using System.ComponentModel.DataAnnotations;
using AirbnbBooking.Validation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;

namespace AirbnbBooking.Models
{
    // =========================================================================
    // MODULE 1: USER & IDENTITY VIEWMODELS
    // =========================================================================
    public class RegisterViewModel
    {
        [Required(ErrorMessage = "Full name is required.")]
        [StringLength(100, MinimumLength = 2)]
        [PersonName]
        [Display(Name = "Full Name")]
        public string FullName { get; set; } = "";

        [Required(ErrorMessage = "Email address is required.")]
        [EmailAddress(ErrorMessage = "Enter a valid email address.")]
        [MaxLength(120)]
        [Remote(action: "CheckEmailAvailable", controller: "Account", ErrorMessage = "This email is already registered.")]
        public string Email { get; set; } = "";

        [Required(ErrorMessage = "Phone region is required.")]
        [RegularExpression("^(MY|SG|US)$", ErrorMessage = "Choose Malaysia (+60), Singapore (+65), or US (+1).")]
        [Display(Name = "Region")]
        public string PhoneCountry { get; set; } = "MY";

        [Required(ErrorMessage = "Phone number is required.")]
        [CountryPhone(nameof(PhoneCountry))]
        [StringLength(25, MinimumLength = 7)]
        [Display(Name = "Phone Number")]
        public string PhoneNumber { get; set; } = "";

        [Required(ErrorMessage = "Please select an account role.")]
        [RegularExpression("^(Guest|Host)$", ErrorMessage = "Role must be Guest or Host.")]
        public string Role { get; set; } = "Guest";

        [Required(ErrorMessage = "Password is required.")]
        [DataType(DataType.Password)]
        [StrongPassword]
        public string Password { get; set; } = "";

        [Required(ErrorMessage = "Please confirm your password.")]
        [DataType(DataType.Password)]
        [Compare(nameof(Password), ErrorMessage = "Passwords do not match.")]
        [Display(Name = "Confirm Password")]
        public string ConfirmPassword { get; set; } = "";

        [Required(ErrorMessage = "Please solve the anti-bot CAPTCHA.")]
        [Display(Name = "Security CAPTCHA")]
        public string CaptchaAnswer { get; set; } = "";
    }

    public class LoginViewModel
    {
        [Required(ErrorMessage = "Email is required.")]
        [EmailAddress]
        public string Email { get; set; } = "";

        [Required(ErrorMessage = "Password is required.")]
        [DataType(DataType.Password)]
        public string Password { get; set; } = "";

        [Display(Name = "Keep me signed in on this device")]
        public bool RememberMe { get; set; } = true;

        [Required(ErrorMessage = "Please answer the anti-bot CAPTCHA.")]
        [Display(Name = "Security CAPTCHA")]
        public string CaptchaAnswer { get; set; } = "";

        public string? ReturnUrl { get; set; }
    }

    public class VerifyEmailViewModel
    {
        [Required, EmailAddress]
        public string Email { get; set; } = "";

        [Required(ErrorMessage = "Enter the 6-digit verification code.")]
        [StringLength(10, MinimumLength = 6)]
        [Display(Name = "Verification Code (OTP)")]
        public string Code { get; set; } = "";
    }

    public class ForgotPasswordViewModel
    {
        [Required(ErrorMessage = "Email address is required."), EmailAddress(ErrorMessage = "Enter a valid email address.")]
        public string Email { get; set; } = "";

        [Required(ErrorMessage = "Please solve the anti-bot CAPTCHA.")]
        [Display(Name = "Security CAPTCHA")]
        public string CaptchaAnswer { get; set; } = "";
    }

    public class ResetPasswordViewModel
    {
        [Required, EmailAddress]
        public string Email { get; set; } = "";

        [Required]
        public string Token { get; set; } = "";

        [Required, DataType(DataType.Password), StrongPassword]
        [Display(Name = "New Password")]
        public string NewPassword { get; set; } = "";

        [Required, DataType(DataType.Password), Compare(nameof(NewPassword), ErrorMessage = "Passwords do not match.")]
        [Display(Name = "Confirm New Password")]
        public string ConfirmPassword { get; set; } = "";
    }

