(function () {
    'use strict';
    const kdText = source => typeof window !== 'undefined' && window.kdL ? window.kdL.message(source) : source;
    const zone = 'Asia/Ho_Chi_Minh';
    function localParts(now) {
        return Object.fromEntries(new Intl.DateTimeFormat('en-GB', { timeZone: zone, hourCycle: 'h23', hour: '2-digit', minute: '2-digit', weekday: 'short' }).formatToParts(now).map(p => [p.type, p.value]));
    }
    function openingStatus(open, close, days, now = new Date()) {
        const pattern = /^([01]\d|2[0-3]):[0-5]\d$/;
        if (!pattern.test(open || '') || !pattern.test(close || '') || open === close) return kdText('Giờ hoạt động đang cập nhật');
        // OpeningDay is free text in the current schema. Unknown day rules must not imply open.
        const normalized = String(days || '').normalize('NFD').replace(/[\u0300-\u036f]/g, '').replace(/đ/g, 'd').toLowerCase().replace(/\s+/g, ' ').trim();
        const daily = /^(hang ngay|moi ngay|ca tuan|thu 2\s*[-–]\s*chu nhat|thu hai\s*[-–]\s*chu nhat|t2\s*[-–]\s*(cn|t7,?\s*cn)|mon\s*[-–]\s*sun|monday\s*[-–]\s*sunday|every day|daily|2\s*[-–]\s*cn)$/.test(normalized);
        if (!daily) return `${open} – ${close} · ${days || kdText('Lịch mở cửa đang cập nhật')}`;
        const p = localParts(now), time = `${p.hour}:${p.minute}`;
        const isOpen = open < close ? time >= open && time < close : time >= open || time < close;
        return `${isOpen ? kdText('Đang mở cửa') : kdText('Đã đóng cửa')} · ${open} – ${close}`;
    }
    function weatherPresentation(code, day) {
        if (code === 0) return [day ? 'bi-sun' : 'bi-moon', kdText('Trời quang')];
        if ([1, 2, 3].includes(code)) return ['bi-cloud-sun', kdText('Có mây')];
        if ([45, 48].includes(code)) return ['bi-cloud-fog2', kdText('Sương mù')];
        if ([51, 53, 55, 56, 57].includes(code)) return ['bi-cloud-drizzle', kdText('Mưa phùn')];
        if ([61, 63, 65, 66, 67, 80, 81, 82].includes(code)) return ['bi-cloud-rain', kdText('Có mưa')];
        if ([71, 73, 75, 77, 85, 86].includes(code)) return ['bi-cloud-snow', kdText('Có tuyết')];
        if ([95, 96, 99].includes(code)) return ['bi-cloud-lightning-rain', kdText('Mưa dông')];
        return ['bi-cloud', kdText('Thời tiết hiện tại')];
    }
    const branchSelector = 'select[name="IdBranch"],select[name="BranchId"],select[name="branchId"],select[name="Form.BranchId"],select[data-ai-branch]';
    function branchNumber(value) { return /^[1-9]\d*$/.test(String(value || '')) && Number.isSafeInteger(Number(value)) ? Number(value) : null; }
    function bindTopbarBranch(doc, env) {
        const form = doc.querySelector('[data-kd-branch-form]');
        if (!form) return;
        const select = form.querySelector('[data-kd-branch-select]'), message = form.querySelector('[data-kd-branch-message]');
        async function change(e) {
            e?.preventDefault();
            if (select.disabled || select.value === select.dataset.current) return;
            const before = select.dataset.current, requested = select.value;
            select.disabled = true; message.hidden = true;
            try {
                const body = new URLSearchParams({ branchId: requested, __RequestVerificationToken: form.querySelector('input[name="__RequestVerificationToken"]').value });
                const response = await env.fetch(form.getAttribute('action'), { method: 'POST', credentials: 'same-origin', headers: { Accept: 'application/json', 'Content-Type': 'application/x-www-form-urlencoded; charset=UTF-8' }, body });
                if (!response.headers.get('content-type')?.includes('application/json')) throw new Error(kdText('Không thể xác minh đổi chi nhánh. Vui lòng tải lại trang.'));
                const data = await response.json();
                if (!response.ok || !data.success) throw new Error(data.message || kdText('Không thể đổi chi nhánh.'));
                select.value = String(data.branchId); select.dataset.current = select.value;
                doc.dispatchEvent(new env.CustomEvent('kd:branch-committed', { detail: { branchId: data.branchId } }));
                if (doc.querySelector('.kd-home')) env.location.reload();
            } catch (err) { select.value = before; message.textContent = err.message; message.hidden = false; }
            finally { select.disabled = false; }
        }
        select.addEventListener('change', change); form.addEventListener('submit', change);
    }
    function bindBranchWeather(weather, doc, env) {
        const label = weather.querySelector('span'), icon = weather.querySelector('i');
        const locationLabel = doc.querySelector('[data-kd-weather-branch-name]');
        const storageKey = 'kd-weather-branch';
        const topbar = doc.querySelector('[data-kd-branch-select]');
        let generation = 0;
        function remember(id) {
            if (topbar) return; // Server cart preference is authoritative; no duplicate branch state.
            try { if (id) env.sessionStorage.setItem(storageKey, String(id)); else env.sessionStorage.removeItem(storageKey); } catch (_) { /* Storage disabled: current page still works. */ }
        }
        async function load(branchId, recoverInvalid = true) {
            const current = ++generation;
            label.textContent = kdText('Đang tải thời tiết'); icon.className = 'bi bi-cloud-sun'; weather.title = kdText('Thời tiết từ Open-Meteo');
            try {
                const url = new URL(weather.dataset.url, env.location.origin);
                if (url.origin !== env.location.origin) throw new Error('weather endpoint');
                if (branchId) url.searchParams.set('branchId', String(branchId)); else url.searchParams.delete('branchId');
                const response = await env.fetch(url.pathname + url.search, { credentials: 'same-origin', headers: { Accept: 'application/json' }, signal: AbortSignal.timeout(5000) });
                if (current !== generation) return;
                if ([400, 404].includes(response.status) && branchId && recoverInvalid) { remember(null); return load(null, false); }
                if (!response.ok || !response.headers.get('content-type')?.includes('application/json')) throw new Error('weather');
                const data = await response.json();
                if (current !== generation) return;
                const resolved = branchNumber(data.branchId);
                if (!resolved) throw new Error('weather branch');
                if (branchId) remember(resolved);
                if (locationLabel) locationLabel.textContent = data.location || `Chi nhánh #${resolved}`;
                const hotline = doc.querySelector('[data-kd-hotline]');
                if (hotline && typeof data.phone !== 'undefined') {
                    hotline.hidden = !data.phone; hotline.setAttribute('href', data.phone ? `tel:${data.phone}` : '#');
                    hotline.querySelector('span').textContent = data.phone || '';
                }
                const hours = doc.querySelector('[data-kd-hours]');
                if (hours && typeof data.openTime !== 'undefined') {
                    hours.dataset.open = data.openTime || ''; hours.dataset.close = data.closeTime || ''; hours.dataset.days = data.openingDays || '';
                    hours.textContent = openingStatus(data.openTime, data.closeTime, data.openingDays);
                }
                if (!data.available || !Number.isFinite(data.temperature)) {
                    label.textContent = kdText(data.message) || kdText('Chưa có dữ liệu thời tiết');
                    weather.title = `${data.location || ''} · ${label.textContent}`;
                    return;
                }
                const [symbol, description] = weatherPresentation(data.code, data.isDay);
                icon.className = `bi ${symbol}`;
                label.textContent = `${Math.round(data.temperature)}°C · ${description}${data.stale ? kdText(' · Đã lưu') : ''}`;
                const updated = data.updatedAtUtc ? new Intl.DateTimeFormat(window.kdL?.language || 'vi-VN', { timeZone: zone, dateStyle: 'short', timeStyle: 'short' }).format(new Date(data.updatedAtUtc)) : '';
                weather.title = `${data.location || ''} · Open-Meteo · ${kdText('Cập nhật')} ${updated}`;
            } catch (_) {
                if (current === generation) {
                    label.textContent = kdText('Thời tiết tạm thời chưa có dữ liệu');
                    if (locationLabel && branchId) locationLabel.textContent = `Chi nhánh #${branchId}`;
                }
            }
        }
        let stored = null;
        try { if (!topbar) stored = branchNumber(env.sessionStorage.getItem(storageKey)); } catch (_) { /* No persistent preference. */ }
        const committed = branchNumber(topbar?.value);
        const selected = Array.from(doc.querySelectorAll(branchSelector)).map(el => branchNumber(el.value)).find(id => id !== null);
        doc.addEventListener('change', e => {
            if (!e.target.matches?.(branchSelector)) return;
            if (topbar || e.target.hasAttribute?.('data-kd-branch-select')) return; // Global chrome waits for the server guard; business forms keep their own flow.
            const id = branchNumber(e.target.value); remember(id); void load(id);
        });
        doc.addEventListener('kd:branch-committed', e => { void load(branchNumber(e.detail.branchId)); });
        return load(committed || selected || stored);
    }
    if (typeof module !== 'undefined' && module.exports) module.exports = { openingStatus, weatherPresentation, localParts, bindBranchWeather, branchNumber, bindTopbarBranch };
    if (typeof document === 'undefined') return;
    function init() {
        const header = document.getElementById('header');
        const measure = () => { if (header) document.body.style.setProperty('--kd-header-height', `${Math.ceil(header.getBoundingClientRect().height)}px`); };
        measure();
        if (typeof ResizeObserver !== 'undefined' && header) new ResizeObserver(measure).observe(header);
        window.addEventListener('resize', measure, { passive: true });
        const tick = () => {
            const now = new Date();
            document.querySelectorAll('[data-kd-clock]').forEach(el => { el.textContent = new Intl.DateTimeFormat(window.kdL?.language || 'vi-VN', { timeZone: zone, hour: '2-digit', minute: '2-digit', second: '2-digit', hourCycle: 'h23' }).format(now); el.dateTime = now.toISOString(); });
            document.querySelectorAll('[data-kd-hours]').forEach(el => { el.textContent = openingStatus(el.dataset.open, el.dataset.close, el.dataset.days, now); });
        };
        tick(); setInterval(tick, 1000);
        const path = window.location.pathname.replace(/\/$/, '') || '/';
        document.querySelectorAll('#navmenu .nav-link').forEach(a => {
            const url = new URL(a.href, window.location.origin);
            const active = url.origin === window.location.origin && !url.hash && (url.pathname.replace(/\/$/, '') || '/') === path;
            if (active) { a.classList.add('active'); a.setAttribute('aria-current', 'page'); }
        });
        const toggle = document.querySelector('.mobile-nav-toggle');
        const syncMenu = () => toggle?.setAttribute('aria-expanded', String(document.body.classList.contains('mobile-nav-active')));
        toggle?.addEventListener('click', syncMenu);
        document.addEventListener('keydown', e => { if (e.key === 'Escape' && document.body.classList.contains('mobile-nav-active')) toggle?.click(); });
        document.querySelectorAll('#navmenu a').forEach(a => a.addEventListener('click', syncMenu));
        document.querySelectorAll('[data-kd-fallback]').forEach(img => {
            const fallback = () => { if (img.dataset.kdFallback) { const src = img.dataset.kdFallback; delete img.dataset.kdFallback; img.src = src; } };
            img.addEventListener('error', fallback, { once: true });
            if (img.complete && !img.naturalWidth) fallback();
        });
        const weather = document.querySelector('[data-kd-weather]');
        bindTopbarBranch(document, window);
        if (weather) void bindBranchWeather(weather, document, window);
    }
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', init); else init();
}());
