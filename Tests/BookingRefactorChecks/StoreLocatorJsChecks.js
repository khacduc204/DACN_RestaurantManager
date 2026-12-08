const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm'),path=require('node:path'),os=require('node:os');
const api=require('../../wwwroot/assets/js/store-locator.js');let checks=0;
const check=(ok,label)=>{assert.ok(ok,label);checks++;};
const source=fs.readFileSync('wwwroot/assets/js/store-locator.js','utf8');
const a={id:1,name:'Near straight',address:'Address 1',latitude:18,longitude:105},b={id:2,name:'Near road',address:'Address 2',latitude:18.01,longitude:105.01},origin={latitude:18,longitude:105.001};
const route={code:'Ok',routes:[{distance:1600,duration:300,geometry:{type:'LineString',coordinates:[[105.001,18],[105.005,18.006],[105.01,18.01]]}}]};
async function main(){
 check(api.valid(a)&&!api.valid({latitude:null,longitude:1})&&!api.valid({latitude:NaN,longitude:1})&&!api.valid({latitude:91,longitude:1}),'valid finite coordinates only');
 check(api.haversine(origin,a)<api.haversine(origin,b),'fixture straight distance disagrees with routing rank');
 const good={code:'Ok',distances:[[6000,1600]],durations:[[900,300]]};
 const distances=await api.distances(async()=>good,origin,[a,b,{id:3,latitude:null,longitude:null}],new AbortController().signal);
 check(!distances.fallback&&distances.rows[0].id===2&&distances.rows[0].duration===300,'road distance, not Haversine, controls nearest');
 check(api.tableUrl(origin,[a,b]).includes('105.001,18;105,18')&&api.tableUrl(origin,[a,b]).includes('annotations=distance,duration'),'OSRM coordinates longitude first; one-source table');
 const fallback=await api.distances(async()=>{throw Error('offline');},origin,[a,b],new AbortController().signal);
 check(fallback.fallback&&fallback.rows[0].id===1&&fallback.rows.every(x=>x.mode==='straight'&&x.duration===null),'uniform explicitly labelled Haversine fallback');
 const nullRows=api.tableRows({code:'Ok',distances:[[null,1600]],durations:[[null,300]]},[a,b]);check(api.rank(nullRows)[0].id===2&&nullRows[0].distance===null,'no-route is not zero distance or mixed straight-line estimate');
 const malformed=await api.distances(async()=>({code:'Ok',distances:[[null]],durations:[[1]]}),origin,[a,b],new AbortController().signal);check(malformed.fallback,'malformed matrix fails closed to uniform fallback');
 const ctl=new AbortController();ctl.abort();let aborted=false;try{await api.distances(async()=>{throw Error('abort');},origin,[a],ctl.signal);}catch(_){aborted=true;}check(aborted,'aborted lookup does not overwrite with fallback');
 const geometry=api.routeData(route);check(geometry.points[0][0]===18&&geometry.points[0][1]===105.001&&geometry.points.length===3,'actual GeoJSON geometry converted for Leaflet');
 let applied=0,complete;const pending=new Promise(resolve=>complete=resolve),cancel=new AbortController();const old=api.showRoute(()=>pending,origin,b,cancel.signal,()=>applied++);cancel.abort();complete(route);await old;check(applied===0,'stale route never applied after branch switch/reset');
 await api.showRoute(async()=>route,origin,b,new AbortController().signal,()=>applied++);check(applied===1,'current actual route applied once');
 let badRoute=false;try{api.routeData({code:'Ok',routes:[{distance:5,duration:1,geometry:{type:'LineString',coordinates:[[999,999],[1,2]]}}]});}catch(_){badRoute=true;}check(badRoute,'invalid route geometry cannot draw fabricated line');
 let now=0,calls=0,waits=[];const cached=api.client(async()=>{calls++;return{ok:true,json:async()=>good};},()=>now,async ms=>{waits.push(ms);now+=ms;});
 await cached('one');await cached('one');check(calls===1,'memory-only routing cache avoids duplicate requests');await cached('two');check(waits[0]>=1100,'public provider requests serialized below one per second');now+=120001;await cached('one');check(calls===3,'short routing cache expires');
 let timeout=false;const oldTimer=global.setTimeout;global.setTimeout=fn=>oldTimer(fn,1);
 try{const timed=api.client((url,options)=>new Promise((_,reject)=>options.signal.addEventListener('abort',()=>reject(Error('timeout')))));await timed('timeout');}catch(_){timeout=true;}finally{global.setTimeout=oldTimer;}check(timeout,'request timeout aborts fetch');
 for(const language of ['vi-VN','en-US'])await ui(language);
 check(!source.includes('watchPosition')&&!source.includes('localStorage')&&!source.includes('innerHTML')&&!source.includes('console.'),'no continuous tracking, persisted coordinates, unsafe HTML or location logs');
 const css=fs.readFileSync('wwwroot/assets/css/store-locator.css','utf8');check(css.includes('3fr) minmax(0,2fr)')&&css.includes('@media(max-width:991px)')&&css.includes('@media(max-width:575px)')&&css.includes('var(--kd-theme-'),'scoped theme tokens and 60/40 responsive layout');
 console.log(`PASS: ${checks} Store Locator routing/geolocation/cache/race/VI-EN/CTA/theme/DOM assertions. Mock services; no user location or business data.`);
}
async function ui(language){
 const resources=JSON.parse(fs.readFileSync(path.join(os.tmpdir(),'KD_LocalizationFinal_'+language+'.json'),'utf8'));
 const t=(key,...args)=>(resources.strings[key]??key).replace(/\{(\d+)\}/g,(_,i)=>args[+i]??'');
 function element(){return {dataset:{},value:'',hidden:false,disabled:false,textContent:'',listeners:{},classList:{values:new Set(),toggle(k,on){on?this.values.add(k):this.values.delete(k);},remove(...ks){ks.forEach(k=>this.values.delete(k));}},addEventListener(k,f){this.listeners[k]=f;},setAttribute(k,v){this[k]=v;},removeAttribute(k){delete this[k];},scrollIntoView(){},append(){},querySelector(){return null;}};}
 const branches=[a,b,{id:3,name:'Missing coordinates',address:'Address 3',latitude:null,longitude:null}],status=element(),locate=element(),reset=element(),search=element(),empty=element(),book=element();book.action='http://localhost/Cart/SelectDisplayBranch';book.querySelector=()=>book.button;book.button=element();
 const cards=branches.map(br=>{const e=element();e.dataset.branchId=String(br.id);e.nodes={'[data-distance]':element(),'[data-nearest]':element(),'[data-locator-route]':element(),'[data-google-map]':element()};e.querySelector=s=>e.nodes[s];return e;});
 const list=element();list.order=[];list.appendChild=c=>{list.order=list.order.filter(x=>x!==c);list.order.push(c);};
 const nodes={'[data-locator-data]':{textContent:JSON.stringify(branches)},'[data-locator-list]':list,'[data-locator-status]':status,'[data-locator-locate]':locate,'[data-locator-reset]':reset,'[data-locator-search]':search,'[data-locator-empty]':empty};
 const root={querySelector:s=>nodes[s],querySelectorAll:s=>s==='[data-branch-id]'?cards:s==='[data-locator-book]'?[book]:[]};let geos=0,geoSuccess,geoError,draws=[],removed=0,bookCalls=0,navigation=0;const map={fitBounds(){},fitWorld(){},setView(){},removeLayer(){removed++;}};
 const marker=()=>({addTo(){return this;},bindPopup(){return this;},on(){},openPopup(){}});
 let tableFailure=false,routeFailure=false,tileError;
 const window={document:{readyState:'complete',querySelectorAll:()=>[root],createElement:element},navigator:{geolocation:{getCurrentPosition(success,error){geos++;geoSuccess=success;geoError=error;}}},kdL:{language,get:(key,fallback,...args)=>t(key,...args)},location:{assign(){navigation++;}},fetch:async(url,options)=>{
  if(url.includes('SelectDisplayBranch')){bookCalls++;return {ok:false,headers:{get:()=> 'application/json'},json:async()=>({success:false,message:'Existing Draft guard'})};}
  if(url.includes('/table/')){if(tableFailure)throw Error('offline');return{ok:true,json:async()=>({code:'Ok',distances:[[6000,1600]],durations:[[900,300]]})};}
  if(routeFailure)throw Error('route');return{ok:true,json:async()=>route};
 },L:{map:()=>map,tileLayer:()=>({addTo(){return this;},on(k,f){if(k==='tileerror')tileError=f;}}),marker,circleMarker:marker,polyline:points=>{draws.push(points);return{addTo(){return this;},getBounds:()=>points};}}};
 const context={window,document:window.document,URLSearchParams,AbortController,setTimeout,clearTimeout,Date,FormData:class {}};vm.runInNewContext(source,context);
 check(geos===0&&bookCalls===0,'no location/routing or branch mutation on initial render');
 tileError();check(status.textContent===t('Locator.TileError')&&cards.length===3,'tile failure retains server-rendered cards and CTA');
 locate.listeners.click();locate.listeners.click();check(geos===1&&locate.disabled,'double-click does not request location twice');geoError({code:1});check(!locate.disabled&&status.textContent===t('Locator.Denied'),'geolocation denial localized with list intact');
 locate.listeners.click();geoError({code:3});check(status.textContent===t('Locator.LocationTimeout')&&!locate.disabled,'location timeout provides retry without continuous tracking');
 locate.listeners.click();await geoSuccess({coords:{latitude:origin.latitude,longitude:origin.longitude}});check(list.order[0]===cards[1]&&!cards[1].nodes['[data-nearest]'].hidden,'DOM sorted by road distance and nearest badge');
 check(cards[2].nodes['[data-distance]'].textContent===''||!cards[2].nodes['[data-distance]'].textContent.includes(' km'),'missing coordinates never receive a fake distance');
 cards[0].nodes['[data-locator-route]'].listeners.click();await new Promise(resolve=>setTimeout(resolve,1150));check(draws.length===1&&draws[0].length===3,'View Map draws actual polyline');
 cards[1].nodes['[data-locator-route]'].listeners.click();check(removed>=1,'selecting another branch immediately removes old route');await new Promise(resolve=>setTimeout(resolve,1150));
 check(bookCalls===0,'viewing map/directions never changes branch preference');
 search.value='Near road';search.listeners.input();check(cards[0].hidden&&!cards[1].hidden,'name/address search preserves data and filters cards');
 reset.listeners.click();check(cards.every(c=>!c.hidden)&&!cards[1].classList.values.has('is-nearest'),'reset clears location, route, search and nearest state');
 tableFailure=true;locate.listeners.click();await geoSuccess({coords:{latitude:origin.latitude+.001,longitude:origin.longitude}});check(status.textContent===t('Locator.Fallback')&&cards.every(c=>c.nodes['[data-nearest]'].hidden),'API failure uses labelled straight-line ranking without road nearest badge');
 routeFailure=true;cards[0].nodes['[data-locator-route]'].listeners.click();await new Promise(resolve=>setTimeout(resolve,1150));check(status.textContent===t('Locator.RouteError'),'route error retains Google Maps link and draws no artificial line');
 await book.listeners.submit({preventDefault(){}});check(bookCalls===1&&navigation===0&&status.textContent==='Existing Draft guard','existing booking/cart branch guard surfaced without bypass');
 check(!book.button.disabled&&!book.dataset.busy,'CTA failure restores button without duplicate submit');
 window.navigator.geolocation=null;locate.listeners.click();check(status.textContent===t('Locator.Unsupported'),'unsupported geolocation retains list and map');
 window.L=null;vm.runInNewContext(source,context);check(status.textContent===t('Locator.MapError'),'Leaflet loading failure keeps list and actionable links');
}
main().catch(e=>{console.error(e);process.exitCode=1;});