    public class ProfileViewModel
    {
        public int UserId { get; set; }
        public string Email { get; set; } = "";
        public string Role { get; set; } = "";
        public string CurrentProfilePhoto { get; set; } = "default.svg";
        public bool IsEmailVerified { get; set; }
        public string IdentityStatus { get; set; } = "Unverified";
        public string? IdentityNotes { get; set; }
        public string? CurrentIdDocumentPhoto { get; set; }
        public string MaskedBankAccount { get; set; } = "Not configured";

        [Required, StringLength(100, MinimumLength = 2), PersonName]
        [Display(Name = "Full Name")]
        public string FullName { get; set; } = "";

        [Required, RegularExpression("^(MY|SG|US)$", ErrorMessage = "Choose Malaysia (+60), Singapore (+65), or US (+1).")]
        [Display(Name = "Region")]
        public string PhoneCountry { get; set; } = "MY";

        [Required, CountryPhone(nameof(PhoneCountry)), StringLength(25, MinimumLength = 7)]
        [Display(Name = "Phone Number")]
        public string PhoneNumber { get; set; } = "";

        [MaxLength(500)]
        public string? Bio { get; set; }

        [Display(Name = "Upload Profile Photo")]
        [ValidUploadFile(".jpg,.jpeg,.png,.webp", 8 * 1024 * 1024, ErrorMessage = "Only JPG, PNG, and WEBP images up to 8 MB are allowed.")]
        public IFormFile? ProfilePhotoFile { get; set; }

        public string? WebcamPhotoBase64 { get; set; }

        [Display(Name = "Identity Document (MyKad / Passport)")]
        [ValidUploadFile(".jpg,.jpeg,.png,.webp", 8 * 1024 * 1024, ErrorMessage = "Only JPG, PNG, and WEBP images up to 8 MB are allowed.")]
        public IFormFile? IdDocumentFile { get; set; }

        // Host Payout Banking (Encrypted at Rest via AES-256)
        [MaxLength(100), Display(Name = "Bank Name")]
        public string? BankName { get; set; }

        [MaxLength(40), Display(Name = "Bank Account Number")]
        public string? BankAccountNumber { get; set; }

        [MaxLength(100), PersonName, Display(Name = "Account Holder Name")]
        public string? BankHolderName { get; set; }

        [Display(Name = "Theme")]
        public string ThemePreference { get; set; } = "light";

        [Display(Name = "Currency")]
        public string PreferredCurrency { get; set; } = "MYR";

        [ValidateNever]
        public ChangePasswordViewModel ChangePasswordForm { get; set; } = new();
    }

    public class ChangePasswordViewModel
    {
        [Required, DataType(DataType.Password), Display(Name = "Current Password")]
        public string CurrentPassword { get; set; } = "";

        [Required, DataType(DataType.Password), StrongPassword, Display(Name = "New Password")]
        public string NewPassword { get; set; } = "";

        [Required, DataType(DataType.Password), Compare(nameof(NewPassword), ErrorMessage = "Passwords do not match."), Display(Name = "Confirm New Password")]
        public string ConfirmNewPassword { get; set; } = "";
    }

    public class VerifyPasswordChangeViewModel
    {
        public string Email { get; set; } = "";

        [Required(ErrorMessage = "Enter the 6-digit verification code.")]
        [RegularExpression(@"^\d{6}$", ErrorMessage = "Verification code must be 6 digits.")]
        [Display(Name = "Verification Code (OTP)")]
        public string Code { get; set; } = "";
    }

    public class SessionDeviceItem
    {
        public int Id { get; set; }
        public string FriendlyName { get; set; } = "";
        public string Browser { get; set; } = "";
        public string Os { get; set; } = "";
        public string IconClass { get; set; } = "bi-laptop";
        public string FriendlyLocation { get; set; } = "";
        public string RawIp { get; set; } = "";
        public string RawDeviceInfo { get; set; } = "";
        public string TokenHashPrefix { get; set; } = "";
        public DateTime CreatedAt { get; set; }
        public DateTime ExpiresAt { get; set; }
        public bool IsActive { get; set; }
        public bool IsRotated { get; set; }
        public bool IsCurrentDevice { get; set; }
    }

    public class SessionsPageViewModel
    {
        public List<SessionDeviceItem> ActiveDevices { get; set; } = [];
        public List<SessionDeviceItem> PastActivity { get; set; } = [];
        public int OtherActiveCount { get; set; }
    }

