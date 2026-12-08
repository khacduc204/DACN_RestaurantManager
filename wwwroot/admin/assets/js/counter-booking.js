(() => {
    const form = document.getElementById('counterBookingForm');
    const notice = document.getElementById('counterNotice');
    if (!form || !notice) return;
    async function send(url) {
        const response = await fetch(url, { method: 'POST', body: new FormData(form), credentials: 'same-origin', headers: { 'X-Requested-With': 'XMLHttpRequest' } });
        const body = await response.json();
        if (!response.ok || body.success === false) throw new Error(body.message || 'Chưa thể hoàn tất. Hãy kiểm tra quyền và tải lại.');
        return body;
    }
    document.getElementById('counterQuote').addEventListener('click', async () => {
        if (!form.reportValidity()) return;
        try { const result = await send(form.action.replace(/\/Create(?:\?.*)?$/, '/CounterQuote'));
            const money = n => new Intl.NumberFormat('vi-VN').format(n) + ' ₫';
            notice.textContent = `Tiền món: ${money(result.goods)} · Khuyến mãi: ${money(result.discount)} · Phải trả trước đổi điểm: ${money(result.payable)}. ${result.message}`;
        } catch (error) { notice.textContent = error.message; }
    });
    form.addEventListener('submit', async event => {
        event.preventDefault(); if (!form.reportValidity()) return;
        const button = event.submitter; if (button) button.disabled = true;
        try { const result = await send(form.action); if (result.redirectUrl) window.location.assign(result.redirectUrl); }
        catch (error) { notice.textContent = error.message; }
        finally { if (button) button.disabled = false; }
    });
})();
