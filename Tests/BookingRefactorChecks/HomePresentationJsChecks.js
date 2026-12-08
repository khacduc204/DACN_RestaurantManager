const assert = require('node:assert/strict'), fs = require('node:fs'), vm = require('node:vm');
const { openingStatus, weatherPresentation, localParts } = require('../../wwwroot/assets/js/customer-chrome.js');
let count = 0;
function check(ok) { assert.ok(ok); count++; }
check(localParts(new Date('2026-12-06T02:00:00Z')).hour === '09');
check(openingStatus('09:00', '23:00', 'Hàng ngày', new Date('2026-12-06T02:00:00Z')).startsWith('Đang mở cửa'));
check(openingStatus('09:00', '23:00', 'Mon - Sun', new Date('2026-12-06T16:00:00Z')).startsWith('Đã đóng cửa'));
check(openingStatus('22:00', '02:00', 'Hàng ngày', new Date('2026-12-06T18:00:00Z')).startsWith('Đang mở cửa'));
check(!openingStatus('09:00', '23:00', 'Lịch riêng').includes('Đang mở cửa'));
check(!openingStatus(null, null, '').includes('Đang mở cửa'));
check(weatherPresentation(95, true)[1] === 'Mưa dông');
check(weatherPresentation(0, false)[0] === 'bi-moon');
check(weatherPresentation(999, true)[1] === 'Thời tiết hiện tại');
class El {
    constructor() { this.dataset = {}; this.events = {}; this.attrs = {}; this.style = {}; this.disabled = false; this.textContent = ''; }
    addEventListener(name, fn) { this.events[name] = fn; }
    setAttribute(k,v) { this.attrs[k] = v; }
    getAttribute(k) { return this.attrs[k]; }
    removeAttribute(k) { delete this.attrs[k]; }
    focus() { this.focused = true; }
    click() { this.clicks = (this.clicks || 0) + 1; this.attrs['aria-expanded'] = 'true'; }
}
(async () => {
    const add = new El(), ai = new El(), toggle = new El(), input = new El(), notice = new El(), badge = new El();
    add.dataset.kdAdd = '-7'; badge.textContent = '2';
    let calls = 0, request, resolveFetch;
    const context = { URLSearchParams, Number, Error, clearTimeout() {}, setTimeout() {}, document: {
        readyState: 'complete',
        querySelectorAll: s => s === '[data-kd-add]' ? [add] : s === '[data-kd-open-ai]' ? [ai] : [],
        querySelector: s => s === '.kd-home-notice' ? notice : s === '.kd-ai-chat-toggle' ? toggle : s.includes('RequestVerificationToken') ? { value: 'fixture-csrf' } : null,
        getElementById: s => s === 'cart-count' ? badge : input
    }, fetch: async (url, options) => { calls++; request = { url, options }; return await new Promise(r => { resolveFetch = r; }); } };
    vm.runInNewContext(fs.readFileSync('wwwroot/assets/js/home-luxury.js', 'utf8'), context);
    const first = add.events.click(); await add.events.click(); check(calls === 1 && add.disabled);
    check(request.url === '/Cart/AddToCart' && request.options.body.get('id') === '-7' && request.options.body.get('__RequestVerificationToken') === 'fixture-csrf');
    resolveFetch({ ok: true, headers: { get: () => 'application/json' }, json: async () => ({ success: true, message: 'Đã thêm' }) }); await first;
    check(badge.textContent === '3' && !add.disabled && notice.textContent === 'Đã thêm');
    const denied = add.events.click(); resolveFetch({ ok: true, headers: { get: () => 'application/json' }, json: async () => ({ success: false, message: 'Combo chỉ áp dụng cho đơn giao hàng.' }) }); await denied;
    check(badge.textContent === '3' && notice.textContent.includes('chỉ áp dụng') && notice.attrs.role === 'alert');
    const network = add.events.click(); resolveFetch({ ok: false, headers: { get: () => 'text/html' } }); await network;
    check(!add.disabled && notice.textContent.includes('tải lại'));
    let prevented = false; ai.events.click({ preventDefault() { prevented = true; } });
    check(prevented && toggle.clicks === 1 && input.focused);
    ai.events.click({ preventDefault() {} }); check(toggle.clicks === 1);
    const layout = fs.readFileSync('Views/Shared/_Layout.cshtml', 'utf8');
    check(layout.includes('<partial name="_AiChat"') && layout.includes('Component.InvokeAsync("Slider")'));
    const account = fs.readFileSync('Views/Shared/_CustomerAccount.cshtml', 'utf8');
    for (const route of ['Reservations', 'Delivery', 'Logout']) check(account.includes(`asp-controller="${route}"`) || account.includes(`asp-action="${route}"`));
    check(account.includes('Html.AntiForgeryToken()') && account.includes('RoleNames.Customer'));
    const home = fs.readFileSync('Views/Home/Index.cshtml', 'utf8');
    check(home.includes('data-kd-add="@(-combo.IdCombo)"') && home.includes('ComboCatalog.ScopeLabel'));
    for (const file of ['customer-chrome.css', 'home-luxury.css']) {
        const css = fs.readFileSync(`wwwroot/assets/css/${file}`, 'utf8');
        check(css.split('{').length === css.split('}').length);
        check(css.includes('@media(max-width:767px)') && css.includes('prefers-reduced-motion'));
    }
    console.log(`PASS: ${count} homepage JS/route/style assertions. DOM/fetch doubles; no browser visual acceptance claimed.`);
})().catch(e => { console.error(e); process.exitCode = 1; });
