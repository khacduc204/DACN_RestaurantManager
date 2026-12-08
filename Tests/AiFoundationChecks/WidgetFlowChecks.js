// Execute the real widget with DOM/fetch doubles; never a provider or live account.
const fs = require('node:fs'), vm = require('node:vm'), assert = require('node:assert/strict');
const { randomUUID } = require('node:crypto');
let checks = 0; const check = ok => { assert.ok(ok); checks++; };
class Element {
    constructor() {
        this.children = []; this.dataset = {}; this.value = ''; this.hidden = false; this.disabled = false; this.className = ''; this.textContent = ''; this.events = {}; this.tagName = 'DIV';
        this.style = { setProperty() {} }; this.attributes = {};
        this.classList = { toggle() {}, remove() {} };
    }
    addEventListener(name, fn) { (this.events[name] ||= []).push(fn); }
    async fire(name, event = { preventDefault() {} }) { for (const fn of this.events[name] || []) await fn(event); }
    setAttribute(k, v) { this.attributes[k] = v; }
    append(el) { el.remove(); el.parent = this; this.children.push(el); }
    prepend(el) { el.parent = this; this.children.unshift(el); }
    replaceChildren(...els) { for (const el of this.children) el.parent = null; this.children = []; for (const el of els) this.append(el); }
    add(el) { this.append(el); }
    remove() { if (this.parent) this.parent.children = this.parent.children.filter(c => c !== this); }
    get parentNode() { return this.parent; }
    after(el) { el.remove(); el.parent = this.parent; this.parent.children.splice(this.parent.children.indexOf(this) + 1, 0, el); }
    querySelector(selector) {
        if (selector === '.kd-ai-chat-empty') return this.children.find(c => c.className === 'kd-ai-chat-empty') || null;
        const key = selector.match(/^\[data-ai-request="([^"]+)"\]$/);
        if (key) return this.children.find(c => c.dataset.aiRequest === key[1]) || null;
        return null;
    }
    click() { return this.fire("click"); }
    focus() {}
    reportValidity() { return true; }
    get scrollHeight() { return this.children.length * 30; }
    set textContent(value) { this.ownText = value; this.children = []; }
    get textContent() { return this.ownText + this.children.map(c => c.textContent).join(''); }
}
const selectors = ['.kd-ai-chat-panel', '.kd-ai-chat-toggle', '[data-ai-history]', '.kd-ai-chat-messages', '.kd-ai-chat-form', 'textarea', '.kd-ai-chat-status', '[data-ai-budget]', '[data-ai-people]', '[data-ai-branch]', '[data-ai-type]', '[data-ai-date]', '[data-ai-slot]', '[data-ai-close]', '[data-ai-new]', '[data-ai-archive]'];
const nodes = Object.fromEntries(selectors.map(s => [s, new Element()]));
const root = new Element(); root.querySelector = s => nodes[s]; root.querySelectorAll = s => s === '[data-ai-prompt]' ? [] : Object.values(nodes);
const form = nodes['.kd-ai-chat-form']; form.querySelector = () => ({ value: 'synthetic-antiforgery' });
const panel = nodes['.kd-ai-chat-panel']; panel.hidden = true;
const messages = nodes['.kd-ai-chat-messages'], text = nodes.textarea, list = nodes['[data-ai-history]'], status = nodes['.kd-ai-chat-status'];
nodes['[data-ai-budget]'].value = '500000'; nodes['[data-ai-people]'].value = '4'; nodes['[data-ai-branch]'].value = '1'; nodes['[data-ai-type]'].value = '2';
const firstId = randomUUID(); let activeId = firstId, rows = [], sends = [], fail = true, wrongDto = false, actions = [], confirmations = 0;
const badge = new Element();
let cartScenario = false, cartQuantity = 0;
const json = (data, code = 200) => new Response(JSON.stringify(data), { status: code, headers: { 'content-type': 'application/json' } });
const documentEvents = {}, languageStorage = new Map();
const context = {
    sessionStorage: { getItem: k => languageStorage.get(k) || null, removeItem: k => languageStorage.delete(k), setItem: (k,v) => languageStorage.set(k,v) },
    document: { addEventListener(k, f) { documentEvents[k] = f; }, querySelector: s => s === '.kd-ai-chat' ? root : s === '#cart-count' ? badge : null, querySelectorAll: () => [], documentElement: { clientWidth: 1280 }, createElement: tag => { const el = new Element(); el.tagName = tag.toUpperCase(); return el; } },
    window: { innerHeight: 800, addEventListener() {} }, requestAnimationFrame: fn => fn(), getComputedStyle: () => ({ display: 'block', visibility: 'visible', opacity: '1' }),
    Option: function (title, value) { const el = new Element(); el.textContent = title; el.value = value; return el; },
    URL, URLSearchParams, crypto: { randomUUID }, Intl, Date, Error, Array, Number, JSON, console, location: { origin: 'https://fixture.invalid' }, confirm: () => true,
    fetch: async (url, options = {}) => {
        if (url === '/AiChat/Catalog') return json({ ready: false, branches: [{ idBranch: 1, branchName: 'Fixture' }], slots: ['18:00'] });
        if (url === '/AiChat/Conversations') return json([{ id: activeId, title: 'Fixture history', updatedAtUtc: '2026-12-06T00:00:00Z' }]);
        if (url.startsWith('/AiChat/History?')) return json({ messages: rows, context: { budget: 500000, people: 4 }, actions });
        if (url === '/AiChat/ConfirmAction') {
            confirmations++; const command = JSON.parse(options.body); check(Object.keys(command).sort().join(',') === 'id,requestId,version');
            const target = actions.find(a => a.id === command.id); target.status = 1; target.canConfirm = false;
            if (target.directBooking) { target.bookingId = 123; target.nextUrl = '/Reservations/Details/123'; target.items = []; }
            else if (cartScenario) { cartQuantity = target.quantityChanges[0].after; for (const a of actions) a.nextUrl = null; target.items = []; target.nextUrl = cartQuantity ? '/Cart' : null; }
            else target.nextUrl = '/Cart/BookingCheckout';
            return json({ action: target, cartCount: cartScenario ? cartQuantity : 3 });
        }
        if (url === '/AiChat/New') { activeId = randomUUID(); rows = []; return json({ id: activeId }); }
        if (url === '/AiChat/Send') {
            const p = JSON.parse(options.body); sends.push(p); if (!rows.length) rows.push({ role: 1, content: p.text });
            if (cartScenario) {
                const after = p.text.includes('Tăng') ? 3 : p.text.includes('Xóa') ? 0 : 1;
                for (const a of actions) if (a.status === 0) { a.status = 3; a.canConfirm = false; a.outcome = 'AI_SUPERSEDED'; }
                rows.push({ role: 1, content: p.text, turnRequestId: p.requestId });
                rows.push({ role: 2, content: 'Đề xuất đang chờ bạn xác nhận.', turnRequestId: p.requestId });
                actions.push({ id: randomUUID(), type: 1, status: 0, canConfirm: true, version: 'synthetic', requestId: randomUUID(), turnRequestId: p.requestId, expiresAtUtc: '2099-01-01T00:00:00Z', items: after ? [{ title: 'Gà nướng', quantity: after, price: 100000 }] : [], quantityChanges: [{ name: 'Gà nướng', before: cartQuantity, after }], goods: after * 100000, discount: 0, fee: 0, payable: after * 100000, notice: 'Chưa tạo đơn' });
                return json({ text: 'Đề xuất đang chờ bạn xác nhận.', conversationId: p.conversationId, requestId: p.requestId, products: [] });
            }
            if (fail) return json({ message: 'Gemini hết quota. Câu hỏi đã lưu.', code: 'PROVIDER_QUOTA' }, 429);
            if (!wrongDto) rows.push({ role: 2, content: '## Gợi ý\n**catalog fixture**\n- Món ăn\n<script>alert(1)</script>' });
            return json({ text: wrongDto ? 'forged reply' : 'Gợi ý từ catalog fixture.', products: [], promotions: [], conversationId: wrongDto ? randomUUID() : p.conversationId, requestId: p.requestId });
        }
        throw new Error('Unexpected fixture URL');
    }
};
vm.runInNewContext(fs.readFileSync('wwwroot/assets/js/ai-chat.js', 'utf8'), context);
(async () => {
    await nodes['.kd-ai-chat-toggle'].fire('click'); check(status.textContent.includes('lịch sử vẫn xem được'));
    list.value = firstId; await list.fire('change'); check(messages.children.some(c => c.className === 'kd-ai-chat-empty' && c.textContent.includes('chưa có tin nhắn')));
    const question = 'Tư vấn Combo và khuyến mãi'; text.value = question;
    const pending = form.fire('submit'); await Promise.all([pending, form.fire('submit')]);
    check(sends.length === 1); check(text.value === question); check(status.textContent.includes('quota'));
    check(messages.children.some(c => c.dataset.role === '1') && !messages.children.some(c => c.dataset.role === '2'));
    check(!messages.children.some(c => c.className === 'kd-ai-chat-empty'));
    const originalRequest = sends[0].requestId; fail = false; await form.fire('submit');
    check(sends.length === 2 && sends[1].requestId === originalRequest); check(text.value === '');
    check(messages.children.some(c => c.dataset.role === '2' && c.textContent.includes('catalog fixture')));
    const answer = messages.children.find(c => c.dataset.role === '2');
    check(answer.children.some(c => c.tagName === 'H4'));
    check(answer.children.some(c => c.children.some(x => x.tagName === 'STRONG')));
    check(answer.children.some(c => c.tagName === 'UL'));
    check(!answer.textContent.includes('**') && answer.textContent.includes('<script>'));
    check(!answer.children.some(c => c.tagName === 'SCRIPT'));
    check(messages.children.find(c => c.dataset.role === '1').textContent === question);
    check(nodes['[data-ai-budget]'].value === 500000 && nodes['[data-ai-people]'].value === 4);
    await nodes['[data-ai-new]'].fire('click'); text.value = question; await form.fire('submit');
    check(sends[2].conversationId === activeId && sends[2].conversationId !== firstId);
    check(!!sends[2].requestId && sends[2].requestId !== originalRequest);
    wrongDto = true; text.value = 'Tư vấn món ăn'; await form.fire('submit');
    check(text.value === 'Tư vấn món ăn'); check(status.textContent.includes('chưa khớp'));
    check(!messages.children.some(c => c.textContent.includes('forged reply')));
    wrongDto = false; actions = [{ id: randomUUID(), type: 2, status: 0, version: 'synthetic', requestId: randomUUID(), expiresAtUtc: '2099-01-01T12:00:00Z', items: [{ title: '<img onerror=alert(1)>', quantity: 2, price: 100000 }], goods: 200000, discount: 0, fee: 0, payable: 200000, notice: 'Chưa tạo đơn' }];
    list.value = activeId; await list.fire('change');
    let action = messages.children.find(c => c.className === 'kd-ai-chat-action'); check(!!action && action.textContent.includes('Chờ xác nhận'));
    check(action.textContent.includes('<img onerror=alert(1)>'));
    const confirmButton = action.children.find(c => c.tagName === 'BUTTON' && c.textContent === 'Xác nhận');
    const originalAction = action;
    await Promise.all([confirmButton.fire('click'), confirmButton.fire('click')]);
    check(confirmations === 1 && badge.textContent === '3');
    action = messages.children.find(c => c.className === 'kd-ai-chat-action'); check(action.textContent.includes('Đã xác nhận'));
    check(action === originalAction);
    check(!action.children.some(c => c.tagName === 'BUTTON'));
    check(!action.children.some(c => c.className === 'kd-ai-chat-product'));
    check(action.children.some(c => c.tagName === 'A' && c.href === '/Cart/BookingCheckout'));
    cartScenario = true; actions = []; rows = [{ role: 2, content: 'Gợi ý Gà nướng từ catalog.' }];
    for (const question of ['Thêm Gà nướng', 'Tăng Gà nướng lên 3', 'Xóa Gà nướng']) {
        text.value = question; await form.fire('submit');
        let cards = messages.children.filter(c => c.className === 'kd-ai-chat-action');
        check(cards.length === actions.length && new Set(cards.map(c => c.dataset.aiActionId)).size === cards.length);
        const pending = cards.find(c => c.dataset.aiActionId === actions.at(-1).id);
        check(pending.textContent.includes(cartQuantity + ' → '));
        const anchor = messages.children[messages.children.indexOf(pending) - 1];
        check(anchor.dataset.turnRequestId === actions.at(-1).turnRequestId && anchor.dataset.role === '2');
        await pending.children.find(c => c.tagName === 'BUTTON' && c.textContent === 'Xác nhận').fire('click');
        cards = messages.children.filter(c => c.className === 'kd-ai-chat-action');
        check(cards.length === actions.length && cards.every(c => !c.children.some(x => x.tagName === 'BUTTON' || x.className === 'kd-ai-chat-product')));
        check(pending === cards.find(c => c.dataset.aiActionId === actions.at(-1).id));
    }
    check(cartQuantity === 0 && badge.textContent === '0');
    const calls = confirmations;
    actions.push({ ...actions[0] }); // Even a duplicate DTO must not produce a duplicate card.
    await list.fire('change'); await list.fire('change');
    let cards = messages.children.filter(c => c.className === 'kd-ai-chat-action');
    check(cards.length === 3 && new Set(cards.map(c => c.dataset.aiActionId)).size === 3);
    check(cards.every(c => !c.children.some(x => x.tagName === 'A' || x.tagName === 'BUTTON')));
    check(confirmations === calls);
    list.value = ''; await list.fire('change'); check(!messages.children.some(c => c.className === 'kd-ai-chat-action'));
    list.value = activeId; await list.fire('change');
    check(messages.children.filter(c => c.className === 'kd-ai-chat-action').length === 3 && confirmations === calls);
    cartScenario = false;
    actions = [{ id: randomUUID(), type: 2, status: 0, canConfirm: true, directBooking: true, version: 'synthetic', requestId: randomUUID(), expiresAtUtc: '2099-01-01T12:00:00Z', items: [], goods: 0, discount: 0, fee: 0, payable: 0, notice: 'Chờ khách xác nhận đặt bàn' }];
    await list.fire('change');
    const bookingCard = messages.children.find(c => c.dataset.aiActionId === actions[0].id);
    const bookingButton = bookingCard.children.find(c => c.tagName === 'BUTTON' && c.textContent === 'Xác nhận đặt bàn');
    check(!!bookingButton && !bookingCard.textContent.includes('Đặt bàn thành công'));
    await Promise.all([bookingButton.fire('click'), bookingButton.fire('click')]);
    check(confirmations === calls + 1);
    check(bookingCard.textContent.includes('Đặt bàn thành công · Booking #123'));
    check(bookingCard.children.some(c => c.tagName === 'A' && c.href === '/Reservations/Details/123'));
    check(!bookingCard.children.some(c => c.tagName === 'BUTTON'));
    text.value = 'Keep my unsent question';
    documentEvents['kd-language-changing']({ preventDefault() { throw new Error('Unexpected busy UI'); } });
    const restoredUi = JSON.parse(languageStorage.get('kd-ai-language-state'));
    check(restoredUi.id === activeId && restoredUi.text === text.value && restoredUi.open);
    const originalConfirmations = confirmations, originalSends = sends.length;
    for (const node of Object.values(nodes)) node.events = {};
    root.events = {}; panel.hidden = true; messages.replaceChildren();
    vm.runInNewContext(fs.readFileSync('wwwroot/assets/js/ai-chat.js', 'utf8'), context);
    await new Promise(resolve => setImmediate(resolve));
    check(list.value === activeId && text.value === 'Keep my unsent question');
    check(messages.children.filter(c => c.className === 'kd-ai-chat-action').length === 1);
    check(!messages.children.some(c => c.className === 'kd-ai-chat-action' && c.children.some(x => x.tagName === 'BUTTON')));
    check(confirmations === originalConfirmations && sends.length === originalSends);
    console.log(`PASS ${checks} real-widget flow assertions: history, empty state, quota failure, question retention, duplicate submit, retry IDs, new conversation and DTO mismatch. DOM/fetch doubles; no browser acceptance claimed.`);
})().catch(error => { console.error(error.stack); process.exitCode = 1; });
