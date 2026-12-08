// Own temporary Chrome profile and synthetic, GET-only, InMemory ASP.NET host.
// Never uses a real browser profile, credentials, production URL or SQL connection.
const fs=require('node:fs'),path=require('node:path'),{spawn}=require('node:child_process');
const assert=require('node:assert/strict');
const base=new URL(process.argv[2]);assert.equal(base.hostname,'127.0.0.1');
assert.notEqual(base.port,'5123','never production');const folder=path.resolve('Tests/StatisticsChecks/obj/browser-review');fs.mkdirSync(folder,{recursive:true});
const profile=path.resolve('Tests/StatisticsChecks/obj/chrome-profile-'+Date.now());fs.mkdirSync(profile,{recursive:true});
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
  await command('Network.setExtraHTTPHeaders',{headers:{'X-Fixture-User':'11'}});
  const results=[];
  for(const width of [1440,768,390]){
    await command('Emulation.setDeviceMetricsOverride',{width,height:1000,deviceScaleFactor:1,mobile:width<500});
    await command('Page.navigate',{url:new URL('/Admin/Home?range=custom&startDate=2026-11-25&endDate=2026-11-25&branchId=1&compare=true',base).href});
    for(let wait=0;wait<30;wait++){
      await delay(200);
      const ready=await command('Runtime.evaluate',{expression:"document.readyState==='complete' && typeof Chart!=='undefined' && Object.keys(Chart.instances||{}).length===3",returnByValue:true});
      if(ready.result.value) break;
    }
    const result=await command('Runtime.evaluate',{expression:`JSON.stringify({width:innerWidth,scroll:document.documentElement.scrollWidth,text:document.body.innerText,charts:Chart.instances?Object.keys(Chart.instances).length:0,kpis:document.querySelectorAll('.statistics-kpi').length})`,returnByValue:true});
    const dom=JSON.parse(result.result.value);
    assert.ok(dom.text.includes('Báo cáo kinh doanh') && dom.text.includes('Độ đầy đủ dữ liệu giá vốn'),'real report rendered with cost quality state');
    const png=await command('Page.captureScreenshot',{format:'png',captureBeyondViewport:false});
    fs.writeFileSync(path.join(folder,'report-'+width+'.png'),Buffer.from(png.data,'base64'));
    assert.equal(dom.kpis,6,'six report KPIs');assert.equal(dom.charts,3,'three real charts; '+JSON.stringify({errors,network}));
    assert.ok(dom.scroll<=dom.width+2,'no document overflow '+width+' '+dom.scroll);
    results.push({width,scroll:dom.scroll,charts:dom.charts});
  }
  assert.equal(errors.length,0,'no JavaScript errors: '+errors.join(' | '));
  assert.equal(network.length,0,'no local network errors: '+JSON.stringify(network));
  console.log('PASS: report Chrome 1440/768/390, 6 KPIs, 3 charts, no overflow/JS/network errors; isolated memory-only fixture.');
})().catch(e=>{console.error(e);process.exitCode=1;}).finally(async()=>{try{if(socket?.readyState===1)await command('Browser.close');}catch{}socket?.close();if(!chrome.killed)chrome.kill();});
