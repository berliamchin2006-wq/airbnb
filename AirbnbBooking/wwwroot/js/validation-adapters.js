// ============================================================================
// StayNest Client-Side jQuery Unobtrusive Validation Adapters
// Mirrors server-side CustomValidationAttributes.cs for full dual validation
// ============================================================================
(function ($) {
    if (!$ || !$.validator || !$.validator.unobtrusive) return;

    // 1. [StrongPassword]
    $.validator.addMethod('strongpassword', function (value, element) {
        if (this.optional(element)) return true;
        return value.length >= 8 &&
            /[A-Z]/.test(value) &&
            /[a-z]/.test(value) &&
            /\d/.test(value) &&
            /[^a-zA-Z0-9]/.test(value);
    });
    $.validator.unobtrusive.adapters.addBool('strongpassword');

    // 2. [FutureDate]
    $.validator.addMethod('futuredate', function (value, element, params) {
        if (this.optional(element) || !value) return true;
        const selected = new Date(value + 'T00:00:00');
        if (isNaN(selected.getTime())) return false;
        const now = new Date();
        const today = new Date(now.getFullYear(), now.getMonth(), now.getDate());
        return params.allowtoday ? selected >= today : selected > today;
    });
    $.validator.unobtrusive.adapters.add('futuredate', ['allowtoday'], function (options) {
        options.rules['futuredate'] = { allowtoday: options.params.allowtoday === 'true' };
        options.messages['futuredate'] = options.message;
    });

    // 3. [DateGreaterThan] (with optional MaxDays duration cap)
    $.validator.addMethod('dategreaterthan', function (value, element, params) {
        if (this.optional(element) || !value) return true;
        const form = element.form;
        if (!form) return true;
        const other = form.querySelector(`[name="${params.other}"], [name$=".${params.other}"]`);
        if (!other || !other.value) return true;
        const endDate = new Date(value.trim() + 'T00:00:00');
        const startDate = new Date(other.value.trim() + 'T00:00:00');
        if (isNaN(endDate.getTime()) || isNaN(startDate.getTime())) return true;
        const orderOk = params.allowequal ? endDate >= startDate : endDate > startDate;
        if (!orderOk) return false;
        if (params.maxdays > 0) {
            const diffDays = Math.round((endDate - startDate) / (1000 * 60 * 60 * 24));
            if (diffDays > params.maxdays) return false;
        }
        return true;
    });
    $.validator.unobtrusive.adapters.add('dategreaterthan', ['other', 'allowequal', 'maxdays'], function (options) {
        options.rules['dategreaterthan'] = {
            other: options.params.other,
            allowequal: options.params.allowequal === 'true',
            maxdays: parseInt(options.params.maxdays || '0', 10) || 0
        };
        options.messages['dategreaterthan'] = options.message;
    });

    // 4. [LuhnCardNumber]
    $.validator.addMethod('luhncard', function (value, element) {
        if (this.optional(element) || !value || !value.trim()) return true;
        const digits = value.replace(/[\s-]/g, '');
        if (!/^\d{13,19}$/.test(digits)) return false;
        let sum = 0;
        let dbl = false;
        for (let i = digits.length - 1; i >= 0; i--) {
            let d = digits.charCodeAt(i) - 48;
            if (dbl) {
                d *= 2;
                if (d > 9) d -= 9;
            }
            sum += d;
            dbl = !dbl;
        }
        return sum % 10 === 0;
    });
    $.validator.unobtrusive.adapters.addBool('luhncard');

    // 5. [ValidCardExpiry]
    $.validator.addMethod('validcardexpiry', function (value, element) {
        if (this.optional(element) || !value || !value.trim()) return true;
        const m = /^(\d{1,2})\/(\d{1,2})$/.exec(value.trim());
        if (!m) {
            element.setAttribute('data-expiry-msg', 'Enter both 2-digit month (01–12) and 2-digit year (YY).');
            return false;
        }
        const month = parseInt(m[1], 10);
        if (isNaN(month) || month < 1 || month > 12) {
            element.setAttribute('data-expiry-msg', 'Expiry month must be between 01 and 12.');
            return false;
        }
        if (m[2].length !== 2) {
            element.setAttribute('data-expiry-msg', 'Enter a 2-digit expiry year (e.g. 29).');
            return false;
        }
        const year = 2000 + parseInt(m[2], 10);
        const expiryEnd = new Date(year, month, 0); // last day of expiry month
        const now = new Date();
        const today = new Date(now.getFullYear(), now.getMonth(), now.getDate());
        if (expiryEnd < today) {
            element.setAttribute('data-expiry-msg', 'This card has already expired.');
            return false;
        }
        element.removeAttribute('data-expiry-msg');
        return true;
    }, function (params, element) {
        return element.getAttribute('data-expiry-msg') || 'Expiry date must follow MM/YY format and not be expired.';
    });
    $.validator.unobtrusive.adapters.add('validcardexpiry', [], function (options) {
        options.rules['validcardexpiry'] = true;
    });

    // 6. [ValidUploadFile] (single & multiple file inputs: extension + max byte size)
    $.validator.addMethod('validuploadfile', function (value, element, params) {
        const files = element.files;
        if (!files || files.length === 0) return true;
        const allowed = (params.extensions || '').split(',').map(s => s.trim().toLowerCase()).filter(Boolean);
        const maxBytes = parseInt(params.maxbytes || '0', 10) || 0;
        for (let i = 0; i < files.length; i++) {
            const f = files[i];
            if (f.size === 0) return false;
            if (maxBytes > 0 && f.size > maxBytes) return false;
            if (allowed.length > 0) {
                const name = (f.name || '').toLowerCase();
                if (!allowed.some(ext => name.endsWith(ext))) return false;
            }
        }
        return true;
    });
    $.validator.unobtrusive.adapters.add('validuploadfile', ['extensions', 'maxbytes'], function (options) {
        options.rules['validuploadfile'] = {
            extensions: options.params.extensions || '',
            maxbytes: options.params.maxbytes || '0'
        };
        options.messages['validuploadfile'] = options.message;
    });

    // 7. [CountryPhone] (MY +60, SG +65, US +1)
    const PHONE_META = {
        MY: {
            placeholder: '12-3456789, 012-3456789, or +60 12-345 6789',
            hint: 'Malaysia (+60): e.g. 12-3456789, 012-3456789, or +60 12-345 6789',
            error: 'Enter a valid Malaysia (+60) number, e.g. 12-3456789, 012-3456789, or +60 12-345 6789.'
        },
        SG: {
            placeholder: '8123 4567 or +65 9123 4567',
            hint: 'Singapore (+65): 8 digits starting with 6, 8, or 9 (e.g. 8123 4567)',
            error: 'Enter a valid Singapore (+65) 8-digit number starting with 6, 8, or 9.'
        },
        US: {
            placeholder: '(415) 555-0192 or +1 415-555-0192',
            hint: 'United States (+1): 10-digit number (e.g. (415) 555-0192)',
            error: 'Enter a valid US (+1) 10-digit number, e.g. (415) 555-0192.'
        }
    };

    function resolvePhoneCountry(element, countryProp) {
        const form = element.form;
        if (!form || !countryProp) return 'MY';
        const sel = form.querySelector(`[name="${countryProp}"], [name$=".${countryProp}"]`);
        const val = (sel ? sel.value : 'MY').trim().toUpperCase();
        return val === 'SG' || val === 'US' ? val : 'MY';
    }

    function validateCountryPhoneValue(value, country) {
        const trimmed = (value || '').trim();
        if (!trimmed) return { ok: true };
        if (!/^\+?[\d\s\-()]+$/.test(trimmed)) {
            return { ok: false, message: 'Phone number can only contain digits, spaces, hyphens, parentheses, and an optional leading +.' };
        }
        const hasPlus = trimmed.startsWith('+');
        let digits = trimmed.replace(/\D/g, '');

        if (country === 'MY') {
            if (hasPlus) {
                if (!digits.startsWith('60')) {
                    return { ok: false, message: 'Malaysia numbers with a country code must start with +60.' };
                }
                digits = '0' + digits.slice(2);
            } else if (digits.startsWith('60') && (digits.length === 11 || digits.length === 12 || (digits.length === 10 && /^[3-9]$/.test(digits[2])))) {
                digits = '0' + digits.slice(2);
            } else if (!digits.startsWith('0')) {
                digits = '0' + digits;
            }
            if (!/^(011\d{8}|015\d{8}|01[02346789]\d{7}|0[3-9]\d{7,8})$/.test(digits)) {
                return { ok: false, message: PHONE_META.MY.error };
            }
            return { ok: true };
        }

        if (country === 'SG') {
            if (hasPlus) {
                if (!digits.startsWith('65')) {
                    return { ok: false, message: 'Singapore numbers with a country code must start with +65.' };
                }
                digits = digits.slice(2);
            } else if (digits.startsWith('65') && digits.length === 10) {
                digits = digits.slice(2);
            }
            if (!/^[689]\d{7}$/.test(digits)) {
                return { ok: false, message: PHONE_META.SG.error };
            }
            return { ok: true };
        }

        // US (+1)
        if (hasPlus) {
            if (!digits.startsWith('1')) {
                return { ok: false, message: 'US numbers with a country code must start with +1.' };
            }
            digits = digits.slice(1);
        } else if (digits.length === 11 && digits.startsWith('1')) {
            digits = digits.slice(1);
        }
        if (!/^[2-9]\d{2}[2-9]\d{6}$/.test(digits)) {
            return { ok: false, message: PHONE_META.US.error };
        }
        return { ok: true };
    }

    $.validator.addMethod('countryphone', function (value, element, params) {
        if (this.optional(element) || !value || !value.trim()) return true;
        const country = resolvePhoneCountry(element, params.countryprop);
        const result = validateCountryPhoneValue(value, country);
        if (!result.ok) {
            element.setAttribute('data-countryphone-dynamic-msg', result.message);
            return false;
        }
        element.removeAttribute('data-countryphone-dynamic-msg');
        return true;
    }, function (params, element) {
        return element.getAttribute('data-countryphone-dynamic-msg') ||
            (PHONE_META[resolvePhoneCountry(element, params.countryprop)] || PHONE_META.MY).error;
    });

    $.validator.unobtrusive.adapters.add('countryphone', ['countryprop'], function (options) {
        options.rules['countryphone'] = { countryprop: options.params.countryprop || 'PhoneCountry' };
        // Use dynamic per-country message generator instead of static message
    });

    function syncPhoneUiForSelect(selectEl) {
        if (!selectEl || !selectEl.form) return;
        const fullName = selectEl.name || '';
        const shortName = fullName.includes('.') ? fullName.split('.').pop() : fullName;
        const country = (selectEl.value || 'MY').trim().toUpperCase();
        const meta = PHONE_META[country] || PHONE_META.MY;
        selectEl.form.querySelectorAll(`[data-val-countryphone-countryprop="${shortName}"]`).forEach(phoneInput => {
            phoneInput.setAttribute('placeholder', meta.placeholder);
            const hintId = phoneInput.getAttribute('data-phone-hint-target');
            if (hintId) {
                const hintEl = document.getElementById(hintId);
                if (hintEl) hintEl.textContent = meta.hint;
            }
            const validator = $(selectEl.form).data('validator');
            if (validator && phoneInput.value.trim()) {
                validator.element(phoneInput);
            }
        });
    }

    // 8. [PersonName] (letters, spaces, and Malaysian name punctuation ' - . / @ — no numbers)
    $.validator.addMethod('personname', function (value, element) {
        if (this.optional(element) || !value || !value.trim()) return true;
        const trimmed = value.trim();
        if (/\p{Nd}/u.test(trimmed)) return false;
        return /^[\p{L}\p{M}][\p{L}\p{M}\s'.\-/@]*$/u.test(trimmed);
    });
    $.validator.unobtrusive.adapters.addBool('personname');

    // Ensure custom-styled hidden file inputs, enhanced selects, and split-expiry hidden field validate immediately & on submit
    $(function () {
        $('form').has('[data-val-validuploadfile], .sn-select-native, [data-val-validcardexpiry]').each(function () {
            const v = $(this).data('validator');
            if (v) {
                v.settings.ignore = ':hidden:not([data-val-validuploadfile]):not(.sn-select-native):not([data-val-validcardexpiry])';
            }
        });
        $(document).on('change', 'input[type="file"][data-val-validuploadfile]', function () {
            const form = this.form;
            if (form && $(form).data('validator')) {
                $(form).validate().element(this);
            }
        });
        // Re-validate dependent [DateGreaterThan] fields immediately whenever their comparison date changes
        $(document).on('change', 'input[type="date"]', function () {
            const form = this.form;
            if (!form) return;
            const validator = $(form).data('validator');
            if (!validator) return;
            const fieldName = this.name || '';
            const shortName = fieldName.includes('.') ? fieldName.split('.').pop() : fieldName;
            if (!shortName) return;
            $(form).find('[data-val-dategreaterthan-other]').each(function () {
                if (this.getAttribute('data-val-dategreaterthan-other') === shortName && this.value) {
                    validator.element(this);
                }
            });
        });
        // Sync phone placeholder/hint and re-validate whenever paired country dropdown changes
        $(document).on('change', 'select[data-phone-country-select]', function () {
            syncPhoneUiForSelect(this);
        });
        $('select[data-phone-country-select]').each(function () {
            syncPhoneUiForSelect(this);
        });
    });
})(window.jQuery);