    // =========================================================================
    // MODULE 2: PROPERTY LISTING, SEARCH & DISCOVERY VIEWMODELS
    // =========================================================================
    public class PropertySearchViewModel
    {
        public string? Query { get; set; }
        public string? City { get; set; }
        public string? PropertyType { get; set; }

        [DataType(DataType.Date)]
        public DateTime? CheckIn { get; set; }

        [DataType(DataType.Date)]
        public DateTime? CheckOut { get; set; }

        [Range(1, 30)]
        public int? Guests { get; set; }

        [Range(0, 50000)]
        public decimal? MinPrice { get; set; }

        [Range(0, 50000)]
        public decimal? MaxPrice { get; set; }

        public List<int> SelectedAmenityIds { get; set; } = [];
        public string SortBy { get; set; } = "featured"; // featured, price_asc, price_desc, rating, newest
        public int Page { get; set; } = 1;
        public int PageSize { get; set; } = 9;
        public int TotalCount { get; set; }
        public int TotalPages => (int)Math.Ceiling((double)TotalCount / PageSize);

        public List<Property> Results { get; set; } = [];
        public List<Amenity> AvailableAmenities { get; set; } = [];
        public List<string> AvailableCities { get; set; } = [];
        public HashSet<int> WishlistedPropertyIds { get; set; } = [];
    }

    public class PropertyFormViewModel
    {
        public int Id { get; set; }

        [Required(ErrorMessage = "Property title is required.")]
        [StringLength(150, MinimumLength = 6)]
        public string Title { get; set; } = "";

        [Required]
        [RegularExpression("^(Condominium|Villa|Townhouse|Chalet|Studio|Apartment|Bungalow)$", ErrorMessage = "Please select a valid property type.")]
        [Display(Name = "Property Type")]
        public string PropertyType { get; set; } = "Condominium";

        [Required, MaxLength(255)]
        public string Address { get; set; } = "";

        [Required, MaxLength(60)]
        public string City { get; set; } = "";

        [Required, MaxLength(60)]
        public string State { get; set; } = "";

        [Required, MaxLength(15)]
        public string Postcode { get; set; } = "";

        [Range(-90, 90)]
        public double Latitude { get; set; } = 3.1390;

        [Range(-180, 180)]
        public double Longitude { get; set; } = 101.6869;

        [Required, StringLength(3000, MinimumLength = 20)]
        public string Description { get; set; } = "";

        [Required, Range(1, 30), Display(Name = "Max Guests")]
        public int MaxGuests { get; set; } = 4;

        [Required, Range(0, 20)]
        public int Bedrooms { get; set; } = 1;

        [Required, Range(1, 30)]
        public int Beds { get; set; } = 2;

        [Required, Range(1, 20)]
        public int Bathrooms { get; set; } = 1;

        [Required, Range(20, 50000), Display(Name = "Base Nightly Rate (RM)")]
        public decimal BaseNightlyRate { get; set; } = 200m;

        [Required, Range(0, 5000), Display(Name = "Cleaning Fee (RM)")]
        public decimal CleaningFee { get; set; } = 50m;

        [Required, Range(20, 50000), Display(Name = "Weekend Nightly Rate (RM)")]
        public decimal CustomWeekendRate { get; set; } = 240m;

        [Required, RegularExpression("^(Flexible|Moderate|Strict)$", ErrorMessage = "Please select a valid cancellation policy."), Display(Name = "Cancellation Policy")]
        public string CancellationPolicy { get; set; } = "Flexible";

        [MaxLength(1200), Display(Name = "House Rules")]
        public string HouseRules { get; set; } = "Check-in after 3:00 PM. Check-out by 11:00 AM. No smoking inside. Quiet hours 10:00 PM – 8:00 AM.";

        [Display(Name = "Active / Published")]
        public bool IsActive { get; set; } = true;

        public List<int> SelectedAmenityIds { get; set; } = [];
        [ValidUploadFile(".jpg,.jpeg,.png,.webp", 8 * 1024 * 1024, ErrorMessage = "Only JPG, PNG, and WEBP images up to 8 MB each are allowed.")]
        public List<IFormFile>? Photos { get; set; }
        public int PrimaryPhotoIndex { get; set; } = 0;

