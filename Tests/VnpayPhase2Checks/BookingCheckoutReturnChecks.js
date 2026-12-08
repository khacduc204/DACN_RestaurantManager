const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
let checks=0;const check=ok=>{assert.ok(ok);checks++;};
function setup(persisted,type) {
 const events={},listeners={};let submits=0,reloads=0,selected=false;
 const button={disabled:false},status={textContent:''};
 const form={addEventListener:(k,f)=>events[k]=f,reportValidity:()=>true,querySelector:selector=>selector.includes(':checked')?(selected?{value:'VNPAY'}:null):status,querySelectorAll:()=>[button]};
 const document={querySelectorAll:()=>[form]};
 const window={addEventListener:(k,f)=>listeners[k]=f,performance:{getEntriesByType:()=>[{type}]},location:{reload:()=>reloads++}};
 vm.runInNewContext(fs.readFileSync('wwwroot/assets/js/booking-checkout.js','utf8'),{window,document});
 let prevented=false;events.submit({preventDefault:()=>prevented=true});check(prevented&&!button.disabled); // No auto-selection or auto-submit.
 selected=true;events.submit({preventDefault:()=>submits++});check(button.disabled);
 events.submit({preventDefault:()=>submits++});check(submits===1); // Second submission blocked.
 listeners.pageshow({persisted});check(reloads===((persisted||type==='back_forward')?1:0));
 check(!status.textContent.includes('thành công'));
}
setup(true,'navigate');setup(false,'back_forward');setup(false,'navigate');
for(const delivery of [false,true]) {
 let replaced=null,handler;
 const window={addEventListener:(n,f)=>handler=f,performance:{getEntriesByType:()=>[{type:'back_forward'}]},location:{replace:u=>replaced=u}};
 const document={querySelector:()=>delivery?null:{href:'/Cart/BookingCheckout?id=42'},getElementById:()=>null};
 vm.runInNewContext(fs.readFileSync('wwwroot/assets/js/vnpay-payment.js','utf8'),{window,document});handler({persisted:true});
 check(replaced===(delivery?null:'/Cart/BookingCheckout?id=42'));
}
const checkout=fs.readFileSync('Views/Cart/Checkout.cshtml','utf8');
const methodCode=checkout.slice(checkout.indexOf('const updatePointsMethod ='),checkout.indexOf("document.querySelectorAll('#paymentForm input",checkout.indexOf('const updatePointsMethod ='))).replace('@Json.Serialize(pointsSnapshotLocked)','true');
let selected=null,recalculations=0;const pointsInput={value:'50',defaultValue:'50',disabled:false};
const scope={document:{querySelector:()=>selected},pointsInput,recalc:()=>recalculations++};
vm.runInNewContext(methodCode+';updatePointsMethod();',scope);check(pointsInput.value==='50'&&pointsInput.disabled);
selected={value:'VNPAY'};vm.runInNewContext(methodCode+';updatePointsMethod();',{...scope,document:{querySelector:()=>selected}});check(pointsInput.value==='50'&&!pointsInput.disabled);
check(!checkout.match(/<input\b[^>]*name="paymentMethod"[^>]*\bchecked\b/));
check(!fs.readFileSync('wwwroot/assets/js/booking-checkout.js','utf8').includes('requestSubmit'));
console.log(`PASS: ${checks} Booking Checkout browser-Back/duplicate-submit/no-auto-selection/points-preservation JS assertions. DOM doubles; no provider.`);
