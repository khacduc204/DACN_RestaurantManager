// Execute the real Razor notification function with DOM doubles; no browser/provider/network.
const fs = require('node:fs');
const vm = require('node:vm');
const assert = require('node:assert/strict');
const menu = fs.readFileSync('Views/Menu/Index.cshtml', 'utf8');
const cart = fs.readFileSync('Views/Cart/Index.cshtml', 'utf8');
const functionSource = menu.slice(menu.indexOf('let toastTimer;'), menu.indexOf("document.querySelectorAll('.btn-add-to-cart')"));
function element() {
    const classes = new Set(['d-none']);
    return { classList: { remove: (...names) => names.forEach(n => classes.delete(n)), add: n => classes.add(n), contains: n => classes.has(n) },
        dataset: {}, textContent: '', setAttribute() {}, scrollIntoView() { this.scrolled = true; }, focus() { this.focused = true; } };
}
const toast = element(); const modalBody = { querySelector() { return this.warning; }, prepend(el) { this.warning = el; } };
let timers = 0;
const context = { toastEl: toast, document: { createElement: element }, setTimeout() { timers++; return timers; }, clearTimeout() {} };
vm.createContext(context); vm.runInContext(functionSource + ';globalThis.notify=showToast;', context);
context.notify('Combo A chỉ áp dụng cho đơn giao hàng.', false);
assert.equal(toast.classList.contains('d-none'), false);
assert.equal(toast.classList.contains('alert-danger'), true);
assert.equal(toast.focused, true); assert.equal(toast.scrolled, true); assert.equal(timers, 0);
const source = { closest: () => ({ querySelector: () => modalBody }) };
context.notify('Combo B chỉ áp dụng khi ăn tại nhà hàng, không hỗ trợ giao hàng.', false, source);
assert.equal(modalBody.warning.textContent.includes('Combo B'), true);
assert.equal(modalBody.warning.classList.contains('alert-danger'), true);
assert.equal(modalBody.warning.focused, true); assert.equal(timers, 0);
context.notify('Đã thêm vào giỏ hàng', true); assert.equal(timers, 1);
assert.ok(menu.includes("showToast(data.message || 'Đã cập nhật giỏ món.', response.ok && data.success===true, btn)"));
assert.ok(cart.indexOf('data-cart-scope-warning') > cart.indexOf('<div class="cart-page container my-5">'));
assert.ok(cart.includes("warning.scrollIntoView({ block: 'center' }); warning.focus({ preventScroll: true });"));
console.log('PASS UI notification assertions: persistent visible Alert, modal-local warning, focus/scroll, JSON wiring and Cart placement. DOM doubles only; no browser acceptance claimed.');