        // Display helpers for Edit
        [ValidateNever]
        public List<Amenity> AllAmenities { get; set; } = [];
        [ValidateNever]
        public List<PropertyPhoto> ExistingPhotos { get; set; } = [];
        [ValidateNever]
        public List<SeasonalRate> ExistingSeasonalRates { get; set; } = [];
        [ValidateNever]
        public SeasonalRateInputViewModel NewSeasonalRate { get; set; } = new();
    }

    public class BatchImportViewModel
    {
        [Required(ErrorMessage = "Please choose a valid .csv file to upload.")]
        [ValidUploadFile(".csv", 2 * 1024 * 1024, ErrorMessage = "Only .csv files up to 2 MB are accepted for batch import.")]
        [Display(Name = "Choose CSV File (.csv)")]
        public IFormFile? CsvFile { get; set; }

        [ValidateNever]
        public List<string> RowErrors { get; set; } = [];

        public int ImportedCount { get; set; }
    }

    public class SeasonalRateInputViewModel : IValidatableObject
    {
        [Required]
        public int PropertyId { get; set; }

        [Required, StringLength(80, MinimumLength = 2), Display(Name = "Season / Holiday Name")]
        public string SeasonName { get; set; } = "";

        [Required, DataType(DataType.Date), Display(Name = "Start Date")]
        public DateTime StartDate { get; set; } = DateTime.Today.AddDays(14);

        [Required, DataType(DataType.Date), DateGreaterThan(nameof(StartDate), AllowEqual = true, ErrorMessage = "End date cannot be earlier than start date."), Display(Name = "End Date")]
        public DateTime EndDate { get; set; } = DateTime.Today.AddDays(20);

