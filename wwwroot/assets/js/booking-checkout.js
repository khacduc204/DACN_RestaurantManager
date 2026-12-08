(() => {
    'use strict';
    const kdText = source => typeof window !== 'undefined' && window.kdL ? window.kdL.message(source) : source;
    document.querySelectorAll('form[data-booking-submit], #paymentForm').forEach(form => {
        const requestKey = form.querySelector('input[name="requestKey"]')?.value;
        if(requestKey && /^[a-f0-9-]{36}$/i.test(requestKey)) {
            const url=new URL(window.location.href);url.searchParams.set('requestKey',requestKey);
            window.history.replaceState(window.history.state,'',url.pathname+url.search);
        }
        let submitted = false;
        form.addEventListener('submit', event => {
            if (submitted || !form.reportValidity() || !form.querySelector('input[name="paymentMethod"]:checked')) {
                event.preventDefault();
                return;
            }
            submitted = true;
            form.querySelectorAll('button[type="submit"]').forEach(button => { button.disabled = true; });
            const status = form.querySelector('[data-submit-status]');
            if (status) status.textContent = kdText('Đang gửi yêu cầu. Vui lòng không gửi thêm hoặc mở thanh toán mới.');
        });
        window.addEventListener('pageshow', event => {
            // Revalidate the existing Order after browser Back; never replay a booking/payment POST.
            if (event.persisted || window.performance?.getEntriesByType('navigation')[0]?.type === 'back_forward') {
                window.location.reload();
                return;
            }
            submitted = false;
            form.querySelectorAll('button[type="submit"]').forEach(button => { button.disabled = false; });
        });
    });
})();
