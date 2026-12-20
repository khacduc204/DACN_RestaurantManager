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
        const artwork = (alt, width, height) => {
            const slide = { dataset: {}, querySelector: () => null };
            return { alt, naturalWidth: width, naturalHeight: height, complete: true,
                closest: () => slide, addEventListener() {}, slide };
        };
        const images = [artwork('Restaurant dining', 2400, 1000), artwork('Nhà hàng Ưu Đãi 30%', 2400, 800),
            artwork('Food menu', 900, 900), artwork('Managed artwork', 2400, 800)];
        const ev = {}, pauseEvents = {}, attributes = {}, buttons = [0,1].map(() => ({ classList: { toggle() {} }, setAttribute(k,v) { this[k] = v; } }));
        const pause = { setAttribute: (k,v) => attributes[k] = v, querySelector: () => ({}), addEventListener: (k,v) => pauseEvents[k] = v };
        const slider = { querySelectorAll: s => s === '.carousel-item' ? Array(count).fill({}) : s === '[data-bs-slide-to]' ? buttons : s === '[data-kd-banner-image]' ? images : [], querySelector: () => pause, addEventListener: (k,v) => ev[k] = v, contains: () => false };
        let cycles = 0, pauses = 0, options;
        const context = { document: { readyState: 'complete', querySelector: s => s === '[data-kd-slider]' ? slider : null, querySelectorAll: () => [] }, window: { matchMedia: () => ({ matches: reduced }), bootstrap: { Carousel: { getOrCreateInstance(el, opts) { options = opts; return { cycle() { cycles++; }, pause() { pauses++; } }; } } } } };
        vm.runInNewContext(fs.readFileSync('wwwroot/assets/js/home-luxury.js','utf8'), context);
        check(images[0].slide.dataset.kdImageFit === 'cover', 'landscape restaurant photo uses full-bleed cover');
        for (const image of images.slice(1)) check(image.slide.dataset.kdImageFit === 'contain', 'promotion/square/unknown artwork stays intact');
        check(cycles === (count > 1 && !reduced ? 1 : 0), 'autoplay respects count and reduced motion');
        check(options.touch && options.keyboard && options.interval === 7000, 'touch/keyboard interval retained');
        if(count > 1) { pauseEvents.click(); check(attributes['aria-pressed'] === String(!reduced) && (reduced ? cycles === 1 : pauses === 1), 'pause/resume works'); ev['slid.bs.carousel']({ to: 1 }); check(buttons[1]['aria-current'] === 'true', 'pagination follows actual active slide'); }
    }
    sliderTest(1, false); sliderTest(2, false); sliderTest(2, true);
    const heroCss = fs.readFileSync('wwwroot/assets/css/home-luxury.css','utf8');
    const heroView = fs.readFileSync('Views/Shared/Components/Slider/Default.cshtml','utf8');
    check(!heroView.includes('kd-hero-backdrop') && !heroCss.includes('blur(12px)'), 'one sharp image without duplicated blurred backdrop');
    check(heroCss.includes('text-wrap:balance') && heroCss.includes('hyphens:none') && heroCss.includes('line-height:1.13'), 'balanced natural heading wrap with Vietnamese line-height');
    check(heroCss.includes('[data-kd-image-fit=cover]') && heroCss.includes('object-fit:contain'), 'scoped photo and intact-banner presentation both retained');
    check(heroCss.includes('calc(100svh - var(--kd-header-height,124px))') && heroCss.includes('calc(100vh - var(--kd-header-height,124px))'), 'desktop Hero subtracts measured header/topbar with viewport fallback');
    check(heroCss.includes('.carousel-item[data-kd-image-fit=cover]{height:var(--kd-hero-height);min-height:0'), 'all desktop slides share a preallocated viewport height independent of image loading');
    check(heroCss.includes('justify-content:safe center') && heroCss.includes('overflow-y:auto'), 'short desktop viewports keep long copy accessible without increasing carousel height');
    for (const view of ['Create','Edit']) {
        const source = fs.readFileSync(`Areas/Admin/Views/Slider/${view}.cshtml`,'utf8');
        for (const hint of ['2400 × 1080','1920 × 864','WebP','200–500 KB','45%','10%']) check(source.includes(hint), `Admin ${view} documents banner recommendation ${hint}`);
        check(source.includes('name="imageFile"') && source.includes('accept="image/*"') && !source.includes('setCustomValidity'), `Admin ${view} keeps existing upload validation unchanged`);
    }
    const fonts = fs.readFileSync('wwwroot/assets/css/home-fonts.css','utf8');
    for(const name of ['Be Vietnam Pro','Cormorant Garamond']) check(fonts.includes(`font-family: '${name}'`) && fonts.includes('U+1EA0-1EF9'), 'official Vietnamese font subsets configured');
    for(const match of fonts.matchAll(/url\(\.\.\/fonts\/home\/([^)]+)\)/g)) check(fs.readFileSync('wwwroot/assets/fonts/home/'+match[1]).subarray(0,4).toString() === 'wOF2', 'self hosted files are WOFF2');
    console.log(`PASS: ${checks} branch confirmation, slider, font-source assertions; mocks/static inspection only.`);
})().catch(e => { console.error(e); process.exitCode=1; });
