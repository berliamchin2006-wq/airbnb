using System.Net;
using System.Net.Mail;

namespace AirbnbBooking.Services
{
    /// <summary>
    /// Gmail SMTP utility adapted from WebApplication1 using System.Net.Mail.SmtpClient
    /// with the updated App Password token configured in appsettings.json.
    /// </summary>
    public class EmailService
    {
        private readonly IConfiguration _config;
        private readonly ILogger<EmailService> _logger;

        public EmailService(IConfiguration config, ILogger<EmailService> logger)
        {
            _config = config;
            _logger = logger;
        }

        private (SmtpClient? client, string senderEmail, string senderName) TryCreateSmtpClient()
        {
            string host = _config["Smtp:Host"] ?? "smtp.gmail.com";
            int port = int.TryParse(_config["Smtp:Port"], out int p) ? p : 587;
            bool enableSsl = !bool.TryParse(_config["Smtp:EnableSsl"], out bool ssl) || ssl;
            string senderEmail = _config["Smtp:SenderEmail"] ?? "AirbnbBookingSystem@gmail.com";
            string senderName = _config["Smtp:SenderName"] ?? "StayNest Airbnb Booking System";
            string rawPassword = _config["Smtp:AppPassword"] ?? "";
            string appPassword = rawPassword.Replace(" ", "").Trim();

            if (string.IsNullOrWhiteSpace(appPassword) ||
                appPassword.StartsWith("YOUR_", StringComparison.OrdinalIgnoreCase) ||
                appPassword.StartsWith("CHANGE_", StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogInformation("SMTP AppPassword is not configured; using local fallback notification flow.");
                return (null, senderEmail, senderName);
            }

            var client = new SmtpClient(host)
            {
                Port = port,
                Credentials = new NetworkCredential(senderEmail, appPassword),
                EnableSsl = enableSsl,
                Timeout = 10000
            };

            return (client, senderEmail, senderName);
        }

        private static string H(string? value) => WebUtility.HtmlEncode(value ?? "");
        private static string CleanSubject(string? value) => (value ?? "").Replace("\r", " ").Replace("\n", " ").Trim();

        // =====================================================================
        // 1. Account Activation / Email Verification (OTP + Instant Link)
        // =====================================================================
        public async Task<bool> SendVerificationCodeAsync(string recipientEmail, string otpCode, string? recipientName = null, string? verifyUrl = null)
        {
            try
            {
                var (smtpClient, senderEmail, senderName) = TryCreateSmtpClient();
                if (smtpClient == null) return false;
                using var disposableClient = smtpClient;

                string displayName = H(string.IsNullOrWhiteSpace(recipientName) ? "Valued Member" : recipientName);
                string safeOtp = H(otpCode);
                string safeVerifyUrl = H(verifyUrl);
                string linkSection = !string.IsNullOrEmpty(verifyUrl)
                    ? $@"<p style='margin-top:20px;text-align:center;'><a href='{safeVerifyUrl}' style='display:inline-block;padding:12px 28px;background:#ff385c;color:#ffffff;text-decoration:none;border-radius:8px;font-weight:700;'>Verify Account Instantly</a></p>
                         <p style='color:#64748b;font-size:12px;'>Or copy this link:<br/><span style='word-break:break-all;'>{safeVerifyUrl}</span></p>"
                    : "";

                using var mailMessage = new MailMessage
                {
                    From = new MailAddress(senderEmail, senderName),
                    Subject = CleanSubject($"[{otpCode}] Activate Your StayNest Airbnb Account"),
                    Body = $@"
                        <div style='font-family:Inter,Arial,sans-serif;max-width:600px;margin:0 auto;border:1px solid #e2e8f0;border-radius:14px;overflow:hidden;background:#ffffff;'>
                            <div style='background:#ff385c;padding:24px;text-align:center;'>
                                <h1 style='color:#ffffff;margin:0;font-size:22px;font-weight:800;'>StayNest Airbnb Booking System</h1>
                            </div>
                            <div style='padding:30px;color:#334155;'>
                                <h2 style='color:#0f172a;margin-top:0;'>Verify Your Email Address</h2>
                                <p>Hello <b>{displayName}</b>,</p>
                                <p>Welcome to <b>StayNest</b>! Enter the 6-digit verification code below to activate your account:</p>
                                <div style='text-align:center;margin:24px 0;'>
                                    <div style='display:inline-block;background:#fff1f2;border:2px dashed #ff385c;padding:14px 30px;border-radius:10px;'>
                                        <span style='font-size:32px;font-weight:800;letter-spacing:6px;color:#ff385c;'>{safeOtp}</span>
                                    </div>
                                    <p style='color:#94a3b8;font-size:12px;margin-top:8px;'>Expires in 15 minutes.</p>
                                </div>
                                {linkSection}
                            </div>
                        </div>",
                    IsBodyHtml = true
                };

                mailMessage.To.Add(recipientEmail);
                await disposableClient.SendMailAsync(mailMessage);
                _logger.LogInformation("Verification email delivered to {Email}", recipientEmail);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not send verification email to {Email}.", recipientEmail);
                return false;
            }
        }

        // =====================================================================
        // 2. Token-Based Password Reset Email
        // =====================================================================
        public async Task<bool> SendPasswordResetEmailAsync(string recipientEmail, string recipientName, string resetUrl)
        {
            try
            {
                var (smtpClient, senderEmail, senderName) = TryCreateSmtpClient();
                if (smtpClient == null) return false;
                using var disposableClient = smtpClient;

                string safeName = H(recipientName);
                string safeResetUrl = H(resetUrl);

                using var mailMessage = new MailMessage
                {
                    From = new MailAddress(senderEmail, senderName),
                    Subject = "Reset Your StayNest Airbnb Password",
                    Body = $@"
                        <div style='font-family:Inter,Arial,sans-serif;max-width:600px;margin:0 auto;border:1px solid #e2e8f0;border-radius:14px;overflow:hidden;background:#ffffff;'>
                            <div style='background:#0f172a;padding:24px;text-align:center;'>
                                <h1 style='color:#ffffff;margin:0;font-size:22px;font-weight:800;'>StayNest Security</h1>
                            </div>
                            <div style='padding:30px;color:#334155;'>
                                <h2 style='color:#0f172a;margin-top:0;'>Password Reset Request</h2>
                                <p>Hello <b>{safeName}</b>,</p>
                                <p>We received a request to reset your password. Click below to choose a new password (valid for 1 hour):</p>
                                <div style='text-align:center;margin:25px 0;'>
                                    <a href='{safeResetUrl}' style='display:inline-block;padding:12px 28px;background:#ff385c;color:#ffffff;text-decoration:none;border-radius:8px;font-weight:700;'>Reset Password Now</a>
                                </div>
                                <p style='color:#64748b;font-size:12px;'>Or copy this URL:<br/><span style='word-break:break-all;'>{safeResetUrl}</span></p>
                            </div>
                        </div>",
                    IsBodyHtml = true
                };

                mailMessage.To.Add(recipientEmail);
                await disposableClient.SendMailAsync(mailMessage);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to send password reset email to {Email}.", recipientEmail);
                return false;
            }
        }

        // =====================================================================
        // 2b. Password Change Email OTP Verification (Profile Security)
        // =====================================================================
        public async Task<bool> SendPasswordChangeOtpAsync(string recipientEmail, string recipientName, string otpCode, string? verifyUrl = null)
        {
            try
            {
                var (smtpClient, senderEmail, senderName) = TryCreateSmtpClient();
                if (smtpClient == null) return false;
                using var disposableClient = smtpClient;

                string safeName = H(string.IsNullOrWhiteSpace(recipientName) ? "Valued Member" : recipientName);
                string safeOtp = H(otpCode);
                string safeVerifyUrl = H(verifyUrl);
                string linkSection = !string.IsNullOrEmpty(verifyUrl)
                    ? $@"<p style='margin-top:20px;text-align:center;'><a href='{safeVerifyUrl}' style='display:inline-block;padding:12px 28px;background:#c81942;color:#ffffff;text-decoration:none;border-radius:8px;font-weight:700;'>Confirm Password Change Instantly</a></p>
                         <p style='color:#64748b;font-size:12px;'>Or copy this link:<br/><span style='word-break:break-all;'>{safeVerifyUrl}</span></p>"
                    : "";

                using var mailMessage = new MailMessage
                {
                    From = new MailAddress(senderEmail, senderName),
                    Subject = CleanSubject($"[{otpCode}] Confirm Your StayNest Password Change"),
                    Body = $@"
                        <div style='font-family:Inter,Arial,sans-serif;max-width:600px;margin:0 auto;border:1px solid #e2e8f0;border-radius:14px;overflow:hidden;background:#ffffff;'>
                            <div style='background:#0f172a;padding:24px;text-align:center;'>
                                <h1 style='color:#ffffff;margin:0;font-size:22px;font-weight:800;'>StayNest Account Security</h1>
                            </div>
                            <div style='padding:30px;color:#334155;'>
                                <h2 style='color:#0f172a;margin-top:0;'>Verify Your Password Update</h2>
                                <p>Hello <b>{safeName}</b>,</p>
                                <p>You requested to update your <b>StayNest</b> password from your Profile page. Enter the 6-digit verification code below to confirm this change:</p>
                                <div style='text-align:center;margin:24px 0;'>
                                    <div style='display:inline-block;background:#fff1f2;border:2px dashed #c81942;padding:14px 30px;border-radius:10px;'>
                                        <span style='font-size:32px;font-weight:800;letter-spacing:6px;color:#c81942;'>{safeOtp}</span>
                                    </div>
                                    <p style='color:#94a3b8;font-size:12px;margin-top:8px;'>Expires in 15 minutes. If you did not request this, ignore this email and your password will remain unchanged.</p>
                                </div>
                                {linkSection}
                            </div>
                        </div>",
                    IsBodyHtml = true
                };

                mailMessage.To.Add(recipientEmail);
                await disposableClient.SendMailAsync(mailMessage);
                _logger.LogInformation("Password change OTP email delivered to {Email}", recipientEmail);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to send password change OTP email to {Email}.", recipientEmail);
                return false;
            }
        }

        // =====================================================================
        // 3. Booking Confirmation & E-Receipt Email (with Inline Scannable QR Pass + PNG Attachment)
        // =====================================================================
        public async Task<bool> SendBookingConfirmationAsync(
            string recipientEmail,
            string recipientName,
            string bookingRef,
            string propertyTitle,
            decimal totalAmount,
            string checkInDate,
            string checkOutDate,
            string qrToken,
            string? checkInPassUrl = null)
        {
            try
            {
                var (smtpClient, senderEmail, senderName) = TryCreateSmtpClient();
                if (smtpClient == null) return false;
                using var disposableClient = smtpClient;

                string safeName = H(recipientName);
                string safeRef = H(bookingRef);
                string safeTitle = H(propertyTitle);
                string safeIn = H(checkInDate);
                string safeOut = H(checkOutDate);
                string safeQr = H(qrToken);
                string safePassUrl = H(checkInPassUrl);

                byte[] qrPngBytes = QrCodePngGenerator.GeneratePng(qrToken, scale: 8, quietZoneModules: 4);
                using var inlineStream = new MemoryStream(qrPngBytes);
                using var attachStream = new MemoryStream(qrPngBytes);

                string passCta = !string.IsNullOrEmpty(checkInPassUrl)
                    ? $@"<p style='margin:14px 0 0;'><a href='{safePassUrl}' style='display:inline-block;padding:10px 22px;background:#111827;color:#ffffff;text-decoration:none;border-radius:8px;font-weight:700;font-size:13px;'>Open Digital Check-In Pass</a></p>"
                    : "";

                string htmlBody = $@"
                    <div style='font-family:Inter,Arial,sans-serif;max-width:600px;margin:0 auto;border:1px solid #e2e8f0;border-radius:14px;overflow:hidden;background:#ffffff;'>
                        <div style='background:#059669;padding:24px;text-align:center;'>
                            <h1 style='color:#ffffff;margin:0;font-size:22px;font-weight:800;'>Reservation Confirmed &amp; QR Check-In Pass</h1>
                        </div>
                        <div style='padding:30px;color:#334155;'>
                            <p>Hello <b>{safeName}</b>,</p>
                            <p>Your booking on <b>StayNest</b> is confirmed! Present the QR Check-In Pass below to your host upon arrival (a downloadable PNG copy is also attached to this email).</p>

                            <div style='text-align:center;background:#f8fafc;border:1px solid #e2e8f0;border-radius:12px;padding:22px;margin:20px 0;'>
                                <div style='font-size:11px;font-weight:700;letter-spacing:1px;text-transform:uppercase;color:#c81942;margin-bottom:10px;'>Digital Check-In Pass</div>
                                <img src='cid:qrpass' alt='QR Check-In Pass {safeQr}' width='200' height='200' style='display:block;margin:0 auto 12px;border-radius:10px;border:1px solid #e2e8f0;background:#ffffff;padding:6px;' />
                                <div style='font-family:Consolas,monospace;font-size:16px;font-weight:800;color:#0f172a;'>{safeQr}</div>
                                <div style='font-size:12px;color:#64748b;margin-top:4px;'>Booking Ref: <b>{safeRef}</b></div>
                                {passCta}
                            </div>

                            <div style='background:#f8fafc;border:1px solid #e2e8f0;border-radius:10px;padding:18px;margin:20px 0;'>
                                <p style='margin:6px 0;'><strong>Property:</strong> {safeTitle}</p>
                                <p style='margin:6px 0;'><strong>Check-In:</strong> {safeIn} (from 3:00 PM)</p>
                                <p style='margin:6px 0;'><strong>Check-Out:</strong> {safeOut} (by 11:00 AM)</p>
                                <p style='margin:10px 0 0;color:#059669;font-size:18px;font-weight:800;'>Total Paid: RM {totalAmount:N2}</p>
                            </div>
                            <p style='font-size:13px;color:#64748b;'>You can also open <b>My Trips</b> anytime to print your PDF E-Receipt or re-send this QR Check-In Pass.</p>
                        </div>
                    </div>";

                using var mailMessage = new MailMessage
                {
                    From = new MailAddress(senderEmail, senderName),
                    Subject = CleanSubject($"Reservation Confirmed & QR Pass: {bookingRef} — {propertyTitle}"),
                    IsBodyHtml = true
                };

                var htmlView = AlternateView.CreateAlternateViewFromString(htmlBody, null, "text/html");
                var inlineQr = new LinkedResource(inlineStream, "image/png")
                {
                    ContentId = "qrpass",
                    TransferEncoding = System.Net.Mime.TransferEncoding.Base64
                };
                htmlView.LinkedResources.Add(inlineQr);
                mailMessage.AlternateViews.Add(htmlView);

                string safeFileRef = new string((bookingRef ?? "PASS").Where(ch => char.IsLetterOrDigit(ch) || ch == '-' || ch == '_').ToArray());
                mailMessage.Attachments.Add(new Attachment(attachStream, $"StayNest-QR-Pass-{safeFileRef}.png", "image/png"));

                mailMessage.To.Add(recipientEmail);
                await disposableClient.SendMailAsync(mailMessage);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to send booking confirmation email to {Email}.", recipientEmail);
                return false;
            }
        }

        // =====================================================================
        // 3b. Dedicated On-Demand QR Check-In Pass Email
        // =====================================================================
        public async Task<bool> SendQrCheckInPassEmailAsync(
            string recipientEmail,
            string recipientName,
            string bookingRef,
            string propertyTitle,
            string propertyAddress,
            string checkInDate,
            string checkOutDate,
            string qrToken,
            string? checkInPassUrl = null)
        {
            try
            {
                var (smtpClient, senderEmail, senderName) = TryCreateSmtpClient();
                if (smtpClient == null) return false;
                using var disposableClient = smtpClient;

                string safeName = H(recipientName);
                string safeRef = H(bookingRef);
                string safeTitle = H(propertyTitle);
                string safeAddress = H(propertyAddress);
                string safeIn = H(checkInDate);
                string safeOut = H(checkOutDate);
                string safeQr = H(qrToken);
                string safePassUrl = H(checkInPassUrl);

                byte[] qrPngBytes = QrCodePngGenerator.GeneratePng(qrToken, scale: 8, quietZoneModules: 4);
                using var inlineStream = new MemoryStream(qrPngBytes);
                using var attachStream = new MemoryStream(qrPngBytes);

                string passCta = !string.IsNullOrEmpty(checkInPassUrl)
                    ? $@"<p style='margin:14px 0 0;'><a href='{safePassUrl}' style='display:inline-block;padding:10px 22px;background:#111827;color:#ffffff;text-decoration:none;border-radius:8px;font-weight:700;font-size:13px;'>View Pass Online</a></p>"
                    : "";

                string htmlBody = $@"
                    <div style='font-family:Inter,Arial,sans-serif;max-width:600px;margin:0 auto;border:1px solid #e2e8f0;border-radius:14px;overflow:hidden;background:#ffffff;'>
                        <div style='background:#111827;padding:24px;text-align:center;'>
                            <h1 style='color:#ffffff;margin:0;font-size:22px;font-weight:800;'>Your StayNest QR Check-In Pass</h1>
                        </div>
                        <div style='padding:30px;color:#334155;'>
                            <p>Hello <b>{safeName}</b>,</p>
                            <p>Here is your digital <b>QR Check-In Pass</b> for <b>{safeTitle}</b>. Show this QR code to your host upon arrival on <b>{safeIn}</b>:</p>

                            <div style='text-align:center;background:#f8fafc;border:1px solid #e2e8f0;border-radius:12px;padding:24px;margin:22px 0;'>
                                <img src='cid:qrpass' alt='QR Check-In Pass {safeQr}' width='210' height='210' style='display:block;margin:0 auto 12px;border-radius:10px;border:1px solid #e2e8f0;background:#ffffff;padding:6px;' />
                                <div style='font-family:Consolas,monospace;font-size:17px;font-weight:800;color:#0f172a;'>{safeQr}</div>
                                <div style='font-size:12px;color:#64748b;margin-top:4px;'>Booking Reference: <b>{safeRef}</b></div>
                                {passCta}
                            </div>

                            <div style='background:#f8fafc;border:1px solid #e2e8f0;border-radius:10px;padding:16px;'>
                                <p style='margin:5px 0;'><strong>Property:</strong> {safeTitle}</p>
                                <p style='margin:5px 0;'><strong>Address:</strong> {safeAddress}</p>
                                <p style='margin:5px 0;'><strong>Check-In:</strong> {safeIn} (3:00 PM)</p>
                                <p style='margin:5px 0;'><strong>Check-Out:</strong> {safeOut} (11:00 AM)</p>
                            </div>
                        </div>
                    </div>";

                using var mailMessage = new MailMessage
                {
                    From = new MailAddress(senderEmail, senderName),
                    Subject = CleanSubject($"QR Check-In Pass: {bookingRef} — {propertyTitle}"),
                    IsBodyHtml = true
                };

                var htmlView = AlternateView.CreateAlternateViewFromString(htmlBody, null, "text/html");
                var inlineQr = new LinkedResource(inlineStream, "image/png")
                {
                    ContentId = "qrpass",
                    TransferEncoding = System.Net.Mime.TransferEncoding.Base64
                };
                htmlView.LinkedResources.Add(inlineQr);
                mailMessage.AlternateViews.Add(htmlView);

                string safeFileRef = new string((bookingRef ?? "PASS").Where(ch => char.IsLetterOrDigit(ch) || ch == '-' || ch == '_').ToArray());
                mailMessage.Attachments.Add(new Attachment(attachStream, $"StayNest-QR-Pass-{safeFileRef}.png", "image/png"));

                mailMessage.To.Add(recipientEmail);
                await disposableClient.SendMailAsync(mailMessage);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to send QR Check-In Pass email to {Email}.", recipientEmail);
                return false;
            }
        }

        // =====================================================================
        // 4. Cancellation & Automated Refund Notice Email
        // =====================================================================
        public async Task<bool> SendRefundNotificationAsync(
            string recipientEmail,
            string recipientName,
            string bookingRef,
            string propertyTitle,
            string policyName,
            decimal refundAmount,
            string reason)
        {
            try
            {
                var (smtpClient, senderEmail, senderName) = TryCreateSmtpClient();
                if (smtpClient == null) return false;
                using var disposableClient = smtpClient;

                string safeName = H(recipientName);
                string safeRef = H(bookingRef);
                string safeTitle = H(propertyTitle);
                string safePolicy = H(policyName);
                string safeReason = H(reason);

                using var mailMessage = new MailMessage
                {
                    From = new MailAddress(senderEmail, senderName),
                    Subject = CleanSubject($"Cancellation & Refund Processed: {bookingRef}"),
                    Body = $@"
                        <div style='font-family:Inter,Arial,sans-serif;max-width:600px;margin:0 auto;border:1px solid #e2e8f0;border-radius:14px;overflow:hidden;background:#ffffff;'>
                            <div style='background:#0f172a;padding:24px;text-align:center;'>
                                <h1 style='color:#ffffff;margin:0;font-size:22px;font-weight:800;'>Cancellation & Refund Summary</h1>
                            </div>
                            <div style='padding:30px;color:#334155;'>
                                <p>Hello <b>{safeName}</b>,</p>
                                <p>Booking <b>{safeRef}</b> ({safeTitle}) has been cancelled.</p>
                                <div style='background:#f8fafc;border:1px solid #e2e8f0;border-radius:10px;padding:18px;margin:20px 0;'>
                                    <p style='margin:6px 0;'><strong>Policy Applied:</strong> {safePolicy}</p>
                                    <p style='margin:6px 0;'><strong>Refund Amount:</strong> RM {refundAmount:N2}</p>
                                    <p style='margin:6px 0;'><strong>Details:</strong> {safeReason}</p>
                                </div>
                            </div>
                        </div>",
                    IsBodyHtml = true
                };

                mailMessage.To.Add(recipientEmail);
                await disposableClient.SendMailAsync(mailMessage);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to send refund notice email to {Email}.", recipientEmail);
                return false;
            }
        }

        // =====================================================================
        // 5. Arrival & Departure Operational Reminder Email
        // =====================================================================
        public async Task<bool> SendStayReminderAsync(
            string recipientEmail,
            string recipientName,
            string eventType,
            string bookingRef,
            string propertyTitle,
            string targetDate)
        {
            try
            {
                var (smtpClient, senderEmail, senderName) = TryCreateSmtpClient();
                if (smtpClient == null) return false;
                using var disposableClient = smtpClient;

                string safeName = H(recipientName);
                string safeEvent = H(eventType);
                string safeRef = H(bookingRef);
                string safeTitle = H(propertyTitle);
                string safeDate = H(targetDate);

                using var mailMessage = new MailMessage
                {
                    From = new MailAddress(senderEmail, senderName),
                    Subject = CleanSubject($"Upcoming {eventType} Reminder: {propertyTitle} ({bookingRef})"),
                    Body = $@"
                        <div style='font-family:Inter,Arial,sans-serif;max-width:600px;margin:0 auto;border:1px solid #e2e8f0;border-radius:14px;overflow:hidden;background:#ffffff;'>
                            <div style='background:#ff385c;padding:22px;text-align:center;'>
                                <h1 style='color:#ffffff;margin:0;font-size:20px;font-weight:800;'>StayNest Operations Reminder</h1>
                            </div>
                            <div style='padding:28px;color:#334155;'>
                                <p>Hello <b>{safeName}</b>,</p>
                                <p>This is a reminder for your upcoming <b>{safeEvent}</b> on <b>{safeDate}</b>:</p>
                                <p><strong>Booking:</strong> {safeRef} — {safeTitle}</p>
                                <p style='font-size:13px;color:#64748b;'>Sign in to StayNest In-Stay Operations to view check-in QR passes, chat live, or log service requests.</p>
                            </div>
                        </div>",
                    IsBodyHtml = true
                };

                mailMessage.To.Add(recipientEmail);
                await disposableClient.SendMailAsync(mailMessage);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to send stay reminder email to {Email}.", recipientEmail);
                return false;
            }
        }
    }
}
