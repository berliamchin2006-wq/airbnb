using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;

namespace AirbnbBooking.Validation
{
    /// <summary>
    /// Ensures a date is today or in the future (Server + Client Unobtrusive Validation).
    /// </summary>
    public class FutureDateAttribute : ValidationAttribute, IClientModelValidator
    {
        public bool AllowToday { get; set; } = true;

        protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
        {
            if (value is DateTime dt)
            {
                var today = DateTime.Today;
                if (AllowToday ? dt.Date < today : dt.Date <= today)
                {
                    return new ValidationResult(FormatErrorMessage(validationContext.DisplayName));
                }
            }
            return ValidationResult.Success;
        }

        public override string FormatErrorMessage(string name)
            => ErrorMessage ?? (AllowToday ? $"{name} must be today or a future date." : $"{name} must be a future date.");

        public void AddValidation(ClientModelValidationContext context)
        {
            MergeAttribute(context.Attributes, "data-val", "true");
            MergeAttribute(context.Attributes, "data-val-futuredate", FormatErrorMessage(context.ModelMetadata.GetDisplayName()));
            MergeAttribute(context.Attributes, "data-val-futuredate-allowtoday", AllowToday ? "true" : "false");
        }

        internal static void MergeAttribute(IDictionary<string, string> attributes, string key, string value)
        {
            if (!attributes.ContainsKey(key)) attributes.Add(key, value);
        }
    }

    /// <summary>
    /// Ensures a date property is greater than (or optionally equal to) another date property on the same ViewModel,
    /// with optional maximum day span enforcement.
    /// </summary>
    public class DateGreaterThanAttribute : ValidationAttribute, IClientModelValidator
    {
        private readonly string _comparisonProperty;
        public bool AllowEqual { get; set; } = false;
        public int MaxDays { get; set; } = 0;

        public DateGreaterThanAttribute(string comparisonProperty)
        {
            _comparisonProperty = comparisonProperty;
        }

        protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
        {
            var property = validationContext.ObjectType.GetProperty(_comparisonProperty);
            if (property == null) return ValidationResult.Success;

            var startVal = property.GetValue(validationContext.ObjectInstance);
            if (value is DateTime endDate && startVal is DateTime startDate)
            {
                bool invalid = AllowEqual ? endDate.Date < startDate.Date : endDate.Date <= startDate.Date;
                if (invalid)
                {
                    return new ValidationResult(FormatErrorMessage(validationContext.DisplayName));
                }
                if (MaxDays > 0 && (endDate.Date - startDate.Date).Days > MaxDays)
                {
                    return new ValidationResult($"Maximum duration is {MaxDays} nights.");
                }
            }
            return ValidationResult.Success;
        }

        public override string FormatErrorMessage(string name)
            => ErrorMessage ?? (AllowEqual ? $"{name} cannot be earlier than {_comparisonProperty}." : $"{name} must be after {_comparisonProperty}.");

        public void AddValidation(ClientModelValidationContext context)
        {
            FutureDateAttribute.MergeAttribute(context.Attributes, "data-val", "true");
            FutureDateAttribute.MergeAttribute(context.Attributes, "data-val-dategreaterthan", FormatErrorMessage(context.ModelMetadata.GetDisplayName()));
            FutureDateAttribute.MergeAttribute(context.Attributes, "data-val-dategreaterthan-other", _comparisonProperty);
            FutureDateAttribute.MergeAttribute(context.Attributes, "data-val-dategreaterthan-allowequal", AllowEqual ? "true" : "false");
            if (MaxDays > 0)
            {
                FutureDateAttribute.MergeAttribute(context.Attributes, "data-val-dategreaterthan-maxdays", MaxDays.ToString());
            }
        }
    }

    /// <summary>
    /// Enforces strong password complexity: min 8 chars, uppercase, lowercase, digit, special character.
    /// </summary>
    public class StrongPasswordAttribute : ValidationAttribute, IClientModelValidator
    {
        protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
        {
            if (value is not string password || string.IsNullOrEmpty(password))
                return ValidationResult.Success; // Let [Required] handle empty

            if (password.Length < 8 ||
                !Regex.IsMatch(password, @"[A-Z]") ||
                !Regex.IsMatch(password, @"[a-z]") ||
                !Regex.IsMatch(password, @"\d") ||
                !Regex.IsMatch(password, @"[^a-zA-Z0-9]"))
            {
                return new ValidationResult(FormatErrorMessage(validationContext.DisplayName));
            }
            return ValidationResult.Success;
        }

