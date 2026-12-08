(() => {
    'use strict';
    const page = document.querySelector('.payment-ledger');
    if (!page) return;
    const feedback = document.getElementById('ledger-feedback');
    let busy = false;
    const message = (text, kind) => {
        feedback.textContent = text;
        feedback.className = `alert alert-${kind}`;
        feedback.focus();
    };
    const forms = [...page.querySelectorAll('[data-ledger-form]')];
    const lock = value => {
        busy = value;
        forms.forEach(form => {
            form.setAttribute('aria-busy', String(value));
            form.querySelectorAll('button[type="submit"]').forEach(button => { button.disabled = value; });
        });
    };
    page.querySelectorAll('[data-ledger-collect]').forEach(form => {
        const method = form.querySelector('[data-ledger-method]');
        const evidence = form.querySelector('[data-ledger-evidence]');
        const update = () => { evidence.required = method.value === '1'; };
        method.addEventListener('change', update);
        update();
    });
    forms.forEach(form => form.addEventListener('submit', async event => {
        event.preventDefault();
        if (busy || !form.reportValidity() || !window.confirm(form.dataset.confirmMessage)) return;
        // Capture the immutable request payload before locking UI. Never retry automatically
        // or manufacture a new idempotency key when the response is uncertain.
        const body = new FormData(form);
        lock(true);
        message('Đang xử lý. Vui lòng không gửi thêm khoản thu…', 'info');
        try {
            const response = await fetch(form.action, { method: 'POST', body, headers: { Accept: 'application/json' }, credentials: 'same-origin' });
            if (response.ok && !response.redirected && response.headers.get('content-type')?.includes('application/json')) {
                window.location.reload();
                return;
            }
            if (response.status === 409) {
                let text = await response.text();
                try { text = JSON.parse(text); } catch { /* A plain text domain response is also supported. */ }
                message(typeof text === 'string' ? text : 'Không thể thực hiện. Tải lại số liệu trước khi thử lại.', 'warning');
                lock(false);
                return;
            }
            if (response.status === 400) {
                message('Yêu cầu hoặc phiên xác thực không hợp lệ. Tải lại trang và kiểm tra thông tin trước khi gửi lại.', 'warning');
                return;
            }
            message(response.status === 403 ? 'Bạn không có quyền thực hiện. Tải lại trang hoặc đăng nhập lại.' :
                'Chưa xác nhận được kết quả. Không thu lại hoặc gửi tiếp. Tải lại lịch sử để kiểm tra trước khi thao tác.', 'danger');
        } catch {
            message('Mất kết nối; chưa xác định kết quả. Không gửi lại hoặc thu thêm. Tải lại lịch sử để kiểm tra.', 'danger');
        }
    }));
})();
