using System.Security.Cryptography;
using System.Text.Json;
using AirbnbBooking.Models;
using AirbnbBooking.Services;
using AirbnbBooking.Validation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AirbnbBooking.Controllers
{
    /// <summary>
    /// Module 1: User & Identity Management
    /// Manual Cookie Auth, Rotating Session Tokens, RBAC/ABAC, Email OTP Verification,
    /// 3-Strike Lockout, Password Reset, Anti-Bot CAPTCHA, Webcam Profile Photo & AES-256 Bank Details.
    /// </summary>
    public class AccountController : Controller
    {
        private readonly DB _db;
        private readonly Helper _helper;
        private readonly EmailService _email;
        private readonly IConfiguration _config;

        public AccountController(DB db, Helper helper, EmailService email, IConfiguration config)
        {
            _db = db;
            _helper = helper;
            _email = email;
            _config = config;
        }

        // [Remote] AJAX Validation for unique email during registration
        [AcceptVerbs("GET", "POST")]
        public async Task<IActionResult> CheckEmailAvailable(string email)
        {
            if (string.IsNullOrWhiteSpace(email)) return Json(true);
            bool exists = await _db.Users.AnyAsync(u => u.Email.ToLower() == email.Trim().ToLower());
            return Json(exists ? "This email address is already registered." : true);
        }

        // Refreshable Self-Coded CAPTCHA endpoint
        [HttpGet]
        public IActionResult RefreshCaptcha()
        {
            string question = _helper.GenerateCaptchaChallenge();
            return Json(new { question });
        }

        // =====================================================================
        // Registration + Email Verification (OTP + Link via Gmail SMTP)
        // =====================================================================
        [HttpGet]
        public IActionResult Register()
        {
            if (User.Identity?.IsAuthenticated == true)
                return RedirectToAction("Catalog", "Property");

            ViewBag.CaptchaQuestion = _helper.GenerateCaptchaChallenge();
            return View(new RegisterViewModel
            {
                PhoneCountry = CountryPhoneAttribute.CountryFromCurrency(_helper.GetActiveCurrency())
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Register(RegisterViewModel vm)
        {
            if (!_helper.VerifyCaptcha(vm.CaptchaAnswer))
            {
                ModelState.AddModelError(nameof(vm.CaptchaAnswer), "Incorrect CAPTCHA answer. Please try again.");
            }

            string normalizedEmail = (vm.Email ?? "").Trim().ToLowerInvariant();
            if (!string.IsNullOrEmpty(normalizedEmail) && await _db.Users.AnyAsync(u => u.Email.ToLower() == normalizedEmail))
            {
                ModelState.AddModelError(nameof(vm.Email), "An account with this email already exists.");
            }

            if (!ModelState.IsValid)
            {
                ViewBag.CaptchaQuestion = _helper.GenerateCaptchaChallenge();
                return View(vm);
            }

            string otp = RandomNumberGenerator.GetInt32(100000, 999999).ToString();

            var user = new User
            {
                FullName = vm.FullName.Trim(),
                Email = normalizedEmail,
                PhoneNumber = CountryPhoneAttribute.FormatNormalizedPhone(vm.PhoneNumber, vm.PhoneCountry),
                Role = vm.Role == "Host" ? "Host" : "Guest",
                PasswordHash = _helper.HashPassword(vm.Password),
                ProfilePhoto = "default.svg",
                IsEmailVerified = false,
                EmailVerificationToken = otp,
                EmailVerificationExpiry = DateTime.Now.AddMinutes(15),
                IdentityStatus = "Unverified",
                IsActive = true,
                CreatedAt = DateTime.Now
            };

            _db.Users.Add(user);
            await _db.SaveChangesAsync();

            string verifyUrl = Url.Action("VerifyEmailLink", "Account", new { email = user.Email, code = otp }, Request.Scheme) ?? "";
            bool sent = await _email.SendVerificationCodeAsync(user.Email, otp, user.FullName, verifyUrl);

            _helper.LogAudit(_db, user.Id, user.Email, "UserIdentity", "UserRegistered",
                $"New {user.Role} account registered. Verification email sent={sent}.", "Info", "User", user.Id);

            TempData["Success"] = sent
                ? $"Account created! We emailed a 6-digit verification code to {user.Email}."
                : $"Account created! SMTP unavailable in this environment — Demo OTP: {otp}";
            TempData["DemoOtp"] = sent ? null : otp;

            return RedirectToAction(nameof(VerifyEmail), new { email = user.Email });
        }

        [HttpGet]
        public IActionResult VerifyEmail(string? email)
        {
            return View(new VerifyEmailViewModel { Email = email ?? "" });
        }

        [HttpGet]
        public async Task<IActionResult> VerifyEmailLink(string email, string code)
        {
            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(code))
            {
                TempData["Error"] = "Invalid verification link.";
                return RedirectToAction(nameof(Login));
            }
            var vm = new VerifyEmailViewModel { Email = email.Trim(), Code = code.Trim() };
            ModelState.Clear();
            TryValidateModel(vm);
            return await VerifyEmail(vm);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> VerifyEmail(VerifyEmailViewModel vm)
        {
            if (!ModelState.IsValid) return View(nameof(VerifyEmail), vm);

            var user = await _db.Users.FirstOrDefaultAsync(u => u.Email.ToLower() == vm.Email.Trim().ToLower());
            if (user == null)
            {
                ModelState.AddModelError("", "Account not found.");
                return View(nameof(VerifyEmail), vm);
            }

            if (user.IsEmailVerified)
            {
                TempData["Success"] = "Your email is already verified. Please sign in.";
                return RedirectToAction(nameof(Login));
            }

            if (user.EmailVerificationToken != vm.Code.Trim() ||
                (user.EmailVerificationExpiry.HasValue && user.EmailVerificationExpiry.Value < DateTime.Now))
            {
                ModelState.AddModelError(nameof(vm.Code), "Invalid or expired verification code.");
                return View(nameof(VerifyEmail), vm);
            }

            user.IsEmailVerified = true;
            user.EmailVerificationToken = null;
            user.EmailVerificationExpiry = null;
            await _db.SaveChangesAsync();

            _helper.LogAudit(_db, user.Id, user.Email, "UserIdentity", "EmailVerified",
                "User successfully activated account via OTP/link.", "Info", "User", user.Id);

            TempData["Success"] = "Email verified! You can now sign in to StayNest.";
            return RedirectToAction(nameof(Login));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ResendOtp(string email)
        {
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Email.ToLower() == (email ?? "").Trim().ToLower());
            if (user == null || user.IsEmailVerified)
            {
                TempData["Info"] = "If an unverified account exists for that email, a new code has been sent.";
                return RedirectToAction(nameof(VerifyEmail), new { email });
            }

            string otp = RandomNumberGenerator.GetInt32(100000, 999999).ToString();
            user.EmailVerificationToken = otp;
            user.EmailVerificationExpiry = DateTime.Now.AddMinutes(15);
            await _db.SaveChangesAsync();

            string verifyUrl = Url.Action("VerifyEmailLink", "Account", new { email = user.Email, code = otp }, Request.Scheme) ?? "";
            bool sent = await _email.SendVerificationCodeAsync(user.Email, otp, user.FullName, verifyUrl);

            TempData["Success"] = sent
                ? $"A fresh verification code was sent to {user.Email}."
                : $"Fresh code generated (SMTP fallback) — Demo OTP: {otp}";
            TempData["DemoOtp"] = sent ? null : otp;

            return RedirectToAction(nameof(VerifyEmail), new { email = user.Email });
        }

        // =====================================================================
        // Login (Manual Cookie Auth + 3-Strike Lockout + CAPTCHA + Rotating Token)
        // =====================================================================
        [HttpGet]
        public IActionResult Login(string? returnUrl = null)
        {
            if (User.Identity?.IsAuthenticated == true)
                return RedirectToAction("Catalog", "Property");

            ViewBag.CaptchaQuestion = _helper.GenerateCaptchaChallenge();
            return View(new LoginViewModel { ReturnUrl = returnUrl });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Login(LoginViewModel vm)
        {
            if (!_helper.VerifyCaptcha(vm.CaptchaAnswer))
            {
                ModelState.AddModelError(nameof(vm.CaptchaAnswer), "Incorrect CAPTCHA answer. Please solve the new challenge.");
            }

            if (!ModelState.IsValid)
            {
                ViewBag.CaptchaQuestion = _helper.GenerateCaptchaChallenge();
                return View(vm);
            }

            string email = vm.Email.Trim().ToLowerInvariant();
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Email.ToLower() == email);

            if (user == null)
            {
                _helper.LogAudit(_db, null, email, "Security", "LoginFailed", "Attempted login for non-existent email.", "Warning");
                ModelState.AddModelError("", "Invalid email or password.");
                ViewBag.CaptchaQuestion = _helper.GenerateCaptchaChallenge();
                return View(vm);
            }

            if (!user.IsActive)
            {
                ModelState.AddModelError("", "This account has been suspended by an administrator.");
                ViewBag.CaptchaQuestion = _helper.GenerateCaptchaChallenge();
                return View(vm);
            }

            // Check 3-Strike Temporary Login Lockout
            if (user.LockoutEnd.HasValue && user.LockoutEnd.Value > DateTime.Now)
            {
                var minsLeft = Math.Ceiling((user.LockoutEnd.Value - DateTime.Now).TotalMinutes);
                ViewBag.LockoutSeconds = (int)(user.LockoutEnd.Value - DateTime.Now).TotalSeconds;
                ModelState.AddModelError("", $"Account temporarily locked due to failed login attempts. Try again in {minsLeft} minute(s).");
                ViewBag.CaptchaQuestion = _helper.GenerateCaptchaChallenge();
                return View(vm);
            }

            if (!_helper.VerifyPassword(user.PasswordHash, vm.Password))
            {
                int maxFails = int.TryParse(_config["Security:MaxFailedLoginAttempts"], out int mf) ? mf : 3;
                int lockMins = int.TryParse(_config["Security:LockoutMinutes"], out int lm) ? lm : 15;

                user.FailedLoginAttempts++;
                if (user.FailedLoginAttempts >= maxFails)
                {
                    user.LockoutEnd = DateTime.Now.AddMinutes(lockMins);
                    user.FailedLoginAttempts = 0;
                    await _db.SaveChangesAsync();

                    _helper.LogAudit(_db, user.Id, user.Email, "Security", "AccountLockedOut",
                        $"Account temporarily locked for {lockMins} minutes after {maxFails} consecutive failed logins.", "Critical", "User", user.Id);

                    ViewBag.LockoutSeconds = lockMins * 60;
                    ModelState.AddModelError("", $"Too many failed attempts ({maxFails}). Account locked for {lockMins} minutes.");
                }
                else
                {
                    int remaining = maxFails - user.FailedLoginAttempts;
                    await _db.SaveChangesAsync();

                    _helper.LogAudit(_db, user.Id, user.Email, "Security", "LoginFailed",
                        $"Invalid password. Attempt {user.FailedLoginAttempts}/{maxFails}.", "Warning", "User", user.Id);

                    ModelState.AddModelError("", $"Invalid email or password. {remaining} attempt(s) remaining before temporary lockout.");
                }

                ViewBag.CaptchaQuestion = _helper.GenerateCaptchaChallenge();
                return View(vm);
            }

            if (!user.IsEmailVerified)
            {
                TempData["Error"] = "Please verify your email address before signing in.";
                return RedirectToAction(nameof(VerifyEmail), new { email = user.Email });
            }

            // Successful login -> reset lockout counters, issue rotating session token & sign in manual cookie bound to session
            user.FailedLoginAttempts = 0;
            user.LockoutEnd = null;
            await _db.SaveChangesAsync();

            var sessionToken = await _helper.IssueSessionTokenAsync(_db, user.Id, vm.RememberMe);
            await _helper.SignInAsync(user.Id, user.Email, user.FullName, user.Role, vm.RememberMe, sessionToken?.Id, user.ProfilePhoto);

            // Sync saved theme & currency cookies
            Response.Cookies.Append("StayNest_Theme", user.ThemePreference, new CookieOptions { Expires = DateTimeOffset.UtcNow.AddDays(30) });
            Response.Cookies.Append("StayNest_Currency", user.PreferredCurrency, new CookieOptions { Expires = DateTimeOffset.UtcNow.AddDays(30) });

            _helper.LogAudit(_db, user.Id, user.Email, "UserIdentity", "LoginSuccess",
                $"User signed in ({user.Role}). Rotating session token issued.", "Info", "User", user.Id);

            if (!string.IsNullOrEmpty(vm.ReturnUrl) && Url.IsLocalUrl(vm.ReturnUrl))
                return Redirect(vm.ReturnUrl);

            return user.Role switch
            {
                "Admin" => RedirectToAction("Admin", "Dashboard"),
                "Host" => RedirectToAction("Host", "Dashboard"),
                _ => RedirectToAction("Catalog", "Property")
            };
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Logout()
        {
            var uid = _helper.GetCurrentUserId();
            var email = _helper.GetCurrentUserEmail();
            await _helper.SignOutAsync(_db);
            _helper.LogAudit(_db, uid, email, "UserIdentity", "Logout", "User signed out and revoked active refresh token.", "Info", "User", uid);
            TempData["Success"] = "You have been signed out securely.";
            return RedirectToAction("Catalog", "Property");
        }

        // =====================================================================
        // Forgot & Reset Password (Email Token Link + Anti-Bot CAPTCHA)
        // =====================================================================
        [HttpGet]
        public IActionResult ForgotPassword()
        {
            ViewBag.CaptchaQuestion = _helper.GenerateCaptchaChallenge();
            return View(new ForgotPasswordViewModel());
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ForgotPassword(ForgotPasswordViewModel vm)
        {
            if (!_helper.VerifyCaptcha(vm.CaptchaAnswer))
            {
                ModelState.AddModelError(nameof(vm.CaptchaAnswer), "Incorrect CAPTCHA answer. Please solve the new challenge.");
            }

            if (!ModelState.IsValid)
            {
                ViewBag.CaptchaQuestion = _helper.GenerateCaptchaChallenge();
                return View(vm);
            }

            var user = await _db.Users.FirstOrDefaultAsync(u => u.Email.ToLower() == vm.Email.Trim().ToLower());
            if (user != null)
            {
                string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
                user.ResetToken = token;
                user.ResetTokenExpiry = DateTime.Now.AddHours(1);
                await _db.SaveChangesAsync();

                string resetUrl = Url.Action("ResetPassword", "Account", new { email = user.Email, token }, Request.Scheme) ?? "";
                bool sent = await _email.SendPasswordResetEmailAsync(user.Email, user.FullName, resetUrl);

                _helper.LogAudit(_db, user.Id, user.Email, "Security", "PasswordResetRequested",
                    $"Password reset token issued. Email sent={sent}.", "Warning", "User", user.Id);

                if (!sent)
                {
                    TempData["DemoResetUrl"] = resetUrl;
                }
            }

            TempData["Success"] = "If an account exists for that email, a password reset link has been sent.";
            return RedirectToAction(nameof(ForgotPassword));
        }

        [HttpGet]
        public IActionResult ResetPassword(string email, string token)
        {
            return View(new ResetPasswordViewModel { Email = email ?? "", Token = token ?? "" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ResetPassword(ResetPasswordViewModel vm)
        {
            if (!ModelState.IsValid) return View(vm);

            var user = await _db.Users.FirstOrDefaultAsync(u => u.Email.ToLower() == vm.Email.Trim().ToLower());
            if (user == null || user.ResetToken != vm.Token || !user.ResetTokenExpiry.HasValue || user.ResetTokenExpiry.Value < DateTime.Now)
            {
                ModelState.AddModelError("", "This password reset link is invalid or has expired.");
                return View(vm);
            }

            user.PasswordHash = _helper.HashPassword(vm.NewPassword);
            user.ResetToken = null;
            user.ResetTokenExpiry = null;
            user.FailedLoginAttempts = 0;
            user.LockoutEnd = null;

            // Revoke all old session tokens on password reset
            var tokens = await _db.UserSessionTokens.Where(t => t.UserId == user.Id && !t.IsRevoked).ToListAsync();
            foreach (var t in tokens) t.IsRevoked = true;

            await _db.SaveChangesAsync();

            _helper.LogAudit(_db, user.Id, user.Email, "Security", "PasswordResetCompleted",
                "Password changed via reset token; all previous session tokens revoked.", "Warning", "User", user.Id);

            TempData["Success"] = "Password reset successfully! Please sign in with your new password.";
            return RedirectToAction(nameof(Login));
        }

        // =====================================================================
        // Profile, Webcam/Crop Photo, Host Identity Doc & AES-256 Bank Details
        // =====================================================================
        private ProfileViewModel BuildProfileViewModel(User user, ChangePasswordViewModel? changePasswordForm = null)
        {
            string decryptedAcct = _helper.Decrypt(user.BankAccountNumberEncrypted ?? "");
            return new ProfileViewModel
            {
                UserId = user.Id,
                Email = user.Email,
                Role = user.Role,
                CurrentProfilePhoto = user.ProfilePhoto,
                IsEmailVerified = user.IsEmailVerified,
                IdentityStatus = user.IdentityStatus,
                IdentityNotes = user.IdentityNotes,
                CurrentIdDocumentPhoto = user.IdDocumentPhoto,
                MaskedBankAccount = _helper.MaskBankAccount(decryptedAcct),
                FullName = user.FullName,
                PhoneCountry = CountryPhoneAttribute.DetectCountryCode(user.PhoneNumber, user.PreferredCurrency),
                PhoneNumber = user.PhoneNumber,
                Bio = user.Bio,
                BankName = user.BankName,
                BankHolderName = user.BankHolderName,
                ThemePreference = user.ThemePreference,
                PreferredCurrency = user.PreferredCurrency,
                ChangePasswordForm = changePasswordForm ?? new ChangePasswordViewModel()
            };
        }

        private void PopulateProfileDisplayState(ProfileViewModel vm, User user)
        {
            vm.UserId = user.Id;
            vm.Email = user.Email;
            vm.Role = user.Role;
            vm.CurrentProfilePhoto = user.ProfilePhoto;
            vm.IsEmailVerified = user.IsEmailVerified;
            vm.IdentityStatus = user.IdentityStatus;
            vm.IdentityNotes = user.IdentityNotes;
            vm.CurrentIdDocumentPhoto = user.IdDocumentPhoto;
            vm.MaskedBankAccount = _helper.MaskBankAccount(_helper.Decrypt(user.BankAccountNumberEncrypted ?? ""));
            vm.ChangePasswordForm ??= new ChangePasswordViewModel();
        }

        [Authorize]
        [HttpGet]
        public async Task<IActionResult> Profile()
        {
            int uid = _helper.GetCurrentUserId()!.Value;
            var user = await _db.Users.FindAsync(uid);
            if (user == null) return RedirectToAction(nameof(Login));

            return View(BuildProfileViewModel(user));
        }

        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Profile(ProfileViewModel vm)
        {
            int uid = _helper.GetCurrentUserId()!.Value;
            var user = await _db.Users.FindAsync(uid);
            if (user == null) return RedirectToAction(nameof(Login));

            if (vm.ProfilePhotoFile != null && (ModelState[nameof(vm.ProfilePhotoFile)]?.Errors.Count ?? 0) == 0)
            {
                var photoErr = _helper.ValidatePhoto(vm.ProfilePhotoFile);
                if (photoErr != null) ModelState.AddModelError(nameof(vm.ProfilePhotoFile), photoErr);
            }

            if (vm.IdDocumentFile != null && (ModelState[nameof(vm.IdDocumentFile)]?.Errors.Count ?? 0) == 0)
            {
                var docErr = _helper.ValidatePhoto(vm.IdDocumentFile);
                if (docErr != null) ModelState.AddModelError(nameof(vm.IdDocumentFile), docErr);
            }

            string? savedWebcamPhoto = null;
            if (!string.IsNullOrWhiteSpace(vm.WebcamPhotoBase64))
            {
                var (webcamFile, webcamErr) = _helper.ValidateAndSaveBase64Photo(vm.WebcamPhotoBase64, "profiles");
                if (webcamErr != null)
                    ModelState.AddModelError(nameof(vm.WebcamPhotoBase64), webcamErr);
                else
                    savedWebcamPhoto = webcamFile;
            }

            if (!ModelState.IsValid)
            {
                if (savedWebcamPhoto != null)
                    _helper.DeleteUploadedFile(savedWebcamPhoto, "profiles");

                PopulateProfileDisplayState(vm, user);
                return View(vm);
            }

            user.FullName = vm.FullName.Trim();
            user.PhoneNumber = CountryPhoneAttribute.FormatNormalizedPhone(vm.PhoneNumber, vm.PhoneCountry);
            user.Bio = vm.Bio?.Trim();
            user.ThemePreference = vm.ThemePreference == "dark" ? "dark" : "light";
            user.PreferredCurrency = vm.PreferredCurrency is "USD" or "SGD" ? vm.PreferredCurrency : "MYR";

            // Profile photo: prefer validated cropped webcam/canvas base64 if supplied, otherwise uploaded file
            string? oldProfilePhoto = user.ProfilePhoto;
            if (savedWebcamPhoto != null)
            {
                user.ProfilePhoto = savedWebcamPhoto;
                _helper.DeleteUploadedFile(oldProfilePhoto, "profiles");
            }
            else if (vm.ProfilePhotoFile != null)
            {
                user.ProfilePhoto = _helper.SavePhoto(vm.ProfilePhotoFile, "profiles");
                _helper.DeleteUploadedFile(oldProfilePhoto, "profiles");
            }

            // Profile / Host Identity Verification Document Upload (stored outside wwwroot in App_Data/ProtectedDocuments)
            if (vm.IdDocumentFile != null)
            {
                string? oldDoc = user.IdDocumentPhoto;
                user.IdDocumentPhoto = _helper.SaveProtectedDocument(vm.IdDocumentFile);
                _helper.DeleteProtectedDocument(oldDoc);

                user.IdentityStatus = "PendingApproval";
                user.IdentityNotes = $"Submitted on {DateTime.Now:dd MMM yyyy HH:mm} for admin verification.";

                // Notify admins atomically with the profile save
                var admins = await _db.Users.Where(u => u.Role == "Admin").Select(u => u.Id).ToListAsync();
                foreach (var aid in admins)
                {
                    _helper.CreateNotification(_db, aid, "Identity Document Uploaded",
                        $"{user.FullName} ({user.Role}) submitted ID verification.", "Security", "/Security/Users", saveChanges: false);
                }
            }

            // Host Banking Details (AES-256 Encrypted at Rest with random IV)
            if (!string.IsNullOrWhiteSpace(vm.BankName)) user.BankName = vm.BankName.Trim();
            if (!string.IsNullOrWhiteSpace(vm.BankHolderName)) user.BankHolderName = vm.BankHolderName.Trim();
            if (!string.IsNullOrWhiteSpace(vm.BankAccountNumber))
            {
                user.BankAccountNumberEncrypted = _helper.Encrypt(vm.BankAccountNumber.Trim());
                _helper.LogAudit(_db, user.Id, user.Email, "Security", "BankAccountEncryptedUpdated",
                    "Host updated payout bank account (stored encrypted with AES-256).", "Warning", "User", user.Id, saveChanges: false);
            }

            _helper.LogAudit(_db, user.Id, user.Email, "UserIdentity", "ProfileUpdated", "Profile details updated.", "Info", "User", user.Id, saveChanges: false);
            await _db.SaveChangesAsync();

            // Refresh auth cookie full name & profile photo (preserving SessionId claim & RememberMe persistence) & preference cookies
            var currentAuth = await HttpContext.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            bool preservePersistent = currentAuth.Properties?.IsPersistent ?? false;
            await _helper.SignInAsync(user.Id, user.Email, user.FullName, user.Role, preservePersistent, profilePhoto: user.ProfilePhoto);
            Response.Cookies.Append("StayNest_Theme", user.ThemePreference, new CookieOptions { Expires = DateTimeOffset.UtcNow.AddDays(30) });
            Response.Cookies.Append("StayNest_Currency", user.PreferredCurrency, new CookieOptions { Expires = DateTimeOffset.UtcNow.AddDays(30) });

            TempData["Success"] = "Profile updated successfully!";
            return RedirectToAction(nameof(Profile));
        }

        // Protected Identity Document Endpoint (Owner or Admin ONLY — never publicly accessible under wwwroot)
        [Authorize]
        [HttpGet]
        public async Task<IActionResult> ViewIdentityDocument(int userId)
        {
            if (!_helper.IsOwnerOrAdmin(userId)) return Forbid();

            var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
            if (user == null || string.IsNullOrWhiteSpace(user.IdDocumentPhoto))
                return NotFound();

            string? fullPath = _helper.GetProtectedDocumentPath(user.IdDocumentPhoto);
            if (fullPath == null) return NotFound();

            Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
            Response.Headers["X-Content-Type-Options"] = "nosniff";
            return PhysicalFile(fullPath, Helper.GetImageContentType(fullPath));
        }

        private const string PendingPasswordChangeSessionKey = "PendingPasswordChange";
        private const int MaxPasswordChangeOtpAttempts = 5;

        private sealed class PendingPasswordChangeState
        {
            public int UserId { get; set; }
            public string PendingPasswordHash { get; set; } = "";
            public string OtpHash { get; set; } = "";
            public string LinkTokenHash { get; set; } = "";
            public long ExpiresUtcTicks { get; set; }
            public int FailedAttempts { get; set; }
        }

        private PendingPasswordChangeState? ReadPendingPasswordChange(int currentUserId)
        {
            string? json = HttpContext.Session.GetString(PendingPasswordChangeSessionKey);
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                var state = JsonSerializer.Deserialize<PendingPasswordChangeState>(json);
                if (state == null || state.UserId != currentUserId || state.ExpiresUtcTicks < DateTimeOffset.UtcNow.Ticks)
                {
                    HttpContext.Session.Remove(PendingPasswordChangeSessionKey);
                    return null;
                }
                return state;
            }
            catch
            {
                HttpContext.Session.Remove(PendingPasswordChangeSessionKey);
                return null;
            }
        }

        private void SavePendingPasswordChange(PendingPasswordChangeState state)
        {
            HttpContext.Session.SetString(PendingPasswordChangeSessionKey, JsonSerializer.Serialize(state));
        }

        private async Task CommitVerifiedPasswordChangeAsync(User user, string newPasswordHash)
        {
            var currentAuth = await HttpContext.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            bool preservePersistent = currentAuth.Properties?.IsPersistent ?? false;

            user.PasswordHash = newPasswordHash;
            HttpContext.Session.Remove(PendingPasswordChangeSessionKey);

            // Revoke ALL existing sessions for this user on password change (SEC-03)
            var activeTokens = await _db.UserSessionTokens
                .Where(t => t.UserId == user.Id && !t.IsRevoked)
                .ToListAsync();
            foreach (var t in activeTokens) t.IsRevoked = true;

            _helper.LogAudit(_db, user.Id, user.Email, "Security", "PasswordChanged",
                "User verified email OTP and updated password from profile; all previous sessions revoked.", "Warning", "User", user.Id, saveChanges: false);
            await _db.SaveChangesAsync();

            // Issue a fresh session token and auth cookie for the current device only (preserving RememberMe persistence & avatar)
            var newSession = await _helper.IssueSessionTokenAsync(_db, user.Id, preservePersistent);
            await _helper.SignInAsync(user.Id, user.Email, user.FullName, user.Role, preservePersistent, newSession?.Id, user.ProfilePhoto);
        }

        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ChangePassword(ChangePasswordViewModel vm)
        {
            int uid = _helper.GetCurrentUserId()!.Value;
            var user = await _db.Users.FindAsync(uid);
            if (user == null) return RedirectToAction(nameof(Login));

            if (!ModelState.IsValid)
            {
                ViewData["ActiveForm"] = "ChangePassword";
                return View("Profile", BuildProfileViewModel(user, vm));
            }

            if (!_helper.VerifyPassword(user.PasswordHash, vm.CurrentPassword))
            {
                ModelState.AddModelError(nameof(vm.CurrentPassword), "Current password is incorrect.");
                ViewData["ActiveForm"] = "ChangePassword";
                return View("Profile", BuildProfileViewModel(user, vm));
            }

            if (_helper.VerifyPassword(user.PasswordHash, vm.NewPassword))
            {
                ModelState.AddModelError(nameof(vm.NewPassword), "New password must be different from your current password.");
                ViewData["ActiveForm"] = "ChangePassword";
                return View("Profile", BuildProfileViewModel(user, vm));
            }

            string otp = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
            string linkToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));

            SavePendingPasswordChange(new PendingPasswordChangeState
            {
                UserId = user.Id,
                PendingPasswordHash = _helper.HashPassword(vm.NewPassword),
                OtpHash = _helper.ComputeSha256(otp),
                LinkTokenHash = _helper.ComputeSha256(linkToken),
                ExpiresUtcTicks = DateTimeOffset.UtcNow.AddMinutes(15).UtcTicks,
                FailedAttempts = 0
            });

            string verifyUrl = Url.Action("VerifyPasswordChangeLink", "Account", new { token = linkToken }, Request.Scheme) ?? "";
            bool sent = await _email.SendPasswordChangeOtpAsync(user.Email, user.FullName, otp, verifyUrl);

            _helper.LogAudit(_db, user.Id, user.Email, "Security", "PasswordChangeOtpRequested",
                $"Password change OTP verification initiated from profile. Email sent={sent}.", "Info", "User", user.Id);

            TempData["Success"] = sent
                ? $"Verification code sent! Enter the 6-digit OTP emailed to {user.Email} to confirm your new password."
                : $"Verification code generated (SMTP unavailable in this environment) — Demo OTP: {otp}";
            TempData["DemoOtp"] = sent ? null : otp;

            return RedirectToAction(nameof(VerifyPasswordChange));
        }

        [Authorize]
        [HttpGet]
        public async Task<IActionResult> VerifyPasswordChange()
        {
            int uid = _helper.GetCurrentUserId()!.Value;
            var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == uid);
            if (user == null) return RedirectToAction(nameof(Login));

            if (ReadPendingPasswordChange(uid) == null)
            {
                TempData["Info"] = "Your password verification code expired or was not found. Please start again from Profile.";
                return RedirectToAction(nameof(Profile));
            }

            return View(new VerifyPasswordChangeViewModel { Email = user.Email });
        }

        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> VerifyPasswordChange(VerifyPasswordChangeViewModel vm)
        {
            int uid = _helper.GetCurrentUserId()!.Value;
            var user = await _db.Users.FindAsync(uid);
            if (user == null) return RedirectToAction(nameof(Login));

            vm.Email = user.Email;
            var pending = ReadPendingPasswordChange(uid);
            if (pending == null)
            {
                TempData["Error"] = "Your verification code has expired. Please submit your password change again.";
                return RedirectToAction(nameof(Profile));
            }

            if (!ModelState.IsValid)
            {
                return View(vm);
            }

            string submittedHash = _helper.ComputeSha256(vm.Code.Trim());
            bool matched = CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(submittedHash),
                System.Text.Encoding.UTF8.GetBytes(pending.OtpHash));

            if (!matched)
            {
                pending.FailedAttempts++;
                if (pending.FailedAttempts >= MaxPasswordChangeOtpAttempts)
                {
                    HttpContext.Session.Remove(PendingPasswordChangeSessionKey);
                    _helper.LogAudit(_db, user.Id, user.Email, "Security", "PasswordChangeOtpLocked",
                        "Exceeded maximum password change OTP attempts; pending password change cancelled.", "Warning", "User", user.Id);
                    TempData["Error"] = "Too many incorrect verification codes. Please restart the password change from Profile.";
                    return RedirectToAction(nameof(Profile));
                }

                SavePendingPasswordChange(pending);
                int remaining = MaxPasswordChangeOtpAttempts - pending.FailedAttempts;
                ModelState.AddModelError(nameof(vm.Code), $"Invalid verification code. {remaining} attempt(s) remaining.");
                return View(vm);
            }

            await CommitVerifiedPasswordChangeAsync(user, pending.PendingPasswordHash);
            TempData["Success"] = "Email verified! Your password has been updated securely and all other sessions have been signed out.";
            return RedirectToAction(nameof(Profile));
        }

        [Authorize]
        [HttpGet]
        public async Task<IActionResult> VerifyPasswordChangeLink(string token)
        {
            int uid = _helper.GetCurrentUserId()!.Value;
            var user = await _db.Users.FindAsync(uid);
            if (user == null) return RedirectToAction(nameof(Login));

            var pending = ReadPendingPasswordChange(uid);
            if (pending == null || string.IsNullOrWhiteSpace(token))
            {
                TempData["Error"] = "This password confirmation link is invalid or has expired.";
                return RedirectToAction(nameof(Profile));
            }

            string submittedHash = _helper.ComputeSha256(token.Trim());
            bool matched = CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(submittedHash),
                System.Text.Encoding.UTF8.GetBytes(pending.LinkTokenHash));

            if (!matched)
            {
                TempData["Error"] = "This password confirmation link is invalid or has expired.";
                return RedirectToAction(nameof(VerifyPasswordChange));
            }

            await CommitVerifiedPasswordChangeAsync(user, pending.PendingPasswordHash);
            TempData["Success"] = "Email verified! Your password has been updated securely and all other sessions have been signed out.";
            return RedirectToAction(nameof(Profile));
        }

        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ResendPasswordChangeOtp()
        {
            int uid = _helper.GetCurrentUserId()!.Value;
            var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == uid);
            if (user == null) return RedirectToAction(nameof(Login));

            var pending = ReadPendingPasswordChange(uid);
            if (pending == null)
            {
                TempData["Info"] = "Your previous password change request expired. Please submit again from Profile.";
                return RedirectToAction(nameof(Profile));
            }

            string otp = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
            string linkToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));

            pending.OtpHash = _helper.ComputeSha256(otp);
            pending.LinkTokenHash = _helper.ComputeSha256(linkToken);
            pending.ExpiresUtcTicks = DateTimeOffset.UtcNow.AddMinutes(15).UtcTicks;
            pending.FailedAttempts = 0;
            SavePendingPasswordChange(pending);

            string verifyUrl = Url.Action("VerifyPasswordChangeLink", "Account", new { token = linkToken }, Request.Scheme) ?? "";
            bool sent = await _email.SendPasswordChangeOtpAsync(user.Email, user.FullName, otp, verifyUrl);

            TempData["Success"] = sent
                ? $"A fresh 6-digit verification code was emailed to {user.Email}."
                : $"Fresh code generated (SMTP fallback) — Demo OTP: {otp}";
            TempData["DemoOtp"] = sent ? null : otp;

            return RedirectToAction(nameof(VerifyPasswordChange));
        }

        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult CancelPasswordChange()
        {
            HttpContext.Session.Remove(PendingPasswordChangeSessionKey);
            TempData["Info"] = "Password update cancelled. Your current password remains unchanged.";
            return RedirectToAction(nameof(Profile));
        }

        // =====================================================================
        // Signed-In Devices Viewer & Revocation (Consumer-Friendly Rotating Sessions)
        // =====================================================================
        [Authorize]
        [HttpGet]
        public async Task<IActionResult> Sessions()
        {
            int uid = _helper.GetCurrentUserId()!.Value;
            int? currentSessionId = _helper.GetCurrentSessionTokenId();
            var now = DateTime.Now;

            var sessions = await _db.UserSessionTokens
                .Where(t => t.UserId == uid)
                .OrderByDescending(t => t.CreatedAt)
                .Take(25)
                .ToListAsync();

            var items = sessions.Select(s =>
            {
                var (friendly, browser, os, icon) = Helper.ParseFriendlyDevice(s.DeviceInfo);
                bool active = !s.IsRevoked && s.ExpiresAt > now;
                return new SessionDeviceItem
                {
                    Id = s.Id,
                    FriendlyName = friendly,
                    Browser = browser,
                    Os = os,
                    IconClass = icon,
                    FriendlyLocation = Helper.FormatFriendlyIp(s.IpAddress),
                    RawIp = s.IpAddress ?? "",
                    RawDeviceInfo = s.DeviceInfo ?? "",
                    TokenHashPrefix = s.TokenHash.Length >= 14 ? s.TokenHash[..14] : s.TokenHash,
                    CreatedAt = s.CreatedAt,
                    ExpiresAt = s.ExpiresAt,
                    IsActive = active,
                    IsRotated = !active && !string.IsNullOrEmpty(s.ReplacedByTokenHash),
                    IsCurrentDevice = active && currentSessionId.HasValue && s.Id == currentSessionId.Value
                };
            }).ToList();

            var activeDevices = items
                .Where(x => x.IsActive)
                .OrderByDescending(x => x.IsCurrentDevice)
                .ThenByDescending(x => x.CreatedAt)
                .ToList();

            var pastActivity = items
                .Where(x => !x.IsActive)
                .ToList();

            var vm = new SessionsPageViewModel
            {
                ActiveDevices = activeDevices,
                PastActivity = pastActivity,
                OtherActiveCount = activeDevices.Count(d => !d.IsCurrentDevice)
            };

            return View(vm);
        }

        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RevokeSession(int id)
        {
            int uid = _helper.GetCurrentUserId()!.Value;
            int? currentSessionId = _helper.GetCurrentSessionTokenId();
            var token = await _db.UserSessionTokens.FindAsync(id);
            if (token == null || !_helper.IsOwnerOrAdmin(token.UserId))
                return Forbid();

            token.IsRevoked = true;
            await _db.SaveChangesAsync();

            _helper.LogAudit(_db, uid, _helper.GetCurrentUserEmail(), "Security", "SessionRevoked",
                $"Signed out device session #{id}.", "Info", "UserSessionToken", id);

            if (currentSessionId.HasValue && currentSessionId.Value == id)
            {
                await _helper.SignOutAsync(_db);
                TempData["Success"] = "You have signed out of this device.";
                return RedirectToAction(nameof(Login));
            }

            TempData["Success"] = "That device has been signed out.";
            return RedirectToAction(nameof(Sessions));
        }

        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RevokeOtherSessions()
        {
            int uid = _helper.GetCurrentUserId()!.Value;
            int? currentSessionId = _helper.GetCurrentSessionTokenId();

            var others = await _db.UserSessionTokens
                .Where(t => t.UserId == uid && !t.IsRevoked && t.ExpiresAt > DateTime.Now &&
                            (!currentSessionId.HasValue || t.Id != currentSessionId.Value))
                .ToListAsync();

            if (others.Count == 0)
            {
                TempData["Info"] = "No other signed-in devices were found.";
                return RedirectToAction(nameof(Sessions));
            }

            foreach (var t in others)
            {
                t.IsRevoked = true;
            }
            await _db.SaveChangesAsync();

            _helper.LogAudit(_db, uid, _helper.GetCurrentUserEmail(), "Security", "OtherSessionsRevoked",
                $"Signed out {others.Count} other active device session(s).", "Warning", "User", uid);

            TempData["Success"] = $"Signed out {others.Count} other {(others.Count == 1 ? "device" : "devices")}. This device remains signed in.";
            return RedirectToAction(nameof(Sessions));
        }

        // AJAX Preference Switcher (Theme / Currency)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SetPreferences(string? theme, string? currency)
        {
            if (theme is "light" or "dark")
                Response.Cookies.Append("StayNest_Theme", theme, new CookieOptions { Expires = DateTimeOffset.UtcNow.AddDays(30) });

            if (currency is "MYR" or "USD" or "SGD")
                Response.Cookies.Append("StayNest_Currency", currency, new CookieOptions { Expires = DateTimeOffset.UtcNow.AddDays(30) });

            var uid = _helper.GetCurrentUserId();
            if (uid.HasValue)
            {
                var user = await _db.Users.FindAsync(uid.Value);
                if (user != null)
                {
                    if (theme is "light" or "dark") user.ThemePreference = theme;
                    if (currency is "MYR" or "USD" or "SGD") user.PreferredCurrency = currency;
                    await _db.SaveChangesAsync();
                }
            }

            return Json(new { ok = true, theme, currency });
        }

        [HttpGet]
        public IActionResult AccessDenied() => View();
    }
}
