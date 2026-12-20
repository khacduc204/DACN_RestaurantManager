const assert = require('node:assert/strict'), fs = require('node:fs');
const { start, key } = require('../../wwwroot/assets/js/customer-theme.js');
let checks = 0;
const check = (ok, label) => { assert.ok(ok, label); checks++; };
function fixture({ saved, dark = false, blocked = false, loading = false, noMedia = false } = {}) {
    const attrs = {}, buttonAttrs = {}, events = {}, docEvents = {}, systemEvents = {}, buttonEvents = {}, icon = {};
    let writes = 0;
    const storage = { getItem() { if (blocked) throw Error('denied'); return saved; }, setItem(k,v) { if (blocked) throw Error('denied'); check(k === key, 'one theme-only storage key'); saved = v; writes++; } };
    const button = { setAttribute(k,v) { buttonAttrs[k] = v; }, querySelector: () => icon, addEventListener(k,v) { buttonEvents[k] = v; } };
    const doc = { readyState: loading ? 'loading' : 'complete', documentElement: { style: {}, setAttribute(k,v) { attrs[k] = v; }, getAttribute:k=>attrs[k] }, querySelectorAll: () => loading ? [] : [button], addEventListener(k,v) { docEvents[k] = v; } };
    const media = { matches: dark, addEventListener(k,v) { systemEvents[k] = v; } };
    const env = { localStorage: storage, addEventListener(k,v) { events[k] = v; } };
    if (!noMedia) env.matchMedia = () => media;
    start(env, doc);
    return { attrs, buttonAttrs, icon, writes: () => writes, system(value) { media.matches=value; systemEvents.change?.(); }, click() { buttonEvents.click(); }, storage(value, k=key, area=storage) { events.storage({key:k,newValue:value,storageArea:area}); }, ready() { loading=false; docEvents.DOMContentLoaded(); } };
}
const light = fixture(); check(light.attrs['data-theme'] === 'light', 'no preference uses system light');
const dark = fixture({dark:true}); check(dark.attrs['data-theme'] === 'dark' && dark.attrs['data-bs-theme'] === 'dark', 'system dark mapped to theme and native Bootstrap');
check(dark.buttonAttrs['aria-pressed'] === 'true' && dark.icon.className.includes('sun') && dark.buttonAttrs['aria-label'].includes('sáng'), 'dark button describes next action');
dark.click(); check(dark.attrs['data-theme'] === 'light' && dark.writes() === 1, 'toggle immediately persists light');
dark.system(true); check(dark.attrs['data-theme'] === 'light', 'manual selection overrides system');
const reload = fixture({saved:'dark',dark:false}); check(reload.attrs['data-theme'] === 'dark', 'persisted dark restored before ready');
const invalid = fixture({saved:'<script>',dark:true}); check(invalid.attrs['data-theme'] === 'dark', 'unknown storage values rejected');
light.system(true); check(light.attrs['data-theme'] === 'dark', 'system follows when no manual choice');
light.storage('light'); check(light.attrs['data-theme'] === 'light', 'other-tab manual selection synchronized');
light.storage(null); check(light.attrs['data-theme'] === 'dark', 'removed preference resumes system');
light.storage('light','unrelated'); check(light.attrs['data-theme'] === 'dark', 'unrelated storage ignored');
light.storage('light',key,{}); check(light.attrs['data-theme'] === 'dark', 'sessionStorage event ignored');
light.storage(null,null); check(light.attrs['data-theme'] === 'dark', 'clear storage resumes system preference');
const blocked = fixture({blocked:true,dark:true}); blocked.click(); check(blocked.attrs['data-theme'] === 'light', 'storage denied still permits toggle'); blocked.system(true); check(blocked.attrs['data-theme'] === 'light', 'blocked-storage manual choice survives system change in document');
const early = fixture({saved:'dark',loading:true}); check(early.attrs['data-theme'] === 'dark', 'theme applied while body and toggle do not yet exist'); early.ready(); check(early.buttonAttrs['aria-pressed'] === 'true', 'button synchronized after DOM ready');
const minimal = fixture({noMedia:true}); check(minimal.attrs['data-theme'] === 'light', 'missing matchMedia gracefully defaults light');
const src = fs.readFileSync('wwwroot/assets/js/customer-theme.js','utf8');
check(!/fetch\(|XMLHttpRequest|\.reload\(|sessionStorage|Cart|AiChat|innerHTML|replaceChildren/.test(src), 'theme does not call backend, reload, touch cart/session or recreate widget');
const layout = fs.readFileSync('Views/Shared/_Layout.cshtml','utf8'); check(layout.indexOf('customer-theme.js') < layout.indexOf('<link '), 'blocking initializer precedes all CSS');
check(!layout.match(/customer-theme\.js[^>]*(?:defer|async)/), 'no delayed initialization flash');
check(!fs.readFileSync('Areas/Admin/Views/Shared/_Layout.cshtml','utf8').includes('customer-theme'), 'Admin never loads customer theme');
const css = fs.readFileSync('wwwroot/assets/css/customer-theme.css','utf8');
check(!/filter\s*:\s*invert|\btransform\s*:/.test(css), 'no image inversion or geometry changes');
check(css.includes('@media print') && css.includes('color-scheme:light'), 'print forces readable light palette');
for(const name of ['bg','surface','soft','text','accent','border','muted','hover','focus','input','overlay','shadow','success','warning','danger','info']) check(css.includes('--kd-theme-'+name), 'semantic token '+name);
check(css.split('{').length===css.split('}').length,'balanced CSS blocks');
console.log(`PASS: ${checks} customer theme state/security/scope assertions; no SQL, provider, or business writes.`);

// Booking success fact card: scoped semantic surfaces and WCAG AA contrast.
const factsCss = fs.readFileSync('wwwroot/assets/css/booking-customer-pages.css','utf8');
const factsRule = factsCss.match(/\.kd-booking-page \.kd-booking-facts \{([^}]+)\}/)?.[1] || '';
check(factsRule.includes('var(--kd-theme-soft') && factsRule.includes('var(--kd-theme-text') && factsRule.includes('var(--kd-theme-border'), 'Booking success facts use scoped theme surface/text/border');
function luminance(hex) { return hex.match(/[a-f0-9]{2}/gi).map(x=>parseInt(x,16)/255).map(v=>v<=.04045?v/12.92:((v+.055)/1.055)**2.4).reduce((a,v,i)=>a+v*[.2126,.7152,.0722][i],0); }
function contrast(a,b) { const x=luminance(a), y=luminance(b); return (Math.max(x,y)+.05)/(Math.min(x,y)+.05); }
for(const [name,selector] of [['light',':root'],['dark',':root[data-theme=dark]']]) {
    const tokens = css.slice(css.indexOf(selector+'{')+selector.length+1).split('}')[0];
    const token = key => tokens.match(new RegExp('--kd-theme-'+key+':(#[a-f0-9]{6})','i'))?.[1];
    check(contrast(token('text'),token('soft'))>=4.5, 'Booking facts text AA '+name);
    check(contrast(token('muted'),token('soft'))>=4.5, 'Booking facts labels AA '+name);
}
console.log(`PASS: ${checks} theme assertions including Booking success contrast.`);
