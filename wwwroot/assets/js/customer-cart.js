(() => {
    const root = document.querySelector('#kd-cart');
    if (!root) return;
    const warning = root.querySelector('[data-cart-scope-warning]');
    if (warning) { warning.scrollIntoView({ block: 'center' }); warning.focus({ preventScroll: true }); }
    const notice = root.querySelector('.shop-feedback');
    const booking = root.querySelector('#booking-form');
    let contents = root.querySelector('#shop-contents');
    let busy = false;

    const picker = root.querySelector('.shop-service');
    const delivery = root.querySelector('#cart-delivery');
    const fields = delivery.querySelector('[data-delivery-fields]');
    const dining = booking.closest('.shop-booking');
    const only = booking.elements.reservationOnly;
    let mode = picker.dataset.active;
    const renderMode = () => {
        const shipping = mode === 'delivery';
        const reserve = mode === 'reserve';
        dining.hidden = shipping;
        delivery.hidden = !shipping;
        delivery.querySelector('.shop-back').hidden = !!fields.querySelector('form');
        only.checked = reserve;
        root.querySelectorAll('[data-dine-only]').forEach(el => el.hidden = shipping || reserve);
        contents.querySelector('[data-delivery-hint]')?.toggleAttribute('hidden', !shipping);
        picker.querySelectorAll('[data-mode]').forEach(a => {
            if (a.dataset.mode === mode) a.setAttribute('aria-current','true');
            else a.removeAttribute('aria-current');
        });
        const empty = contents.dataset.count === '0';
        booking.querySelector('[data-reserve]').hidden = !empty && !reserve;
        booking.querySelector('[data-continue]').hidden = empty || reserve;
        const summary = contents.querySelector('.shop-summary nav');
        if (summary) {
            summary.querySelector('[data-mode=dine]').hidden = shipping || reserve;
            summary.querySelector('[data-mode=delivery]').hidden = reserve;
        }
    };

    async function selectMode(link) {
        if (busy) return;
        const next = link.dataset.mode;
        const shipping = next === 'delivery';
        if (shipping && contents.dataset.count === '0') {
            feedback(root.dataset.empty, true);
            return;
        }
        busy = true;
        root.setAttribute('aria-busy', 'true');
        notice.hidden = true;
        try {
            if (next !== 'reserve' && (next !== mode || !picker.dataset.validated ||
                (shipping && !fields.querySelector('form')))) {
                // Only the real Checkout GET may select Delivery and issue its request key.
                const response = await fetch(link.href, {cache:'no-store'});
                const path = new URL(response.url).pathname;
                if (response.redirected && !/^\/Cart(?:\/Index)?\/?$/i.test(path)) {
                    location.assign(link.href);
                    return;
                }
                if (!response.ok) throw new Error();
                const page = new DOMParser().parseFromString(await response.text(), 'text/html');
                const error = page.querySelector('[data-cart-scope-warning]');
                if (error) {
                    feedback(error.textContent, true);
                    notice.focus({preventScroll:true});
                    return;
                }
                if (shipping) {
                    const checkout = page.querySelector('.kd-delivery');
                    if (!checkout) throw new Error();
                    const form = checkout.querySelector('form[data-delivery-submit]');
                    // Keep editable values in memory only. Never restore a key, quote, token or confirmation.
                    if (form) {
                        for (const control of form.querySelectorAll('input:not([type=hidden]),select,textarea')) {
                            const old = fields.querySelector('form')?.elements.namedItem(control.name);
                            if (old && (control.tagName !== 'SELECT' || [...control.options].some(o => o.value === old.value)))
                                control.value = old.value;
                        }
                        form.action = link.href;
                    }
                    const parts = checkout.querySelectorAll('.validation-summary-errors,.booking-empty,form[data-delivery-submit]');
                    if (!parts.length) throw new Error();
                    fields.replaceChildren(...parts);
                } else if (!page.querySelector('#booking-form')) throw new Error();
                picker.dataset.validated = 'true';
            }
            mode = next;
            renderMode();
            const target = shipping ? delivery : dining;
            target.scrollIntoView({block:'start'});
            (shipping ? target : booking.querySelector('select')).focus({preventScroll:true});
        } catch {
            feedback(root.dataset.error, true);
            const fallback = document.createElement('a');
            fallback.href = link.href;
            fallback.textContent = link.textContent.trim();
            notice.append(' ', fallback);
        } finally {
            busy = false;
            root.removeAttribute('aria-busy');
        }
    }

    root.addEventListener('click', event => {
        const link = event.target.closest('a[data-mode]');
        if (!link || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
        event.preventDefault();
        selectMode(link);
    });
    only.addEventListener('change', () => {
        if (busy) { renderMode(); return; }
        if (only.checked) {
            mode = 'reserve';
            renderMode();
        } else {
            only.checked = true;
            selectMode(picker.querySelector('[data-mode=dine]'));
        }
    });
    delivery.addEventListener('submit', event => {
        if (busy || event.defaultPrevented) return;
        busy = true;
        event.target.setAttribute('aria-busy','true');
        event.target.querySelector('[data-delivery-loading]').hidden = false;
    });
    window.addEventListener('pageshow', event => {
        if (event.persisted && delivery.querySelector('[aria-busy]')) {
            busy = false;
            delivery.querySelector('[aria-busy]').removeAttribute('aria-busy');
            delivery.querySelector('[data-delivery-loading]').hidden = true;
        }
    });

    let feedbackTimer;
    function sync() {
        contents.querySelectorAll('.shop-thumb img').forEach(image => {
            const fallback = () => { image.hidden = true; image.nextElementSibling.hidden = false; };
            image.addEventListener('error', fallback, {once:true});
            if (image.complete && !image.naturalWidth) fallback();
        });
        const badge = document.getElementById('cart-count');
        if (badge) badge.textContent = contents.dataset.count;
        if (contents.dataset.count === '0') {
            fields.replaceChildren();
            mode = 'reserve';
        }
        renderMode();
    }
    function feedback(message, error = false) {
        clearTimeout(feedbackTimer);
        notice.hidden = false;
        if (!error && message === root.dataset.ok) feedbackTimer = setTimeout(() => notice.hidden = true, 2800);
        notice.textContent = message;
        notice.classList.toggle('is-error', error);
    }
    async function post(action, values) {
        const response = await fetch('/Cart/' + action, {
            method: 'POST',
            body: new URLSearchParams({...values, __RequestVerificationToken: booking.elements.__RequestVerificationToken.value})
        });
        const data = await response.json();
        return response.ok && data.success === true ? null : data.message || root.dataset.error;
    }
    async function update(row, action, value) {
        if (busy) return;
        const clearing = action === 'clear';
        if (clearing && !confirm(root.dataset.clear)) return;
        const input = row?.querySelector('input');
        const previous = Number(row?.dataset.qty);
        if (input) input.value = previous;
        if (input && action !== 'remove') {
            if (!Number.isSafeInteger(value) || value < 1) return feedback(root.dataset.invalid, true);
            if (value === previous) return;
        }
        busy = true;
        contents.inert = true;
        root.setAttribute('aria-busy', 'true');
        feedback(root.dataset.saving);
        try {
            let failure;
            if (clearing || action === 'remove') {
                for (const line of clearing ? contents.querySelectorAll('[data-key]') : [row]) {
                    failure = await post('RemoveFromCart', {id: line.dataset.key});
                    if (failure) break;
                }
            } else {
                failure = await post('UpdateQuantity', {id:row.dataset.key, quantity:value});
            }
            // Reuse the server quote, including promotion eligibility. Leave the booking form untouched.
            const response = await fetch(root.dataset.url, {cache:'no-store'});
            if (!response.ok || response.redirected) throw new Error();
            const fresh = new DOMParser().parseFromString(await response.text(), 'text/html').querySelector('#shop-contents');
            if (!fresh) throw new Error();
            const code = contents.querySelector('#cartPromotionCode');
            const branch = contents.querySelector('#promotionBranch');
            if (code && fresh.querySelector('#cartPromotionCode')) {
                fresh.querySelector('#cartPromotionCode').value = code.value;
                fresh.querySelector('#promotionBranch').value = branch.value;
            }
            contents.replaceWith(fresh);
            contents = fresh;
            sync();
            const current = row && contents.querySelector('[data-key="' + row.dataset.key + '"]');
            const confirmed = clearing ? contents.dataset.count === '0' :
                action === 'remove' ? !current : Number(current?.dataset.qty) === value;
            const error = failure || contents.querySelector('[data-cart-scope-warning]')?.textContent;
            feedback(error || (confirmed ? root.dataset.ok : root.dataset.error), !!error || !confirmed);
            const focus = current?.querySelector('[data-change="' + action + '"]:enabled') || current?.querySelector('input') ||
                contents.querySelector('.shop-remove, .shop-empty a');
            focus?.focus({preventScroll:true});
        } catch {
            feedback(root.dataset.error, true);
            const reload = document.createElement('a');
            reload.href = root.dataset.url;
            reload.textContent = root.dataset.reload;
            notice.append(' ', reload);
        } finally {
            contents.inert = false;
            root.removeAttribute('aria-busy');
            busy = false;
        }
    }
    root.addEventListener('submit', event => { if (busy) event.preventDefault(); }, true);
    root.addEventListener('click', event => {
        const button = event.target.closest('[data-change]');
        if (!button) return;
        const row = button.closest('[data-key]');
        const action = button.dataset.change;
        update(row, action, Number(row?.dataset.qty) + (action === 'more' ? 1 : -1));
    });
    root.addEventListener('change', event => {
        if (event.target.matches('.shop-step input'))
            update(event.target.closest('[data-key]'), 'input', event.target.valueAsNumber);
    });
    root.addEventListener('keydown', event => {
        if (event.key === 'Enter' && event.target.matches('.shop-step input')) event.target.blur();
    });
    sync();
})();
