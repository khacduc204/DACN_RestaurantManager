// Own temporary Chrome profile and synthetic, GET-only, InMemory ASP.NET host.
// Never uses a real browser profile, credentials, production URL or SQL connection.
const fs=require('node:fs'),path=require('node:path'),{spawn}=require('node:child_process');
const assert=require('node:assert/strict');
const base=new URL(process.argv[2]);assert.equal(base.hostname,'127.0.0.1');
const folder=path.resolve('docs/booking-browser-fixture');fs.mkdirSync(folder,{recursive:true});
const profile=path.resolve('Tests/BookingRefactorChecks/obj/chrome-profile-'+Date.now());fs.mkdirSync(profile,{recursive:true});
const chrome=spawn('C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe',[
  '--headless=new','--disable-gpu','--disable-background-networking','--disable-extensions','--no-first-run','--no-default-browser-check',
  '--remote-debugging-port=0','--remote-allow-origins=*','--user-data-dir='+profile,'about:blank'
],{windowsHide:true,stdio:'ignore'});
const delay=ms=>new Promise(r=>setTimeout(r,ms));
let socket;const pending=new Map();let sequence=0;const errors=[];const network=[];
async function command(method,params={}){const id=++sequence;return new Promise((resolve,reject)=>{pending.set(id,{resolve,reject});socket.send(JSON.stringify({id,method,params}));setTimeout(()=>{if(pending.has(id)){pending.delete(id);reject(new Error('CDP timeout '+method));}},90000).unref();});}
(async()=>{
  const activeFile=path.join(profile,'DevToolsActivePort');for(let i=0;i<100&&!fs.existsSync(activeFile);i++)await delay(100);
  assert.ok(fs.existsSync(activeFile),'owned headless browser starts');const port=fs.readFileSync(activeFile,'utf8').split(/\r?\n/)[0];
  const pages=await(await fetch('http://127.0.0.1:'+port+'/json/list')).json();socket=new WebSocket(pages.find(p=>p.type==='page').webSocketDebuggerUrl);
  await new Promise((resolve,reject)=>{socket.onopen=resolve;socket.onerror=reject;});
  socket.onmessage=event=>{const msg=JSON.parse(event.data);if(msg.id&&pending.has(msg.id)){const p=pending.get(msg.id);pending.delete(msg.id);msg.error?p.reject(new Error(JSON.stringify(msg.error))):p.resolve(msg.result);}
    if(msg.method==='Runtime.exceptionThrown')errors.push(msg.params.exceptionDetails.text+' '+(msg.params.exceptionDetails.exception?.description||''));
    if(msg.method==='Runtime.consoleAPICalled'&&msg.params.type==='error')errors.push(msg.params.args.map(a=>a.value||a.description).join(' '));
    if(msg.method==='Network.responseReceived'&&msg.params.response.url.startsWith(base.origin)&&msg.params.response.status>=400)network.push({url:msg.params.response.url,status:msg.params.response.status});};
  await command('Page.enable');await command('Runtime.enable');await command('Network.enable');
  const results=[];
  const routes=[['management','/Admin/Bookings'],['no-order','/Admin/Bookings/Details/2'],['multiple-orders','/Admin/Bookings/Details/3'],
    ['serving-empty','/Admin/Bookings/CurrentOrder?bookingId=2'],['invoices','/Admin/Book/History'],['invoice-paid','/Admin/Bookings/Invoice?bookingId=3&orderId=100'],
    ['customer-history','/Reservations'],['customer-details','/Reservations/Details/3'],['reservation-form','/Cart'],
    ['counter','/Admin/Bookings/Counter'],['payment-desk','/Admin/PaymentDesk?orderId=101'],['promotion','/Admin/Promotion'],['promotion-detail','/Admin/Promotion/Details/1'],['promotion-form','/Admin/Promotion/Edit/1'],['current-order-items','/Admin/Bookings/CurrentOrder?bookingId=3&orderId=101']];
  for(const width of [1440,768,390]){
    await command('Emulation.setDeviceMetricsOverride',{width,height:1000,deviceScaleFactor:1,mobile:width<500});
    for(const [name,route]of routes){
      const beforeErrors=errors.length;const beforeNetwork=network.length;
      await command('Page.navigate',{url:new URL(route,base).href});await delay(450);
      const state=await command('Runtime.evaluate',{expression:'JSON.stringify({title:document.title,width:innerWidth,scroll:document.documentElement.scrollWidth,text:document.body.innerText,ready:document.readyState})',returnByValue:true});
      const dom=JSON.parse(state.result.value);assert.ok(!/Invalid object name|An unhandled exception|ExceptionHandler/.test(dom.text),name+' no runtime page error');
      assert.ok(dom.scroll<=dom.width+2,name+' no document horizontal overflow at '+width+' ('+dom.scroll+'/'+dom.width+')');
      assert.equal(errors.length,beforeErrors,name+' no JavaScript errors');assert.equal(network.length,beforeNetwork,name+' no local HTTP errors');
      if(name==='multiple-orders')assert.ok(dom.text.includes('Order riêng biệt')||dom.text.includes('ORDER RIÊNG BIỆT'));
      if(name==='no-order')assert.ok(dom.text.includes('Chưa đặt món'));
      if(name==='payment-desk') {
        await command('Runtime.evaluate',{expression:`(() => { const f=document.querySelector('form[data-payment-confirm]'); f.querySelector('[name=atm]').value='100000'; f.requestSubmit(); })()`});
        await delay(400);
        const confirmState=await command('Runtime.evaluate',{expression:`JSON.stringify({visible:document.getElementById('paymentDeskConfirm').classList.contains('show'),busy:document.querySelector('form[data-payment-confirm]').dataset.submitting||null})`,returnByValue:true});
        assert.deepEqual(JSON.parse(confirmState.result.value),{visible:true,busy:null},'confirmation precedes any submit');
        await command('Runtime.evaluate',{expression:`document.querySelector('#paymentDeskConfirm [data-bs-dismiss="modal"]').click()`});await delay(400);
      }
      if(name==='invoice-paid'){
        assert.ok(dom.text.includes('#INV-100')&&dom.text.includes('Booking #3'),'invoice identifier uses exact Order, not Booking');
        if(width===1440){const pdf=await command('Page.printToPDF',{printBackground:true,preferCSSPageSize:true});const bytes=Buffer.from(pdf.data,'base64');assert.ok(bytes.length>1000,'browser print produces nonempty PDF');fs.writeFileSync(path.join(folder,'invoice-order100.pdf'),bytes);}
      }
      if(name==='reservation-form'){
        const options=await command('Runtime.evaluate',{expression:'document.querySelectorAll("#customerBookingTimes option").length',returnByValue:true});assert.equal(options.result.value,29,'browser has all 29 time options');
        await command('Runtime.evaluate',{expression:'document.querySelector("#booking-form [name=TimeSlot]").value="";document.querySelector("#booking-form [name=TimeSlot]").focus()'});
        await command('Input.insertText',{text:'18:30'});
        const typed=await command('Runtime.evaluate',{expression:'document.querySelector("#booking-form [name=TimeSlot]").value',returnByValue:true});assert.equal(typed.result.value,'18:30','real keyboard insertion preserves exact minutes');
        const invalid=await command('Runtime.evaluate',{expression:'document.querySelector("#booking-form [name=TimeSlot]").value="18:15";document.querySelector("#booking-form [name=TimeSlot]").checkValidity()',returnByValue:true});assert.equal(invalid.result.value,false,'browser rejects off-step minutes');
        await command('Runtime.evaluate',{expression:'document.querySelector("#booking-form [name=TimeSlot]").value="18:30";document.querySelector("#booking-form [name=TimeSlot]").dispatchEvent(new Event("input",{bubbles:true}))'});
      }
      const screenshot=await command('Page.captureScreenshot',{format:'png',captureBeyondViewport:false});fs.writeFileSync(path.join(folder,name+'-'+width+'.png'),Buffer.from(screenshot.data,'base64'));
      results.push({route,width,title:dom.title,scrollWidth:dom.scroll,javaScriptErrors:errors.slice(beforeErrors),httpErrors:network.slice(beforeNetwork),screenshot:name+'-'+width+'.png'});
    }
  }
  fs.writeFileSync(path.join(folder,'results.json'),JSON.stringify({mode:'ISOLATED FIXTURE ONLY — NOT PRODUCTION ACCEPTANCE',realCredentials:false,productionAccess:false,results},null,2));
  console.log('PASS: '+results.length+' real headless Chrome page/viewport checks; synthetic fixture only, screenshots saved.');
})().catch(e=>{console.error(e);process.exitCode=1;}).finally(async()=>{try{if(socket?.readyState===1)await command('Browser.close');}catch{}socket?.close();if(!chrome.killed)chrome.kill();});
