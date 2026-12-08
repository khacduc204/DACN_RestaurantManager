const assert = require('node:assert/strict');
// The browser supplies window even when no localization script is configured in this fixture.
global.window = {};
const { bindBranchWeather, branchNumber } = require('../../wwwroot/assets/js/customer-chrome.js');
let checks = 0;
const check = (ok, message) => { assert.ok(ok, message); checks++; };
const response = (data, status = 200) => ({ ok: status === 200, status, headers: { get: () => 'application/json' }, json: async () => data });
const reading = (id, extra = {}) => ({ branchId: id, location: `Branch ${id}`, available: true, temperature: 20 + id, code: 0, isDay: true, updatedAtUtc: '2026-12-06T12:00:00Z', ...extra });
const flush = () => new Promise(resolve => setImmediate(resolve));
function fixture({ selected, stored, handler, denyStorage = false } = {}) {
    let saved = stored || null; const calls = [], events = {};
    const label = { textContent: '' }, icon = { className: '' }, location = { textContent: '' };
    const weather = { dataset: { url: '/Home/Weather' }, querySelector: q => q === 'span' ? label : icon };
    const doc = { querySelector: s => s === '[data-kd-weather-branch-name]' ? location : null, querySelectorAll: () => selected ? [{ value: selected }] : [], addEventListener: (name, action) => { events[name] = action; } };
    const env = { location: { origin: 'http://localhost:7069' }, sessionStorage: {
        getItem() { if (denyStorage) throw new Error('storage denied'); return saved; },
        setItem(_k, value) { if (denyStorage) throw new Error('storage denied'); saved = value; },
        removeItem() { if (denyStorage) throw new Error('storage denied'); saved = null; }
    }, async fetch(url) { calls.push(url); return handler ? handler(url) : response(reading(Number(new URL(url, env.location.origin).searchParams.get('branchId')) || 1)); } };
    return { weather, doc, env, label, icon, location, calls, saved: () => saved, change(value, matches = true) { events.change({ target: { value, matches: () => matches } }); } };
}
(async () => {
    check(branchNumber('2') === 2 && branchNumber('-1') === null && branchNumber('https://evil') === null && branchNumber('1.2') === null, 'branch input is positive integer only');
    const basic = fixture(); await bindBranchWeather(basic.weather, basic.doc, basic.env);
    check(basic.calls[0] === '/Home/Weather' && basic.location.textContent === 'Branch 1', 'server default used before any selection');
    check(basic.saved() === null, 'automatic default does not overwrite user preference');
    const selected = fixture({ selected: '2', stored: '1' }); await bindBranchWeather(selected.weather, selected.doc, selected.env);
    check(selected.calls[0].endsWith('branchId=2') && selected.saved() === '2', 'existing form selection wins over stored weather preference');
    const stored = fixture({ stored: '2' }); await bindBranchWeather(stored.weather, stored.doc, stored.env);
    check(stored.location.textContent === 'Branch 2', 'preference restored on homepage');
    selected.change('1'); await flush(); await flush();
    check(selected.label.textContent.startsWith('21°C') && selected.location.textContent === 'Branch 1', 'switch existing branch input updates weather');
    const calls = selected.calls.length; selected.change('99', false); await flush();
    check(selected.calls.length === calls, 'unrelated form inputs ignored');
    selected.change(''); await flush(); await flush();
    check(selected.calls.at(-1) === '/Home/Weather' && selected.saved() === null, 'clear selection returns to validated server default');
    const invalid = fixture({ stored: '999', handler: url => url.includes('999') ? response({}, 404) : response(reading(1)) });
    await bindBranchWeather(invalid.weather, invalid.doc, invalid.env);
    check(invalid.calls.length === 2 && invalid.location.textContent === 'Branch 1' && invalid.saved() === null, 'removed/inactive stored branch recovers once to default');
    const missing = fixture({ selected: '2', handler: () => response(reading(2, { available: false, temperature: null, message: 'Chi nhánh chưa cấu hình tọa độ thời tiết' })) });
    await bindBranchWeather(missing.weather, missing.doc, missing.env);
    check(!missing.label.textContent.includes('°C') && missing.label.textContent.includes('tọa độ') && missing.location.textContent === 'Branch 2', 'no coordinates never borrows another branch weather');
    const failed = fixture({ selected: '2', handler: () => response({}, 503) });
    await bindBranchWeather(failed.weather, failed.doc, failed.env);
    check(failed.label.textContent.includes('chưa có dữ liệu') && failed.icon.className === 'bi bi-cloud-sun', 'API failure removes old weather and shows fallback');
    const denied = fixture({ denyStorage: true }); await bindBranchWeather(denied.weather, denied.doc, denied.env);
    check(denied.label.textContent.startsWith('21°C'), 'disabled storage does not break weather');
    let finishFirst, finishSecond;
    const raced = fixture({ selected: '1', handler: url => new Promise(resolve => { if (url.endsWith('=1')) finishFirst = resolve; else finishSecond = resolve; }) });
    const first = bindBranchWeather(raced.weather, raced.doc, raced.env); raced.change('2');
    finishSecond(response(reading(2))); await flush(); await flush(); finishFirst(response(reading(1))); await first;
    check(raced.location.textContent === 'Branch 2' && raced.label.textContent.startsWith('22°C') && raced.saved() === '2', 'slow earlier request cannot overwrite the latest selected branch');
    const hostile = fixture(); hostile.weather.dataset.url = 'https://evil.example/weather'; await bindBranchWeather(hostile.weather, hostile.doc, hostile.env);
    check(hostile.calls.length === 0 && hostile.label.textContent.includes('chưa có dữ liệu'), 'no client-selected external weather endpoint');
    console.log(`PASS: ${checks} multi-branch weather JS assertions; mocked fetch/DOM only.`);
})().catch(e => { console.error(e); process.exitCode = 1; });
