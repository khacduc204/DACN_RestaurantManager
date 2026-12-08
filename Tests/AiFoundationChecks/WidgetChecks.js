const fs = require('node:fs');
const assert = require('node:assert/strict');
const source = fs.readFileSync('wwwroot/assets/js/ai-chat.js', 'utf8');
const geometry = source.slice(source.indexOf('function computePlacement('), source.indexOf('function placeWidget('));
const placement = new Function(geometry + '; return computePlacement;')();
const responseCode = source.slice(source.indexOf('async function readResponse('), source.indexOf('async function api('));
const readResponse = new Function('const kdText = source => source;' + responseCode + '; return readResponse;')();
let checks = 0;
function check(value) { assert.ok(value); checks++; }
for (const [w, h, rail] of [
    [1440, 900, { left: 1260, right: 1420, top: 620, bottom: 870 }],
    [768, 1024, { left: 600, right: 748, top: 750, bottom: 1000 }],
    [390, 844, { left: 244, right: 374, top: 600, bottom: 820 }],
    [375, 667, { left: 230, right: 359, top: 440, bottom: 643 }],
    [320, 568, { left: 175, right: 304, top: 340, bottom: 544 }]
]) {
    const obstacles = [rail, { left: w - 55, right: w - 15, top: h - 55, bottom: h - 15 }];
    const p = placement(w, h, 95, obstacles);
    const panel = { left: w - p.right - p.width, right: w - p.right, top: h - p.bottom - p.height, bottom: h - p.bottom };
    check(panel.left >= 0 && panel.right <= w && panel.top >= 0 && panel.bottom <= h);
    for (const o of obstacles) check(!(panel.left < o.right && o.left < panel.right && panel.top < o.bottom && o.top < panel.bottom));
    check(w - p.launcherRight <= rail.left);
}
(async () => {
    await assert.rejects(() => readResponse(new Response('', { status: 404 }), 'Catalog'), /build/); checks++;
    await assert.rejects(() => readResponse(new Response('<html>error</html>', { status: 500, headers: { 'content-type': 'text/html' } }), 'Conversations'), /HTTP 500/); checks++;
    await assert.rejects(() => readResponse(new Response('', { status: 401 }), 'History'), /đăng nhập/); checks++;
    await assert.rejects(() => readResponse(new Response('{bad', { headers: { 'content-type': 'application/json' } }), 'Catalog'), /JSON/); checks++;
    await assert.rejects(() => readResponse(new Response(JSON.stringify({ message: 'AI hết quota' }), { status: 429, headers: { 'content-type': 'application/json' } }), 'Send'), /quota/); checks++;
    const c = await readResponse(new Response(JSON.stringify({ ready: false, branches: [], slots: [] }), { headers: { 'content-type': 'application/json' } }), 'Catalog'); check(c.ready === false);
    check(source.includes("Promise.allSettled([api('Catalog'), conversations()])"));
    check(!source.includes('innerHTML') && source.includes('textContent'));
    const css = fs.readFileSync('wwwroot/assets/css/ai-chat.css', 'utf8');
    check(css.includes('margin:0;padding:0;scroll-margin:0') && css.includes('min-height:0;overflow-y:auto'));
    const view = fs.readFileSync('Views/Shared/_AiChat.cshtml', 'utf8');
    check(!view.includes('<header>') && view.includes('kd-ai-chat-header') && !view.includes('<details open'));
    console.log(`PASS ${checks} widget response/geometry/UI assertions. DOM geometry fixtures only; no browser acceptance claimed.`);
})().catch(error => { console.error(error.message); process.exitCode = 1; });
