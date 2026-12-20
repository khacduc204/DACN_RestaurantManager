(() => {
    const root = document.querySelector('.kd-dish');
    if (!root) return;
    const qty = root.querySelector('#detail-quantity');
    root.querySelectorAll('[data-step]').forEach(button => button.addEventListener('click', () => {
        if (button.dataset.step === '1') qty.stepUp();
        else qty.stepDown();
    }));

    async function send(url, body, button, label, busy, notice, error, successKey, fallback) {
        if (button.disabled) return false;
        const original = label.textContent;
        button.disabled = true;
        label.textContent = busy;
        notice.textContent = '';
        let ok = false;
        try {
            const response = await fetch(url, {
                method: 'POST', body, headers: { 'X-Requested-With': 'XMLHttpRequest' }
            });
            const result = await response.json();
            ok = response.ok && result[successKey] === true;
            notice.textContent = result.message || (ok ? fallback : error);
        } catch {
            notice.textContent = error;
        } finally {
            notice.classList.toggle('is-error', !ok);
            button.disabled = false;
            label.textContent = original;
        }
        return ok;
    }

    const cart = root.querySelector('.js-add-to-cart');
    cart.addEventListener('click', () => {
        if (!qty.reportValidity()) return;
        send('/Cart/AddToCart', new URLSearchParams({ id: cart.dataset.id, quantity: qty.value }),
            cart, cart.querySelector('span'), cart.dataset.loading, root.querySelector('#dish-cart-result'),
            cart.dataset.error, 'success', cart.dataset.ok);
    });

    const form = root.querySelector('#review-form');
    const submit = form.querySelector('[type=submit]');
    const comment = form.elements.message;
    const refresh = () => {
        form.querySelector('output').textContent = form.querySelector('input[name=rating]:checked').dataset.caption;
        form.querySelector('.dish-counter').textContent = comment.value.length + '/' + comment.maxLength;
    };
    form.addEventListener('input', event => {
        event.target.setCustomValidity('');
        refresh();
    });
    form.addEventListener('invalid', event => {
        if (event.target.dataset.invalid) event.target.setCustomValidity(event.target.dataset.invalid);
    }, true);
    form.addEventListener('submit', async event => {
        event.preventDefault();
        if (submit.disabled) return;
        const notice = form.querySelector('.dish-notice');
        if (await send(form.action, new FormData(form), submit, submit, form.dataset.sending,
            notice, form.dataset.error, 'status', '')) {
            form.reset();
            refresh();
        }
    });
    refresh();
})();
