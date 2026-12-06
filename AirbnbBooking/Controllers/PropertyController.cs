using System.Globalization;
using System.Text;
using AirbnbBooking.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualBasic.FileIO;

namespace AirbnbBooking.Controllers
{
    /// <summary>
    /// Module 2 (Combined): Property Listing, Search & Discovery
    /// Full Host CRUD, Multi-Photo Gallery + Primary Designation, Amenities, Seasonal Rates,
    /// Dynamic AJAX Search/Filter/Sort/Paging, Real-Time Availability Exclusion, Leaflet Map & Wishlists.
    /// </summary>
    public class PropertyController : Controller
    {
        private readonly DB _db;
        private readonly Helper _helper;

        public PropertyController(DB db, Helper helper)
        {
            _db = db;
            _helper = helper;
        }

        // =====================================================================
        // Public Discovery & Dynamic Search (Full Page + AJAX Partial)
        // =====================================================================
        [HttpGet]
        public async Task<IActionResult> Catalog(PropertySearchViewModel filter)
        {
            var now = DateTime.Now;
            bool hasPendingToPublish = await _db.Reviews.AnyAsync(r =>
                !r.IsPublished &&
                ((r.GuestSubmittedAt != null && r.HostSubmittedAt != null) ||
                 (r.GuestSubmittedAt != null && r.PublishDeadline <= now)));
            if (hasPendingToPublish)
            {
                await _helper.SyncReviewVisibilityAndAggregateAsync(_db);
            }

            var vm = await ExecuteSearchAsync(filter);
            return View(vm);
        }

        [HttpGet]
        public async Task<IActionResult> SearchAjax(PropertySearchViewModel filter)
        {
            var vm = await ExecuteSearchAsync(filter);
            return PartialView("_PropertyCatalogGrid", vm);
        }

        private async Task<PropertySearchViewModel> ExecuteSearchAsync(PropertySearchViewModel filter)
        {
            var query = _db.Properties
                .Include(p => p.Photos)
                .Include(p => p.Host)
                .Include(p => p.PropertyAmenities).ThenInclude(pa => pa.Amenity)
                .Include(p => p.SeasonalRates)
                .Where(p => p.IsActive)
                .AsQueryable();

            if (!string.IsNullOrWhiteSpace(filter.Query))
            {
                string q = filter.Query.Trim().ToLower();
                query = query.Where(p =>
                    p.Title.ToLower().Contains(q) ||
                    p.City.ToLower().Contains(q) ||
                    p.State.ToLower().Contains(q) ||
                    p.Description.ToLower().Contains(q));
            }

            if (!string.IsNullOrWhiteSpace(filter.City))
            {
                query = query.Where(p => p.City == filter.City);
            }

            if (!string.IsNullOrWhiteSpace(filter.PropertyType))
            {
                query = query.Where(p => p.PropertyType == filter.PropertyType);
            }

            if (filter.Guests.HasValue && filter.Guests.Value > 0)
            {
                query = query.Where(p => p.MaxGuests >= filter.Guests.Value);
            }

            // Convert MinPrice / MaxPrice from active display currency back to MYR for accurate filtering
            string activeCurrency = _helper.GetActiveCurrency();
            decimal toMyrRate = activeCurrency switch
            {
                "USD" => 4.45m,
                "SGD" => 3.32m,
                _ => 1m
            };

            if (filter.MinPrice.HasValue && filter.MinPrice.Value >= 0)
            {
                decimal minMyr = Math.Round(filter.MinPrice.Value * toMyrRate, 2);
                query = query.Where(p => p.BaseNightlyRate >= minMyr);
            }

            if (filter.MaxPrice.HasValue && filter.MaxPrice.Value > 0)
            {
                decimal maxMyr = Math.Round(filter.MaxPrice.Value * toMyrRate, 2);
                query = query.Where(p => p.BaseNightlyRate <= maxMyr);
            }

            // Amenity filtering (must contain all selected amenities)
            if (filter.SelectedAmenityIds != null && filter.SelectedAmenityIds.Count > 0)
            {
                foreach (var amenityId in filter.SelectedAmenityIds)
                {
                    int aid = amenityId;
                    query = query.Where(p => p.PropertyAmenities.Any(pa => pa.AmenityId == aid));
                }
            }

            // Real-time availability check: exclude properties with overlapping active bookings
            if (filter.CheckIn.HasValue && filter.CheckOut.HasValue && filter.CheckOut.Value.Date > filter.CheckIn.Value.Date)
            {
                await _helper.ExpireStalePendingBookingsAsync(_db);
                var reqStart = filter.CheckIn.Value.Date;
                var reqEnd = filter.CheckOut.Value.Date;

                query = query.Where(p => !p.Bookings.Any(b =>
                    b.Status != "Cancelled" &&
                    b.CheckInDate < reqEnd &&
                    b.CheckOutDate > reqStart));
            }

            // Dynamic sorting
            query = filter.SortBy switch
            {
                "price_asc" => query.OrderBy(p => p.BaseNightlyRate),
                "price_desc" => query.OrderByDescending(p => p.BaseNightlyRate),
                "rating" => query.OrderByDescending(p => p.AverageRating).ThenByDescending(p => p.ReviewCount),
                "newest" => query.OrderByDescending(p => p.CreatedAt),
                _ => query.OrderByDescending(p => p.AverageRating).ThenBy(p => p.Id)
            };

            filter.Page = Math.Max(1, filter.Page);
            filter.PageSize = 9;
            filter.TotalCount = await query.CountAsync();
            filter.Results = await query
                .Skip((filter.Page - 1) * filter.PageSize)
                .Take(filter.PageSize)
                .ToListAsync();

            filter.AvailableAmenities = await _db.Amenities.OrderBy(a => a.Category).ThenBy(a => a.Name).ToListAsync();
            filter.AvailableCities = await _db.Properties
                .Where(p => p.IsActive)
                .Select(p => p.City)
                .Distinct()
                .OrderBy(c => c)
                .ToListAsync();

            var uid = _helper.GetCurrentUserId();
            if (uid.HasValue)
            {
                filter.WishlistedPropertyIds = (await _db.Wishlists
                    .Where(w => w.GuestId == uid.Value)
                    .Select(w => w.PropertyId)
                    .ToListAsync()).ToHashSet();
            }

            return filter;
        }

