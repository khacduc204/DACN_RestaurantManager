(() => {
    'use strict';
    const kdText = source => typeof window !== 'undefined' && window.kdL ? window.kdL.message(source) : source;

    document.querySelectorAll('form.vnpay-query').forEach(form => {
        const button = form.querySelector('button');
        const status = form.querySelector('.query-status');
        let busy = false;
        form.addEventListener('submit', async event => {
            event.preventDefault();
            if (busy) return;
            busy = true;
            button.disabled = true;
            status.textContent = kdText('Đang xác minh tại máy chủ; không thanh toán lại.');
            try {
                const response = await fetch(form.action, {method: 'POST', credentials: 'same-origin', body: new FormData(form)});
                if (response.status === 403) {
                    status.textContent = kdText('BLOCKED — HTTP 403: yêu cầu bị từ chối. Kiểm tra quyền tài khoản; nếu VNPAY từ chối QueryDR, cần xác minh quyền API và IP máy chủ. Không thanh toán lại.');
                    return;
                }
                if (!response.ok || response.redirected || !response.headers.get('content-type')?.includes('application/json')) throw new Error('unverified');
                const result = await response.json();
                status.textContent = result.code === 'Succeeded'
                    ? kdText('Khoản thu đã được máy chủ xác minh thành công. Tải lại trạng thái Order để kiểm tra tổng đã thu và số tiền còn lại.')
                    : result.message;
                status.classList.remove('text-success', 'text-danger', 'text-warning');
                status.classList.add(result.code === 'Succeeded' ? 'text-success'
                    : result.code === 'ProviderForbidden' || result.code === 'NeedsReview' ? 'text-danger' : 'text-warning');
                if (result.code === 'Succeeded') {
                    const reload = document.createElement('a');
                    reload.href = window.location.pathname + window.location.search;
                    reload.className = 'btn btn-outline-primary ms-2';
                    reload.textContent = kdText('Tải lại trạng thái');
                    status.appendChild(reload);
                }
            } catch {
                status.textContent = kdText('Chưa xác minh được kết quả hoặc phiên đăng nhập không hợp lệ. Kiểm tra lại sau, không thanh toán lại.');
            } finally {
                // No polling/retry loop. Server independently enforces the retry budget.
                setTimeout(() => { busy = false; button.disabled = false; }, 300000);
            }
        });
        if (form.dataset.autoQuery === 'true') form.requestSubmit();
    });
})();
