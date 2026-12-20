(function () {
    'use strict';
    const kdText = source => typeof window !== 'undefined' && window.kdL ? window.kdL.message(source) : source;

    function init() {
        const slider = document.querySelector('[data-kd-slider]');
        if (slider && window.bootstrap?.Carousel) {
            const multiple = slider.querySelectorAll('.carousel-item').length > 1;
            const reduced = window.matchMedia('(prefers-reduced-motion: reduce)').matches;
            const carousel = window.bootstrap.Carousel.getOrCreateInstance(slider, { interval: 7000, pause: false, touch: true, keyboard: true, ride: false });
            const pause = slider.querySelector('[data-kd-slider-pause]');
            let paused = reduced;
            let focused = false;
            const syncAutoplay = () => { if (multiple && !paused && !focused && !document.hidden) carousel.cycle(); else carousel.pause(); };
            const update = () => { if (pause) { pause.setAttribute('aria-pressed', String(paused)); pause.setAttribute('aria-label', paused ? kdText('Tiếp tục chuyển banner') : kdText('Tạm dừng chuyển banner')); pause.querySelector('i').className = paused ? 'bi bi-play' : 'bi bi-pause'; } };
            if (multiple && !paused) carousel.cycle(); update();
            pause?.addEventListener('click', () => { paused = !paused; if (!paused) focused = false; syncAutoplay(); update(); });
            slider.addEventListener('focusin', () => { focused = true; syncAutoplay(); });
            slider.addEventListener('focusout', e => { focused = slider.contains(e.relatedTarget); syncAutoplay(); });
            document.addEventListener?.('visibilitychange', syncAutoplay);
            slider.addEventListener('slid.bs.carousel', e => slider.querySelectorAll('[data-bs-slide-to]').forEach((button, i) => { const active = i === e.to; button.classList.toggle('active', active); button.setAttribute('aria-current', String(active)); }));
            slider.querySelectorAll('[data-kd-banner-image]').forEach(img => {
                // No image-type/focal-point metadata exists in the managed banner model.
                // Unknown/artwork stays intact; only clearly described photos opt into
                // cover. Aspect mismatch uses the same intact fallback on small screens.
                const slide = img.closest('.carousel-item');
                const description = [img.alt, slide?.querySelector('.kd-hero-description')?.textContent || ''].join(' ')
                    .normalize('NFD').replace(/[\u0300-\u036f]/g, '').replace(/[đĐ]/g, 'd').toLowerCase();
                const promotion = /\b(combo|khuyen mai|uu dai|giam gia|mua|tang|voucher|sale|discount|offer|promotion|buy|free)\b|%/.test(description);
                const photo = /\b(mon an|thuc don|nha hang|khong gian|am thuc|restaurant|dining|food|dish|menu|interior)\b/.test(description);
                const fit = () => {
                    if (!slide || !img.naturalWidth || !img.naturalHeight) return;
                    const portrait = img.naturalWidth / img.naturalHeight < 1.45;
                    slide.dataset.kdImageFit = !promotion && photo && !portrait ? 'cover' : 'contain';
                };
                img.addEventListener('load', fit); if (img.complete) fit();
                const fail = () => { img.hidden = true; img.parentElement.querySelector('.kd-banner-image-error').hidden = false; };
                img.addEventListener('error', fail, { once: true }); if (img.complete && !img.naturalWidth) fail();
            });
        }
        let noticeTimer;
        const notice = (message, error) => {
            const el = document.querySelector('.kd-home-notice');
            if (!el) return;
            clearTimeout(noticeTimer); el.textContent = message; el.hidden = false; el.setAttribute('role', error ? 'alert' : 'status');
            noticeTimer = setTimeout(() => { el.hidden = true; }, error ? 10000 : 4500);
        };
        document.querySelectorAll('[data-kd-open-ai]').forEach(a => a.addEventListener('click', e => {
            const toggle = document.querySelector('.kd-ai-chat-toggle');
            if (!toggle) return; // Existing sign-in link remains useful to anonymous visitors.
            e.preventDefault();
            if (toggle.getAttribute('aria-expanded') !== 'true') toggle.click();
            document.getElementById('kd-ai-text')?.focus();
        }));
        document.querySelectorAll('[data-kd-add]').forEach(button => button.addEventListener('click', async () => {
            if (button.disabled) return;
            const id = Number(button.dataset.kdAdd);
            if (!Number.isInteger(id) || id === 0) return;
            button.disabled = true; button.setAttribute('aria-busy', 'true');
            try {
                const token = document.querySelector('[data-kd-cart-token] input[name="__RequestVerificationToken"]')?.value;
                const form = new URLSearchParams({ id: String(id), quantity: '1' });
                if (token) form.set('__RequestVerificationToken', token);
                const response = await fetch('/Cart/AddToCart', { method: 'POST', credentials: 'same-origin', headers: { 'Content-Type': 'application/x-www-form-urlencoded; charset=UTF-8', Accept: 'application/json' }, body: form });
                if (!response.headers.get('content-type')?.includes('application/json')) throw new Error(kdText('Không thể thêm món. Vui lòng tải lại trang hoặc đăng nhập.'));
                const data = await response.json();
                if (!response.ok || !data.success) throw new Error(data.message || kdText('Không thể thêm món hoặc Combo vào giỏ hàng.'));
                const badge = document.getElementById('cart-count');
                if (badge) { const old = Number.parseInt(badge.textContent, 10) || 0; badge.textContent = String(Number.isInteger(data.cartCount) ? data.cartCount : old + 1); badge.style.display = 'inline-block'; }
                notice(data.message || kdText('Đã thêm vào giỏ hàng.'), false);
            } catch (e) { notice(e.message || kdText('Không thể kết nối. Vui lòng thử lại.'), true); }
            finally { button.disabled = false; button.removeAttribute('aria-busy'); }
        }));
    }
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', init); else init();
}());
