document.addEventListener('DOMContentLoaded', () => {
    // 0. Header Tier-2 location selector (safe data-attribute binding, avoids inline Razor JS interpolation)
    const navLocationSelect = document.getElementById('navLocationSelect');
    if (navLocationSelect) {
        navLocationSelect.addEventListener('change', () => {
            const url = new URL(window.location.origin + '/');
            const activeCategory = navLocationSelect.dataset.activeCategory;
            if (activeCategory) {
                url.searchParams.set('category', activeCategory);
            }
            if (navLocationSelect.value) {
                url.searchParams.set('location', navLocationSelect.value);
            }
            window.location.href = url.toString();
        });
    }

    // 0b. Featured 5-event carousel counter & dot sync
    const featSlideCounter = document.getElementById('tnFeaturedSlideCounter');
    const featCarouselEl = document.getElementById('featuredEventsCarousel');
    if (featCarouselEl) {
        const dots = document.querySelectorAll('.tn-carousel-dot');
        const totalSlides = dots.length || featCarouselEl.querySelectorAll('.carousel-item').length;
        featCarouselEl.addEventListener('slide.bs.carousel', (ev) => {
            const idx = typeof ev.to === 'number' ? ev.to : 0;
            if (featSlideCounter && totalSlides > 0) {
                featSlideCounter.textContent = `${idx + 1} / ${totalSlides}`;
            }
            dots.forEach((dot, dIdx) => {
                dot.classList.toggle('active', dIdx === idx);
                dot.setAttribute('aria-current', dIdx === idx ? 'true' : 'false');
            });
        });
    }

    // 1. Copy-to-clipboard buttons for IDs
    document.querySelectorAll('[data-copy-text]').forEach((btn) => {
        btn.addEventListener('click', async () => {
            const text = btn.getAttribute('data-copy-text');
            if (!text) return;
            const original = btn.textContent;
            try {
                await navigator.clipboard.writeText(text);
                btn.textContent = 'Đã chép';
                setTimeout(() => { btn.textContent = original; }, 1600);
            } catch {
                // Ignore if clipboard permission denied
            }
        });
    });

    // 2. Shared confirmation modal for cancel-booking forms
    const modalEl = document.getElementById('etConfirmModal');
    const modalMessage = document.getElementById('etConfirmMessage');
    const modalConfirmBtn = document.getElementById('etConfirmSubmitBtn');
    let pendingForm = null;

    if (modalEl && typeof bootstrap !== 'undefined') {
        const modal = new bootstrap.Modal(modalEl);
        let isHiding = false;
        let reopenRequested = false;

        modalEl.addEventListener('hide.bs.modal', () => {
            isHiding = true;
        });

        modalEl.addEventListener('hidden.bs.modal', () => {
            isHiding = false;
            if (reopenRequested) {
                reopenRequested = false;
                modal.show();
                return;
            }
            if (pendingForm && pendingForm.dataset.confirmed !== 'true') {
                pendingForm = null;
            }
        });

        document.querySelectorAll('form[data-confirm-message]').forEach((form) => {
            form.addEventListener('submit', (e) => {
                if (form.dataset.confirmed === 'true') {
                    return;
                }
                e.preventDefault();
                pendingForm = form;
                if (modalMessage) {
                    if (form.hasAttribute('data-details-book-form')) {
                        const qty = document.getElementById('qtyInput')?.value || '1';
                        const totalText = document.getElementById('bookingTotalPreview')?.textContent?.trim() || '';
                        const titleText = document.querySelector('h1.et-page-title')?.textContent?.trim() || 'sự kiện này';
                        modalMessage.textContent = `Xác nhận đặt ${qty} vé cho "${titleText}" (tạm tính: ${totalText})?`;
                    } else {
                        modalMessage.textContent = form.getAttribute('data-confirm-message') || 'Bạn có chắc muốn thực hiện thao tác này?';
                    }
                }
                if (modalConfirmBtn) {
                    modalConfirmBtn.textContent = form.getAttribute('data-confirm-ok') || 'Xác nhận';
                    const variant = form.getAttribute('data-confirm-variant') || 'danger';
                    modalConfirmBtn.className = `btn btn-${variant} fw-semibold`;
                }
                if (isHiding) {
                    reopenRequested = true;
                } else {
                    modal.show();
                }
            });
        });

        if (modalConfirmBtn) {
            modalConfirmBtn.addEventListener('click', () => {
                if (!pendingForm) return;
                const targetForm = pendingForm;
                targetForm.dataset.confirmed = 'true';
                reopenRequested = false;
                modal.hide();
                targetForm.requestSubmit();
            });
        }
    }

    // 3. Quantity stepper & live total + wallet sufficiency preview on Event Details page
    const qtyInput = document.getElementById('qtyInput');
    const totalEl = document.getElementById('bookingTotalPreview');
    const walletInsufficientEl = document.getElementById('walletInsufficientAlert');
    const detailsWalletEl = document.getElementById('detailsWalletBalance');
    const getMaxQty = () => qtyInput ? Number(qtyInput.getAttribute('max') || '10') : 10;

    const formatVndJs = (value) => Number(value || 0).toLocaleString('vi-VN') + ' đ';

    const syncWalletInsufficientBanner = (orderTotal) => {
        if (!walletInsufficientEl || !detailsWalletEl) return;
        const unitPrice = Number(totalEl?.getAttribute('data-unit-price') || '0');
        if (unitPrice <= 0) {
            walletInsufficientEl.classList.add('d-none');
            return;
        }
        const walletBalance = Number(detailsWalletEl.getAttribute('data-details-wallet-balance') || '0');
        walletInsufficientEl.classList.toggle('d-none', walletBalance >= orderTotal);
    };

    const updateTotal = (clampInput = false) => {
        if (!qtyInput || !totalEl) return;
        const maxQty = getMaxQty();
        const unitPrice = Number(totalEl.getAttribute('data-unit-price') || '0');
        const parsed = Number(qtyInput.value);
        const isPositiveInt = Number.isInteger(parsed) && parsed >= 1;
        const clamped = Number.isFinite(parsed)
            ? Math.max(1, Math.min(maxQty, Math.floor(parsed)))
            : 1;
        if (clampInput) {
            qtyInput.value = String(clamped);
        }
        const qtyForTotal = isPositiveInt ? Math.min(maxQty, parsed) : 0;
        const orderTotal = Math.max(0, unitPrice * qtyForTotal);
        totalEl.textContent = !isPositiveInt
            ? 'Số lượng không hợp lệ'
            : unitPrice <= 0
                ? 'Miễn phí'
                : formatVndJs(orderTotal);
        if (isPositiveInt) {
            syncWalletInsufficientBanner(orderTotal);
        }
    };

    // 3b. Demo Wallet preset amount buttons (/Wallet page)
    const topUpAmountInput = document.getElementById('topUpAmountInput');
    document.querySelectorAll('[data-topup-preset]').forEach((btn) => {
        btn.addEventListener('click', () => {
            if (!topUpAmountInput) return;
            const amount = btn.getAttribute('data-topup-preset');
            if (amount) {
                topUpAmountInput.value = amount;
                topUpAmountInput.focus();
            }
        });
    });

    document.querySelectorAll('[data-qty-step]').forEach((btn) => {
        btn.addEventListener('click', () => {
            if (!qtyInput) return;
            const delta = Number(btn.getAttribute('data-qty-step') || '0');
            const parsed = Number(qtyInput.value);
            const current = Number.isFinite(parsed) && parsed >= 1 ? Math.floor(parsed) : 1;
            qtyInput.value = String(Math.max(1, Math.min(getMaxQty(), current + delta)));
            updateTotal(true);
        });
    });

    if (qtyInput) {
        qtyInput.addEventListener('input', () => updateTotal(false));
        updateTotal(false);
    }

    // 4. SignalR realtime updates for Inventory & Booking Status
    const hubUrl = document.body.getAttribute('data-signalr-hub');
    const hubToken = document.body.getAttribute('data-signalr-token') || '';
    const dotEl = document.getElementById('etRealtimeDot');
    const labelEl = document.getElementById('etRealtimeLabel');

    const setSignalRState = (connected, text, color) => {
        window.etSignalRConnected = connected;
        if (dotEl) dotEl.style.background = color;
        if (labelEl) labelEl.textContent = text;
    };

    const getEventPresentation = (available, total, isOpen, isDetailsPage) => {
        const isClosed = isOpen === false;
        const isSoldOut = available <= 0;
        const isLowStock = !isClosed && available > 0 && available <= 3;
        const ratio = total > 0 ? Math.round((available * 100) / total) : 0;
        const stockClass = isClosed
            ? 'et-status-cancelled'
            : isSoldOut
                ? 'et-status-rejected'
                : isLowStock
                    ? 'et-status-pending'
                    : 'et-status-confirmed';
        const barColor = isClosed ? '#64748b' : isSoldOut ? '#dc2626' : isLowStock ? '#d97706' : '#16a34a';
        const stockText = isClosed
            ? 'Tạm đóng bán'
            : isSoldOut
                ? 'Đã hết vé'
                : isLowStock
                    ? (isDetailsPage ? `Chỉ còn ${available} vé cuối` : `Chỉ còn ${available} vé`)
                    : (isDetailsPage ? `Còn ${available} / ${total} vé` : `Còn ${available}/${total} vé`);
        return { isClosed, isSoldOut, ratio, stockClass, barColor, stockText };
    };

    const adjustHeroCounters = (openDelta, availDelta) => {
        if (openDelta !== 0) {
            const heroOpen = document.getElementById('heroOpenEventsStat');
            if (heroOpen) {
                const parts = heroOpen.textContent.split('/').map((s) => Number(s.trim()));
                if (parts.length === 2 && !Number.isNaN(parts[0]) && !Number.isNaN(parts[1])) {
                    const nextOpen = Math.max(0, Math.min(parts[1], parts[0] + openDelta));
                    heroOpen.textContent = `${nextOpen} / ${parts[1]}`;
                }
            }
        }
        if (availDelta !== 0) {
            const heroTotal = document.getElementById('heroTotalTicketsStat');
            if (heroTotal) {
                const current = Number(heroTotal.textContent.replace(/[^\d-]/g, '') || '0');
                if (!Number.isNaN(current)) {
                    heroTotal.textContent = String(Math.max(0, current + availDelta));
                }
            }
        }
    };

    const syncEventVisuals = (eventId, availableOverride, totalOverride, isOpenOverride, maxPerUserOverride) => {
        const normalizedId = String(eventId || '').toLowerCase();

        document.querySelectorAll('[data-event-card]').forEach((card) => {
            if ((card.getAttribute('data-event-card') || '').toLowerCase() !== normalizedId) return;

            const prevAvail = Number(card.getAttribute('data-available-tickets') || '0');
            const prevTotal = Number(card.getAttribute('data-total-tickets') || '0');
            const prevOpen = card.getAttribute('data-is-open') !== 'false';
            const prevMaxPerUser = Number(card.getAttribute('data-max-per-user') || '4');
            const usedTickets = Number(card.getAttribute('data-used-tickets') || '0');

            const availableTickets = typeof availableOverride === 'number' ? availableOverride : prevAvail;
            const totalTickets = typeof totalOverride === 'number' ? totalOverride : prevTotal;
            const isOpen = typeof isOpenOverride === 'boolean' ? isOpenOverride : prevOpen;
            const maxPerUser = typeof maxPerUserOverride === 'number' ? maxPerUserOverride : prevMaxPerUser;

            const openDelta = (isOpen && availableTickets > 0 ? 1 : 0) - (prevOpen && prevAvail > 0 ? 1 : 0);
            const availDelta = (isOpen ? availableTickets : 0) - (prevOpen ? prevAvail : 0);
            adjustHeroCounters(openDelta, availDelta);

            const ui = getEventPresentation(availableTickets, totalTickets, isOpen, false);
            card.setAttribute('data-available-tickets', String(availableTickets));
            card.setAttribute('data-total-tickets', String(totalTickets));
            card.setAttribute('data-is-open', isOpen ? 'true' : 'false');
            card.setAttribute('data-max-per-user', String(maxPerUser));
            card.classList.toggle('is-soldout', ui.isSoldOut);
            card.classList.toggle('is-closed', ui.isClosed);

            const badge = card.querySelector('[data-event-stock-badge]');
            if (badge) {
                badge.className = `et-status-pill ${ui.stockClass}`;
                badge.textContent = ui.stockText;
            }

            const ratioText = card.querySelector('[data-event-ratio-text]');
            if (ratioText) ratioText.textContent = `${ui.ratio}%`;

            const progressBar = card.querySelector('[data-event-progress]');
            if (progressBar) {
                progressBar.style.width = `${ui.ratio}%`;
                progressBar.style.backgroundColor = ui.barColor;
            }

            const quotaLabel = card.querySelector('[data-event-quota-label]');
            const isLockedBuy = maxPerUser <= 0;
            const remainingAllowance = Math.max(0, maxPerUser - usedTickets);
            const isQuotaFull = !isLockedBuy && Boolean(hubToken) && remainingAllowance === 0;
            if (quotaLabel) {
                quotaLabel.innerHTML = isLockedBuy
                    ? '<span class="text-danger fw-medium">Sự kiện đang tạm khóa quyền mua vé mới</span>'
                    : hubToken
                        ? `Hạn mức: Đã đặt/giữ <strong>${usedTickets}/${maxPerUser}</strong> vé`
                        : `Giới hạn: Tối đa ${maxPerUser} vé / tài khoản`;
            }

            const closedBox = card.querySelector('[data-event-closed]');
            const soldOutBox = card.querySelector('[data-event-soldout]');
            const lockedBox = card.querySelector('[data-event-locked]');
            const loginBox = card.querySelector('[data-event-book-login]');
            const quotaFullBox = card.querySelector('[data-event-quota-full]');
            const bookForm = card.querySelector('[data-event-book-form]');
            if (closedBox) closedBox.classList.toggle('d-none', !ui.isClosed);
            if (soldOutBox) soldOutBox.classList.toggle('d-none', ui.isClosed || !ui.isSoldOut);
            if (lockedBox) lockedBox.classList.toggle('d-none', ui.isClosed || ui.isSoldOut || !isLockedBuy);
            if (loginBox) loginBox.classList.toggle('d-none', ui.isClosed || ui.isSoldOut || isLockedBuy);
            if (quotaFullBox) {
                quotaFullBox.classList.toggle('d-none', ui.isClosed || ui.isSoldOut || isLockedBuy || !isQuotaFull);
                const fullBtn = quotaFullBox.querySelector('button');
                if (fullBtn) fullBtn.textContent = `Đã đạt giới hạn ${usedTickets}/${maxPerUser} vé`;
            }
            if (bookForm) bookForm.classList.toggle('d-none', ui.isClosed || ui.isSoldOut || isLockedBuy || isQuotaFull);

            const cardQty = card.querySelector('[data-event-qty-input]');
            if (cardQty) {
                const maxPerOrder = Math.min(Math.max(1, availableTickets), Math.max(1, remainingAllowance));
                cardQty.setAttribute('max', String(maxPerOrder));
                if (Number(cardQty.value || '1') > maxPerOrder) {
                    cardQty.value = String(maxPerOrder);
                }
            }
        });

        // Update matching Featured Carousel slides if present
        document.querySelectorAll('[data-featured-event]').forEach((featBanner) => {
            if ((featBanner.getAttribute('data-featured-event') || '').toLowerCase() !== normalizedId) {
                return;
            }
            const prevAvail = Number(featBanner.getAttribute('data-available-tickets') || '0');
            const prevTotal = Number(featBanner.getAttribute('data-total-tickets') || '0');
            const prevOpen = featBanner.getAttribute('data-is-open') !== 'false';

            const availableTickets = typeof availableOverride === 'number' ? availableOverride : prevAvail;
            const totalTickets = typeof totalOverride === 'number' ? totalOverride : prevTotal;
            const isOpen = typeof isOpenOverride === 'boolean' ? isOpenOverride : prevOpen;

            featBanner.setAttribute('data-available-tickets', String(availableTickets));
            featBanner.setAttribute('data-total-tickets', String(totalTickets));
            featBanner.setAttribute('data-is-open', isOpen ? 'true' : 'false');

            const ui = getEventPresentation(availableTickets, totalTickets, isOpen, false);
            const featBadge = featBanner.querySelector('[data-featured-badge]');
            if (featBadge) {
                featBadge.className = `et-status-pill ${ui.stockClass}`;
                featBadge.textContent = isOpen ? 'Sự kiện nổi bật' : ui.stockText;
            }
            const featStock = featBanner.querySelector('[data-featured-stock]');
            if (featStock) {
                featStock.textContent = isOpen
                    ? `Còn ${availableTickets}/${totalTickets} vé`
                    : 'Tạm đóng bán';
            }
            const featSub = featBanner.querySelector('[data-featured-sub]');
            if (featSub) {
                const venuePart = (featSub.textContent || '').split('·')[0].trim();
                featSub.textContent = isOpen
                    ? `${venuePart} · Còn ${availableTickets}/${totalTickets} vé`
                    : `${venuePart} · Tạm đóng bán`;
            }
        });

        // Update Event Details page if matching
        const detailsHeader = document.querySelector('[data-event-details]');
        if (detailsHeader && (detailsHeader.getAttribute('data-event-details') || '').toLowerCase() === normalizedId) {
            const prevAvail = Number(detailsHeader.getAttribute('data-available-tickets') || '0');
            const prevTotal = Number(detailsHeader.getAttribute('data-total-tickets') || '0');
            const prevOpen = detailsHeader.getAttribute('data-is-open') !== 'false';
            const prevMaxPerUser = Number(detailsHeader.getAttribute('data-max-per-user') || '4');
            const usedTickets = Number(detailsHeader.getAttribute('data-used-tickets') || '0');

            const availableTickets = typeof availableOverride === 'number' ? availableOverride : prevAvail;
            const totalTickets = typeof totalOverride === 'number' ? totalOverride : prevTotal;
            const isOpen = typeof isOpenOverride === 'boolean' ? isOpenOverride : prevOpen;
            const maxPerUser = typeof maxPerUserOverride === 'number' ? maxPerUserOverride : prevMaxPerUser;

            detailsHeader.setAttribute('data-available-tickets', String(availableTickets));
            detailsHeader.setAttribute('data-total-tickets', String(totalTickets));
            detailsHeader.setAttribute('data-is-open', isOpen ? 'true' : 'false');
            detailsHeader.setAttribute('data-max-per-user', String(maxPerUser));

            const ui = getEventPresentation(availableTickets, totalTickets, isOpen, true);
            const isLockedBuy = maxPerUser <= 0;
            const remainingAllowance = Math.max(0, maxPerUser - usedTickets);
            const isQuotaExhausted = !isLockedBuy && Boolean(hubToken) && remainingAllowance === 0;

            const badge = document.querySelector('[data-details-stock-badge]');
            if (badge) {
                badge.className = `et-status-pill ${ui.stockClass}`;
                badge.textContent = ui.stockText;
            }

            const summary = document.querySelector('[data-details-stock-summary]');
            if (summary) summary.textContent = `Còn ${availableTickets} / ${totalTickets} vé`;

            const progress = document.querySelector('[data-details-progress]');
            if (progress) {
                progress.style.width = `${ui.ratio}%`;
                progress.style.backgroundColor = ui.barColor;
            }

            const quotaText = document.querySelector('[data-details-quota-text]');
            if (quotaText) {
                quotaText.innerHTML = `Hạn mức sự kiện: Đã đặt/giữ <strong>${usedTickets} / ${maxPerUser}</strong> vé (còn đặt thêm tối đa <strong>${remainingAllowance}</strong> vé).`;
            }

            const closedPanel = document.querySelector('[data-details-closed-panel]');
            const soldPanel = document.querySelector('[data-details-soldout-panel]');
            const lockedPanel = document.querySelector('[data-details-locked-panel]');
            const loginPanel = document.querySelector('[data-details-login-panel]');
            const exhaustedPanel = document.querySelector('[data-details-exhausted-panel]');
            const detailsForm = document.querySelector('[data-details-book-form]');
            if (closedPanel) closedPanel.classList.toggle('d-none', !ui.isClosed);
            if (soldPanel) soldPanel.classList.toggle('d-none', ui.isClosed || !ui.isSoldOut);
            if (lockedPanel) lockedPanel.classList.toggle('d-none', ui.isClosed || ui.isSoldOut || !isLockedBuy);
            if (loginPanel) loginPanel.classList.toggle('d-none', ui.isClosed || ui.isSoldOut || isLockedBuy);
            if (exhaustedPanel) exhaustedPanel.classList.toggle('d-none', ui.isClosed || ui.isSoldOut || isLockedBuy || !isQuotaExhausted);
            if (detailsForm) detailsForm.classList.toggle('d-none', ui.isClosed || ui.isSoldOut || isLockedBuy || isQuotaExhausted);

            const maxAllowed = Math.min(Math.max(1, availableTickets), Math.max(1, remainingAllowance));
            const qtyLabel = document.querySelector('[data-details-qty-label]');
            if (qtyLabel) qtyLabel.textContent = `Số lượng vé (tối đa ${maxAllowed})`;
            if (qtyInput) {
                qtyInput.setAttribute('max', String(maxAllowed));
                updateTotal();
            }
        }
    };

    const applyBookingStatusUpdate = (bookingId, status) => {
        const normalizedBooking = String(bookingId || '').toLowerCase();

        const statusCard = document.getElementById('bookingStatusCard');
        if (statusCard && (statusCard.dataset.bookingId || '').toLowerCase() === normalizedBooking) {
            if (status && statusCard.dataset.status !== status) {
                window.location.reload();
                return;
            }
        }

        document.querySelectorAll('[data-booking-card]').forEach((card) => {
            if ((card.getAttribute('data-booking-card') || '').toLowerCase() === normalizedBooking) {
                const current = card.getAttribute('data-booking-status');
                if (status && current !== status) {
                    window.location.reload();
                }
            }
        });
    };

    if (hubUrl && typeof signalR !== 'undefined') {
        const connection = new signalR.HubConnectionBuilder()
            .withUrl(hubUrl, hubToken ? { accessTokenFactory: () => hubToken } : {})
            .withAutomaticReconnect([0, 1500, 3000, 5000])
            .build();

        connection.on('InventoryUpdated', (eventId, availableTickets, totalTickets) => {
            syncEventVisuals(eventId, availableTickets, totalTickets, undefined, undefined);
        });

        connection.on('EventSaleStatusUpdated', (eventId, isOpen) => {
            syncEventVisuals(eventId, undefined, undefined, Boolean(isOpen), undefined);
        });

        connection.on('EventPolicyUpdated', (eventId, isOpen, maxTicketsPerUser) => {
            syncEventVisuals(eventId, undefined, undefined, Boolean(isOpen), Number(maxTicketsPerUser));
        });

        connection.on('BookingStatusUpdated', (bookingId, _eventId, _userId, status) => {
            applyBookingStatusUpdate(bookingId, status);
        });

        connection.on('WalletBalanceUpdated', (_userId, newBalance) => {
            const numeric = Number(newBalance || 0);
            const formatted = formatVndJs(numeric);

            const headerWallet = document.getElementById('headerWalletBalance');
            if (headerWallet) {
                headerWallet.setAttribute('data-wallet-balance', String(numeric));
                headerWallet.textContent = formatted;
            }

            const walletPageBalance = document.getElementById('walletPageBalance');
            if (walletPageBalance) {
                walletPageBalance.setAttribute('data-wallet-balance', String(numeric));
                walletPageBalance.textContent = formatted;
            }

            if (detailsWalletEl) {
                detailsWalletEl.setAttribute('data-details-wallet-balance', String(numeric));
                detailsWalletEl.textContent = formatted;
                updateTotal(false);
            }
        });

        connection.onreconnecting(() => setSignalRState(false, 'Đang nối lại', '#f59e0b'));
        connection.onreconnected(async () => {
            setSignalRState(true, 'Cập nhật trực tiếp', '#22c55e');
            const statusCard = document.getElementById('bookingStatusCard');
            const activeStatus = statusCard?.dataset.status;
            if (statusCard && activeStatus === 'Pending' && statusCard.dataset.bookingId) {
                try {
                    const res = await fetch(`?handler=Json&id=${statusCard.dataset.bookingId}`, { cache: 'no-store' });
                    if (res.ok) {
                        const data = await res.json();
                        if (data.status && data.status !== activeStatus) {
                            window.location.reload();
                        }
                    }
                } catch {
                    // Fallback heartbeat in Status page will retry
                }
            }
        });
        connection.onclose(() => setSignalRState(false, 'Ngoại tuyến', '#ef4444'));

        connection.start()
            .then(() => setSignalRState(true, 'Cập nhật trực tiếp', '#22c55e'))
            .catch(() => setSignalRState(false, 'Ngoại tuyến', '#94a3b8'));
    } else {
        setSignalRState(false, 'Ngoại tuyến', '#94a3b8');
    }

    // 4b. Auto-format dd/mm/yyyy date filter inputs
    document.querySelectorAll('input[data-date-dmy]').forEach(input => {
        input.addEventListener('input', () => {
            const digits = input.value.replace(/\D/g, '').slice(0, 8);
            if (digits.length >= 5) {
                input.value = `${digits.slice(0, 2)}/${digits.slice(2, 4)}/${digits.slice(4)}`;
            } else if (digits.length >= 3) {
                input.value = `${digits.slice(0, 2)}/${digits.slice(2)}`;
            } else {
                input.value = digits;
            }
        });
    });

    // 5. Admin Create/Edit Event modal controller
    const adminModalEl = document.getElementById('etAdminEventModal');
    if (adminModalEl && typeof bootstrap !== 'undefined') {
        const adminModal = new bootstrap.Modal(adminModalEl);
        let adminIsHiding = false;
        let adminReopenRequested = false;

        adminModalEl.addEventListener('hide.bs.modal', () => { adminIsHiding = true; });
        adminModalEl.addEventListener('hidden.bs.modal', () => {
            adminIsHiding = false;
            if (adminReopenRequested) {
                adminReopenRequested = false;
                adminModal.show();
            }
        });

        const showAdminModal = () => {
            if (adminIsHiding) {
                adminReopenRequested = true;
            } else {
                adminModal.show();
            }
        };

        const modalTitle = document.getElementById('etAdminEventModalLabel');
        const idInput = document.getElementById('adminEventIdInput');
        const titleInput = document.getElementById('adminEventTitleInput');
        const catInput = document.getElementById('adminEventCategoryInput');
        const venueInput = document.getElementById('adminEventVenueInput');
        const dateInput = document.getElementById('adminEventDateInput');
        const ticketsInput = document.getElementById('adminEventTicketsInput');
        const priceInput = document.getElementById('adminEventPriceInput');
        const limitInput = document.getElementById('adminEventLimitInput');
        const openSwitch = document.getElementById('adminEventOpenSwitch');
        const presetSelect = document.getElementById('adminImagePresetSelect');
        const imgUrlInput = document.getElementById('adminImageUrlInput');
        const imgPreview = document.getElementById('adminImagePreview');
        const descInput = document.getElementById('adminEventDescInput');
        const saveBtn = document.getElementById('adminSaveEventBtn');

        const isSafeImageUrl = (url) => {
            const clean = (url || '').trim();
            if (!clean) return false;
            if (clean.startsWith('/') && !clean.startsWith('//') && !clean.startsWith('/\\')) return true;
            return /^https?:\/\/[^/\s]+/i.test(clean);
        };

        const syncPreviewFromUrl = (url) => {
            const clean = (url || '').trim();
            if (imgPreview) {
                imgPreview.src = isSafeImageUrl(clean) ? clean : '/images/events/tg-01-beethoven.jpg';
            }
            if (presetSelect) {
                const match = Array.from(presetSelect.options).find((opt) => opt.value === clean);
                presetSelect.value = match ? match.value : '__custom__';
            }
        };

        if (presetSelect) {
            presetSelect.addEventListener('change', () => {
                if (presetSelect.value !== '__custom__' && imgUrlInput) {
                    imgUrlInput.value = presetSelect.value;
                    if (imgPreview) imgPreview.src = presetSelect.value;
                }
            });
        }

        if (imgUrlInput) {
            imgUrlInput.addEventListener('input', () => {
                syncPreviewFromUrl(imgUrlInput.value);
            });
        }

        document.querySelectorAll('[data-admin-open-create]').forEach((btn) => {
            btn.addEventListener('click', () => {
                if (modalTitle) modalTitle.textContent = 'Thêm sự kiện mới';
                if (idInput) idInput.value = '';
                if (titleInput) titleInput.value = '';
                if (catInput) catInput.value = 'Âm nhạc';
                if (venueInput) venueInput.value = '';
                if (dateInput) dateInput.value = dateInput.dataset.defaultDate || '';
                if (ticketsInput) ticketsInput.value = '50';
                if (priceInput) priceInput.value = '150000';
                if (limitInput) limitInput.value = '4';
                if (openSwitch) openSwitch.checked = true;
                const defaultImg = imgUrlInput?.dataset.defaultImg || '/images/events/tg-01-beethoven.jpg';
                if (imgUrlInput) imgUrlInput.value = defaultImg;
                syncPreviewFromUrl(defaultImg);
                if (descInput) descInput.value = '';
                if (saveBtn) saveBtn.disabled = false;
                showAdminModal();
            });
        });

        document.querySelectorAll('[data-admin-open-edit]').forEach((btn) => {
            btn.addEventListener('click', () => {
                const evId = btn.getAttribute('data-event-id') || '';
                if (modalTitle) modalTitle.textContent = 'Chỉnh sửa sự kiện';
                if (idInput) idInput.value = evId;
                if (titleInput) titleInput.value = btn.getAttribute('data-event-title') || '';
                if (catInput) catInput.value = btn.getAttribute('data-event-category') || '';
                if (venueInput) venueInput.value = btn.getAttribute('data-event-venue') || '';
                if (dateInput) dateInput.value = btn.getAttribute('data-event-date') || '';
                if (ticketsInput) ticketsInput.value = btn.getAttribute('data-event-total') || '1';
                if (priceInput) priceInput.value = btn.getAttribute('data-event-price') || '0';
                if (limitInput) limitInput.value = btn.getAttribute('data-event-limit') || '4';
                if (openSwitch) openSwitch.checked = btn.getAttribute('data-event-open') !== 'false';
                const evImg = btn.getAttribute('data-event-image') || '/images/events/tg-01-beethoven.jpg';
                if (imgUrlInput) imgUrlInput.value = evImg;
                syncPreviewFromUrl(evImg);
                if (descInput) descInput.value = btn.getAttribute('data-event-description') || '';
                if (saveBtn) saveBtn.disabled = false;

                showAdminModal();
            });
        });
    }
});
