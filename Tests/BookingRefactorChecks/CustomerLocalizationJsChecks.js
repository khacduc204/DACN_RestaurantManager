const fs = require('node:fs'), vm = require('node:vm'), assert = require('node:assert/strict'), os = require('node:os'), path = require('node:path');
let checks = 0; const check = ok => { assert.ok(ok); checks++; };
// Generated from the current compiled resources by --checkout-localization, not a stale rendered page.
const data = JSON.parse(fs.readFileSync(path.join(os.tmpdir(), 'KD_LocalizationFinal_en-US.json'), 'utf8'));
const handlers = {}, events = {}, form = { addEventListener: (k, f) => handlers[k] = f };
let dirty = false, agreed = false, businessSubmits = 0;
const document = {
    readyState: 'complete', getElementById: () => ({ textContent: JSON.stringify(data) }),
    addEventListener: (k, f) => events[k] = f, querySelectorAll: () => [form], querySelector: () => null,
    dispatchEvent: () => { businessSubmits++; return true; }
};
const window = {};
vm.runInNewContext(fs.readFileSync('wwwroot/assets/js/customer-localization.js', 'utf8'), { document, window, Event, confirm: () => agreed, alert() {} });
check(window.kdL.language === 'en-US');
check(window.kdL.message('Đang tải thời tiết') === 'Loading weather');
check(window.kdL.message('Combo chỉ có tên trong database') === 'Combo chỉ có tên trong database');
check(window.kdL.get('Reservation.Guests', '', 6) === '6 guests');
check(window.kdL.get('missing', 'Dự phòng') === 'Dự phòng');
check(Object.isFrozen(window.kdL));
check(window.kdL.message('<script>alert(1)</script>') === '<script>alert(1)</script>');
let cancelled = false;
events.input({ target: { closest: () => ({}) } });
handlers.submit({ preventDefault: () => cancelled = true });
check(cancelled && businessSubmits === 0);
agreed = true; cancelled = false; handlers.submit({ preventDefault: () => cancelled = true });
check(!cancelled && businessSubmits === 1); // Only a UI state event, never a business form submit.
document.querySelector = () => ({}); cancelled = false; handlers.submit({ preventDefault: () => cancelled = true });
check(cancelled && businessSubmits === 1);
const broken = {};
vm.runInNewContext(fs.readFileSync('wwwroot/assets/js/customer-localization.js', 'utf8'), { window: broken, document: { ...document, getElementById: () => ({ textContent: '{bad' }) }, Event, confirm: () => true, alert() {} });
check(broken.kdL.language === 'vi-VN' && broken.kdL.message('Dự phòng') === 'Dự phòng');
const ai = fs.readFileSync('wwwroot/assets/js/ai-chat.js', 'utf8');
check(ai.includes('kd-language-changing') && ai.includes('rows.some(c => c.id === uiRestore.id)') && ai.includes('await loadHistory(id)'));
check(!ai.includes('innerHTML') && ai.includes('textContent'));
console.log(`PASS: ${checks} localization JS resource/fallback/escaping/unsaved-form/busy/state assertions. No network or business writes.`);

for (const language of ['vi-VN', 'en-US']) {
 const strings=JSON.parse(fs.readFileSync(path.join(os.tmpdir(),'KD_LocalizationFinal_'+language+'.json'),'utf8'));
 const listeners={},doc={readyState:'complete',documentElement:{dataset:{}},getElementById:()=>({textContent:JSON.stringify(strings)}),addEventListener:(type,fn)=>{(listeners[type]??=[]).push(fn);},querySelectorAll:()=>[],querySelector:()=>null};
 const win={};const source=fs.readFileSync('wwwroot/assets/js/customer-localization.js','utf8');
 vm.runInNewContext(source,{document:doc,window:win,Event,WeakMap});
 const eventCount=listeners.invalid.length;
 vm.runInNewContext(source,{document:doc,window:win,Event,WeakMap});
 check(listeners.invalid.length===eventCount); // One delegated validation handler, even on duplicate inclusion.
 function field(name,type='text',tagName='INPUT') {
  let custom='';const native={valid:false,valueMissing:true};
  return {name,type,tagName,min:'1',max:'100',maxLength:100,labels:[],native,get validity(){return {...this.native,customError:!!custom,valid:!custom&&!!this.native.valid};},get validationMessage(){return custom||'Browser-language message';},setCustomValidity:v=>custom=v};
 }
 const validate=f=>listeners.invalid[0]({target:f});
 for(const name of ['Form.BranchId','FullName','Form.RecipientName','PhoneNumber','Email','Form.Address','BookingDate','TimeSlot','NumberGuests','Form.ScheduledLocal','paymentMethod']) {
  const f=field(name,'text',name.includes('Branch')?'SELECT':'INPUT');validate(f);
  check(f.validationMessage.startsWith(language==='en-US'?'Please':'Vui lòng'));
  check(!f.validationMessage.includes('Browser-language'));
  listeners.input[0]({target:f});check(f.validationMessage==='Browser-language message');
 }
 const email=field('Email','email');email.native={valid:false,typeMismatch:true};validate(email);check(email.validationMessage===strings.strings['Validation.Email']);
 const count=field('NumberGuests','number');count.native={valid:false,rangeOverflow:true};validate(count);check(count.validationMessage.includes('100')&&count.validationMessage.includes(strings.strings['Field.Guests']));
 const clock=field('TimeSlot');clock.setCustomValidity('Không thể đặt bàn trong quá khứ (giờ Việt Nam).');validate(clock);check(clock.validationMessage===strings.strings['Validation.BookingPast']);
 listeners.input[0]({target:clock});check(clock.validationMessage===strings.strings['Validation.BookingPast']); // Business guard is not cleared by presentation.
 const first='Combo Mua 3 tặng 1 chỉ áp dụng khi ăn tại nhà hàng, không hỗ trợ giao hàng.';
 const second='Combo COMBO Ưu đãi mua hạnh phúc chỉ áp dụng cho đơn giao hàng.';
 const warning=win.kdL.message(first+' '+second);
 check(warning.includes('Mua 3 tặng 1')&&warning.includes('COMBO Ưu đãi mua hạnh phúc'));
 check(language==='vi-VN'?warning===first+' '+second:warning.includes('dine-in only')&&warning.includes('delivery orders only'));
 check(win.kdL.message('Product <script>')==='Product <script>');
 check(win.kdL.message('Đã thêm vào giỏ hàng')===strings.strings[ strings.aliases['Đã thêm vào giỏ hàng'] ]);
}
console.log(`PASS: ${checks} total localization/native-validation/template/duplicate-handler/domain-guard JS assertions. DOM doubles; no network.`);