        [Required, Range(20, 50000), Display(Name = "Seasonal Nightly Rate (RM)")]
        public decimal NightlyRate { get; set; } = 350m;

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            if (EndDate.Date < StartDate.Date)
            {
                yield return new ValidationResult("End date cannot be earlier than start date.", [nameof(EndDate)]);
            }
        }
    }

    public class PropertyDetailViewModel
    {
        public Property Property { get; set; } = null!;
        public List<Review> PublishedReviews { get; set; } = [];
        public bool IsWishlisted { get; set; }
        public string? SavedWishlistFolder { get; set; }
        public List<string> WishlistFolders { get; set; } = [];
        public double AvgCleanliness { get; set; }
        public double AvgAccuracy { get; set; }
        public double AvgCommunication { get; set; }
        public double AvgLocation { get; set; }
        public HashSet<int> VotedReviewIds { get; set; } = [];
        public BookingCreateViewModel BookingForm { get; set; } = new();
    }

    // =========================================================================
    // MODULE 3: BOOKING & RESERVATION VIEWMODELS
    // =========================================================================
    public class BookingCreateViewModel : IValidatableObject
    {
        [Required]
        public int PropertyId { get; set; }

        [Required, DataType(DataType.Date), FutureDate(AllowToday = true), Display(Name = "Check-In")]
        public DateTime CheckInDate { get; set; } = DateTime.Today.AddDays(3);

        [Required, DataType(DataType.Date), DateGreaterThan(nameof(CheckInDate), MaxDays = 60, ErrorMessage = "Check-out date must be after check-in date (max 60 nights)."), Display(Name = "Check-Out")]
        public DateTime CheckOutDate { get; set; } = DateTime.Today.AddDays(6);

        [Required, Range(1, 30), Display(Name = "Guests")]
        public int GuestCount { get; set; } = 2;

        [MaxLength(30), Display(Name = "Promo Code")]
        public string? PromoCode { get; set; }

        [MaxLength(500), Display(Name = "Special Requests")]
        public string? SpecialRequests { get; set; }

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            if ((CheckOutDate.Date - CheckInDate.Date).Days > 60)
            {
                yield return new ValidationResult("Maximum short-stay booking duration is 60 nights.", [nameof(CheckOutDate)]);
            }
        }
    }

    // =========================================================================
    // MODULE 4: PAYMENT & TRANSACTION VIEWMODELS
    // =========================================================================
    public class CheckoutViewModel : IValidatableObject
    {
        public int BookingId { get; set; }
        public Booking? Booking { get; set; }

        [Required]
        [Display(Name = "Payment Method")]
        public string PaymentMethod { get; set; } = "Credit / Debit Card";

        [Display(Name = "Cardholder Name")]
        [MaxLength(100)]
        [PersonName(RequirePaymentMethod = "Credit / Debit Card")]
        public string? CardHolderName { get; set; }

        [Display(Name = "Card Number")]
        [LuhnCardNumber]
        public string? CardNumber { get; set; }

        [Display(Name = "Expiry (MM / YY)")]
        [ValidCardExpiry]
        public string? CardExpiry { get; set; }

        [Display(Name = "Expiry Month")]
        [MaxLength(2)]
        public string? CardExpiryMonth { get; set; }

        [Display(Name = "Expiry Year")]
        [MaxLength(2)]
        public string? CardExpiryYear { get; set; }

        [Display(Name = "CVV")]
        [MaxLength(4)]
        public string? CardCvv { get; set; }

        [Display(Name = "FPX Bank")]
        [MaxLength(35)]
        public string? FpxBank { get; set; }

        [Display(Name = "eWallet Region")]
        [RegularExpression("^(MY|SG|US)$", ErrorMessage = "Choose Malaysia (+60), Singapore (+65), or US (+1).")]
        public string WalletPhoneCountry { get; set; } = "MY";

        [Display(Name = "eWallet Phone")]
        [CountryPhone(nameof(WalletPhoneCountry), RequirePaymentMethod = "Touch 'n Go eWallet")]
        [MaxLength(25)]
        public string? WalletPhone { get; set; }

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            if (PaymentMethod == "Credit / Debit Card")
            {
                if (string.IsNullOrWhiteSpace(CardHolderName))
                    yield return new ValidationResult("Cardholder name is required for card payments.", [nameof(CardHolderName)]);
                if (string.IsNullOrWhiteSpace(CardNumber))
                    yield return new ValidationResult("Card number is required for card payments.", [nameof(CardNumber)]);

                // Combine split Month & Year boxes if CardExpiry was not already synced
                string mm = (CardExpiryMonth ?? "").Trim();
                string yy = (CardExpiryYear ?? "").Trim();
                if (!string.IsNullOrEmpty(mm) || !string.IsNullOrEmpty(yy))
                {
                    string paddedMm = mm.Length == 1 && char.IsDigit(mm[0]) ? "0" + mm : mm;
                    CardExpiry = $"{paddedMm}/{yy}";
                }

                if (string.IsNullOrWhiteSpace(CardExpiry) || CardExpiry == "/")
                {
                    yield return new ValidationResult("Card expiry month and year (MM / YY) are required.", [nameof(CardExpiry)]);
                }
                else
                {
                    var expMatch = System.Text.RegularExpressions.Regex.Match(CardExpiry.Trim(), @"^(\d{1,2})\/(\d{1,2})$");
                    if (!expMatch.Success)
                    {
                        yield return new ValidationResult("Enter both 2-digit month (01–12) and 2-digit year (YY).", [nameof(CardExpiry)]);
                    }
                    else if (!int.TryParse(expMatch.Groups[1].Value, out int expM) || expM < 1 || expM > 12)
                    {
                        yield return new ValidationResult("Expiry month must be between 01 and 12.", [nameof(CardExpiry)]);
                    }
                    else if (expMatch.Groups[2].Value.Length != 2 || !int.TryParse(expMatch.Groups[2].Value, out int expY))
                    {
                        yield return new ValidationResult("Enter a 2-digit expiry year (e.g. 29).", [nameof(CardExpiry)]);
                    }
                    else
                    {
                        int fullYear = 2000 + expY;
                        var expiryEnd = new DateTime(fullYear, expM, DateTime.DaysInMonth(fullYear, expM));
                        if (expiryEnd < DateTime.Today)
                            yield return new ValidationResult("This card has already expired.", [nameof(CardExpiry)]);
                    }
                }

                if (string.IsNullOrWhiteSpace(CardCvv))
                    yield return new ValidationResult("Card CVV is required.", [nameof(CardCvv)]);
                else if (!System.Text.RegularExpressions.Regex.IsMatch(CardCvv.Trim(), @"^\d{3,4}$"))
                    yield return new ValidationResult("CVV must be 3 or 4 digits.", [nameof(CardCvv)]);
            }
            else if (PaymentMethod == "FPX Online Banking")
            {
                if (string.IsNullOrWhiteSpace(FpxBank))
                    yield return new ValidationResult("Please choose your FPX bank.", [nameof(FpxBank)]);
            }
            else if (PaymentMethod == "Touch 'n Go eWallet")
            {
                if (string.IsNullOrWhiteSpace(WalletPhone))
                    yield return new ValidationResult("Please enter your eWallet mobile number.", [nameof(WalletPhone)]);
                else if (!CountryPhoneAttribute.IsValidForCountry(WalletPhone, WalletPhoneCountry, out string phoneErr))
                    yield return new ValidationResult(phoneErr, [nameof(WalletPhone)]);
            }
            else
            {
                yield return new ValidationResult("Invalid payment method selected.", [nameof(PaymentMethod)]);
            }
        }
    }

    // =========================================================================
    // MODULE 5: IN-STAY & OPERATIONS VIEWMODELS
    // =========================================================================
    public class ServiceRequestCreateViewModel
    {
        [Required]
        public int BookingId { get; set; }

        [Required, RegularExpression(@"^(Housekeeping|Extra Amenities|Air-Conditioning|Wi-Fi & Tech|Plumbing|Safety / Dispute)$", ErrorMessage = "Please select a valid category.")]
        public string Category { get; set; } = "Housekeeping";

        [Required, StringLength(150, MinimumLength = 4), Display(Name = "Issue Summary")]
        public string IssueTitle { get; set; } = "";

        [Required, StringLength(1500, MinimumLength = 10)]
        public string Description { get; set; } = "";

        [Required, RegularExpression("^(Low|Medium|High|Urgent)$", ErrorMessage = "Please select a valid priority.")]
        public string Priority { get; set; } = "Medium";

        [Display(Name = "Attach Photo Evidence (Optional)")]
        [ValidUploadFile(".jpg,.jpeg,.png,.webp", 8 * 1024 * 1024, ErrorMessage = "Only JPG, PNG, and WEBP images up to 8 MB are allowed.")]
        public IFormFile? PhotoProofFile { get; set; }
    }

    public class ServiceRequestsPageViewModel
    {
        public List<ServiceRequest> Requests { get; set; } = [];
        public List<Booking> GuestBookings { get; set; } = [];
        public ServiceRequestCreateViewModel NewRequest { get; set; } = new();
    }

    // =========================================================================
    // MODULE 6: REVIEW & REPUTATION VIEWMODELS
    // =========================================================================
    public class GuestReviewViewModel
    {
        [Required]
        public int BookingId { get; set; }
        public string? PropertyTitle { get; set; }

        [Required, Range(1, 5), Display(Name = "Cleanliness")]
        public int CleanlinessRating { get; set; } = 5;

        [Required, Range(1, 5), Display(Name = "Accuracy")]
        public int AccuracyRating { get; set; } = 5;

        [Required, Range(1, 5), Display(Name = "Communication")]
        public int CommunicationRating { get; set; } = 5;

        [Required, Range(1, 5), Display(Name = "Location")]
        public int LocationRating { get; set; } = 5;

        [Required, StringLength(1500, MinimumLength = 10), Display(Name = "Your Review")]
        public string Comment { get; set; } = "";

        [Display(Name = "Attach Stay Photo (Optional)")]
        [ValidUploadFile(".jpg,.jpeg,.png,.webp", 8 * 1024 * 1024, ErrorMessage = "Only JPG, PNG, and WEBP images up to 8 MB are allowed.")]
        public IFormFile? ReviewPhoto { get; set; }
    }

    public class HostReviewViewModel
    {
        [Required]
        public int BookingId { get; set; }
        public string? GuestName { get; set; }
        public string? PropertyTitle { get; set; }

        [Required, Range(1, 5), Display(Name = "Guest Rating (1–5)")]
        public int HostRatingForGuest { get; set; } = 5;

        [Required, StringLength(1000, MinimumLength = 5), Display(Name = "Private/Mutual Feedback for Guest")]
        public string HostFeedbackForGuest { get; set; } = "";

        [MaxLength(1000), Display(Name = "Public Reply to Guest Review (Optional)")]
        public string? HostReply { get; set; }
    }

    // =========================================================================
    // MODULE 7: DASHBOARD & REPORTING VIEWMODELS
    // =========================================================================
    public class HostDashboardViewModel
    {
        public int TotalListings { get; set; }
        public int ActiveListings { get; set; }
        public int TotalBookings { get; set; }
        public int ActiveStaysCount { get; set; }
        public double OccupancyRatePercent { get; set; }
        public decimal TotalGrossEarnings { get; set; }
        public decimal TotalNetPayouts { get; set; }
        public decimal PendingPayoutAmount { get; set; }
        public double AverageHostRating { get; set; }
        public int OpenServiceRequests { get; set; }
        public int RangeDays { get; set; } = 90;
        public string ActiveCurrency { get; set; } = "MYR";
        public string CurrencySymbol { get; set; } = "RM";

        public List<Booking> UpcomingArrivals { get; set; } = [];
        public List<Booking> UpcomingDepartures { get; set; } = [];
        public List<Booking> RecentBookings { get; set; } = [];
        public List<string> ChartLabels { get; set; } = [];
        public List<decimal> MonthlyEarnings { get; set; } = [];
        public List<int> MonthlyBookingCounts { get; set; } = [];
        public Dictionary<string, int> StatusDistribution { get; set; } = [];
    }

    public class AdminDashboardViewModel
    {
        public int TotalUsers { get; set; }
        public int TotalHosts { get; set; }
        public int TotalGuests { get; set; }
        public int PendingHostVerifications { get; set; }
        public int TotalProperties { get; set; }
        public int ActiveProperties { get; set; }
        public int TotalBookings { get; set; }
        public decimal PlatformGmv { get; set; }
        public decimal PlatformCommissionRevenue { get; set; }
        public decimal TotalPromoSubsidies { get; set; }
        public decimal TotalRefundsProcessed { get; set; }
        public int OpenDisputesCount { get; set; }
        public int FlaggedReviewsCount { get; set; }
        public int RangeDays { get; set; } = 180;
        public string ActiveCurrency { get; set; } = "MYR";
        public string CurrencySymbol { get; set; } = "RM";

        public List<string> MonthLabels { get; set; } = [];
        public List<decimal> MonthlyGmv { get; set; } = [];
        public List<int> MonthlyNewUsers { get; set; } = [];
        public Dictionary<string, int> PropertyTypeCounts { get; set; } = [];
        public List<AuditLog> RecentSecurityEvents { get; set; } = [];
        public List<ServiceRequest> OpenDisputes { get; set; } = [];
    }

    // =========================================================================
    // MODULE 8: SECURITY & ADMIN VIEWMODELS
    // =========================================================================
    public class PromoCodeFormViewModel : IValidatableObject
    {
        public int Id { get; set; }

        [Required(ErrorMessage = "Promo code is required."), StringLength(30, MinimumLength = 3)]
        [RegularExpression("^[A-Za-z0-9_-]+$", ErrorMessage = "Use letters, numbers, hyphens, or underscores.")]
        [Display(Name = "Code (UPPERCASE)")]
        public string Code { get; set; } = "";

        [Required(ErrorMessage = "Description is required."), StringLength(150, MinimumLength = 4)]
        public string Description { get; set; } = "";

        [Required, RegularExpression("^(Percent|Fixed)$", ErrorMessage = "Discount type must be Percent or Fixed.")]
        [Display(Name = "Type")]
        public string DiscountType { get; set; } = "Percent";

        [Required, Range(1, 5000)]
        [Display(Name = "Value")]
        public decimal DiscountValue { get; set; } = 15m;

        [Range(0, 50000), Display(Name = "Min Spend (RM)")]
        public decimal MinSpend { get; set; } = 200m;

        [Range(1, 100000), Display(Name = "Max Uses")]
        public int MaxUses { get; set; } = 100;

        [Required, DataType(DataType.Date), FutureDate(AllowToday = true, ErrorMessage = "Expiry date must be today or in the future.")]
        [Display(Name = "Expiry Date")]
        public DateTime ExpiryDate { get; set; } = DateTime.Today.AddMonths(6);

        public bool IsActive { get; set; } = true;

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            if (DiscountType == "Percent" && DiscountValue > 100m)
            {
                yield return new ValidationResult("Percentage discount cannot exceed 100%.", [nameof(DiscountValue)]);
            }
        }
    }

    public class PromoCodesPageViewModel
    {
        public List<PromoCode> PromoCodes { get; set; } = [];
        public PromoCodeFormViewModel NewPromo { get; set; } = new();
    }
}
