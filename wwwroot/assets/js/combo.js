(() => {
    const page = document.querySelector('.kd-combo-page');
    if (!page) return;
    page.querySelector('[data-combo-filter] select')?.addEventListener('change', event => event.target.form.requestSubmit());
    page.querySelectorAll('[data-combo-purchase]').forEach(form => {
        const input = form.querySelector('input[name="quantity"]');
        const decrease = form.querySelector('[data-combo-step="-1"]');
        const sync = () => { decrease.disabled = !Number.isFinite(input.valueAsNumber) || input.valueAsNumber <= Number(input.min || 1); };
        form.querySelectorAll('[data-combo-step]').forEach(button => {
            button.addEventListener('click', () => {
                const minimum = Number(input.min || 1);
                const current = Number.isFinite(input.valueAsNumber) ? Math.trunc(input.valueAsNumber) : minimum;
                input.value = String(Math.max(minimum, current + Number(button.dataset.comboStep)));
                input.dispatchEvent(new Event('input', { bubbles: true }));
            });
        });
        input.addEventListener('input', sync);
        sync();
        // Preserve the original form POST, antiforgery and server validation.
    });
    page.querySelectorAll('[data-combo-image]').forEach(img => {
        const fallback = () => {
            img.hidden = true;
            img.parentElement.querySelector('[data-combo-image-fallback]').hidden = false;
        };
        img.addEventListener('error', fallback, { once: true });
        if (img.complete && img.naturalWidth === 0) fallback();
    });
})();
