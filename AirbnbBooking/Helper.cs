using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AirbnbBooking.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace AirbnbBooking
{
    public class Helper
    {
        private readonly IWebHostEnvironment _env;
        private readonly IHttpContextAccessor _http;
        private readonly IConfiguration _config;
        private readonly PasswordHasher<object> _hasher = new();

        private static readonly object _keyFileLock = new();

        private const string SessionTokenCookieName = "StayNest_RefreshToken";
        private const string SessionIdClaimType = "SessionId";
        private const string ProfilePhotoClaimType = "ProfilePhoto";

        private static readonly string[] ProfanityList =
        [
            "badword", "scam", "cheat", "bastard", "idiot", "damn", "hell", "fuck", "shit", "bitch", "asshole", "stupid"
        ];

        public Helper(IWebHostEnvironment env, IHttpContextAccessor http, IConfiguration config)
        {
            _env = env;
            _http = http;
            _config = config;
        }

        // =====================================================================
        // 1. Password Hashing (Salted PBKDF2 — No ASP.NET Core Identity Tables)
        // =====================================================================
        public string HashPassword(string password)
        {
            return _hasher.HashPassword(0, password);
        }

        public bool VerifyPassword(string hash, string password)
        {
            var result = _hasher.VerifyHashedPassword(0, hash, password);
            return result == PasswordVerificationResult.Success ||
                   result == PasswordVerificationResult.SuccessRehashNeeded;
        }

        public string ComputeSha256(string input)
        {
            byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
            return Convert.ToHexString(bytes);
        }

        // =====================================================================
        // 2. Manual Cookie Authentication + Rotating Session / Refresh Tokens
        // =====================================================================
        public async Task SignInAsync(int userId, string email, string fullName, string role, bool rememberMe, int? sessionTokenId = null, string? profilePhoto = null)
        {
            string? resolvedPhoto = profilePhoto;
            if (string.IsNullOrWhiteSpace(resolvedPhoto) && GetCurrentUserId() == userId)
            {
                resolvedPhoto = _http.HttpContext?.User.FindFirstValue(ProfilePhotoClaimType);
            }

            List<Claim> claims =
            [
                new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                new Claim(ClaimTypes.Name, email),
                new Claim("FullName", fullName),
                new Claim(ClaimTypes.Role, role),
                new Claim(ProfilePhotoClaimType, string.IsNullOrWhiteSpace(resolvedPhoto) ? "default.svg" : resolvedPhoto)
            ];

            int? resolvedSessionId = sessionTokenId;
            if (!resolvedSessionId.HasValue && GetCurrentUserId() == userId)
            {
                resolvedSessionId = GetCurrentSessionTokenId();
            }
            if (resolvedSessionId.HasValue)
            {
                claims.Add(new Claim(SessionIdClaimType, resolvedSessionId.Value.ToString()));
            }

            var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
            var principal = new ClaimsPrincipal(identity);
            var properties = new AuthenticationProperties
            {
                IsPersistent = rememberMe,
                ExpiresUtc = rememberMe ? DateTimeOffset.UtcNow.AddDays(14) : DateTimeOffset.UtcNow.AddHours(6)
            };

            if (_http.HttpContext != null)
            {
                await _http.HttpContext.SignInAsync(
                    CookieAuthenticationDefaults.AuthenticationScheme,
                    principal,
                    properties);
                // Ensure the current request pipeline (e.g. token rotation before UseAuthorization) sees the authenticated principal immediately
                _http.HttpContext.User = principal;
            }
        }

        public async Task<UserSessionToken?> IssueSessionTokenAsync(DB db, int userId, bool rememberMe)
        {
            if (_http.HttpContext == null) return null;

            string rawToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
            string tokenHash = ComputeSha256(rawToken);
            string ua = _http.HttpContext.Request.Headers.UserAgent.ToString();
            string device = string.IsNullOrWhiteSpace(ua) ? "Web Browser" : ua[..Math.Min(ua.Length, 160)];
            string ip = GetClientIp();

            var entity = new UserSessionToken
            {
                UserId = userId,
                TokenHash = tokenHash,
                DeviceInfo = device,
                IpAddress = ip,
                ExpiresAt = rememberMe ? DateTime.Now.AddDays(14) : DateTime.Now.AddHours(8),
                IsRevoked = false,
                CreatedAt = DateTime.Now
            };

            db.UserSessionTokens.Add(entity);
            await db.SaveChangesAsync();

            _http.HttpContext.Response.Cookies.Append(SessionTokenCookieName, rawToken, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = _http.HttpContext.Request.IsHttps,
                Expires = entity.ExpiresAt,
                IsEssential = true
            });

            return entity;
        }

        public async Task<bool> RotateSessionTokenIfNeededAsync(DB db)
        {
            var ctx = _http.HttpContext;
            if (ctx == null) return false;
            if (!ctx.Request.Cookies.TryGetValue(SessionTokenCookieName, out var rawToken) || string.IsNullOrWhiteSpace(rawToken))
                return false;

            string oldHash = ComputeSha256(rawToken);
            var existing = await db.UserSessionTokens
                .Include(t => t.User)
                .FirstOrDefaultAsync(t => t.TokenHash == oldHash);

            if (existing == null || existing.IsRevoked || existing.ExpiresAt < DateTime.Now || !existing.User.IsActive)
            {
                ctx.Response.Cookies.Delete(SessionTokenCookieName);
                return false;
            }

            // Rotate token: revoke old token & chain new token hash
            string newRawToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
            string newHash = ComputeSha256(newRawToken);

            existing.IsRevoked = true;
            existing.ReplacedByTokenHash = newHash;

            var replacement = new UserSessionToken
            {
                UserId = existing.UserId,
                TokenHash = newHash,
                DeviceInfo = existing.DeviceInfo,
                IpAddress = GetClientIp(),
                ExpiresAt = DateTime.Now.AddDays(14),
                IsRevoked = false,
                CreatedAt = DateTime.Now
            };
            db.UserSessionTokens.Add(replacement);
            await db.SaveChangesAsync();

            ctx.Response.Cookies.Append(SessionTokenCookieName, newRawToken, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = ctx.Request.IsHttps,
                Expires = replacement.ExpiresAt,
                IsEssential = true
            });

            await SignInAsync(existing.User.Id, existing.User.Email, existing.User.FullName, existing.User.Role, true, replacement.Id, existing.User.ProfilePhoto);
            return true;
        }

        public async Task SignOutAsync(DB? db = null)
        {
            var ctx = _http.HttpContext;
            if (ctx == null) return;

            if (db != null)
            {
                bool revokedAny = false;
                if (ctx.Request.Cookies.TryGetValue(SessionTokenCookieName, out var rawToken) && !string.IsNullOrWhiteSpace(rawToken))
                {
                    string hash = ComputeSha256(rawToken);
                    var token = await db.UserSessionTokens.FirstOrDefaultAsync(t => t.TokenHash == hash);
                    if (token != null && !token.IsRevoked)
                    {
                        token.IsRevoked = true;
                        revokedAny = true;
                    }
                }

                var sid = GetCurrentSessionTokenId();
                if (sid.HasValue)
                {
                    var boundToken = await db.UserSessionTokens.FindAsync(sid.Value);
                    if (boundToken != null && !boundToken.IsRevoked)
                    {
                        boundToken.IsRevoked = true;
                        revokedAny = true;
                    }
                }

                if (revokedAny)
                {
                    await db.SaveChangesAsync();
                }
            }

            ctx.Response.Cookies.Delete(SessionTokenCookieName);
            await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }

        // =====================================================================
        // 3. RBAC / Resource-Based Access Control (ABAC) Identity Helpers
        // =====================================================================
        public int? GetCurrentUserId()
        {
            var idStr = _http.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier);
            return int.TryParse(idStr, out int id) ? id : null;
        }

        public int? GetCurrentSessionTokenId()
        {
            var sidStr = _http.HttpContext?.User.FindFirstValue(SessionIdClaimType);
            return int.TryParse(sidStr, out int sid) ? sid : null;
        }

        public string GetCurrentUserEmail() => _http.HttpContext?.User.Identity?.Name ?? "Anonymous";

        public string GetCurrentUserRole() => _http.HttpContext?.User.FindFirstValue(ClaimTypes.Role) ?? "";

        public string GetCurrentUserFullName() => _http.HttpContext?.User.FindFirstValue("FullName") ?? "Guest";

        public string? GetCurrentUserAvatarUrl(DB? db = null)
        {
            var uid = GetCurrentUserId();
            if (!uid.HasValue) return null;

            string? photo = _http.HttpContext?.User.FindFirstValue(ProfilePhotoClaimType);
            if (string.IsNullOrWhiteSpace(photo) && db != null)
            {
                photo = db.Users.AsNoTracking()
                    .Where(u => u.Id == uid.Value)
                    .Select(u => u.ProfilePhoto)
                    .FirstOrDefault();
            }

            if (string.IsNullOrWhiteSpace(photo) ||
                photo.Equals("default.svg", StringComparison.OrdinalIgnoreCase) ||
                photo.Equals("default.png", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return ResolvePhotoUrl(photo, "profiles");
        }

        public bool IsOwnerOrAdmin(int resourceOwnerId)
        {
            var currentId = GetCurrentUserId();
            if (currentId == null) return false;
            return currentId.Value == resourceOwnerId || GetCurrentUserRole().Equals("Admin", StringComparison.OrdinalIgnoreCase);
        }

        public string GetClientIp()
        {
            return _http.HttpContext?.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";
        }

        public static (string FriendlyName, string Browser, string Os, string IconClass) ParseFriendlyDevice(string? userAgent)
        {
            string ua = (userAgent ?? "").Trim();
            if (string.IsNullOrEmpty(ua))
                return ("Web Browser", "Web Browser", "Unknown OS", "bi-globe");

            string browser = "Web Browser";
            if (ua.Contains("Edg/", StringComparison.OrdinalIgnoreCase) || ua.Contains("Edge/", StringComparison.OrdinalIgnoreCase))
                browser = "Microsoft Edge";
            else if (ua.Contains("OPR/", StringComparison.OrdinalIgnoreCase) || ua.Contains("Opera", StringComparison.OrdinalIgnoreCase))
                browser = "Opera";
            else if (ua.Contains("Firefox/", StringComparison.OrdinalIgnoreCase))
                browser = "Firefox";
            else if (ua.Contains("Chrome/", StringComparison.OrdinalIgnoreCase) && !ua.Contains("Chromium", StringComparison.OrdinalIgnoreCase))
                browser = "Chrome";
            else if (ua.Contains("Safari/", StringComparison.OrdinalIgnoreCase) && !ua.Contains("Chrome/", StringComparison.OrdinalIgnoreCase))
                browser = "Safari";

            string os = "Desktop";
            string icon = "bi-laptop";
            if (ua.Contains("iPhone", StringComparison.OrdinalIgnoreCase))
            {
                os = "iPhone";
                icon = "bi-phone";
            }
            else if (ua.Contains("iPad", StringComparison.OrdinalIgnoreCase))
            {
                os = "iPad";
                icon = "bi-tablet";
            }
            else if (ua.Contains("Android", StringComparison.OrdinalIgnoreCase))
            {
                os = ua.Contains("Mobile", StringComparison.OrdinalIgnoreCase) ? "Android Phone" : "Android Tablet";
                icon = ua.Contains("Mobile", StringComparison.OrdinalIgnoreCase) ? "bi-phone" : "bi-tablet";
            }
            else if (ua.Contains("Windows", StringComparison.OrdinalIgnoreCase))
            {
                os = "Windows";
                icon = "bi-laptop";
            }
            else if (ua.Contains("Macintosh", StringComparison.OrdinalIgnoreCase) || ua.Contains("Mac OS X", StringComparison.OrdinalIgnoreCase))
            {
                os = "macOS";
                icon = "bi-laptop";
            }
            else if (ua.Contains("Linux", StringComparison.OrdinalIgnoreCase))
            {
                os = "Linux";
                icon = "bi-pc-display";
            }

            string friendly = os == "Desktop" && browser == "Web Browser"
                ? (ua.Length > 42 ? ua[..42] + "…" : ua)
                : $"{browser} on {os}";
            return (friendly, browser, os, icon);
        }

        public static string FormatFriendlyIp(string? ip)
        {
            if (string.IsNullOrWhiteSpace(ip)) return "Local device";
            string trimmed = ip.Trim();
            if (trimmed is "::1" or "127.0.0.1" or "0.0.0.1" or "::ffff:127.0.0.1")
                return "This computer (Local network)";
            return $"Network {trimmed}";
        }

        // =====================================================================
        // 4. Self-Coded Anti-Bot Math CAPTCHA (Session-Backed)
        // =====================================================================
        public string GenerateCaptchaChallenge()
        {
            int a = RandomNumberGenerator.GetInt32(2, 16);
            int b = RandomNumberGenerator.GetInt32(2, 12);
            bool add = RandomNumberGenerator.GetInt32(0, 2) == 0;
            if (!add && a < b) (a, b) = (b, a);

            int answer = add ? a + b : a - b;
            string question = add ? $"{a} + {b} = ?" : $"{a} − {b} = ?";

            _http.HttpContext?.Session.SetString("CaptchaAnswer", answer.ToString());
            _http.HttpContext?.Session.SetString("CaptchaQuestion", question);
            return question;
        }

        public bool VerifyCaptcha(string? submittedAnswer)
        {
            var expected = _http.HttpContext?.Session.GetString("CaptchaAnswer");
            if (string.IsNullOrWhiteSpace(expected) || string.IsNullOrWhiteSpace(submittedAnswer))
                return false;

            bool ok = string.Equals(expected.Trim(), submittedAnswer.Trim(), StringComparison.OrdinalIgnoreCase);
            _http.HttpContext?.Session.Remove("CaptchaAnswer");
            return ok;
        }

        // =====================================================================
        // 5. File Upload, Protected Documents & Webcam Base64 Photo Processing
        // =====================================================================
        private static readonly HashSet<string> AllowedImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".png", ".webp"
        };

        private static readonly HashSet<string> AllowedImageMimeTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            "image/jpeg", "image/jpg", "image/png", "image/webp"
        };

        private static bool TryDetectImageFormat(ReadOnlySpan<byte> header, out string detectedExt)
        {
            detectedExt = "";
            if (header.Length >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
            {
                detectedExt = ".jpg";
                return true;
            }
            if (header.Length >= 8 &&
                header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47 &&
                header[4] == 0x0D && header[5] == 0x0A && header[6] == 0x1A && header[7] == 0x0A)
            {
                detectedExt = ".png";
                return true;
            }
            if (header.Length >= 12 &&
                header[0] == 0x52 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x46 &&
                header[8] == 0x57 && header[9] == 0x45 && header[10] == 0x42 && header[11] == 0x50)
            {
                detectedExt = ".webp";
                return true;
            }
            return false;
        }

        private static bool ExtensionMatchesDetected(string ext, string detectedExt)
        {
            return (detectedExt == ".jpg" && (ext == ".jpg" || ext == ".jpeg")) ||
                   (detectedExt == ".png" && ext == ".png") ||
                   (detectedExt == ".webp" && ext == ".webp");
        }

        public string? ValidatePhoto(IFormFile? f)
        {
            if (f == null || f.Length == 0)
                return "Please choose a non-empty image file.";

            var ext = Path.GetExtension(f.FileName ?? "").ToLowerInvariant();
            if (!AllowedImageExtensions.Contains(ext))
                return "Only JPG, PNG, and WEBP images are allowed.";

            if (f.Length > 8 * 1024 * 1024)
                return "Image size cannot exceed 8 MB.";

            string mediaType = (f.ContentType ?? "").Split(';')[0].Trim();
            if (string.IsNullOrWhiteSpace(mediaType) || !AllowedImageMimeTypes.Contains(mediaType))
                return "Invalid image content type. Only JPEG, PNG, and WEBP images are allowed.";

            byte[] header = new byte[12];
            using var stream = f.OpenReadStream();
            int read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            if (!TryDetectImageFormat(header.AsSpan(0, read), out string detectedExt) || !ExtensionMatchesDetected(ext, detectedExt))
                return "File content does not match a valid JPG, PNG, or WEBP image.";

            return null;
        }

        public string SavePhoto(IFormFile f, string subFolder)
        {
            string folderPath = Path.Combine(_env.WebRootPath, "uploads", subFolder);
            if (!Directory.Exists(folderPath))
            {
                Directory.CreateDirectory(folderPath);
            }

            string fileName = Guid.NewGuid().ToString("N") + Path.GetExtension(f.FileName).ToLowerInvariant();
            string fullPath = Path.Combine(folderPath, fileName);

            using var stream = new FileStream(fullPath, FileMode.Create);
            f.CopyTo(stream);

            return fileName;
        }

        public (string? FileName, string? Error) ValidateAndSaveBase64Photo(string base64Data, string subFolder)
        {
            if (string.IsNullOrWhiteSpace(base64Data))
                return (null, "Webcam photo data is empty.");

            // Allow up to ~7 MB base64 (~5 MB raw bytes)
            if (base64Data.Length > 7_000_000)
                return (null, "Webcam photo exceeds the maximum allowed size of 5 MB.");

            var match = Regex.Match(base64Data.Trim(), @"^data:image/(png|jpeg|jpg|webp);base64,([A-Za-z0-9+/=\r\n]+)$", RegexOptions.IgnoreCase);
            if (!match.Success)
                return (null, "Invalid webcam photo format. Expected a PNG, JPEG, or WEBP data URI.");

            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(match.Groups[2].Value);
            }
            catch (FormatException)
            {
                return (null, "Webcam photo contains invalid Base64 data.");
            }

            if (bytes.Length == 0 || bytes.Length > 5 * 1024 * 1024)
                return (null, "Webcam photo size must be between 1 byte and 5 MB.");

            if (!TryDetectImageFormat(bytes.AsSpan(0, Math.Min(bytes.Length, 12)), out string detectedExt))
                return (null, "Webcam photo data is not a valid PNG, JPEG, or WEBP image.");

            string folderPath = Path.Combine(_env.WebRootPath, "uploads", subFolder);
            if (!Directory.Exists(folderPath))
            {
                Directory.CreateDirectory(folderPath);
            }

            string fileName = Guid.NewGuid().ToString("N") + detectedExt;
            string fullPath = Path.Combine(folderPath, fileName);
            File.WriteAllBytes(fullPath, bytes);

            return (fileName, null);
        }

        public string SaveBase64Photo(string base64Data, string subFolder)
        {
            var (fileName, error) = ValidateAndSaveBase64Photo(base64Data, subFolder);
            if (fileName == null)
                throw new InvalidOperationException(error ?? "Invalid webcam image data.");
            return fileName;
        }

        public void DeleteUploadedFile(string? fileName, string subFolder)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return;
            if (fileName == "default.svg" || fileName == "default.png" ||
                fileName.StartsWith("/") ||
                fileName.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                fileName.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            string safeName = Path.GetFileName(fileName);
            if (string.IsNullOrWhiteSpace(safeName)) return;

            string fullPath = Path.Combine(_env.WebRootPath, "uploads", subFolder, safeName);
            if (File.Exists(fullPath))
            {
                try { File.Delete(fullPath); } catch { }
            }
        }

        // Private Identity Document Storage (Outside wwwroot -> Strictly Authorization-Protected)
        public string SaveProtectedDocument(IFormFile f)
        {
            string folderPath = Path.Combine(_env.ContentRootPath, "App_Data", "ProtectedDocuments");
            if (!Directory.Exists(folderPath))
            {
                Directory.CreateDirectory(folderPath);
            }

            string ext = Path.GetExtension(f.FileName).ToLowerInvariant();
            string fileName = Guid.NewGuid().ToString("N") + ext;
            string fullPath = Path.Combine(folderPath, fileName);

            using var stream = new FileStream(fullPath, FileMode.Create);
            f.CopyTo(stream);

            return fileName;
        }

        public string? GetProtectedDocumentPath(string? fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return null;
            string safeName = Path.GetFileName(fileName);
            if (string.IsNullOrWhiteSpace(safeName)) return null;

            string protectedPath = Path.Combine(_env.ContentRootPath, "App_Data", "ProtectedDocuments", safeName);
            if (File.Exists(protectedPath)) return protectedPath;

            // Legacy fallback if an older document was saved under wwwroot/uploads/documents
            string legacyPath = Path.Combine(_env.WebRootPath, "uploads", "documents", safeName);
            if (File.Exists(legacyPath)) return legacyPath;

            return null;
        }

        public void DeleteProtectedDocument(string? fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return;
            string safeName = Path.GetFileName(fileName);
            if (string.IsNullOrWhiteSpace(safeName)) return;

            string protectedPath = Path.Combine(_env.ContentRootPath, "App_Data", "ProtectedDocuments", safeName);
            if (File.Exists(protectedPath))
            {
                try { File.Delete(protectedPath); } catch { }
            }

            string legacyPath = Path.Combine(_env.WebRootPath, "uploads", "documents", safeName);
            if (File.Exists(legacyPath))
            {
                try { File.Delete(legacyPath); } catch { }
            }
        }

        public static string GetImageContentType(string filePath)
        {
            return Path.GetExtension(filePath).ToLowerInvariant() switch
            {
                ".png" => "image/png",
                ".webp" => "image/webp",
                _ => "image/jpeg"
            };
        }

        public static string ResolvePhotoUrl(string? fileName, string subFolder)
        {
            if (string.IsNullOrWhiteSpace(fileName))
                return subFolder == "profiles" ? "/images/default-avatar.svg" : "/images/placeholder-property.svg";

            // Legacy rows seeded with Unsplash URLs are served from the locally bundled copy (offline-safe)
            var legacy = Regex.Match(fileName, @"images\.unsplash\.com/(photo-[0-9a-f-]+)", RegexOptions.IgnoreCase);
            if (legacy.Success)
                return $"/images/properties/{legacy.Groups[1].Value}.jpg";

            if (fileName.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                fileName.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                fileName.StartsWith("/"))
            {
                return fileName;
            }

            if (fileName == "default.svg" || fileName == "default.png")
                return "/images/default-avatar.svg";

            return $"/uploads/{subFolder}/{fileName}";
        }

        /// <summary>
        /// Serves right-sized WebP/AVIF Unsplash variants when available to eliminate legacy JPEG oversizing.
        /// </summary>
        public static string ResolveOptimizedPhotoUrl(string? fileName, string subFolder, int width = 640, int height = 480)
        {
            string url = ResolvePhotoUrl(fileName, subFolder);
            if (url.Contains("images.unsplash.com/", StringComparison.OrdinalIgnoreCase))
            {
                int qIdx = url.IndexOf('?');
                string baseUrl = qIdx >= 0 ? url[..qIdx] : url;
                return $"{baseUrl}?auto=format&fit=crop&w={width}&h={height}&q=78";
            }
            return url;
        }

        public string GetActiveCurrency() => _http.HttpContext?.Request.Cookies["StayNest_Currency"] ?? "MYR";

        // =====================================================================
        // 6. AES-256 Data-at-Rest Encryption (Random IV per call) & Masking
        // =====================================================================
        private byte[] GetEncryptionKey()
        {
            string? configured = _config["Security:EncryptionKey"];
            if (!string.IsNullOrWhiteSpace(configured))
            {
                byte[] utf8 = Encoding.UTF8.GetBytes(configured);
                return utf8.Length == 32 ? utf8 : SHA256.HashData(utf8);
            }

            string appData = Path.Combine(_env.ContentRootPath, "App_Data");
            string keyFile = Path.Combine(appData, "encryption.key");
            lock (_keyFileLock)
            {
                if (!Directory.Exists(appData))
                    Directory.CreateDirectory(appData);

                if (File.Exists(keyFile))
                {
                    byte[] existing = File.ReadAllBytes(keyFile);
                    if (existing.Length == 32) return existing;
                }

                byte[] generated = RandomNumberGenerator.GetBytes(32);
                File.WriteAllBytes(keyFile, generated);
                return generated;
            }
        }

        private const string AuthenticatedCipherPrefix = "v2:";

        private static byte[] DeriveSubKey(byte[] masterKey, string purpose)
        {
            byte[] purposeBytes = Encoding.UTF8.GetBytes(purpose);
            byte[] combined = new byte[masterKey.Length + purposeBytes.Length];
            Buffer.BlockCopy(masterKey, 0, combined, 0, masterKey.Length);
            Buffer.BlockCopy(purposeBytes, 0, combined, masterKey.Length, purposeBytes.Length);
            return SHA256.HashData(combined);
        }

        public string Encrypt(string plainText)
        {
            if (string.IsNullOrEmpty(plainText)) return "";
            byte[] masterKey = GetEncryptionKey();
            byte[] encKey = DeriveSubKey(masterKey, "aes-enc");
            byte[] macKey = DeriveSubKey(masterKey, "hmac-auth");

            using var aes = Aes.Create();
            aes.Key = encKey;
            aes.GenerateIV(); // Cryptographically random 16-byte IV per ciphertext

            byte[] cipherBytes;
            using (var encryptor = aes.CreateEncryptor(aes.Key, aes.IV))
            using (var ms = new MemoryStream())
            {
                using (var cs = new CryptoStream(ms, encryptor, CryptoStreamMode.Write))
                using (var sw = new StreamWriter(cs))
                {
                    sw.Write(plainText);
                }
                cipherBytes = ms.ToArray();
            }

            // Encrypt-then-MAC: IV (16) || Ciphertext -> HMAC-SHA256 (32)
            byte[] ivAndCipher = new byte[aes.IV.Length + cipherBytes.Length];
            Buffer.BlockCopy(aes.IV, 0, ivAndCipher, 0, aes.IV.Length);
            Buffer.BlockCopy(cipherBytes, 0, ivAndCipher, aes.IV.Length, cipherBytes.Length);

            byte[] tag = HMACSHA256.HashData(macKey, ivAndCipher);
            byte[] payload = new byte[aes.IV.Length + tag.Length + cipherBytes.Length];
            Buffer.BlockCopy(aes.IV, 0, payload, 0, aes.IV.Length);
            Buffer.BlockCopy(tag, 0, payload, aes.IV.Length, tag.Length);
            Buffer.BlockCopy(cipherBytes, 0, payload, aes.IV.Length + tag.Length, cipherBytes.Length);

            return AuthenticatedCipherPrefix + Convert.ToBase64String(payload);
        }

        private bool TryDecryptAuthenticatedV2(string cipherText, out string plainText)
        {
            plainText = "";
            if (!cipherText.StartsWith(AuthenticatedCipherPrefix, StringComparison.Ordinal))
                return false;

            try
            {
                byte[] payload = Convert.FromBase64String(cipherText[AuthenticatedCipherPrefix.Length..]);
                // Minimum: 16-byte IV + 32-byte HMAC + 16-byte AES block = 64 bytes
                if (payload.Length < 64 || (payload.Length - 48) % 16 != 0)
                    return false;

                byte[] masterKey = GetEncryptionKey();
                byte[] encKey = DeriveSubKey(masterKey, "aes-enc");
                byte[] macKey = DeriveSubKey(masterKey, "hmac-auth");

                ReadOnlySpan<byte> iv = payload.AsSpan(0, 16);
                ReadOnlySpan<byte> tag = payload.AsSpan(16, 32);
                ReadOnlySpan<byte> cipherBytes = payload.AsSpan(48);

                byte[] ivAndCipher = new byte[16 + cipherBytes.Length];
                iv.CopyTo(ivAndCipher);
                cipherBytes.CopyTo(ivAndCipher.AsSpan(16));

                byte[] expectedTag = HMACSHA256.HashData(macKey, ivAndCipher);
                if (!CryptographicOperations.FixedTimeEquals(tag, expectedTag))
                    return false;

                using var aes = Aes.Create();
                aes.Key = encKey;
                aes.IV = iv.ToArray();

                using var decryptor = aes.CreateDecryptor(aes.Key, aes.IV);
                using var ms = new MemoryStream(payload, 48, payload.Length - 48);
                using var cs = new CryptoStream(ms, decryptor, CryptoStreamMode.Read);
                using var sr = new StreamReader(cs);
                plainText = sr.ReadToEnd();
                return true;
            }
            catch
            {
                return false;
            }
        }

        private bool TryDecryptRandomIv(string cipherText, out string plainText)
        {
            plainText = "";
            try
            {
                byte[] fullBuffer = Convert.FromBase64String(cipherText);
                // Minimum size: 16-byte IV + 16-byte AES block; ciphertext portion must be block-aligned
                if (fullBuffer.Length < 32 || (fullBuffer.Length - 16) % 16 != 0)
                    return false;

                using var aes = Aes.Create();
                aes.Key = GetEncryptionKey();
                aes.IV = fullBuffer[..16];

                using var decryptor = aes.CreateDecryptor(aes.Key, aes.IV);
                using var ms = new MemoryStream(fullBuffer, 16, fullBuffer.Length - 16);
                using var cs = new CryptoStream(ms, decryptor, CryptoStreamMode.Read);
                using var sr = new StreamReader(cs);
                plainText = sr.ReadToEnd();
                return true;
            }
            catch
            {
                return false;
            }
        }

        private bool TryDecryptLegacy(string cipherText, out string plainText)
        {
            plainText = "";
            string? legacyKeyStr = _config["Security:LegacyEncryptionKey"];
            string? legacyIvStr = _config["Security:LegacyEncryptionIV"];
            if (string.IsNullOrWhiteSpace(legacyKeyStr) || string.IsNullOrWhiteSpace(legacyIvStr))
                return false;

            try
            {
                byte[] legacyKey = Encoding.UTF8.GetBytes(legacyKeyStr);
                byte[] legacyIv = Encoding.UTF8.GetBytes(legacyIvStr);
                if (legacyKey.Length != 32 || legacyIv.Length != 16)
                    return false;

                byte[] buffer = Convert.FromBase64String(cipherText);
                if (buffer.Length == 0 || buffer.Length % 16 != 0)
                    return false;

                using var aes = Aes.Create();
                aes.Key = legacyKey;
                aes.IV = legacyIv;
                using var decryptor = aes.CreateDecryptor(aes.Key, aes.IV);
                using var ms = new MemoryStream(buffer);
                using var cs = new CryptoStream(ms, decryptor, CryptoStreamMode.Read);
                using var sr = new StreamReader(cs);
                plainText = sr.ReadToEnd();
                return true;
            }
            catch
            {
                return false;
            }
        }

        public string Decrypt(string cipherText)
        {
            if (string.IsNullOrEmpty(cipherText)) return "";
            if (TryDecryptAuthenticatedV2(cipherText, out string v2Plain))
                return v2Plain;

            if (TryDecryptLegacy(cipherText, out string legacyPlain))
                return legacyPlain;

            if (TryDecryptRandomIv(cipherText, out string v1Plain))
                return v1Plain;

            return cipherText;
        }

        /// <summary>
        /// Automatically upgrades any pre-existing seeded records encrypted with legacy static-IV
        /// or unauthenticated formats into the authenticated random-IV v2 AES-256 format on startup.
        /// </summary>
        public async Task MigrateLegacyEncryptedBankAccountsAsync(DB db)
        {
            var usersWithBank = await db.Users
                .Where(u => !string.IsNullOrEmpty(u.BankAccountNumberEncrypted))
                .ToListAsync();

            bool changed = false;
            foreach (var u in usersWithBank)
            {
                string enc = u.BankAccountNumberEncrypted!;
                if (TryDecryptAuthenticatedV2(enc, out _))
                    continue;

                if (TryDecryptLegacy(enc, out string legacyPlain))
                {
                    u.BankAccountNumberEncrypted = Encrypt(legacyPlain);
                    changed = true;
                }
                else if (TryDecryptRandomIv(enc, out string v1Plain))
                {
                    u.BankAccountNumberEncrypted = Encrypt(v1Plain);
                    changed = true;
                }
            }

            if (changed)
            {
                await db.SaveChangesAsync();
            }
        }

        public string MaskBankAccount(string accountNumber)
        {
            if (string.IsNullOrWhiteSpace(accountNumber)) return "Not configured";
            string trimmed = accountNumber.Trim();
            if (trimmed.Length <= 4) return "****";
            return new string('•', trimmed.Length - 4) + trimmed[^4..];
        }

        // =====================================================================
        // 7. Profanity Filter & Currency Converter (from WebApplication1)
        // =====================================================================
        public string FilterProfanity(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            string result = text;
            foreach (var badWord in ProfanityList)
            {
                string pattern = @"\b" + badWord + @"\b";
                string replacement = badWord[0] + new string('*', Math.Max(1, badWord.Length - 1));
                result = Regex.Replace(result, pattern, replacement, RegexOptions.IgnoreCase);
            }
            return result;
        }

        public (decimal convertedAmount, string symbol) ConvertCurrency(decimal amountInMyr, string? currency)
        {
            return currency?.ToUpperInvariant() switch
            {
                "USD" => (Math.Round(amountInMyr / 4.45m, 2), "$"),
                "SGD" => (Math.Round(amountInMyr / 3.32m, 2), "S$"),
                _ => (Math.Round(amountInMyr, 2), "RM")
            };
        }

        public string FormatMoney(decimal amountInMyr, string? currency = null)
        {
            currency ??= _http.HttpContext?.Request.Cookies["StayNest_Currency"] ?? "MYR";
            var (amt, sym) = ConvertCurrency(amountInMyr, currency);
            return $"{sym} {amt:N2}";
        }

        // =====================================================================
        // 8. Reputation Aggregation & Mutual Double-Blind Review Helper
        // =====================================================================
        public async Task SyncReviewVisibilityAndAggregateAsync(DB db, int? propertyId = null, bool forceAll = false)
        {
            var now = DateTime.Now;
            var pendingReviews = await db.Reviews
                .Where(r => !r.IsPublished &&
                            ((r.GuestSubmittedAt != null && r.HostSubmittedAt != null) ||
                             (r.GuestSubmittedAt != null && r.PublishDeadline <= now)))
                .ToListAsync();

            var affectedPropertyIds = new HashSet<int>();
            if (propertyId.HasValue) affectedPropertyIds.Add(propertyId.Value);

            foreach (var r in pendingReviews)
            {
                r.IsPublished = true;
                affectedPropertyIds.Add(r.PropertyId);
            }

            if (pendingReviews.Count > 0)
            {
                await db.SaveChangesAsync();
            }

            if (forceAll)
            {
                var allIds = await db.Properties.Select(p => p.Id).ToListAsync();
                foreach (var id in allIds) affectedPropertyIds.Add(id);
            }

            foreach (var pid in affectedPropertyIds)
            {
                var prop = await db.Properties.FindAsync(pid);
                if (prop == null) continue;

                var published = await db.Reviews
                    .Where(r => r.PropertyId == pid && r.IsPublished && r.GuestSubmittedAt != null)
                    .Select(r => r.OverallRating)
                    .ToListAsync();

                prop.ReviewCount = published.Count;
                prop.AverageRating = published.Count > 0 ? Math.Round(published.Average(), 2) : 0.0;
            }

            if (affectedPropertyIds.Count > 0)
            {
                await db.SaveChangesAsync();
            }
        }

        // =====================================================================
        // 8b. Pending Booking Hold Expiration Helper (BUG-01)
        // =====================================================================
        public int GetPendingBookingHoldMinutes()
        {
            return int.TryParse(_config["Security:PendingBookingHoldMinutes"], out int m) && m > 0 ? m : 30;
        }

        /// <summary>
        /// Automatically cancels unpaid Pending reservations older than the hold window (default 30 min),
        /// freeing calendar dates and returning reserved PromoCode uses.
        /// </summary>
        public async Task<int> ExpireStalePendingBookingsAsync(DB db, int? propertyId = null)
        {
            int holdMinutes = GetPendingBookingHoldMinutes();
            var expiryCutoff = DateTime.Now.AddMinutes(-holdMinutes);

            var query = db.Bookings
                .Include(b => b.PromoCode)
                .Where(b => b.Status == "Pending" && b.BookingDate < expiryCutoff);

            if (propertyId.HasValue)
            {
                query = query.Where(b => b.PropertyId == propertyId.Value);
            }

            var stale = await query.ToListAsync();
            if (stale.Count == 0) return 0;

            var now = DateTime.Now;
            foreach (var b in stale)
            {
                b.Status = "Cancelled";
                b.CancelledAt = now;
                b.CancellationReason = $"Payment hold expired after {holdMinutes} minutes.";
                if (b.PromoCode != null && b.PromoCode.CurrentUses > 0)
                {
                    b.PromoCode.CurrentUses--;
                }
            }

            await db.SaveChangesAsync();
            return stale.Count;
        }

        // =====================================================================
        // 9. Audit Trail & In-App Notifications
        // =====================================================================
        public void LogAudit(
            DB db,
            int? userId,
            string userEmail,
            string module,
            string action,
            string details,
            string severity = "Info",
            string? entityName = null,
            int? entityId = null,
            bool saveChanges = true)
        {
            try
            {
                var log = new AuditLog
                {
                    UserId = userId,
                    UserEmail = string.IsNullOrWhiteSpace(userEmail) ? "Anonymous" : userEmail,
                    Module = module,
                    Action = action,
                    EntityName = entityName,
                    EntityId = entityId,
                    Details = details,
                    IpAddress = GetClientIp(),
                    Severity = severity,
                    Timestamp = DateTime.Now
                };
                db.AuditLogs.Add(log);
                if (saveChanges)
                {
                    db.SaveChanges();
                }
            }
            catch
            {
                // Keep primary workflow resilient if audit persistence encounters a transient error
            }
        }

        public void CreateNotification(DB db, int userId, string title, string message, string type, string? linkUrl = null, bool saveChanges = true)
        {
            try
            {
                db.Notifications.Add(new Notification
                {
                    UserId = userId,
                    Title = title,
                    Message = message,
                    Type = type,
                    LinkUrl = linkUrl,
                    IsRead = false,
                    CreatedAt = DateTime.Now
                });
                if (saveChanges)
                {
                    db.SaveChanges();
                }
            }
            catch
            {
                // Resilient notification helper
            }
        }
    }
}