        // =====================================================================
        // Property Detail View (Gallery, Map, Seasonal Rates, Reviews, Booking Widget)
        // =====================================================================
        [HttpGet]
        public async Task<IActionResult> Details(int id, DateTime? checkIn = null, DateTime? checkOut = null, int? guests = null)
        {
            await _helper.SyncReviewVisibilityAndAggregateAsync(_db, id);

            var prop = await _db.Properties
                .Include(p => p.Host)
                .Include(p => p.Photos.OrderByDescending(ph => ph.IsPrimary).ThenBy(ph => ph.DisplayOrder))
                .Include(p => p.PropertyAmenities).ThenInclude(pa => pa.Amenity)
                .Include(p => p.SeasonalRates.OrderBy(s => s.StartDate))
                .FirstOrDefaultAsync(p => p.Id == id);

            if (prop == null) return NotFound();
            if (!prop.IsActive && !_helper.IsOwnerOrAdmin(prop.HostId)) return NotFound();

            var reviews = await _db.Reviews
                .Include(r => r.Guest)
                .Where(r => r.PropertyId == id && r.IsPublished && r.GuestSubmittedAt != null)
                .OrderByDescending(r => r.CreatedAt)
                .ToListAsync();

            var uid = _helper.GetCurrentUserId();
            string? savedFolder = null;
            List<string> wishlistFolders = [];
            if (uid.HasValue)
            {
                var userWishlists = await _db.Wishlists.AsNoTracking()
                    .Where(w => w.GuestId == uid.Value)
                    .Select(w => new { w.PropertyId, w.FolderName })
                    .ToListAsync();
                savedFolder = userWishlists.FirstOrDefault(w => w.PropertyId == id)?.FolderName;
                wishlistFolders = userWishlists
                    .Select(w => w.FolderName)
                    .Where(f => !string.IsNullOrWhiteSpace(f))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(f => f)
                    .ToList();
            }

            var defaultIn = checkIn.HasValue && checkIn.Value.Date >= DateTime.Today ? checkIn.Value.Date : DateTime.Today.AddDays(3);
            var defaultOut = checkOut.HasValue && checkOut.Value.Date > defaultIn ? checkOut.Value.Date : defaultIn.AddDays(3);
            int defaultGuests = guests.HasValue && guests.Value >= 1 ? Math.Min(guests.Value, prop.MaxGuests) : Math.Min(2, prop.MaxGuests);

            var votedCsv = HttpContext.Session.GetString("VotedReviews") ?? "";
            var votedReviewIds = votedCsv
                .Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => int.TryParse(s, out int rid) ? rid : 0)
                .Where(rid => rid > 0)
                .ToHashSet();

            var vm = new PropertyDetailViewModel
            {
                Property = prop,
                PublishedReviews = reviews,
                IsWishlisted = savedFolder != null,
                SavedWishlistFolder = savedFolder,
                WishlistFolders = wishlistFolders,
                AvgCleanliness = reviews.Count > 0 ? Math.Round(reviews.Average(r => r.CleanlinessRating ?? 5), 2) : 0,
                AvgAccuracy = reviews.Count > 0 ? Math.Round(reviews.Average(r => r.AccuracyRating ?? 5), 2) : 0,
                AvgCommunication = reviews.Count > 0 ? Math.Round(reviews.Average(r => r.CommunicationRating ?? 5), 2) : 0,
                AvgLocation = reviews.Count > 0 ? Math.Round(reviews.Average(r => r.LocationRating ?? 5), 2) : 0,
                VotedReviewIds = votedReviewIds,
                BookingForm = new BookingCreateViewModel
                {
                    PropertyId = prop.Id,
                    CheckInDate = defaultIn,
                    CheckOutDate = defaultOut,
                    GuestCount = defaultGuests
                }
            };

            return View(vm);
        }

        // =====================================================================
        // Host Property Management (CRUD, Multi-Photo, Seasonal Rates, Batch)
        // =====================================================================
        [Authorize(Roles = "Host,Admin")]
        [HttpGet]
        public async Task<IActionResult> MyProperties()
        {
            int uid = _helper.GetCurrentUserId()!.Value;
            bool isAdmin = _helper.GetCurrentUserRole() == "Admin";

            var props = await _db.Properties
                .Include(p => p.Photos)
                .Include(p => p.SeasonalRates)
                .Include(p => p.Bookings)
                .Where(p => isAdmin || p.HostId == uid)
                .OrderByDescending(p => p.CreatedAt)
                .ToListAsync();

            return View(props);
        }

