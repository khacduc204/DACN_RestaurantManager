
        (() => {
            const form = document.getElementById('bookingHistoryFilters');
            if (!form) return;
            form.querySelectorAll('[data-history-submit]').forEach(input => input.addEventListener('change', () => {
                if (form.requestSubmit) form.requestSubmit(); else form.submit();
            }));
        })();
    