// Execute the actual external filter script with a minimal DOM; no browser, network or database.
const fs = require('node:fs');
const vm = require('node:vm');
const assert = require('node:assert/strict');
const view = fs.readFileSync('Areas/Admin/Views/Bookings/History.cshtml', 'utf8');
const match = view.includes('booking-history.js') ? [null, fs.readFileSync('wwwroot/admin/assets/js/booking-history.js', 'utf8')] : null;
let checks = 0;
function check(value, label) { assert.ok(value, label); checks++; }
check(!!match, 'actual History script found');
for (const modern of [true, false]) {
  const handlers = [];
  let submitted = 0;
  const form = {
    querySelectorAll(selector) {
      check(selector === '[data-history-submit]', 'only GET filter inputs selected');
      return ['branchId', 'date', 'pageSize'].map(name => ({ addEventListener(event, handler) {
        check(event === 'change', 'change registration for ' + name);
        handlers.push({ name, handler });
      } }));
    },
    submit() { check(!modern, 'fallback only without requestSubmit'); submitted++; }
  };
  if (modern) form.requestSubmit = () => { submitted++; };
  vm.runInNewContext(match[1], { document: { getElementById(id) {
    check(id === 'bookingHistoryFilters', 'correct GET form used'); return form;
  } } });
  check(handlers.length === 3, 'branch/date/page size handlers attached');
  handlers.forEach(({ name, handler }, i) => { handler(); check(submitted === i + 1, name + ' submits again'); });
}
vm.runInNewContext(match[1], { document: { getElementById() { return null; } } });
checks++;
console.log(`PASS: ${checks} History JavaScript filter checks; isolated DOM, no network/database.`);
