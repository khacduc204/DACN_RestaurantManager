(function () {
    'use strict';
    let data = { language: 'vi-VN', strings: {}, aliases: {} };
    try { const node = document.getElementById('kd-localization'); if (node) data = JSON.parse(node.textContent); } catch (_) { /* Vietnamese is the safe display fallback. */ }
    const normalize = value => String(value ?? '').trim().replace(/\s+/g, ' ');
    const templates = Object.entries(data.aliases).filter(([s]) => /\{\d+\}/.test(s)).map(([s, key]) => {
        const ids = [];
        const pattern = s.split(/(\{\d+\})/).map(part => {
            if (/^\{\d+\}$/.test(part)) { ids.push(Number(part.slice(1, -1))); return '(.{0,1000}?)'; }
            return part.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
        }).join('');
        return { regex: new RegExp('^' + pattern + '$'), ids, key };
    });
    const message = source => {
        const normalized = normalize(source);
        const exact = data.strings[normalized] ?? data.strings[data.aliases[normalized]];
        if (exact !== undefined) return exact;
        if (data.language !== 'en-US' || normalized.length > 4000) return source;
        const parts = normalized.split(/(?<=\.)\s+(?=Combo |Vui lòng )/);
        if (parts.length > 1) return parts.map(message).join(' ');
        for (const t of templates) {
            const match = t.regex.exec(normalized);
            if (match) {
                const args = []; t.ids.forEach((id, i) => args[id] = match[i + 1]);
                return get(t.key, source, ...args);
            }
        }
        return source;
    };
    const get = (key, fallback, ...args) => (data.strings[key] ?? fallback).replace(/\{(\d+)\}/g, (m, i) => args[Number(i)] ?? m);
    window.kdL = Object.freeze({ language: data.language === 'en-US' ? 'en-US' : 'vi-VN', message, get });
    function bind() {
        if (document.documentElement?.dataset.kdLocalizationBound) return;
        if (document.documentElement) document.documentElement.dataset.kdLocalizationBound = 'true';
        const owned = new WeakMap();
        const fieldKeys = { idbranch: 'Branch', branchid: 'Branch', fullname: 'Name', recipientname: 'Name', phone: 'Phone', phonenumber: 'Phone', email: 'Email', address: 'Address', bookingdate: 'Date', timeslot: 'Time', scheduledlocal: 'Schedule', numberguests: 'Guests', paymentmethod: 'Payment', paymentchoice: 'Payment', username: 'UserName', password: 'Password', confirmpassword: 'ConfirmPassword', firstname: 'FirstName', lastname: 'LastName' };
        const fieldLabel = field => {
            const name = (field.name || '').split('.').pop().toLowerCase();
            const key = fieldKeys[name];
            return key ? get('Field.' + key, 'Thông tin') : field.labels?.[0]?.textContent.trim().replace(/\s*\*$/, '') || get('Field.Value', 'Thông tin');
        };
        const reset = field => {
            if (owned.has(field)) {
                if (field.validationMessage === owned.get(field)) field.setCustomValidity('');
                owned.delete(field);
            }
        };
        // Capture native invalid events, including reportValidity and dynamically inserted forms.
        document.addEventListener('invalid', e => {
            const field = e.target;
            if (!field.validity || !field.setCustomValidity) return;
            reset(field);
            const v = field.validity, label = fieldLabel(field);
            let translated = '';
            if (v.customError) { field.setCustomValidity(message(field.validationMessage)); return; }
            if (v.valueMissing) translated = get(field.tagName === 'SELECT' || ['radio', 'checkbox'].includes(field.type) ? 'Validation.SelectField' : 'Validation.RequiredField', 'Vui lòng nhập {0}.', label);
            else if (v.typeMismatch && field.type === 'email') translated = get('Validation.Email', 'Email không hợp lệ');
            else if (v.rangeUnderflow) translated = get('Validation.MinimumField', '{0}: giá trị tối thiểu là {1}.', label, field.min);
            else if (v.rangeOverflow) translated = get('Validation.MaximumField', '{0}: giá trị tối đa là {1}.', label, field.max);
            else if (v.tooLong) translated = get('Validation.LengthField', '{0}: tối đa {1} ký tự.', label, field.maxLength);
            else if (!v.valid) translated = get('Validation.InvalidField', 'Vui lòng kiểm tra {0}.', label);
            if (translated) { field.setCustomValidity(translated); owned.set(field, translated); }
        }, true);
        for (const event of ['input', 'change']) document.addEventListener(event, e => reset(e.target), true);
        let dirty = false;
        document.addEventListener('input', e => { if (e.target.closest('form:not([data-kd-language])')) dirty = true; });
        document.querySelectorAll('[data-kd-language]').forEach(form => form.addEventListener('submit', e => {
            if (document.querySelector('.kd-ai-chat[aria-busy="true"], form[aria-busy="true"], [data-kd-branch-select]:disabled')) { e.preventDefault(); alert(get('Language.Busy', 'Vui lòng chờ thao tác đang xử lý hoàn tất.')); return; }
            if (dirty && !confirm(get('Language.Unsaved', 'Bạn có thay đổi chưa lưu. Đổi ngôn ngữ sẽ tải lại trang. Tiếp tục?'))) { e.preventDefault(); return; }
            // Only UI navigation state is retained, never a payment or AI action request.
            if (!document.dispatchEvent(new Event('kd-language-changing', { cancelable: true }))) e.preventDefault();
        }));
    }
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', bind); else bind();
}());
