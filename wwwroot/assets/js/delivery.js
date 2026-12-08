/* Scoped to the delivery forms; no provider requests or global checkout handlers. */
document.querySelectorAll('form[data-delivery-submit]').forEach(form => {
    form.addEventListener('input', () => form.querySelectorAll('[data-delivery-confirm]').forEach(b => b.hidden = true));
    form.addEventListener('submit', event => {
        if (form.dataset.busy === 'true') { event.preventDefault(); return; }
        if (!form.checkValidity()) return;
        form.dataset.busy = 'true'; form.setAttribute('aria-busy', 'true');
        const loading = form.querySelector('[data-delivery-loading]'); if (loading) loading.hidden = false;
        // Preserve the submitter name/value in the original POST.
        setTimeout(() => form.querySelectorAll('button[type="submit"], button:not([type])').forEach(b => b.disabled = true), 0);
    });
});
