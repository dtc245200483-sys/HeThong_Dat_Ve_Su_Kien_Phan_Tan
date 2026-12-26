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
                modal.show();
            });
        });

        if (modalConfirmBtn) {
            modalConfirmBtn.addEventListener('click', () => {
                if (!pendingForm) return;
                pendingForm.dataset.confirmed = 'true';
                modal.hide();
                pendingForm.requestSubmit();
            });
        }
    }

    // 3. Quantity stepper & live total calculation on Event Details page
    const qtyInput = document.getElementById('qtyInput');
    const totalEl = document.getElementById('bookingTotalPreview');
    const maxQty = qtyInput ? Number(qtyInput.getAttribute('max') || '10') : 10;

    const updateTotal = () => {
        if (!qtyInput || !totalEl) return;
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
            qtyInput.value = String(Math.max(1, Math.min(maxQty, current + delta)));
            updateTotal();
        });
    });

    if (qtyInput) {
        qtyInput.addEventListener('input', updateTotal);
        updateTotal();
    }
});
