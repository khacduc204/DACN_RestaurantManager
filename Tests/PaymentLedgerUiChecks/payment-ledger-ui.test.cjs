// Focused event-handler tests: no browser, sockets, SQL, SMTP or external package.
const fs = require('node:fs');
const vm = require('node:vm');
const assert = require('node:assert/strict');
const source = fs.readFileSync('wwwroot/admin/assets/js/payment-ledger.js', 'utf8');
let checks = 0;
function check(value, label) { assert.ok(value, label); checks++; console.log(`PASS: ${label}`); }
function fixture(response, approved = true, valid = true) {
    const feedback = { textContent: '', className: '', focus() {} };
    const method = { value: '0', addEventListener(_, fn) { this.change = fn; } };
    const evidence = { required: false };
    const makeForm = () => ({
        dataset: { confirmMessage: 'Confirm receipt?' }, action: '/fixture', button: { disabled: false },
        payload: { requestKey: 'same-request-key' }, aria: {}, reportValidity: () => valid,
        setAttribute(k, v) { this.aria[k] = v; }, addEventListener(_, fn) { this.submit = fn; },
        querySelectorAll() { return [this.button]; },
        querySelector(selector) { return selector === '[data-ledger-method]' ? method : evidence; }
    });
    const forms = [makeForm(), makeForm()];
    let reloads = 0, calls = 0; const bodies = [];
    const page = { querySelectorAll(selector) { return selector === '[data-ledger-form]' ? forms : [forms[0]]; } };
    vm.runInNewContext(source, {
        document: { querySelector: () => page, getElementById: () => feedback },
        window: { confirm: () => approved, location: { reload() { reloads++; } } },
        FormData: class { constructor(form) { this.payload = { ...form.payload }; } },
        async fetch(_, request) { calls++; bodies.push(request.body.payload); if (response instanceof Error) throw response; return response; }
    });
    return { forms, method, evidence, feedback, bodies, get calls() { return calls; }, get reloads() { return reloads; },
        async submit(index = 0) { await forms[index].submit({ preventDefault() {} }); } };
}
function response(status, body = '', type = 'text/plain', redirected = false) {
    return { status, ok: status >= 200 && status < 300, redirected, headers: { get: () => type }, text: async () => body };
}
(async () => {
    let f = fixture(response(200, '{}', 'application/json'));
    check(!f.evidence.required, 'cash reference optional in presentation');
    f.method.value = '1'; f.method.change(); check(f.evidence.required, 'bank reference required in presentation');
    await f.submit(); check(f.calls === 1 && f.reloads === 1, 'successful JSON result reloads server summary once');
    check(f.forms.every(x => x.button.disabled), 'all payment forms locked during successful navigation');
    f = fixture(response(200), false); await f.submit(); check(f.calls === 0, 'confirmation cancellation prevents submission');
    f = fixture(response(200), true, false); await f.submit(); check(f.calls === 0, 'invalid native form prevents submission');
    f = fixture(response(409, JSON.stringify('<script>domain error</script>'))); await f.submit();
    check(!f.forms[0].button.disabled && f.feedback.textContent === '<script>domain error</script>', 'known rejection unlocks and displays inert text');
    await f.submit(); check(f.bodies.length === 2 && f.bodies.every(x => x.requestKey === 'same-request-key'), 'no client idempotency key replacement on rejection');
    for (const outcome of [new Error('offline'), response(503), response(403), response(400), response(200, '<html>login</html>', 'text/html', true)]) {
        f = fixture(outcome); await f.submit(); await f.submit(1);
        check(f.calls === 1 && f.reloads === 0 && f.forms.every(x => x.button.disabled), 'uncertain/expired/forbidden response locks further writes: ' + (outcome.status ?? 'network'));
    }
    console.log(`PASS: ${checks} focused JavaScript UI assertions; no network or database.`);
})().catch(error => { console.error(error); process.exitCode = 1; });
