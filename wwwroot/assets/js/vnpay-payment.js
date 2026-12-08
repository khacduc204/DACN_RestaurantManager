(() => {
    const kdText = source => window.kdL ? window.kdL.message(source) : source;
    window.addEventListener('pageshow', event => {
        const checkout = document.querySelector('[data-booking-checkout-back]');
        if (checkout && (event.persisted || window.performance?.getEntriesByType('navigation')[0]?.type === 'back_forward'))
            window.location.replace(checkout.href);
    });
    const form = document.getElementById('vnpay-start');
    if (!form) return;
    let submitting = false;
    form.addEventListener('submit', event => {
        if (submitting || !form.reportValidity() || !window.confirm(kdText('Tiếp tục thanh toán toàn bộ Order bằng VNPAY Sandbox?'))) {
            event.preventDefault(); return;
        }
        submitting = true;
        form.setAttribute('aria-busy', 'true');
        form.querySelector('button[type="submit"]').disabled = true;
        document.getElementById('vnpay-progress').classList.remove('d-none');
    });
})();
