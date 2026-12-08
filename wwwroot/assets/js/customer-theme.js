/* Synchronous head initializer: theme must be known before styles/body paint. No network or business state. */
(function () {
    'use strict';
    const kdText = source => typeof window !== 'undefined' && window.kdL ? window.kdL.message(source) : source;

    const key = 'kd-customer-theme';
    const valid = value => value === 'light' || value === 'dark';
    function start(env, doc) {
        const system = env.matchMedia?.('(prefers-color-scheme: dark)');
        let manual = null;
        let storage = null;
        try { storage = env.localStorage; const saved = storage.getItem(key); if (valid(saved)) manual = saved; } catch (_) { /* Private/blocked storage: retain manual choice in this document. */ }
        function apply() {
            const theme = manual || (system?.matches ? 'dark' : 'light');
            doc.documentElement.setAttribute('data-theme', theme);
            doc.documentElement.setAttribute('data-bs-theme', theme);
            doc.documentElement.style.colorScheme = theme;
            doc.querySelectorAll('[data-kd-theme-toggle]').forEach(button => {
                const label = kdText(theme === 'dark' ? 'Chuyển sang giao diện sáng' : 'Chuyển sang giao diện tối');
                button.setAttribute('aria-label', label);
                button.setAttribute('title', label);
                button.setAttribute('aria-pressed', String(theme === 'dark'));
                const icon = button.querySelector('i');
                if (icon) icon.className = `bi ${theme === 'dark' ? 'bi-sun' : 'bi-moon'}`;
            });
        }
        apply();
        const systemChanged = () => { if (!manual) apply(); };
        if (system?.addEventListener) system.addEventListener('change', systemChanged);
        else system?.addListener?.(systemChanged);
        env.addEventListener('storage', e => {
            if ((e.key !== key && e.key !== null) || (e.storageArea && e.storageArea !== storage)) return;
            manual = valid(e.newValue) ? e.newValue : null;
            apply();
        });
        function bind() {
            doc.querySelectorAll('[data-kd-theme-toggle]').forEach(button => button.addEventListener('click', () => {
                manual = doc.documentElement.getAttribute('data-theme') === 'dark' ? 'light' : 'dark';
                try { storage?.setItem(key, manual); } catch (_) { /* Theme still works without persistence. */ }
                apply();
            }));
            apply();
        }
        if (doc.readyState === 'loading') doc.addEventListener('DOMContentLoaded', bind, { once: true }); else bind();
    }
    if (typeof module !== 'undefined' && module.exports) module.exports = { start, key };
    if (typeof window !== 'undefined' && typeof document !== 'undefined') start(window, document);
}());