        [Authorize(Roles = "Host,Admin")]
        [HttpGet]
        public async Task<IActionResult> Create()
        {
            var vm = new PropertyFormViewModel
            {
                AllAmenities = await _db.Amenities.OrderBy(a => a.Category).ThenBy(a => a.Name).ToListAsync()
            };
            return View(vm);
        }

        [Authorize(Roles = "Host,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(PropertyFormViewModel vm, string? publishAction = null)
        {
            bool publishNow = !string.Equals(publishAction, "draft", StringComparison.OrdinalIgnoreCase);
            vm.IsActive = publishNow;

            if (vm.Photos != null && (ModelState[nameof(vm.Photos)]?.Errors.Count ?? 0) == 0)
            {
                foreach (var file in vm.Photos)
                {
                    var err = _helper.ValidatePhoto(file);
                    if (err != null) ModelState.AddModelError(nameof(vm.Photos), $"{file.FileName}: {err}");
                }
            }

            if (!ModelState.IsValid)
            {
                vm.AllAmenities = await _db.Amenities.OrderBy(a => a.Category).ThenBy(a => a.Name).ToListAsync();
                return View(vm);
            }

            int uid = _helper.GetCurrentUserId()!.Value;
            var prop = new Property
            {
                HostId = uid,
                Title = vm.Title.Trim(),
                PropertyType = vm.PropertyType,
                Address = vm.Address.Trim(),
                City = vm.City.Trim(),
                State = vm.State.Trim(),
                Postcode = vm.Postcode.Trim(),
                Latitude = vm.Latitude,
                Longitude = vm.Longitude,
                Description = vm.Description.Trim(),
                MaxGuests = vm.MaxGuests,
                Bedrooms = vm.Bedrooms,
                Beds = vm.Beds,
                Bathrooms = vm.Bathrooms,
                BaseNightlyRate = vm.BaseNightlyRate,
                CleaningFee = vm.CleaningFee,
                CustomWeekendRate = vm.CustomWeekendRate,
                CancellationPolicy = vm.CancellationPolicy,
                HouseRules = vm.HouseRules.Trim(),
                IsActive = vm.IsActive,
                CreatedAt = DateTime.Now
            };

            _db.Properties.Add(prop);
            await _db.SaveChangesAsync();

            // Amenity tagging (validate IDs exist to prevent FK violation)
            if (vm.SelectedAmenityIds != null && vm.SelectedAmenityIds.Count > 0)
            {
                var distinctIds = vm.SelectedAmenityIds.Distinct().ToList();
                var validIds = await _db.Amenities
                    .Where(a => distinctIds.Contains(a.Id))
                    .Select(a => a.Id)
                    .ToListAsync();
                foreach (var aid in validIds)
                {
                    _db.PropertyAmenities.Add(new PropertyAmenity { PropertyId = prop.Id, AmenityId = aid });
                }
            }

            // Multi-photo gallery save with primary designation
            if (vm.Photos != null && vm.Photos.Count > 0)
            {
                int primaryIdx = (vm.PrimaryPhotoIndex >= 0 && vm.PrimaryPhotoIndex < vm.Photos.Count) ? vm.PrimaryPhotoIndex : 0;
                int idx = 0;
                foreach (var file in vm.Photos)
                {
                    string saved = _helper.SavePhoto(file, "properties");
                    _db.PropertyPhotos.Add(new PropertyPhoto
                    {
                        PropertyId = prop.Id,
                        FileName = saved,
                        IsPrimary = idx == primaryIdx,
                        DisplayOrder = idx + 1
                    });
                    idx++;
                }
            }
            else
            {
                _db.PropertyPhotos.Add(new PropertyPhoto
                {
                    PropertyId = prop.Id,
                    FileName = "/images/properties/photo-1502672260266-1c1ef2d93688.jpg",
                    IsPrimary = true,
                    DisplayOrder = 1
                });
            }

            await _db.SaveChangesAsync();

            _helper.LogAudit(_db, uid, _helper.GetCurrentUserEmail(), "Property", "PropertyCreated",
                $"Created listing '{prop.Title}' in {prop.City} (RM {prop.BaseNightlyRate:N2}/night, Published={prop.IsActive}).", "Info", "Property", prop.Id);

            TempData["Success"] = prop.IsActive
                ? $"Listing \"{prop.Title}\" is now published and visible to guests! You can also configure custom seasonal rates below."
                : $"Listing \"{prop.Title}\" saved as a draft. Click Publish Listing whenever you're ready to go live.";
            return RedirectToAction(nameof(Edit), new { id = prop.Id });
        }

        private async Task<PropertyFormViewModel> BuildEditViewModelAsync(Property prop, SeasonalRateInputViewModel? seasonalRateForm = null)
        {
            return new PropertyFormViewModel
            {
                Id = prop.Id,
                Title = prop.Title,
                PropertyType = prop.PropertyType,
                Address = prop.Address,
                City = prop.City,
                State = prop.State,
                Postcode = prop.Postcode,
                Latitude = prop.Latitude,
                Longitude = prop.Longitude,
                Description = prop.Description,
                MaxGuests = prop.MaxGuests,
                Bedrooms = prop.Bedrooms,
                Beds = prop.Beds,
                Bathrooms = prop.Bathrooms,
                BaseNightlyRate = prop.BaseNightlyRate,
                CleaningFee = prop.CleaningFee,
                CustomWeekendRate = prop.CustomWeekendRate,
                CancellationPolicy = prop.CancellationPolicy,
                HouseRules = prop.HouseRules,
                IsActive = prop.IsActive,
                SelectedAmenityIds = prop.PropertyAmenities.Select(pa => pa.AmenityId).ToList(),
                AllAmenities = await _db.Amenities.OrderBy(a => a.Category).ThenBy(a => a.Name).ToListAsync(),
                ExistingPhotos = prop.Photos.OrderByDescending(ph => ph.IsPrimary).ThenBy(ph => ph.DisplayOrder).ToList(),
                ExistingSeasonalRates = prop.SeasonalRates.OrderBy(s => s.StartDate).ToList(),
                NewSeasonalRate = seasonalRateForm ?? new SeasonalRateInputViewModel { PropertyId = prop.Id }
            };
        }

        [Authorize(Roles = "Host,Admin")]
        [HttpGet]
        public async Task<IActionResult> Edit(int id)
        {
            var prop = await _db.Properties
                .Include(p => p.Photos.OrderByDescending(ph => ph.IsPrimary).ThenBy(ph => ph.DisplayOrder))
                .Include(p => p.PropertyAmenities)
                .Include(p => p.SeasonalRates.OrderBy(s => s.StartDate))
                .FirstOrDefaultAsync(p => p.Id == id);

            if (prop == null) return NotFound();

            // ABAC: Ensure host owns this property (or is Admin)
            if (!_helper.IsOwnerOrAdmin(prop.HostId))
            {
                _helper.LogAudit(_db, _helper.GetCurrentUserId(), _helper.GetCurrentUserEmail(), "Security", "UnauthorizedEditAttempt",
                    $"Blocked unauthorized edit attempt on Property #{id} owned by Host #{prop.HostId}.", "Critical", "Property", id);
                return Forbid();
            }

            var vm = await BuildEditViewModelAsync(prop);
            return View(vm);
        }

        [Authorize(Roles = "Host,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(PropertyFormViewModel vm)
        {
            var prop = await _db.Properties
                .Include(p => p.Photos)
                .Include(p => p.PropertyAmenities)
                .Include(p => p.SeasonalRates)
                .FirstOrDefaultAsync(p => p.Id == vm.Id);

            if (prop == null) return NotFound();
            if (!_helper.IsOwnerOrAdmin(prop.HostId)) return Forbid();

            if (vm.Photos != null && (ModelState[nameof(vm.Photos)]?.Errors.Count ?? 0) == 0)
            {
                foreach (var file in vm.Photos)
                {
                    var err = _helper.ValidatePhoto(file);
                    if (err != null) ModelState.AddModelError(nameof(vm.Photos), $"{file.FileName}: {err}");
                }
            }

            if (!ModelState.IsValid)
            {
                vm.IsActive = prop.IsActive;
                vm.AllAmenities = await _db.Amenities.OrderBy(a => a.Category).ThenBy(a => a.Name).ToListAsync();
                vm.ExistingPhotos = prop.Photos.OrderByDescending(ph => ph.IsPrimary).ThenBy(ph => ph.DisplayOrder).ToList();
                vm.ExistingSeasonalRates = prop.SeasonalRates.OrderBy(s => s.StartDate).ToList();
                vm.NewSeasonalRate = new SeasonalRateInputViewModel { PropertyId = prop.Id };
                return View(vm);
            }

            prop.Title = vm.Title.Trim();
            prop.PropertyType = vm.PropertyType;
            prop.Address = vm.Address.Trim();
            prop.City = vm.City.Trim();
            prop.State = vm.State.Trim();
            prop.Postcode = vm.Postcode.Trim();
            prop.Latitude = vm.Latitude;
            prop.Longitude = vm.Longitude;
            prop.Description = vm.Description.Trim();
            prop.MaxGuests = vm.MaxGuests;
            prop.Bedrooms = vm.Bedrooms;
            prop.Beds = vm.Beds;
            prop.Bathrooms = vm.Bathrooms;
            prop.BaseNightlyRate = vm.BaseNightlyRate;
            prop.CleaningFee = vm.CleaningFee;
            prop.CustomWeekendRate = vm.CustomWeekendRate;
            prop.CancellationPolicy = vm.CancellationPolicy;
            prop.HouseRules = vm.HouseRules.Trim();
            // Visibility (IsActive) is managed explicitly via the Publish / Unpublish button (TogglePublish)

            // Replace amenity tags (validate IDs exist to prevent FK violation)
            _db.PropertyAmenities.RemoveRange(prop.PropertyAmenities);
            if (vm.SelectedAmenityIds != null && vm.SelectedAmenityIds.Count > 0)
            {
                var distinctIds = vm.SelectedAmenityIds.Distinct().ToList();
                var validIds = await _db.Amenities
                    .Where(a => distinctIds.Contains(a.Id))
                    .Select(a => a.Id)
                    .ToListAsync();
                foreach (var aid in validIds)
                {
                    _db.PropertyAmenities.Add(new PropertyAmenity { PropertyId = prop.Id, AmenityId = aid });
                }
            }

            // Append newly uploaded photos
            if (vm.Photos != null && vm.Photos.Count > 0)
            {
                int nextOrder = prop.Photos.Count > 0 ? prop.Photos.Max(p => p.DisplayOrder) + 1 : 1;
                bool hasPrimary = prop.Photos.Any(p => p.IsPrimary);
                foreach (var file in vm.Photos)
                {
                    string saved = _helper.SavePhoto(file, "properties");
                    _db.PropertyPhotos.Add(new PropertyPhoto
                    {
                        PropertyId = prop.Id,
                        FileName = saved,
                        IsPrimary = !hasPrimary,
                        DisplayOrder = nextOrder++
                    });
                    hasPrimary = true;
                }
            }

            await _db.SaveChangesAsync();

            _helper.LogAudit(_db, _helper.GetCurrentUserId(), _helper.GetCurrentUserEmail(), "Property", "PropertyUpdated",
                $"Updated listing '{prop.Title}' (#{prop.Id}).", "Info", "Property", prop.Id);

            TempData["Success"] = "Property updated successfully.";
            return RedirectToAction(nameof(Edit), new { id = prop.Id });
        }

        [Authorize(Roles = "Host,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> TogglePublish(int id, string? returnTo = null)
        {
            var prop = await _db.Properties.FirstOrDefaultAsync(p => p.Id == id);
            if (prop == null) return NotFound();
            if (!_helper.IsOwnerOrAdmin(prop.HostId)) return Forbid();

            prop.IsActive = !prop.IsActive;
            await _db.SaveChangesAsync();

            _helper.LogAudit(_db, _helper.GetCurrentUserId(), _helper.GetCurrentUserEmail(), "Property",
                prop.IsActive ? "PropertyPublished" : "PropertyUnpublished",
                $"{(prop.IsActive ? "Published" : "Unpublished")} listing '{prop.Title}' (#{prop.Id}).",
                "Info", "Property", prop.Id);

            TempData["Success"] = prop.IsActive
                ? $"\"{prop.Title}\" is now published and visible to guests."
                : $"\"{prop.Title}\" has been unpublished and moved to drafts.";

            if (string.Equals(returnTo, "edit", StringComparison.OrdinalIgnoreCase))
            {
                return RedirectToAction(nameof(Edit), new { id = prop.Id });
            }
            return RedirectToAction(nameof(MyProperties));
        }

        [Authorize(Roles = "Host,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SetPrimaryPhoto(int propertyId, int photoId)
        {
            var prop = await _db.Properties.Include(p => p.Photos).FirstOrDefaultAsync(p => p.Id == propertyId);
            if (prop == null) return NotFound();
            if (!_helper.IsOwnerOrAdmin(prop.HostId)) return Forbid();

            foreach (var ph in prop.Photos)
            {
                ph.IsPrimary = ph.Id == photoId;
            }
            await _db.SaveChangesAsync();
            TempData["Success"] = "Primary cover photo updated.";
            return RedirectToAction(nameof(Edit), new { id = propertyId });
        }

        [Authorize(Roles = "Host,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeletePhoto(int propertyId, int photoId)
        {
            var prop = await _db.Properties.Include(p => p.Photos).FirstOrDefaultAsync(p => p.Id == propertyId);
            if (prop == null) return NotFound();
            if (!_helper.IsOwnerOrAdmin(prop.HostId)) return Forbid();

            var photo = prop.Photos.FirstOrDefault(ph => ph.Id == photoId);
            if (photo != null && prop.Photos.Count > 1)
            {
                bool wasPrimary = photo.IsPrimary;
                string deletedFileName = photo.FileName;
                _db.PropertyPhotos.Remove(photo);
                await _db.SaveChangesAsync();

                _helper.DeleteUploadedFile(deletedFileName, "properties");

                if (wasPrimary)
                {
                    var firstRemaining = await _db.PropertyPhotos.FirstOrDefaultAsync(p => p.PropertyId == propertyId);
                    if (firstRemaining != null)
                    {
                        firstRemaining.IsPrimary = true;
                        await _db.SaveChangesAsync();
                    }
                }
                TempData["Success"] = "Photo removed from gallery.";
            }
            else
            {
                TempData["Error"] = "A listing must keep at least one photo.";
            }

            return RedirectToAction(nameof(Edit), new { id = propertyId });
        }

        // Custom Seasonal Rate Management
        [Authorize(Roles = "Host,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddSeasonalRate(SeasonalRateInputViewModel vm)
        {
            var prop = await _db.Properties
                .Include(p => p.Photos)
                .Include(p => p.PropertyAmenities)
                .Include(p => p.SeasonalRates)
                .FirstOrDefaultAsync(p => p.Id == vm.PropertyId);
            if (prop == null) return NotFound();
            if (!_helper.IsOwnerOrAdmin(prop.HostId)) return Forbid();

            if (ModelState.IsValid)
            {
                bool overlaps = await _db.SeasonalRates.AnyAsync(s =>
                    s.PropertyId == vm.PropertyId &&
                    s.StartDate <= vm.EndDate.Date &&
                    s.EndDate >= vm.StartDate.Date);

                if (overlaps)
                {
                    ModelState.AddModelError(nameof(vm.StartDate), "This seasonal rate overlaps with an existing seasonal date range.");
                }
            }

            if (!ModelState.IsValid)
            {
                ViewData["ActiveForm"] = "SeasonalRate";
                var editVm = await BuildEditViewModelAsync(prop, vm);
                return View("Edit", editVm);
            }

            _db.SeasonalRates.Add(new SeasonalRate
            {
                PropertyId = vm.PropertyId,
                SeasonName = vm.SeasonName.Trim(),
                StartDate = vm.StartDate.Date,
                EndDate = vm.EndDate.Date,
                NightlyRate = vm.NightlyRate
            });
            await _db.SaveChangesAsync();

            _helper.LogAudit(_db, _helper.GetCurrentUserId(), _helper.GetCurrentUserEmail(), "Property", "SeasonalRateAdded",
                $"Added seasonal rate '{vm.SeasonName}' (RM {vm.NightlyRate:N2}) to Property #{vm.PropertyId}.", "Info", "Property", vm.PropertyId);

            TempData["Success"] = $"Seasonal rate \"{vm.SeasonName}\" added.";
            return RedirectToAction(nameof(Edit), new { id = vm.PropertyId });
        }

        [Authorize(Roles = "Host,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteSeasonalRate(int id)
        {
            var rate = await _db.SeasonalRates.Include(s => s.Property).FirstOrDefaultAsync(s => s.Id == id);
            if (rate == null) return NotFound();
            if (!_helper.IsOwnerOrAdmin(rate.Property.HostId)) return Forbid();

            int pid = rate.PropertyId;
            _db.SeasonalRates.Remove(rate);
            await _db.SaveChangesAsync();
            TempData["Success"] = "Seasonal rate removed.";
            return RedirectToAction(nameof(Edit), new { id = pid });
        }

        [Authorize(Roles = "Host,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id)
        {
            var prop = await _db.Properties
                .Include(p => p.Photos)
                .Include(p => p.Bookings)
                .Include(p => p.Reviews)
                .FirstOrDefaultAsync(p => p.Id == id);
            if (prop == null) return NotFound();
            if (!_helper.IsOwnerOrAdmin(prop.HostId)) return Forbid();

            bool hasActiveBookings = prop.Bookings.Any(b => b.Status is "Confirmed" or "CheckedIn" or "Pending");
            bool hasHistory = prop.Bookings.Count > 0 || prop.Reviews.Count > 0;
            if (hasActiveBookings || hasHistory)
            {
                prop.IsActive = false;
                await _db.SaveChangesAsync();

                _helper.LogAudit(_db, _helper.GetCurrentUserId(), _helper.GetCurrentUserEmail(), "Property", "PropertyArchived",
                    $"Unpublished listing '{prop.Title}' (#{id}) to preserve reservation/review history.", "Warning", "Property", id);

                TempData["Error"] = hasActiveBookings
                    ? "Listing has active reservations so it was unpublished instead of permanently deleted."
                    : "Listing has past booking/review records so it was unpublished to preserve financial & review history.";
                return RedirectToAction(nameof(MyProperties));
            }

            var uploadedPhotos = prop.Photos.Select(ph => ph.FileName).ToList();
            _db.Properties.Remove(prop);
            await _db.SaveChangesAsync();

            foreach (var photoFile in uploadedPhotos)
            {
                _helper.DeleteUploadedFile(photoFile, "properties");
            }

            _helper.LogAudit(_db, _helper.GetCurrentUserId(), _helper.GetCurrentUserEmail(), "Property", "PropertyDeleted",
                $"Deleted listing '{prop.Title}' (#{id}).", "Warning", "Property", id);

            TempData["Success"] = "Property listing deleted.";
            return RedirectToAction(nameof(MyProperties));
        }

        // Batch Operations for Hosts (Publish / Unpublish / Adjust Price %)
        [Authorize(Roles = "Host,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> BatchAction(int[] selectedIds, string batchOperation, decimal? pricePercent)
        {
            if (selectedIds == null || selectedIds.Length == 0)
            {
                TempData["Error"] = "Select at least one property to perform a batch action.";
                return RedirectToAction(nameof(MyProperties));
            }

            if (batchOperation == "adjust_price" && (!pricePercent.HasValue || pricePercent.Value is < -50 or > 100))
            {
                TempData["Error"] = "Price adjustment percentage must be between -50% and +100%.";
                return RedirectToAction(nameof(MyProperties));
            }

            int uid = _helper.GetCurrentUserId()!.Value;
            bool isAdmin = _helper.GetCurrentUserRole() == "Admin";

            var props = await _db.Properties
                .Where(p => selectedIds.Contains(p.Id) && (isAdmin || p.HostId == uid))
                .ToListAsync();

            foreach (var p in props)
            {
                switch (batchOperation)
                {
                    case "publish":
                        p.IsActive = true;
                        break;
                    case "unpublish":
                        p.IsActive = false;
                        break;
                    case "adjust_price" when pricePercent.HasValue && pricePercent.Value is >= -50 and <= 100:
                        decimal factor = 1m + (pricePercent.Value / 100m);
                        p.BaseNightlyRate = Math.Max(20m, Math.Round(p.BaseNightlyRate * factor, 2));
                        p.CustomWeekendRate = Math.Max(20m, Math.Round(p.CustomWeekendRate * factor, 2));
                        break;
                }
            }

            await _db.SaveChangesAsync();
            _helper.LogAudit(_db, uid, _helper.GetCurrentUserEmail(), "Property", "BatchPropertyUpdate",
                $"Applied batch operation '{batchOperation}' to {props.Count} listings.", "Info");

            TempData["Success"] = $"Batch action applied to {props.Count} listing(s).";
            return RedirectToAction(nameof(MyProperties));
        }

        private static readonly HashSet<string> AllowedPropertyTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            "Condominium", "Villa", "Townhouse", "Chalet", "Studio", "Apartment", "Bungalow"
        };

        private static (double Lat, double Lng) ResolveDefaultCityCoordinates(string city)
        {
            return city.Trim().ToLowerInvariant() switch
            {
                "george town" or "penang" => (5.4141, 100.3288),
                "langkawi" => (6.3500, 99.8000),
                "melaka" or "malacca" => (2.1896, 102.2501),
                "kota kinabalu" => (5.9804, 116.0735),
                "cameron highlands" => (4.4721, 101.3756),
                "ipoh" => (4.5975, 101.0901),
                "johor bahru" => (1.4927, 103.7414),
                "kuching" => (1.5533, 110.3592),
                "subang jaya" or "petaling jaya" => (3.0738, 101.5183),
                _ => (3.1390, 101.6869)
            };
        }

        // Batch CSV Import for Hosts (ViewModel-bound + RFC-4180 TextFieldParser + Row Validation + Transaction)
        [Authorize(Roles = "Host,Admin")]
        [HttpGet]
        public IActionResult BatchImport() => View(new BatchImportViewModel());

        [Authorize(Roles = "Host,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> BatchImport(BatchImportViewModel vm)
        {
            if ((ModelState[nameof(vm.CsvFile)]?.Errors.Count ?? 0) == 0)
            {
                if (vm.CsvFile == null || vm.CsvFile.Length == 0)
                {
                    ModelState.AddModelError(nameof(vm.CsvFile), "Please choose a non-empty .csv file.");
                }
                else if (!vm.CsvFile.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
                {
                    ModelState.AddModelError(nameof(vm.CsvFile), "Only .csv files are accepted for batch import.");
                }
                else if (vm.CsvFile.Length > 2 * 1024 * 1024)
                {
                    ModelState.AddModelError(nameof(vm.CsvFile), "CSV file size cannot exceed 2 MB.");
                }
            }

            if (!ModelState.IsValid)
            {
                return View(vm);
            }

            int uid = _helper.GetCurrentUserId()!.Value;
            var validProperties = new List<Property>();
            var rowErrors = new List<string>();
            int rowNumber = 1;

            try
            {
                using var stream = vm.CsvFile!.OpenReadStream();
                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                using var parser = new TextFieldParser(reader)
                {
                    TextFieldType = FieldType.Delimited,
                    HasFieldsEnclosedInQuotes = true,
                    TrimWhiteSpace = true
                };
                parser.SetDelimiters(",");

                // Skip header row
                if (!parser.EndOfData)
                {
                    parser.ReadFields();
                }

                const int maxCsvRows = 500;
                while (!parser.EndOfData)
                {
                    rowNumber++;
                    if (rowNumber - 1 > maxCsvRows)
                    {
                        rowErrors.Add($"Row limit exceeded: maximum {maxCsvRows} listings per CSV upload.");
                        break;
                    }
                    string[]? cols;
                    try
                    {
                        cols = parser.ReadFields();
                    }
                    catch (MalformedLineException ex)
                    {
                        rowErrors.Add($"Row {rowNumber}: Malformed CSV syntax ({ex.Message}).");
                        continue;
                    }

                    if (cols == null || cols.All(string.IsNullOrWhiteSpace)) continue;

                    if (cols.Length < 8)
                    {
                        rowErrors.Add($"Row {rowNumber}: Expected at least 8 columns (Title, PropertyType, Address, City, State, Postcode, BaseNightlyRate, MaxGuests).");
                        continue;
                    }

                    var errorsForRow = new List<string>();
                    string title = cols[0].Trim();
                    string rawType = cols[1].Trim();
                    string address = cols[2].Trim();
                    string city = cols[3].Trim();
                    string state = cols[4].Trim();
                    string postcode = cols[5].Trim();
                    string rateStr = cols[6].Trim();
                    string guestsStr = cols[7].Trim();
                    string description = cols.Length > 8 && !string.IsNullOrWhiteSpace(cols[8])
                        ? cols[8].Trim()
                        : $"Imported StayNest listing in {city}.";

                    if (title.Length < 6 || title.Length > 150)
                        errorsForRow.Add("Title must be 6–150 characters.");

                    string matchedType = AllowedPropertyTypes.FirstOrDefault(t => t.Equals(rawType, StringComparison.OrdinalIgnoreCase)) ?? "";
                    if (string.IsNullOrEmpty(matchedType))
                        errorsForRow.Add($"Invalid PropertyType '{rawType}' (allowed: Condominium, Villa, Townhouse, Chalet, Studio, Apartment, Bungalow).");

                    if (string.IsNullOrWhiteSpace(address) || address.Length > 255)
                        errorsForRow.Add("Address is required (max 255 chars).");
                    if (string.IsNullOrWhiteSpace(city) || city.Length > 60)
                        errorsForRow.Add("City is required (max 60 chars).");
                    if (string.IsNullOrWhiteSpace(state) || state.Length > 60)
                        errorsForRow.Add("State is required (max 60 chars).");
                    if (string.IsNullOrWhiteSpace(postcode) || postcode.Length > 15)
                        errorsForRow.Add("Postcode is required (max 15 chars).");

                    if (!decimal.TryParse(rateStr, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal rate) || rate < 20m || rate > 50000m)
                        errorsForRow.Add("BaseNightlyRate must be a number between 20 and 50000.");

                    if (!int.TryParse(guestsStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int maxGuests) || maxGuests < 1 || maxGuests > 30)
                        errorsForRow.Add("MaxGuests must be an integer between 1 and 30.");

                    if (description.Length < 20 || description.Length > 3000)
                        errorsForRow.Add("Description must be 20–3000 characters.");

                    var (defaultLat, defaultLng) = ResolveDefaultCityCoordinates(city);
                    double lat = defaultLat;
                    double lng = defaultLng;
                    if (cols.Length > 10 &&
                        double.TryParse(cols[9].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedLat) &&
                        double.TryParse(cols[10].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedLng) &&
                        parsedLat is >= -90 and <= 90 && parsedLng is >= -180 and <= 180)
                    {
                        lat = parsedLat;
                        lng = parsedLng;
                    }

                    if (errorsForRow.Count > 0)
                    {
                        rowErrors.Add($"Row {rowNumber}: {string.Join(" ", errorsForRow)}");
                        continue;
                    }

                    var prop = new Property
                    {
                        HostId = uid,
                        Title = title,
                        PropertyType = matchedType,
                        Address = address,
                        City = city,
                        State = state,
                        Postcode = postcode,
                        Latitude = lat,
                        Longitude = lng,
                        BaseNightlyRate = Math.Round(rate, 2),
                        CustomWeekendRate = Math.Min(50000m, Math.Round(rate * 1.15m, 2)),
                        CleaningFee = 50m,
                        MaxGuests = maxGuests,
                        Description = description,
                        IsActive = true,
                        CreatedAt = DateTime.Now,
                        Photos =
                        [
                            new PropertyPhoto
                            {
                                FileName = "/images/properties/photo-1502672260266-1c1ef2d93688.jpg",
                                IsPrimary = true,
                                DisplayOrder = 1
                            }
                        ]
                    };

                    validProperties.Add(prop);
                }
            }
            catch (Exception)
            {
                ModelState.AddModelError(nameof(vm.CsvFile), "Unable to read the CSV file. Ensure it is valid UTF-8 comma-separated text.");
                return View(vm);
            }

            if (validProperties.Count == 0 && rowErrors.Count == 0)
            {
                ModelState.AddModelError(nameof(vm.CsvFile), "The uploaded CSV file contains no data rows.");
                return View(vm);
            }

            if (validProperties.Count > 0)
            {
                var strategy = _db.Database.CreateExecutionStrategy();
                await strategy.ExecuteAsync(async () =>
                {
                    _db.ChangeTracker.Clear();
                    await using var tx = await _db.Database.BeginTransactionAsync();
                    _db.Properties.AddRange(validProperties);
                    await _db.SaveChangesAsync();
                    await tx.CommitAsync();
                });

                _helper.LogAudit(_db, uid, _helper.GetCurrentUserEmail(), "Property", "BatchCsvImport",
                    $"Batch-imported {validProperties.Count} listing(s) via CSV ({rowErrors.Count} row(s) skipped).", "Info");
            }

            if (rowErrors.Count > 0)
            {
                vm.ImportedCount = validProperties.Count;
                vm.RowErrors = rowErrors;
                if (validProperties.Count > 0)
                {
                    TempData["Info"] = $"Imported {validProperties.Count} valid listing(s). {rowErrors.Count} row(s) had validation errors and were skipped.";
                }
                else
                {
                    ModelState.AddModelError("", "No listings were imported because all rows failed validation.");
                }
                return View(vm);
            }

            TempData["Success"] = $"Successfully imported {validProperties.Count} listing(s) from CSV.";
            return RedirectToAction(nameof(MyProperties));
        }

        // =====================================================================
        // Guest Wishlist (AJAX Toggle & Saved Folders)
        // =====================================================================
        [Authorize]
        [HttpGet]
        public async Task<IActionResult> Wishlist()
        {
            int uid = _helper.GetCurrentUserId()!.Value;
            var items = await _db.Wishlists
                .Include(w => w.Property).ThenInclude(p => p.Photos)
                .Where(w => w.GuestId == uid)
                .OrderByDescending(w => w.AddedAt)
                .ToListAsync();

            return View(items);
        }

        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ToggleWishlist(int propertyId, string? folderName)
        {
            if (propertyId <= 0 || !await _db.Properties.AnyAsync(p => p.Id == propertyId))
                return NotFound(new { ok = false, error = "Property not found." });

            int uid = _helper.GetCurrentUserId()!.Value;
            var existing = await _db.Wishlists.FirstOrDefaultAsync(w => w.GuestId == uid && w.PropertyId == propertyId);
            bool saved;

            string? savedFolder = null;
            if (existing != null)
            {
                _db.Wishlists.Remove(existing);
                saved = false;
            }
            else
            {
                string folder = string.IsNullOrWhiteSpace(folderName) ? "Saved Stays" : folderName.Trim();
                if (folder.Length > 60) folder = folder[..60];
                _db.Wishlists.Add(new Wishlist
                {
                    GuestId = uid,
                    PropertyId = propertyId,
                    FolderName = folder,
                    AddedAt = DateTime.Now
                });
                saved = true;
                savedFolder = folder;
            }

            await _db.SaveChangesAsync();
            return Json(new { ok = true, saved, folderName = savedFolder });
        }
    }
}
