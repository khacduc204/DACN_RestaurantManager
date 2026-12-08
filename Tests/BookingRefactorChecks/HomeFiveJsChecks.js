const fs = require('node:fs'), vm = require('node:vm'), assert = require('node:assert/strict');
const { bindTopbarBranch } = require('../../wwwroot/assets/js/customer-chrome.js');
let checks = 0; const check = (ok, label) => { assert.ok(ok, label); checks++; };
(async () => {
    const events = {}, formEvents = {}, committed = [];
    const select = { value: '1', dataset: { current: '1' }, disabled: false, addEventListener: (k,v) => events[k] = v };
    const message = { hidden: true };
    const form = { querySelector: s => s.includes('branch-select') ? select : s.includes('branch-message') ? message : { value: 'csrf-fixture' }, getAttribute: () => '/Cart/SelectDisplayBranch', addEventListener: (k,v) => formEvents[k] = v };
    const doc = { querySelector: s => s === '[data-kd-branch-form]' ? form : null, dispatchEvent: e => committed.push(e.detail.branchId) };
    let fail = true, requests = 0;
    const env = { CustomEvent: class { constructor(name, opts) { this.type = name; this.detail = opts.detail; } }, location: { reload() { throw Error('non-home must not reload'); } }, async fetch(url, opts) {
        requests++; check(url === '/Cart/SelectDisplayBranch' && opts.body.get('__RequestVerificationToken') === 'csrf-fixture', 'real branch form endpoint and antiforgery preserved');
        return { ok: !fail, headers: { get: () => 'application/json' }, json: async () => fail ? { message: 'Combo không khả dụng tại chi nhánh này.' } : { success: true, branchId: 3 } };
    } };
    bindTopbarBranch(doc, env);
    select.value = '3'; await events.change();
    check(select.value === '1' && select.dataset.current === '1' && committed.length === 0 && !message.hidden, 'denied switch restores old selection without weather event');
    fail = false; select.value = '3'; await events.change();
    check(select.value === '3' && select.dataset.current === '3' && committed.join() === '3' && message.hidden, 'only accepted branch emits weather update');
    select.disabled = true; await events.change(); check(requests === 2, 'duplicate submissions blocked');
    function sliderTest(count, reduced) {
        const ev = {}, pauseEvents = {}, attributes = {}, buttons = [0,1].map(() => ({ classList: { toggle() {} }, setAttribute(k,v) { this[k] = v; } }));
        const pause = { setAttribute: (k,v) => attributes[k] = v, querySelector: () => ({}), addEventListener: (k,v) => pauseEvents[k] = v };
        const slider = { querySelectorAll: s => s === '.carousel-item' ? Array(count).fill({}) : s === '[data-bs-slide-to]' ? buttons : [], querySelector: () => pause, addEventListener: (k,v) => ev[k] = v, contains: () => false };
        let cycles = 0, pauses = 0, options;
        const context = { document: { readyState: 'complete', querySelector: s => s === '[data-kd-slider]' ? slider : null, querySelectorAll: () => [] }, window: { matchMedia: () => ({ matches: reduced }), bootstrap: { Carousel: { getOrCreateInstance(el, opts) { options = opts; return { cycle() { cycles++; }, pause() { pauses++; } }; } } } } };
        vm.runInNewContext(fs.readFileSync('wwwroot/assets/js/home-luxury.js','utf8'), context);
        check(cycles === (count > 1 && !reduced ? 1 : 0), 'autoplay respects count and reduced motion');
        check(options.touch && options.keyboard && options.interval === 7000, 'touch/keyboard interval retained');
        if(count > 1) { pauseEvents.click(); check(attributes['aria-pressed'] === String(!reduced) && (reduced ? cycles === 1 : pauses === 1), 'pause/resume works'); ev['slid.bs.carousel']({ to: 1 }); check(buttons[1]['aria-current'] === 'true', 'pagination follows actual active slide'); }
    }
    sliderTest(1, false); sliderTest(2, false); sliderTest(2, true);
    const fonts = fs.readFileSync('wwwroot/assets/css/home-fonts.css','utf8');
    for(const name of ['Be Vietnam Pro','Cormorant Garamond']) check(fonts.includes(`font-family: '${name}'`) && fonts.includes('U+1EA0-1EF9'), 'official Vietnamese font subsets configured');
    for(const match of fonts.matchAll(/url\(\.\.\/fonts\/home\/([^)]+)\)/g)) check(fs.readFileSync('wwwroot/assets/fonts/home/'+match[1]).subarray(0,4).toString() === 'wOF2', 'self hosted files are WOFF2');
    console.log(`PASS: ${checks} branch confirmation, slider, font-source assertions; mocks/static inspection only.`);
})().catch(e => { console.error(e); process.exitCode=1; });