        public override string FormatErrorMessage(string name)
            => ErrorMessage ?? "Password must be at least 8 characters and include uppercase, lowercase, a number, and a special character.";

        public void AddValidation(ClientModelValidationContext context)
        {
            FutureDateAttribute.MergeAttribute(context.Attributes, "data-val", "true");
            FutureDateAttribute.MergeAttribute(context.Attributes, "data-val-strongpassword", FormatErrorMessage(context.ModelMetadata.GetDisplayName()));
        }
    }

    /// <summary>
    /// Validates credit/debit card numbers using the Luhn checksum algorithm when Card payment is selected.
    /// </summary>
    public class LuhnCardNumberAttribute : ValidationAttribute, IClientModelValidator
    {
        public static bool PassesLuhn(string digitsOnly)
        {
            if (digitsOnly.Length < 13 || digitsOnly.Length > 19 || !digitsOnly.All(char.IsDigit))
                return false;

            int sum = 0;
            bool doubleDigit = false;
            for (int i = digitsOnly.Length - 1; i >= 0; i--)
            {
                int digit = digitsOnly[i] - '0';
                if (doubleDigit)
                {
                    digit *= 2;
                    if (digit > 9) digit -= 9;
                }
                sum += digit;
                doubleDigit = !doubleDigit;
            }
            return sum % 10 == 0;
        }

        private static bool IsCardPaymentSelected(ValidationContext validationContext)
        {
            var pmProp = validationContext.ObjectType.GetProperty("PaymentMethod");
            if (pmProp == null) return true;
            var pmVal = pmProp.GetValue(validationContext.ObjectInstance) as string;
            return string.IsNullOrEmpty(pmVal) || string.Equals(pmVal, "Credit / Debit Card", StringComparison.Ordinal);
        }

        protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
        {
            if (!IsCardPaymentSelected(validationContext))
                return ValidationResult.Success;

            if (value is not string raw || string.IsNullOrWhiteSpace(raw))
                return ValidationResult.Success;

            string digits = Regex.Replace(raw, @"[\s-]", "");
            if (!PassesLuhn(digits))
            {
                return new ValidationResult(FormatErrorMessage(validationContext.DisplayName));
            }
            return ValidationResult.Success;
        }

        public override string FormatErrorMessage(string name)
            => ErrorMessage ?? "Please enter a valid card number (failed Luhn check).";

        public void AddValidation(ClientModelValidationContext context)
        {
            FutureDateAttribute.MergeAttribute(context.Attributes, "data-val", "true");
            FutureDateAttribute.MergeAttribute(context.Attributes, "data-val-luhncard", FormatErrorMessage(context.ModelMetadata.GetDisplayName()));
        }
    }

    /// <summary>
    /// Validates MM/YY expiry string is properly formatted and not expired when Card payment is selected.
    /// </summary>
    public class ValidCardExpiryAttribute : ValidationAttribute, IClientModelValidator
    {
        protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
        {
            var pmProp = validationContext.ObjectType.GetProperty("PaymentMethod");
            if (pmProp != null)
            {
                var pmVal = pmProp.GetValue(validationContext.ObjectInstance) as string;
                if (!string.IsNullOrEmpty(pmVal) && !string.Equals(pmVal, "Credit / Debit Card", StringComparison.Ordinal))
                    return ValidationResult.Success;
            }

            if (value is not string raw || string.IsNullOrWhiteSpace(raw))
                return ValidationResult.Success;

            var match = Regex.Match(raw.Trim(), @"^(\d{1,2})\/(\d{1,2})$");
            if (!match.Success)
                return new ValidationResult(ErrorMessage ?? "Enter both 2-digit month (01–12) and 2-digit year (YY).");

            if (!int.TryParse(match.Groups[1].Value, out int month) || month < 1 || month > 12)
                return new ValidationResult("Expiry month must be between 01 and 12.");

            if (match.Groups[2].Value.Length != 2 || !int.TryParse(match.Groups[2].Value, out int yy))
                return new ValidationResult("Enter a 2-digit expiry year (e.g. 29).");

            int year = 2000 + yy;
            var expiryEnd = new DateTime(year, month, DateTime.DaysInMonth(year, month));
            if (expiryEnd < DateTime.Today)
                return new ValidationResult("This card has already expired.");

            return ValidationResult.Success;
        }

