// ============================================================================
// StayNest Global Security Helpers (CSRF Token + HTML Escaping)
// ============================================================================
window.getCsrfToken = function () {
    return document.querySelector('meta[name="csrf-token"]')?.getAttribute('content') || '';
};

window.escapeHtml = function (value) {
    return String(value ?? '')
        .replace(/&/g, '&amp;')
        .replace(/</g, '&lt;')
        .replace(/>/g, '&gt;')
        .replace(/"/g, '&quot;')
        .replace(/'/g, '&#39;');
};

// ============================================================================
// StayNest Profile-Style Rounded Select Dropdowns (.form-select -> .sn-dropdown)
// ============================================================================
window.syncRoundedSelect = function (selectOrId) {
    const sel = typeof selectOrId === 'string' ? document.getElementById(selectOrId) : selectOrId;
    if (!sel || !sel._snSyncSelect) return;
    sel._snSyncSelect();
};

window.initRoundedSelects = function (root) {
    const scope = root || document;
    const selects = scope.querySelectorAll('select.form-select:not([data-native-select]):not([multiple])');

    selects.forEach(sel => {
        if (sel.dataset.snSelectEnhanced === '1') {
            if (sel._snSyncSelect) sel._snSyncSelect();
            return;
        }
        sel.dataset.snSelectEnhanced = '1';

        const isPill = sel.classList.contains('sn-pill-select');
        const isSmall = sel.classList.contains('form-select-sm');
        const isToolbar = sel.classList.contains('sn-toolbar-control');
        const isAutoWidth = isPill || isToolbar ||
            (sel.style.width && sel.style.width.toLowerCase() === 'auto') ||
            sel.classList.contains('w-auto');

        const wrap = document.createElement('div');
        wrap.className = 'dropdown sn-select-wrap' + (isAutoWidth ? ' sn-select-auto' : '');

        sel.parentNode.insertBefore(wrap, sel);
        wrap.appendChild(sel);

        sel.classList.add('sn-select-native');
        sel.setAttribute('tabindex', '-1');
        sel.setAttribute('aria-hidden', 'true');

        const trigger = document.createElement('button');
        trigger.type = 'button';
        let trigClasses = 'btn sn-select-trigger';
        if (isPill) trigClasses += ' sn-select-pill';
        if (isSmall && !isPill) trigClasses += ' sn-select-sm';
        if (isToolbar) trigClasses += ' sn-toolbar-control';
        trigger.className = trigClasses;
        trigger.setAttribute('data-bs-toggle', 'dropdown');
        trigger.setAttribute('aria-expanded', 'false');
        trigger.setAttribute('aria-haspopup', 'listbox');

        if (sel.style.height) {
            trigger.style.height = sel.style.height;
        }

        const ariaLabel = sel.getAttribute('aria-label');
        if (ariaLabel) {
            trigger.setAttribute('aria-label', ariaLabel);
        } else if (sel.id) {
            const lbl = document.querySelector(`label[for="${CSS.escape(sel.id)}"]`);
            if (lbl && lbl.textContent.trim()) {
                trigger.setAttribute('aria-label', lbl.textContent.trim());
            }
        }

        // Prevent clipping inside scrollable tables, offcanvas drawers, or modals
        if (wrap.closest('.table-responsive, .offcanvas, .modal')) {
            trigger.setAttribute('data-bs-popper-config', '{"strategy":"fixed"}');
        }

        const labelSpan = document.createElement('span');
        labelSpan.className = 'sn-select-label';

        const chevron = document.createElement('i');
        chevron.className = 'bi bi-chevron-down sn-select-chevron';
        chevron.setAttribute('aria-hidden', 'true');

        trigger.append(labelSpan, chevron);

        const menu = document.createElement('ul');
        const alignEnd = isPill || sel.id === 'currencySwitcher' || sel.id === 'filterSortBy';
        menu.className = 'dropdown-menu sn-dropdown sn-select-menu' + (alignEnd ? ' dropdown-menu-end' : '');
        menu.setAttribute('role', 'listbox');

        function rebuildAndSync() {
            const selectedOpt = sel.options[sel.selectedIndex] || sel.options[0];
            labelSpan.textContent = selectedOpt ? selectedOpt.textContent.trim() : '';
            trigger.disabled = sel.disabled;
            const hasErr = sel.classList.contains('input-validation-error') || sel.classList.contains('is-invalid');
            trigger.classList.toggle('is-invalid-select', hasErr);

            menu.replaceChildren();
            Array.from(sel.options).forEach((opt, idx) => {
                const li = document.createElement('li');
                li.setAttribute('role', 'presentation');

                const itemBtn = document.createElement('button');
                itemBtn.type = 'button';
                const isSel = idx === sel.selectedIndex;
                itemBtn.className = 'dropdown-item sn-select-option' + (isSel ? ' is-selected' : '');
                itemBtn.setAttribute('role', 'option');
                itemBtn.setAttribute('aria-selected', isSel ? 'true' : 'false');
                itemBtn.disabled = opt.disabled;

                const textSpan = document.createElement('span');
                textSpan.textContent = opt.textContent.trim();
                itemBtn.appendChild(textSpan);

                if (isSel) {
                    const check = document.createElement('i');
                    check.className = 'bi bi-check2 flex-shrink-0';
                    check.setAttribute('aria-hidden', 'true');
                    itemBtn.appendChild(check);
                }

                itemBtn.addEventListener('click', () => {
                    if (sel.disabled || opt.disabled) return;
                    const changed = sel.selectedIndex !== idx;
                    sel.selectedIndex = idx;
                    if (changed) {
                        sel.dispatchEvent(new Event('change', { bubbles: true }));
                        if (window.jQuery && sel.form && window.jQuery(sel.form).data('validator')) {
                            window.jQuery(sel.form).validate().element(sel);
                        }
                    } else {
                        rebuildAndSync();
                    }
                    trigger.focus();
                });

                li.appendChild(itemBtn);
                menu.appendChild(li);
            });
        }

        sel._snSyncSelect = rebuildAndSync;
        sel.addEventListener('change', rebuildAndSync);

        if (sel.form) {
            sel.form.addEventListener('reset', () => setTimeout(rebuildAndSync, 0));
        }

        // Match menu width cleanly to trigger width in both absolute and fixed Popper strategies
        // (prevents position:fixed menus inside offcanvas/modals/tables from stretching to 100vw)
        wrap.addEventListener('show.bs.dropdown', () => {
            const trigW = Math.round(trigger.getBoundingClientRect().width);
            const viewportMax = Math.max(200, window.innerWidth - 24);
            const minW = Math.min(Math.max(trigW, isAutoWidth ? 168 : 0), viewportMax);
            const maxW = Math.min(Math.max(trigW, 340), viewportMax);
            menu.style.minWidth = `${minW}px`;
            menu.style.maxWidth = `${maxW}px`;
        });

        // Ensure jQuery Validate does not skip enhanced selects if initialized on this form
        if (window.jQuery && sel.form) {
            const v = window.jQuery(sel.form).data('validator');
            if (v && v.settings.ignore && !String(v.settings.ignore).includes('.sn-select-native')) {
                v.settings.ignore = `${v.settings.ignore}:not(.sn-select-native)`;
            }
        }

        // Observe dynamic disabled/validation-error class changes (e.g., Checkout panel toggles & jQuery Validate)
        const mo = new MutationObserver(() => {
            trigger.disabled = sel.disabled;
            const hasErr = sel.classList.contains('input-validation-error') || sel.classList.contains('is-invalid');
            trigger.classList.toggle('is-invalid-select', hasErr);
        });
        mo.observe(sel, { attributes: true, attributeFilter: ['disabled', 'class'] });

        // Forward <label for="id"> clicks directly to the visible rounded trigger
        if (sel.id) {
            document.querySelectorAll(`label[for="${CSS.escape(sel.id)}"]`).forEach(lbl => {
                lbl.addEventListener('click', e => {
                    e.preventDefault();
                    if (!trigger.disabled) {
                        trigger.focus();
                        trigger.click();
                    }
                });
            });
        }

        wrap.append(trigger, menu);
        rebuildAndSync();
    });
};

// ============================================================================
// StayNest Global Interactions: Theme, Currency, Notifications, Wishlist, PWA
// ============================================================================
document.addEventListener('DOMContentLoaded', () => {
    // 0. Upgrade all .form-select dropdowns to Profile-style rounded .sn-dropdown menus
    window.initRoundedSelects(document);

    // 0b. Initialize Bootstrap 5 Tooltips (e.g., Check-In Opens info badges)
    if (window.bootstrap && window.bootstrap.Tooltip) {
        document.querySelectorAll('[data-bs-toggle="tooltip"]').forEach(el => {
            window.bootstrap.Tooltip.getOrCreateInstance(el);
        });
    }

    // 0c. Password Visibility Toggle ([data-pw-toggle])
    document.addEventListener('click', (e) => {
        const toggleBtn = e.target.closest('[data-pw-toggle]');
        if (!toggleBtn) return;
        const wrap = toggleBtn.closest('.sn-pw-wrap');
        const input = wrap ? wrap.querySelector('input') : null;
        if (!input) return;

        const reveal = input.type === 'password';
        input.type = reveal ? 'text' : 'password';
        toggleBtn.setAttribute('aria-pressed', reveal ? 'true' : 'false');
        toggleBtn.setAttribute('aria-label', reveal ? 'Hide password' : 'Show password');
        toggleBtn.setAttribute('title', reveal ? 'Hide password' : 'Show password');
        const icon = toggleBtn.querySelector('i');
        if (icon) {
            icon.className = reveal ? 'bi bi-eye-slash' : 'bi bi-eye';
        }
    });

    // 1. Register PWA Service Worker
    if ('serviceWorker' in navigator) {
        navigator.serviceWorker.register('/sw.js').catch(() => {});
    }

    // 2. Dark / Light Theme Toggle (Accessible aria-pressed sync + CSRF)
    const themeBtn = document.getElementById('themeToggle');
    if (themeBtn) {
        themeBtn.addEventListener('click', async () => {
            const html = document.documentElement;
            const next = html.getAttribute('data-theme') === 'dark' ? 'light' : 'dark';
            html.setAttribute('data-theme', next);
            themeBtn.setAttribute('aria-pressed', next === 'dark' ? 'true' : 'false');
            themeBtn.innerHTML = next === 'dark'
                ? '<i class="bi bi-sun-fill" aria-hidden="true"></i>'
                : '<i class="bi bi-moon-stars" aria-hidden="true"></i>';
            await fetch(`/Account/SetPreferences?theme=${encodeURIComponent(next)}`, {
                method: 'POST',
                headers: { 'RequestVerificationToken': window.getCsrfToken() }
            }).catch(() => {});
        });
    }

    // 3. Currency Switcher (MYR / USD / SGD + CSRF)
    const currSel = document.getElementById('currencySwitcher');
    if (currSel) {
        currSel.addEventListener('change', async () => {
            await fetch(`/Account/SetPreferences?currency=${encodeURIComponent(currSel.value)}`, {
                method: 'POST',
                headers: { 'RequestVerificationToken': window.getCsrfToken() }
            }).catch(() => {});
            window.location.reload();
        });
    }

    // 4. Unread Notification Bell Poll
    const notifBadge = document.getElementById('notifBadge');
    if (notifBadge) {
        fetch('/Stay/UnreadCount')
            .then(r => r.ok ? r.json() : null)
            .then(data => {
                if (data && data.count > 0) {
                    notifBadge.textContent = data.count > 9 ? '9+' : data.count;
                    notifBadge.classList.remove('d-none');
                }
            })
            .catch(() => {});
    }

    // 5. Global Wishlist AJAX Toggle (folder picker, instant Wishlist DOM removal, aria-pressed + CSRF)
    async function toggleWishlistButton(btn, explicitFolderName) {
        const propId = btn.dataset.propertyId;
        if (!propId) return;

        let folderName = explicitFolderName;
        if (!folderName && !btn.classList.contains('saved') && btn.dataset.folderInput) {
            const folderInput = document.querySelector(btn.dataset.folderInput);
            if (folderInput && folderInput.value.trim()) {
                folderName = folderInput.value.trim();
            }
        }

        btn.disabled = true;
        try {
            const qs = new URLSearchParams({ propertyId: propId });
            if (folderName) qs.set('folderName', folderName);

            const res = await fetch(`/Property/ToggleWishlist?${qs.toString()}`, {
                method: 'POST',
                headers: { 'RequestVerificationToken': window.getCsrfToken() }
            });
            if (res.redirected) {
                const ret = encodeURIComponent(window.location.pathname + window.location.search);
                window.location.href = `/Account/Login?returnUrl=${ret}`;
                return;
            }
            if (!res.ok) return;
            const data = await res.json();
            btn.classList.toggle('saved', data.saved);
            btn.setAttribute('aria-pressed', data.saved ? 'true' : 'false');
            const icon = btn.querySelector('i');
            if (icon) {
                icon.className = data.saved ? 'bi bi-heart-fill' + (btn.querySelector('[data-wish-label]') ? ' me-1' : '') : 'bi bi-heart' + (btn.querySelector('[data-wish-label]') ? ' me-1' : '');
            }
            const lbl = btn.querySelector('[data-wish-label]');
            if (lbl) {
                lbl.textContent = data.saved
                    ? (data.folderName ? `Saved · ${data.folderName}` : 'Saved')
                    : 'Save';
            }

            // Instant DOM removal on /Property/Wishlist when un-saving a card
            if (!data.saved) {
                const wishCard = btn.closest('[data-wishlist-card]');
                if (wishCard) {
                    const folderSection = wishCard.closest('[data-wishlist-folder]');
                    wishCard.remove();
                    if (folderSection) {
                        const remainingInFolder = folderSection.querySelectorAll('[data-wishlist-card]').length;
                        if (remainingInFolder === 0) {
                            folderSection.remove();
                        } else {
                            const countEl = folderSection.querySelector('[data-folder-count]');
                            if (countEl) countEl.textContent = String(remainingInFolder);
                        }
                    }
                    const container = document.getElementById('wishlistGroupsContainer');
                    if (container && container.querySelectorAll('[data-wishlist-card]').length === 0) {
                        document.getElementById('wishlistEmptyState')?.classList.remove('d-none');
                    }
                }
            }
        } catch {
            // resilient failure
        } finally {
            btn.disabled = false;
        }
    }

    document.body.addEventListener('click', async (e) => {
        const pickFolderBtn = e.target.closest('[data-pick-wish-folder]');
        if (pickFolderBtn) {
            const input = document.getElementById('detailWishFolderInput');
            if (input) input.value = pickFolderBtn.dataset.pickWishFolder || 'Saved Stays';
            return;
        }

        const saveFolderBtn = e.target.closest('[data-save-to-folder-for]');
        if (saveFolderBtn) {
            const targetBtn = document.querySelector(saveFolderBtn.dataset.saveToFolderFor);
            const input = document.getElementById('detailWishFolderInput');
            const chosenFolder = input?.value.trim() || 'Saved Stays';
            if (targetBtn) {
                // If already saved, unsave first then re-save into the chosen folder
                if (targetBtn.classList.contains('saved')) {
                    await toggleWishlistButton(targetBtn);
                }
                await toggleWishlistButton(targetBtn, chosenFolder);
                const dropdownToggle = saveFolderBtn.closest('.dropdown')?.querySelector('[data-bs-toggle="dropdown"]');
                if (dropdownToggle && window.bootstrap?.Dropdown) {
                    window.bootstrap.Dropdown.getInstance(dropdownToggle)?.hide();
                }
            }
            return;
        }

        const rejectBtn = e.target.closest('[data-reject-identity-btn]');
        if (rejectBtn) {
            const userName = rejectBtn.dataset.userName || 'this user';
            const reason = window.prompt(`Enter identity rejection reason for ${userName} (optional):`, 'Document image unclear — please re-upload a clear MyKad/Passport photo.');
            if (reason === null) {
                e.preventDefault();
                return;
            }
            const notesInput = document.getElementById('rejectIdentityNotes');
            if (notesInput) notesInput.value = reason.trim();
            return;
        }

        const btn = e.target.closest('.sn-wish-btn');
        if (!btn) return;
        e.preventDefault();
        e.stopPropagation();
        await toggleWishlistButton(btn);
    });

    // 5b. Admin Table Select-All Checkboxes ([data-select-all="inputName"])
    document.querySelectorAll('[data-select-all]').forEach(master => {
        const targetName = master.dataset.selectAll;
        const form = master.closest('form') || document;
        const getRows = () => Array.from(form.querySelectorAll(`input[type="checkbox"][name="${CSS.escape(targetName)}"]`));

        master.addEventListener('change', () => {
            getRows().forEach(cb => { cb.checked = master.checked; });
            master.indeterminate = false;
        });

        form.addEventListener('change', (e) => {
            if (e.target && e.target.matches && e.target.matches(`input[type="checkbox"][name="${CSS.escape(targetName)}"]`)) {
                const rows = getRows();
                const checkedCount = rows.filter(cb => cb.checked).length;
                master.checked = rows.length > 0 && checkedCount === rows.length;
                master.indeterminate = checkedCount > 0 && checkedCount < rows.length;
            }
        });
    });

    // 6. Keyboard Shortcut: "/" focuses catalog search bar (respects all editable fields)
    document.addEventListener('keydown', (e) => {
        const active = document.activeElement;
        const isEditing = active && (
            active.tagName === 'INPUT' ||
            active.tagName === 'TEXTAREA' ||
            active.tagName === 'SELECT' ||
            active.isContentEditable
        );
        if (e.key === '/' && !isEditing) {
            const searchInput = document.getElementById('searchQuery');
            if (searchInput) {
                e.preventDefault();
                searchInput.focus();
            }
        }
    });
});
