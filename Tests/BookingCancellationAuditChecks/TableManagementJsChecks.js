'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const { formPayload } = require('../../wwwroot/admin/assets/js/booking-tables.js');
let checks = 0;
class Fields {
    constructor() { this.data = new Map([['IsActive', 'false'], ['AreaId', '12'], ['__RequestVerificationToken', 'fixture']]); }
    set(k, v) { this.data.set(k, v); }
    get(k) { return this.data.get(k); }
}
for (const checked of [true, false]) {
    const payload = formPayload({ querySelector: () => ({ checked }) }, Fields);
    assert.equal(payload.get('IsActive'), String(checked)); checks++;
    assert.equal(payload.get('AreaId'), '12'); checks++;
    assert.equal(payload.get('__RequestVerificationToken'), 'fixture'); checks++;
}
const payload = formPayload({ querySelector: () => null }, Fields);
assert.equal(payload.get('IsActive'), 'false'); checks++;
const css = fs.readFileSync('wwwroot/assets/css/store-locator.css', 'utf8');
assert.match(css, /\.kd-customer\.kd-inner-page \.kd-locator\{padding-top:calc\(var\(--kd-header-height,124px\)/); checks++;
assert.match(css, /\.kd-locator \.kd-locator-map-panel\{top:calc\(var\(--kd-header-height,124px\)/); checks++;
assert.match(css, /@media\(max-width:991px\)\{\.kd-locator \.kd-locator-map-panel\{position:static\}/); checks++;
console.log(`PASS: ${checks} table payload and locator responsive/header CSS checks; no browser verification claimed.`);