        public override string FormatErrorMessage(string name)
            => ErrorMessage ?? "Expiry date must follow MM/YY format and not be expired.";

        public void AddValidation(ClientModelValidationContext context)
        {
            FutureDateAttribute.MergeAttribute(context.Attributes, "data-val", "true");
            FutureDateAttribute.MergeAttribute(context.Attributes, "data-val-validcardexpiry", FormatErrorMessage(context.ModelMetadata.GetDisplayName()));
        }
    }

    /// <summary>
    /// Validates uploaded file extension(s) and maximum size on both client and server (supports single IFormFile or IEnumerable&lt;IFormFile&gt;).
    /// </summary>
    public class ValidUploadFileAttribute : ValidationAttribute, IClientModelValidator
    {
        private readonly string[] _extensions;
        public long MaxBytes { get; }

        public ValidUploadFileAttribute(string extensionsCsv, long maxBytes)
        {
            _extensions = extensionsCsv
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(e => e.StartsWith('.') ? e.ToLowerInvariant() : "." + e.ToLowerInvariant())
                .ToArray();
            MaxBytes = maxBytes;
        }

        protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
        {
            if (value == null) return ValidationResult.Success;

            IEnumerable<IFormFile> files = value switch
            {
                IFormFile single => [single],
                IEnumerable<IFormFile> many => many,
                _ => []
            };

            foreach (var f in files)
            {
                if (f == null) continue;
                if (f.Length == 0)
                    return new ValidationResult($"{f.FileName}: File cannot be empty.");

                string ext = Path.GetExtension(f.FileName ?? "").ToLowerInvariant();
                if (!_extensions.Contains(ext))
                    return new ValidationResult(FormatErrorMessage(validationContext.DisplayName));

                if (f.Length > MaxBytes)
                    return new ValidationResult($"File size cannot exceed {MaxBytes / (1024 * 1024)} MB.");
            }
            return ValidationResult.Success;
        }

        public override string FormatErrorMessage(string name)
            => ErrorMessage ?? $"Only {string.Join(", ", _extensions).ToUpperInvariant()} files up to {MaxBytes / (1024 * 1024)} MB are allowed.";

        public void AddValidation(ClientModelValidationContext context)
        {
            FutureDateAttribute.MergeAttribute(context.Attributes, "data-val", "true");
            FutureDateAttribute.MergeAttribute(context.Attributes, "data-val-validuploadfile", FormatErrorMessage(context.ModelMetadata.GetDisplayName()));
            FutureDateAttribute.MergeAttribute(context.Attributes, "data-val-validuploadfile-extensions", string.Join(",", _extensions));
            FutureDateAttribute.MergeAttribute(context.Attributes, "data-val-validuploadfile-maxbytes", MaxBytes.ToString());
        }
    }

    /// <summary>
    /// Validates phone numbers against selected region format: MY (+60), SG (+65), or US (+1).
    /// Mirrors client-side jQuery Unobtrusive Validation adapter for dual validation.
    /// </summary>
    public class CountryPhoneAttribute : ValidationAttribute, IClientModelValidator
    {
        public string CountryPropertyName { get; }
        public string? RequirePaymentMethod { get; set; }

        public CountryPhoneAttribute(string countryPropertyName)
        {
            CountryPropertyName = countryPropertyName;
        }

        public static string NormalizeCountryCode(string? countryCode)
        {
            return (countryCode ?? "").Trim().ToUpperInvariant() switch
            {
                "SG" or "SGD" or "+65" => "SG",
                "US" or "USD" or "+1" => "US",
                _ => "MY"
            };
        }

        public static string CountryFromCurrency(string? currency)
        {
            return (currency ?? "").Trim().ToUpperInvariant() switch
            {
                "USD" => "US",
                "SGD" => "SG",
                _ => "MY"
            };
        }

