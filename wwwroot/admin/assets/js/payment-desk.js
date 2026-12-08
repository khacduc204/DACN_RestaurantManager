(() => {
    const modalElement = document.getElementById('paymentDeskConfirm');
    if (!modalElement || !window.bootstrap) return;
    const modal = bootstrap.Modal.getOrCreateInstance(modalElement);
    const confirm = modalElement.querySelector('[data-confirm-payment]');
    let pending = null;
    document.querySelectorAll('form[data-payment-confirm]').forEach(form => {
        let approved = false;
        form.addEventListener('submit', event => {
            if (form.dataset.submitting === 'true') { event.preventDefault(); return; }
            if (!approved) {
                event.preventDefault();
                if (!form.reportValidity()) return;
                pending = () => { approved = true; form.requestSubmit(); };
                modalElement.querySelector('[data-payment-message]').textContent = form.dataset.paymentConfirm;
                modal.show();
                return;
            }
            form.dataset.submitting = 'true'; form.setAttribute('aria-busy', 'true');
            form.querySelectorAll('button').forEach(button => { button.disabled = true; button.textContent = 'Đang xử lý…'; });
        });
    });
    confirm.addEventListener('click', () => { const action = pending; pending = null; modal.hide(); action?.(); });
    modalElement.addEventListener('hidden.bs.modal', () => { pending = null; });
})();
