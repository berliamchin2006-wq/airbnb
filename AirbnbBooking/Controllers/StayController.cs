using AirbnbBooking.Models;
using AirbnbBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AirbnbBooking.Controllers
{
    /// <summary>
    /// Module 5: In-Stay & Operations Management
    /// Check-in/Check-out workflow, Webcam QR Verification, Guest Service Requests & Issues,
    /// Real-Time Guest–Host SignalR Chat, Notifications & Automated Arrival/Departure Reminders.
    /// </summary>
    [Authorize]
    public class StayController : Controller
    {
        private readonly DB _db;
        private readonly Helper _helper;
        private readonly EmailService _email;

        public StayController(DB db, Helper helper, EmailService email)
        {
            _db = db;
            _helper = helper;
            _email = email;
        }

        // In-Stay Operations Hub (Shows Active/Upcoming Stays & Alerts for Guest, Host, or Admin)
        [HttpGet]
        public async Task<IActionResult> Index()
        {
            int uid = _helper.GetCurrentUserId()!.Value;
            string role = _helper.GetCurrentUserRole();

            var query = _db.Bookings
                .Include(b => b.Property).ThenInclude(p => p.Photos)
                .Include(b => b.Property).ThenInclude(p => p.Host)
                .Include(b => b.Guest)
                .Include(b => b.ServiceRequests)
                .Include(b => b.Messages)
                .Where(b => b.Status == "Confirmed" || b.Status == "CheckedIn");

            if (role == "Guest")
                query = query.Where(b => b.GuestId == uid);
            else if (role == "Host")
                query = query.Where(b => b.Property.HostId == uid);

            var activeStays = await query.OrderBy(b => b.CheckInDate).ToListAsync();

            var today = DateTime.Today;
            ViewBag.ArrivalsSoon = activeStays.Where(b => b.Status == "Confirmed" && b.CheckInDate <= today.AddDays(3)).ToList();
            ViewBag.DeparturesSoon = activeStays.Where(b => b.Status == "CheckedIn" && b.CheckOutDate <= today.AddDays(2)).ToList();

            return View(activeStays);
        }

        // Check-In Transition (Confirmed -> CheckedIn) — Host / Admin ONLY + Stay-Date Enforcement
        [Authorize(Roles = "Host,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CheckIn(int bookingId)
        {
            var booking = await _db.Bookings
                .Include(b => b.Property)
                .Include(b => b.Guest)
                .FirstOrDefaultAsync(b => b.Id == bookingId);

            if (booking == null) return NotFound();
            int uid = _helper.GetCurrentUserId()!.Value;
            if (!_helper.IsOwnerOrAdmin(booking.Property.HostId))
                return Forbid();

            if (booking.Status != "Confirmed")
            {
                TempData["Error"] = $"Booking must be Confirmed to check in (current: {booking.Status}).";
                return RedirectToAction(nameof(Index));
            }

            var today = DateTime.Today;
            if (today < booking.CheckInDate.Date)
            {
                TempData["Error"] = $"Early check-in is not allowed before the scheduled arrival date ({booking.CheckInDate:dd MMM yyyy}).";
                return RedirectToAction("Details", "Booking", new { id = booking.Id });
            }

            if (today > booking.CheckOutDate.Date)
            {
                TempData["Error"] = $"Cannot check in because the scheduled stay window ended on {booking.CheckOutDate:dd MMM yyyy}.";
                return RedirectToAction("Details", "Booking", new { id = booking.Id });
            }

            booking.Status = "CheckedIn";
            booking.CheckedInAt = DateTime.Now;
            await _db.SaveChangesAsync();

            _helper.CreateNotification(_db, booking.GuestId, "Checked In Confirmed",
                $"You are now checked in to {booking.Property.Title} ({booking.BookingReference}). Enjoy your stay!",
                "Arrival", $"/Booking/Details/{booking.Id}");

            _helper.LogAudit(_db, uid, _helper.GetCurrentUserEmail(), "InStay", "GuestCheckedIn",
                $"Host/Admin checked in booking {booking.BookingReference}.", "Info", "Booking", booking.Id);

            TempData["Success"] = $"Check-in recorded for {booking.BookingReference}!";
            return RedirectToAction("Details", "Booking", new { id = booking.Id });
        }

        // Check-Out Transition (CheckedIn -> Completed) — Host / Admin ONLY + Stay-Date Enforcement
        [Authorize(Roles = "Host,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CheckOut(int bookingId)
        {
            var booking = await _db.Bookings
                .Include(b => b.Property)
                .Include(b => b.Guest)
                .FirstOrDefaultAsync(b => b.Id == bookingId);

            if (booking == null) return NotFound();
            int uid = _helper.GetCurrentUserId()!.Value;
            if (!_helper.IsOwnerOrAdmin(booking.Property.HostId))
                return Forbid();

            if (booking.Status != "CheckedIn")
            {
                TempData["Error"] = $"Only Checked-In bookings can be checked out (current: {booking.Status}).";
                return RedirectToAction(nameof(Index));
            }

            if (DateTime.Today < booking.CheckInDate.Date)
            {
                TempData["Error"] = $"Cannot complete check-out before the stay's scheduled arrival date ({booking.CheckInDate:dd MMM yyyy}).";
                return RedirectToAction("Details", "Booking", new { id = booking.Id });
            }

            booking.Status = "Completed";
            booking.CheckedOutAt = DateTime.Now;
            await _db.SaveChangesAsync();

            // Notify both Guest & Host that the 14-day double-blind review window is now open
            _helper.CreateNotification(_db, booking.GuestId, "Stay Completed — Leave a Review",
                $"Thanks for staying at {booking.Property.Title}! Share your 4-category review within 14 days.",
                "Review", "/Review/Pending", saveChanges: false);

            _helper.CreateNotification(_db, booking.Property.HostId, "Guest Checked Out — Rate Guest",
                $"{booking.Guest.FullName} checked out of {booking.Property.Title}. Submit your host review!",
                "Review", "/Review/Pending", saveChanges: false);

            _helper.LogAudit(_db, uid, _helper.GetCurrentUserEmail(), "InStay", "GuestCheckedOut",
                $"Completed checkout for {booking.BookingReference}. 14-day mutual review window opened.",
                "Info", "Booking", booking.Id, saveChanges: false);

            await _db.SaveChangesAsync();

            TempData["Success"] = $"Check-out completed for {booking.BookingReference}! Post-stay mutual reviews are now unlocked.";
            return RedirectToAction("Pending", "Review");
        }

        // =====================================================================
        // Host Webcam QR Scanner & Two-Step Check-In Verification (Lookup -> Confirm)
        // =====================================================================
        [Authorize(Roles = "Host,Admin")]
        [HttpGet]
        public IActionResult QrScanner() => View();

        [Authorize(Roles = "Host,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> LookupQr(string qrToken)
        {
            if (string.IsNullOrWhiteSpace(qrToken))
            {
                return Json(new { ok = false, message = "QR token is empty." });
            }

            string clean = qrToken.Trim();
            int uid = _helper.GetCurrentUserId()!.Value;
            bool isAdmin = _helper.GetCurrentUserRole() == "Admin";

            var booking = await _db.Bookings
                .Include(b => b.Property)
                .Include(b => b.Guest)
                .FirstOrDefaultAsync(b => b.QrCheckInToken == clean || b.BookingReference == clean);

            if (booking == null)
                return Json(new { ok = false, message = "No reservation matches that QR pass or booking reference." });

            if (!isAdmin && booking.Property.HostId != uid)
                return Json(new { ok = false, message = "Access denied: this booking belongs to a different host." });

            var today = DateTime.Today;
            bool canCheckIn = false;
            string? blockReason = null;

            if (booking.Status == "Confirmed")
            {
                if (today < booking.CheckInDate.Date)
                {
                    blockReason = $"Early check-in blocked: scheduled arrival is {booking.CheckInDate:dd MMM yyyy}.";
                }
                else if (today > booking.CheckOutDate.Date)
                {
                    blockReason = $"Expired QR pass: stay window ended on {booking.CheckOutDate:dd MMM yyyy}.";
                }
                else
                {
                    canCheckIn = true;
                }
            }
            else if (booking.Status == "CheckedIn")
            {
                blockReason = booking.CheckedInAt.HasValue
                    ? $"Guest is already checked in (since {booking.CheckedInAt.Value:dd MMM yyyy, hh:mm tt})."
                    : "Guest is already checked in.";
            }
            else
            {
                blockReason = $"Cannot check in while booking status is '{booking.Status}'.";
            }

            return Json(new
            {
                ok = true,
                previewOnly = true,
                bookingId = booking.Id,
                reference = booking.BookingReference,
                qrToken = booking.QrCheckInToken,
                guestName = booking.Guest.FullName,
                guestEmail = booking.Guest.Email,
                guestPhone = booking.Guest.PhoneNumber,
                identityStatus = booking.Guest.IdentityStatus,
                propertyTitle = booking.Property.Title,
                checkInDate = booking.CheckInDate.ToString("dd MMM yyyy"),
                checkOutDate = booking.CheckOutDate.ToString("dd MMM yyyy"),
                guestCount = booking.GuestCount,
                status = booking.Status,
                canCheckIn,
                blockReason,
                message = canCheckIn
                    ? $"Pass verified for {booking.Guest.FullName}. Review guest details below and click Confirm Check-In."
                    : (blockReason ?? $"Booking {booking.BookingReference} found ({booking.Status}).")
            });
        }

        [Authorize(Roles = "Host,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public Task<IActionResult> ConfirmQrCheckIn(string qrToken) => VerifyQr(qrToken, confirm: true);

        [Authorize(Roles = "Host,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> VerifyQr(string qrToken, bool confirm = false)
        {
            if (!confirm)
            {
                return await LookupQr(qrToken);
            }

            if (string.IsNullOrWhiteSpace(qrToken))
            {
                return Json(new { ok = false, message = "QR token is empty." });
            }

            string clean = qrToken.Trim();
            int uid = _helper.GetCurrentUserId()!.Value;
            bool isAdmin = _helper.GetCurrentUserRole() == "Admin";

            var booking = await _db.Bookings
                .Include(b => b.Property)
                .Include(b => b.Guest)
                .FirstOrDefaultAsync(b => b.QrCheckInToken == clean || b.BookingReference == clean);

            if (booking == null)
                return Json(new { ok = false, message = "No reservation matches that QR pass or booking reference." });

            if (!isAdmin && booking.Property.HostId != uid)
                return Json(new { ok = false, message = "Access denied: this booking belongs to a different host." });

            if (booking.Status != "Confirmed")
            {
                return Json(new
                {
                    ok = false,
                    bookingId = booking.Id,
                    reference = booking.BookingReference,
                    status = booking.Status,
                    message = $"Check-in not applied: booking {booking.BookingReference} is currently '{booking.Status}'."
                });
            }

            var today = DateTime.Today;
            if (today < booking.CheckInDate.Date)
            {
                return Json(new
                {
                    ok = false,
                    message = $"Early check-in blocked: scheduled arrival for {booking.BookingReference} is {booking.CheckInDate:dd MMM yyyy}."
                });
            }

            if (today > booking.CheckOutDate.Date)
            {
                return Json(new
                {
                    ok = false,
                    message = $"Expired QR pass: stay window for {booking.BookingReference} ended on {booking.CheckOutDate:dd MMM yyyy}."
                });
            }

            booking.Status = "CheckedIn";
            booking.CheckedInAt = DateTime.Now;
            await _db.SaveChangesAsync();

            _helper.CreateNotification(_db, booking.GuestId, "Checked In Confirmed",
                $"You are now checked in to {booking.Property.Title} ({booking.BookingReference}). Enjoy your stay!",
                "Arrival", $"/Booking/Details/{booking.Id}");

            _helper.LogAudit(_db, uid, _helper.GetCurrentUserEmail(), "InStay", "QrCheckInVerified",
                $"Host confirmed QR check-in ({clean}) for {booking.Guest.FullName} ({booking.BookingReference}).",
                "Info", "Booking", booking.Id);

            return Json(new
            {
                ok = true,
                action = "Checked In",
                status = booking.Status,
                bookingId = booking.Id,
                reference = booking.BookingReference,
                guest = booking.Guest.FullName,
                property = booking.Property.Title,
                checkedInAt = booking.CheckedInAt.Value.ToString("dd MMM yyyy, hh:mm tt"),
                message = $"Check-in confirmed! {booking.Guest.FullName} is now Checked In and has been notified."
            });
        }

        // =====================================================================
        // Guest Service Requests & Issue Tracking
        // =====================================================================
        private async Task<ServiceRequestsPageViewModel> BuildServiceRequestsPageViewModelAsync(int? bookingId, ServiceRequestCreateViewModel? formVm = null)
        {
            int uid = _helper.GetCurrentUserId()!.Value;
            string role = _helper.GetCurrentUserRole();

            var query = _db.ServiceRequests
                .Include(sr => sr.Booking).ThenInclude(b => b.Property)
                .Include(sr => sr.Guest)
                .AsQueryable();

            if (role == "Guest")
                query = query.Where(sr => sr.GuestId == uid);
            else if (role == "Host")
                query = query.Where(sr => sr.Booking.Property.HostId == uid);

            if (bookingId.HasValue)
                query = query.Where(sr => sr.BookingId == bookingId.Value);

            var guestBookings = await _db.Bookings
                .Include(b => b.Property)
                .Where(b => b.GuestId == uid && (b.Status == "Confirmed" || b.Status == "CheckedIn" || b.Status == "Completed"))
                .OrderByDescending(b => b.CheckInDate)
                .ToListAsync();

            var list = await query.OrderByDescending(sr => sr.CreatedAt).ToListAsync();

            var newReq = formVm ?? new ServiceRequestCreateViewModel
            {
                BookingId = bookingId ?? guestBookings.FirstOrDefault()?.Id ?? 0
            };

            return new ServiceRequestsPageViewModel
            {
                Requests = list,
                GuestBookings = guestBookings,
                NewRequest = newReq
            };
        }

        [HttpGet]
        public async Task<IActionResult> ServiceRequests(int? bookingId)
        {
            var pageVm = await BuildServiceRequestsPageViewModelAsync(bookingId);
            return View(pageVm);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateRequest(ServiceRequestCreateViewModel vm)
        {
            var booking = await _db.Bookings
                .Include(b => b.Property)
                .FirstOrDefaultAsync(b => b.Id == vm.BookingId);

            if (booking == null)
            {
                ModelState.AddModelError(nameof(vm.BookingId), "Please select a valid booking.");
            }
            else
            {
                int currentUid = _helper.GetCurrentUserId()!.Value;
                if (booking.GuestId != currentUid && _helper.GetCurrentUserRole() != "Admin")
                    return Forbid();
                if (booking.Status is not ("Confirmed" or "CheckedIn" or "Completed"))
                {
                    ModelState.AddModelError(nameof(vm.BookingId), $"Service requests are only allowed for confirmed, checked-in, or completed stays (current: {booking.Status}).");
                }
            }

            if (vm.PhotoProofFile != null && (ModelState[nameof(vm.PhotoProofFile)]?.Errors.Count ?? 0) == 0)
            {
                var err = _helper.ValidatePhoto(vm.PhotoProofFile);
                if (err != null) ModelState.AddModelError(nameof(vm.PhotoProofFile), err);
            }

            if (!ModelState.IsValid)
            {
                var pageVm = await BuildServiceRequestsPageViewModelAsync(null, vm);
                return View(nameof(ServiceRequests), pageVm);
            }

            int uid = _helper.GetCurrentUserId()!.Value;
            string? savedPhoto = vm.PhotoProofFile != null ? _helper.SavePhoto(vm.PhotoProofFile, "issues") : null;

            var req = new ServiceRequest
            {
                BookingId = vm.BookingId,
                GuestId = uid,
                Category = vm.Category,
                IssueTitle = vm.IssueTitle.Trim(),
                Description = vm.Description.Trim(),
                Priority = vm.Priority,
                PhotoProof = savedPhoto,
                Status = vm.Category == "Safety / Dispute" ? "Escalated" : "Open",
                CreatedAt = DateTime.Now
            };

            _db.ServiceRequests.Add(req);
            await _db.SaveChangesAsync();

            _helper.CreateNotification(_db, booking!.Property.HostId, $"New {req.Priority} Service Request",
                $"{booking.Property.Title}: {req.IssueTitle}", "ServiceRequest", "/Stay/ServiceRequests");

            _helper.LogAudit(_db, uid, _helper.GetCurrentUserEmail(), "InStay", "ServiceRequestCreated",
                $"Logged {req.Priority} request '{req.IssueTitle}' on booking {booking.BookingReference}.",
                req.Priority == "Urgent" ? "Warning" : "Info", "ServiceRequest", req.Id);

            TempData["Success"] = "Service request logged! Your host has been notified.";
            return RedirectToAction(nameof(ServiceRequests));
        }

        [Authorize(Roles = "Host,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateRequest(int id, string status, string? hostResponse, decimal repairCost)
        {
            var req = await _db.ServiceRequests
                .Include(sr => sr.Booking).ThenInclude(b => b.Property)
                .FirstOrDefaultAsync(sr => sr.Id == id);

            if (req == null) return NotFound();
            if (!_helper.IsOwnerOrAdmin(req.Booking.Property.HostId)) return Forbid();

            if (repairCost < 0m || repairCost > 999999.99m)
            {
                TempData["Error"] = "Repair cost must be between RM 0.00 and RM 999,999.99.";
                return RedirectToAction(nameof(ServiceRequests));
            }

            string? cleanResponse = hostResponse?.Trim();
            if (cleanResponse != null && cleanResponse.Length > 1000)
                cleanResponse = cleanResponse[..1000];

            req.Status = status is "Open" or "InProgress" or "Resolved" or "Escalated" ? status : req.Status;
            req.HostResponse = cleanResponse;
            req.RepairCost = Math.Round(repairCost, 2);
            if (req.Status == "Resolved") req.ResolvedAt = DateTime.Now;

            await _db.SaveChangesAsync();

            _helper.CreateNotification(_db, req.GuestId, $"Service Request {req.Status}",
                $"Update on '{req.IssueTitle}': {req.HostResponse ?? "Status updated."}",
                "ServiceRequest", "/Stay/ServiceRequests");

            _helper.LogAudit(_db, _helper.GetCurrentUserId(), _helper.GetCurrentUserEmail(), "InStay", "ServiceRequestUpdated",
                $"Updated service request #{id} to {req.Status}.", "Info", "ServiceRequest", id);

            TempData["Success"] = $"Request #{id} updated to {req.Status}.";
            return RedirectToAction(nameof(ServiceRequests));
        }

        // =====================================================================
        // Real-Time In-Stay Guest–Host Messaging (SignalR + DB Persistence)
        // =====================================================================
        [HttpGet]
        public async Task<IActionResult> Chat(int id)
        {
            var booking = await _db.Bookings
                .Include(b => b.Property).ThenInclude(p => p.Host)
                .Include(b => b.Guest)
                .Include(b => b.Messages.OrderBy(m => m.SentAt)).ThenInclude(m => m.Sender)
                .FirstOrDefaultAsync(b => b.Id == id);

            if (booking == null) return NotFound();
            int uid = _helper.GetCurrentUserId()!.Value;
            if (booking.GuestId != uid && booking.Property.HostId != uid && _helper.GetCurrentUserRole() != "Admin")
                return Forbid();

            // Mark incoming messages read
            foreach (var msg in booking.Messages.Where(m => m.SenderId != uid && !m.IsRead))
            {
                msg.IsRead = true;
            }
            await _db.SaveChangesAsync();

            return View(booking);
        }

        // Fallback non-JS POST for Chat
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SendMessage(int bookingId, string messageText)
        {
            var booking = await _db.Bookings.Include(b => b.Property).FirstOrDefaultAsync(b => b.Id == bookingId);
            if (booking == null) return NotFound();
            int uid = _helper.GetCurrentUserId()!.Value;
            if (booking.GuestId != uid && booking.Property.HostId != uid && _helper.GetCurrentUserRole() != "Admin")
                return Forbid();

            if (!string.IsNullOrWhiteSpace(messageText))
            {
                string clean = messageText.Trim();
                if (clean.Length > 1500) clean = clean[..1500];
                _db.BookingMessages.Add(new BookingMessage
                {
                    BookingId = bookingId,
                    SenderId = uid,
                    MessageText = clean,
                    SentAt = DateTime.Now
                });
                int recipientId = uid == booking.GuestId ? booking.Property.HostId : booking.GuestId;
                if (recipientId != uid)
                {
                    _db.Notifications.Add(new Notification
                    {
                        UserId = recipientId,
                        Title = $"New Message from {_helper.GetCurrentUserFullName()}",
                        Message = clean.Length > 80 ? clean[..80] + "..." : clean,
                        Type = "Booking",
                        LinkUrl = $"/Stay/Chat/{bookingId}",
                        IsRead = false,
                        CreatedAt = DateTime.Now
                    });
                }
                await _db.SaveChangesAsync();
            }

            return RedirectToAction(nameof(Chat), new { id = bookingId });
        }

        // =====================================================================
        // Notification Center & Automated Arrival/Departure Reminders
        // =====================================================================
        [HttpGet]
        public async Task<IActionResult> Notifications()
        {
            int uid = _helper.GetCurrentUserId()!.Value;
            var list = await _db.Notifications
                .Where(n => n.UserId == uid)
                .OrderByDescending(n => n.CreatedAt)
                .Take(50)
                .ToListAsync();
            return View(list);
        }

        [HttpGet]
        public async Task<IActionResult> UnreadCount()
        {
            int uid = _helper.GetCurrentUserId()!.Value;
            int count = await _db.Notifications.CountAsync(n => n.UserId == uid && !n.IsRead);
            return Json(new { count });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MarkAllRead()
        {
            int uid = _helper.GetCurrentUserId()!.Value;
            var unread = await _db.Notifications.Where(n => n.UserId == uid && !n.IsRead).ToListAsync();
            foreach (var n in unread) n.IsRead = true;
            await _db.SaveChangesAsync();
            TempData["Success"] = "All notifications marked as read.";
            return RedirectToAction(nameof(Notifications));
        }

        [Authorize(Roles = "Host,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SendUpcomingReminders()
        {
            int uid = _helper.GetCurrentUserId()!.Value;
            bool isAdmin = _helper.GetCurrentUserRole() == "Admin";
            var horizon = DateTime.Today.AddDays(5);

            var upcoming = await _db.Bookings
                .Include(b => b.Property).ThenInclude(p => p.Host)
                .Include(b => b.Guest)
                .Where(b => (isAdmin || b.Property.HostId == uid) &&
                            ((b.Status == "Confirmed" && b.CheckInDate <= horizon) ||
                             (b.Status == "CheckedIn" && b.CheckOutDate <= horizon)))
                .ToListAsync();

            int sentCount = 0;
            foreach (var b in upcoming)
            {
                bool isArrival = b.Status == "Confirmed";
                string evt = isArrival ? "Check-In Arrival" : "Check-Out Departure";
                string dateStr = (isArrival ? b.CheckInDate : b.CheckOutDate).ToString("dd MMM yyyy");

                _helper.CreateNotification(_db, b.GuestId, $"Upcoming {evt}",
                    $"Reminder: {evt} for {b.Property.Title} ({b.BookingReference}) on {dateStr}.",
                    isArrival ? "Arrival" : "Departure", $"/Booking/Details/{b.Id}", saveChanges: false);

                _helper.CreateNotification(_db, b.Property.HostId, $"Host {evt} Alert",
                    $"{b.Guest.FullName} — {evt} at {b.Property.Title} on {dateStr}.",
                    isArrival ? "Arrival" : "Departure", "/Stay/Index", saveChanges: false);

                await _email.SendStayReminderAsync(b.Guest.Email, b.Guest.FullName, evt, b.BookingReference, b.Property.Title, dateStr);
                sentCount++;
            }

            if (sentCount > 0)
            {
                await _db.SaveChangesAsync();
            }

            TempData["Success"] = $"Dispatched arrival/departure reminders for {sentCount} upcoming stay(s).";
            return RedirectToAction(nameof(Index));
        }
    }
}