        public static bool IsValidForCountry(string? rawPhone, string? countryCode, out string errorMessage)
        {
            errorMessage = "";
            if (string.IsNullOrWhiteSpace(rawPhone)) return true;

            string country = NormalizeCountryCode(countryCode);
            string trimmed = rawPhone.Trim();

            if (!Regex.IsMatch(trimmed, @"^\+?[\d\s\-()]+$"))
            {
                errorMessage = "Phone number can only contain digits, spaces, hyphens, parentheses, and an optional leading +.";
                return false;
            }

            bool hasPlus = trimmed.StartsWith('+');
            string digits = Regex.Replace(trimmed, @"\D", "");

            if (country == "MY")
            {
                if (hasPlus)
                {
                    if (!digits.StartsWith("60"))
                    {
                        errorMessage = "Malaysia numbers with a country code must start with +60 (e.g. +60 12-345 6789).";
                        return false;
                    }
                    digits = "0" + digits[2..];
                }
                else if (digits.StartsWith("60") && (digits.Length is 11 or 12 || (digits.Length == 10 && digits[2] is >= '3' and <= '9')))
                {
                    digits = "0" + digits[2..];
                }
                else if (!digits.StartsWith('0'))
                {
                    // Allow local entry without leading trunk '0' when MY (+60) is selected (e.g. 12-3456789 or 11-22334455)
                    digits = "0" + digits;
                }

                // Mobile: 011-XXXXXXXX (11), 015-XXXXXXXX (11), 01[0,2-9]-XXXXXXX (10); Landline: 0[3-9]-XXXXXXX(X) (9-10)
                bool valid = Regex.IsMatch(digits, @"^(011\d{8}|015\d{8}|01[02346789]\d{7}|0[3-9]\d{7,8})$");
                if (!valid)
                {
                    errorMessage = "Enter a valid Malaysia (+60) number, e.g. 12-3456789, 012-3456789, or +60 12-345 6789.";
                    return false;
                }
                return true;
            }

            if (country == "SG")
            {
                if (hasPlus)
                {
                    if (!digits.StartsWith("65"))
                    {
                        errorMessage = "Singapore numbers with a country code must start with +65 (e.g. +65 8123 4567).";
                        return false;
                    }
                    digits = digits[2..];
                }
                else if (digits.StartsWith("65") && digits.Length == 10)
                {
                    digits = digits[2..];
                }

                bool valid = Regex.IsMatch(digits, @"^[689]\d{7}$");
                if (!valid)
                {
                    errorMessage = "Enter a valid Singapore (+65) 8-digit number starting with 6, 8, or 9 (e.g. 8123 4567).";
                    return false;
                }
                return true;
            }

            // US (+1) NANP 10-digit validation
            if (hasPlus)
            {
                if (!digits.StartsWith('1'))
                {
                    errorMessage = "US numbers with a country code must start with +1 (e.g. +1 415-555-0192).";
                    return false;
                }
                digits = digits[1..];
            }
            else if (digits.Length == 11 && digits.StartsWith('1'))
            {
                digits = digits[1..];
            }

            if (!Regex.IsMatch(digits, @"^[2-9]\d{2}[2-9]\d{6}$"))
            {
                errorMessage = "Enter a valid US (+1) 10-digit number, e.g. (415) 555-0192 or +1 415-555-0192.";
                return false;
            }
            return true;
        }

        public static string DetectCountryCode(string? rawPhone, string? fallbackCurrency = null)
        {
            if (!string.IsNullOrWhiteSpace(rawPhone))
            {
                string trimmed = rawPhone.Trim();
                if (trimmed.StartsWith("+65")) return "SG";
                if (trimmed.StartsWith("+1")) return "US";
                if (trimmed.StartsWith("+60")) return "MY";

                if (IsValidForCountry(trimmed, "MY", out _)) return "MY";
                if (IsValidForCountry(trimmed, "SG", out _)) return "SG";
                if (IsValidForCountry(trimmed, "US", out _)) return "US";
            }
            return CountryFromCurrency(fallbackCurrency);
        }

        public static string FormatNormalizedPhone(string rawPhone, string? countryCode)
        {
            if (string.IsNullOrWhiteSpace(rawPhone)) return "";
            string country = NormalizeCountryCode(countryCode);
            string trimmed = rawPhone.Trim();
            if (!IsValidForCountry(trimmed, country, out _))
                return trimmed.Length > 25 ? trimmed[..25] : trimmed;

            bool hasPlus = trimmed.StartsWith('+');
            string digits = Regex.Replace(trimmed, @"\D", "");

            if (country == "MY")
            {
                if (hasPlus && digits.StartsWith("60")) digits = digits[2..];
                else if (digits.StartsWith("60") && (digits.Length is 11 or 12 || (digits.Length == 10 && digits[2] is >= '3' and <= '9'))) digits = digits[2..];
                else if (digits.StartsWith('0')) digits = digits[1..];

                if ((digits.StartsWith("11") || digits.StartsWith("15")) && digits.Length == 10)
                    return $"+60 {digits[..2]}-{digits[2..6]} {digits[6..]}";
                if (digits.StartsWith('1') && digits.Length == 9)
                    return $"+60 {digits[..2]}-{digits[2..5]} {digits[5..]}";
                if (digits.Length >= 8)
                    return $"+60 {digits[..1]}-{digits[1..5]} {digits[5..]}";
                return $"+60 {digits}";
            }

            if (country == "SG")
            {
                if (digits.StartsWith("65") && digits.Length == 10) digits = digits[2..];
                return digits.Length == 8 ? $"+65 {digits[..4]} {digits[4..]}" : $"+65 {digits}";
            }

            if (digits.Length == 11 && digits.StartsWith('1')) digits = digits[1..];
            return digits.Length == 10
                ? $"+1 ({digits[..3]}) {digits[3..6]}-{digits[6..]}"
                : $"+1 {digits}";
        }

        protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
        {
            if (!string.IsNullOrEmpty(RequirePaymentMethod))
            {
                var pmProp = validationContext.ObjectType.GetProperty("PaymentMethod");
                if (pmProp != null)
                {
                    var pmVal = pmProp.GetValue(validationContext.ObjectInstance) as string;
                    if (!string.Equals(pmVal, RequirePaymentMethod, StringComparison.Ordinal))
                        return ValidationResult.Success;
                }
            }

            if (value is not string raw || string.IsNullOrWhiteSpace(raw))
                return ValidationResult.Success;

            var countryProp = validationContext.ObjectType.GetProperty(CountryPropertyName);
            string country = countryProp?.GetValue(validationContext.ObjectInstance) as string ?? "MY";

            if (!IsValidForCountry(raw, country, out string err))
            {
                string[]? members = string.IsNullOrEmpty(validationContext.MemberName) ? null : [validationContext.MemberName];
                return new ValidationResult(ErrorMessage ?? err, members);
            }
            return ValidationResult.Success;
        }

        public override string FormatErrorMessage(string name)
            => ErrorMessage ?? $"Please enter a valid {name} for the selected region.";

        public void AddValidation(ClientModelValidationContext context)
        {
            FutureDateAttribute.MergeAttribute(context.Attributes, "data-val", "true");
            FutureDateAttribute.MergeAttribute(context.Attributes, "data-val-countryphone", FormatErrorMessage(context.ModelMetadata.GetDisplayName()));
            FutureDateAttribute.MergeAttribute(context.Attributes, "data-val-countryphone-countryprop", CountryPropertyName);
        }
    }

    /// <summary>
    /// Ensures person/holder names contain letters (and valid name punctuation like spaces, ', -, ., /, @) without digits.
    /// </summary>
    public class PersonNameAttribute : ValidationAttribute, IClientModelValidator
    {
        public string? RequirePaymentMethod { get; set; }

        public static bool IsValidPersonName(string? rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName)) return true;
            string trimmed = rawName.Trim();
            if (Regex.IsMatch(trimmed, @"\p{Nd}")) return false;
            return Regex.IsMatch(trimmed, @"^[\p{L}\p{M}][\p{L}\p{M}\s'\.\-/@]*$");
        }

        protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
        {
            if (!string.IsNullOrEmpty(RequirePaymentMethod))
            {
                var pmProp = validationContext.ObjectType.GetProperty("PaymentMethod");
                if (pmProp != null)
                {
                    var pmVal = pmProp.GetValue(validationContext.ObjectInstance) as string;
                    if (!string.IsNullOrEmpty(pmVal) && !string.Equals(pmVal, RequirePaymentMethod, StringComparison.Ordinal))
                        return ValidationResult.Success;
                }
            }

            if (value is not string raw || string.IsNullOrWhiteSpace(raw))
                return ValidationResult.Success;

            if (!IsValidPersonName(raw))
                return new ValidationResult(FormatErrorMessage(validationContext.DisplayName));

            return ValidationResult.Success;
        }

        public override string FormatErrorMessage(string name)
            => ErrorMessage ?? $"{name} must contain letters only and cannot include numbers.";

        public void AddValidation(ClientModelValidationContext context)
        {
            FutureDateAttribute.MergeAttribute(context.Attributes, "data-val", "true");
            FutureDateAttribute.MergeAttribute(context.Attributes, "data-val-personname", FormatErrorMessage(context.ModelMetadata.GetDisplayName()));
        }
    }
}
