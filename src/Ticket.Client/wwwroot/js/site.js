document.addEventListener('DOMContentLoaded', () => {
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
                    modalMessage.textContent = form.getAttribute('data-confirm-message') || 'Bạn có chắc muốn thực hiện thao tác này?';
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

    // 3. Quantity stepper & live total calculation on Event Details page
    const qtyInput = document.getElementById('qtyInput');
    const totalEl = document.getElementById('bookingTotalPreview');
    const getMaxQty = () => qtyInput ? Number(qtyInput.getAttribute('max') || '10') : 10;

    const updateTotal = () => {
        if (!qtyInput || !totalEl) return;
        const maxQty = getMaxQty();
        const unitPrice = Number(totalEl.getAttribute('data-unit-price') || '0');
        const qty = Math.max(1, Math.min(maxQty, Number(qtyInput.value || '1')));
        qtyInput.value = String(qty);
        totalEl.textContent = unitPrice <= 0
            ? 'Miễn phí'
            : (unitPrice * qty).toLocaleString('vi-VN') + ' đ';
    };

    document.querySelectorAll('[data-qty-step]').forEach((btn) => {
        btn.addEventListener('click', () => {
            if (!qtyInput) return;
            const delta = Number(btn.getAttribute('data-qty-step') || '0');
            const current = Number(qtyInput.value || '1');
            qtyInput.value = String(Math.max(1, Math.min(getMaxQty(), current + delta)));
            updateTotal();
        });
    });

    if (qtyInput) {
        qtyInput.addEventListener('input', updateTotal);
        updateTotal();
    }

    // 4. SignalR realtime updates for Inventory & Booking Status
    const hubUrl = document.body.getAttribute('data-signalr-hub');
    const dotEl = document.getElementById('etRealtimeDot');
    const labelEl = document.getElementById('etRealtimeLabel');

    const setSignalRState = (connected, text, color) => {
        window.etSignalRConnected = connected;
        if (dotEl) dotEl.style.background = color;
        if (labelEl) labelEl.textContent = text;
    };

    const getStockPresentation = (available, total, isDetailsPage) => {
        const isSoldOut = available <= 0;
        const isLowStock = available > 0 && available <= 3;
        const ratio = total > 0 ? Math.round((available * 100) / total) : 0;
        const stockClass = isSoldOut ? 'et-status-rejected' : isLowStock ? 'et-status-pending' : 'et-status-confirmed';
        const barColor = isSoldOut ? '#dc2626' : isLowStock ? '#d97706' : '#16a34a';
        const stockText = isSoldOut
            ? 'Đã hết vé'
            : isLowStock
                ? (isDetailsPage ? `Chỉ còn ${available} vé cuối` : `Chỉ còn ${available} vé`)
                : (isDetailsPage ? `Còn ${available} / ${total} vé` : `Còn ${available}/${total} vé`);
        return { isSoldOut, ratio, stockClass, barColor, stockText };
    };

    const applyInventoryUpdate = (eventId, availableTickets, totalTickets) => {
        const normalizedId = String(eventId || '').toLowerCase();

        document.querySelectorAll('[data-event-card]').forEach((card) => {
            if ((card.getAttribute('data-event-card') || '').toLowerCase() !== normalizedId) return;

            const ui = getStockPresentation(availableTickets, totalTickets, false);
            card.setAttribute('data-available-tickets', String(availableTickets));
            card.classList.toggle('is-soldout', ui.isSoldOut);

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

            const soldOutBox = card.querySelector('[data-event-soldout]');
            const bookForm = card.querySelector('[data-event-book-form]');
            if (soldOutBox && bookForm) {
                soldOutBox.classList.toggle('d-none', !ui.isSoldOut);
                bookForm.classList.toggle('d-none', ui.isSoldOut);
            }

            const cardQty = card.querySelector('[data-event-qty-input]');
            if (cardQty) {
                const maxPerOrder = Math.min(10, Math.max(1, availableTickets));
                cardQty.setAttribute('max', String(maxPerOrder));
                if (Number(cardQty.value || '1') > maxPerOrder) {
                    cardQty.value = String(maxPerOrder);
                }
            }
        });

        // Recompute hero summary stats across visible cards on Index
        const cards = document.querySelectorAll('[data-event-card]');
        if (cards.length > 0) {
            let openCount = 0;
            let totalAvail = 0;
            cards.forEach((c) => {
                const avail = Number(c.getAttribute('data-available-tickets') || '0');
                if (avail > 0) openCount++;
                totalAvail += Math.max(0, avail);
            });
            const heroOpen = document.getElementById('heroOpenEventsStat');
            const heroTotal = document.getElementById('heroTotalTicketsStat');
            if (heroOpen) heroOpen.textContent = `${openCount} / ${cards.length}`;
            if (heroTotal) heroTotal.textContent = String(totalAvail);
        }

        // Update Event Details page if matching
        const detailsHeader = document.querySelector('[data-event-details]');
        if (detailsHeader && (detailsHeader.getAttribute('data-event-details') || '').toLowerCase() === normalizedId) {
            const ui = getStockPresentation(availableTickets, totalTickets, true);

            const badge = document.querySelector('[data-details-stock-badge]');
            if (badge) {
                badge.className = `et-status-pill ${ui.stockClass}`;
                badge.textContent = ui.stockText;
            }

            const summary = document.querySelector('[data-details-stock-summary]');
            if (summary) summary.textContent = `${availableTickets} / ${totalTickets} vé (${ui.ratio}%)`;

            const progress = document.querySelector('[data-details-progress]');
            if (progress) {
                progress.style.width = `${ui.ratio}%`;
                progress.style.backgroundColor = ui.barColor;
            }

            const soldPanel = document.querySelector('[data-details-soldout-panel]');
            const detailsForm = document.querySelector('[data-details-book-form]');
            if (soldPanel && detailsForm) {
                soldPanel.classList.toggle('d-none', !ui.isSoldOut);
                detailsForm.classList.toggle('d-none', ui.isSoldOut);
            }

            const maxAllowed = Math.min(10, Math.max(1, availableTickets));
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
            .withUrl(hubUrl)
            .withAutomaticReconnect([0, 1500, 3000, 5000])
            .build();

        connection.on('InventoryUpdated', (eventId, availableTickets, totalTickets) => {
            applyInventoryUpdate(eventId, availableTickets, totalTickets);
        });

        connection.on('BookingStatusUpdated', (bookingId, _eventId, _userId, status) => {
            applyBookingStatusUpdate(bookingId, status);
        });

        connection.onreconnecting(() => setSignalRState(false, 'Đang nối lại', '#f59e0b'));
        connection.onreconnected(async () => {
            setSignalRState(true, 'Trực tiếp', '#22c55e');
            const statusCard = document.getElementById('bookingStatusCard');
            if (statusCard && statusCard.dataset.status === 'Pending' && statusCard.dataset.bookingId) {
                try {
                    const res = await fetch(`?handler=Json&id=${statusCard.dataset.bookingId}`, { cache: 'no-store' });
                    if (res.ok) {
                        const data = await res.json();
                        if (data.status && data.status !== 'Pending') {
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
            .then(() => setSignalRState(true, 'Trực tiếp', '#22c55e'))
            .catch(() => setSignalRState(false, 'Ngoại tuyến', '#94a3b8'));
    } else {
        setSignalRState(false, 'Ngoại tuyến', '#94a3b8');
    }
});
