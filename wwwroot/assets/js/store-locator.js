/* Leaflet/OSRM presentation only. Location stays in page memory, never application logs/session. */
(function (global) {
'use strict';
const endpoint = 'https://routing.openstreetmap.de/routed-car';
const valid = p => Number.isFinite(p?.latitude) && Number.isFinite(p?.longitude) && Math.abs(p.latitude) <= 90 && Math.abs(p.longitude) <= 180;
const coordinate = p => `${p.longitude},${p.latitude}`;
function haversine(a,b) {
 const rad=x=>x*Math.PI/180, dlat=rad(b.latitude-a.latitude),dlon=rad(b.longitude-a.longitude);
 const q=Math.sin(dlat/2)**2+Math.cos(rad(a.latitude))*Math.cos(rad(b.latitude))*Math.sin(dlon/2)**2;
 return 6371000*2*Math.atan2(Math.sqrt(q),Math.sqrt(Math.max(0,1-q)));
}
function tableUrl(origin,branches) { return `${endpoint}/table/v1/driving/${[origin,...branches].map(coordinate).join(';')}?sources=0&destinations=${branches.map((_,i)=>i+1).join(';')}&annotations=distance,duration`; }
function routeUrl(origin,branch) { return `${endpoint}/route/v1/driving/${coordinate(origin)};${coordinate(branch)}?overview=full&geometries=geojson&steps=false`; }
function tableRows(data,branches) {
 if(data?.code!=='Ok'||data.distances?.[0]?.length!==branches.length||data.durations?.[0]?.length!==branches.length) throw Error('table');
 return branches.map((b,i)=> {
  const distance=data.distances[0][i],duration=data.durations[0][i];
  if(distance===null&&duration===null)return {...b,distance:null,duration:null,mode:'road'};
  if(!Number.isFinite(distance)||distance<0||!Number.isFinite(duration)||duration<0)throw Error('table');
  return {...b,distance,duration,mode:'road'};
 });
}
function routeData(data) {
 const r=data?.routes?.[0],points=r?.geometry?.coordinates;
 if(data?.code!=='Ok'||r?.geometry?.type!=='LineString'||!Number.isFinite(r.distance)||r.distance<0||!Number.isFinite(r.duration)||r.duration<0||!Array.isArray(points)||points.length<2||!points.every(p=>Array.isArray(p)&&valid({longitude:p[0],latitude:p[1]})))throw Error('route');
 return {distance:r.distance,duration:r.duration,points:points.map(p=>[p[1],p[0]])};
}
const rank=rows=>[...rows].sort((a,b)=>(a.distance??Infinity)-(b.distance??Infinity)||a.id-b.id);
function client(fetcher=global.fetch.bind(global),now=()=>Date.now(),sleep=ms=>new Promise(resolve=>setTimeout(resolve,ms))) {
 const cache=new Map();let tail=Promise.resolve(),last=-Infinity;
 return function request(url,signal) {
  const run=async()=>{
   if(signal?.aborted)throw Error('abort');
   const hit=cache.get(url);if(hit&&now()-hit.time<120000)return hit.value;
   const wait=Math.max(0,1100-(now()-last));if(wait)await sleep(wait);
   if(signal?.aborted)throw Error('abort');
   const controller=new AbortController(),abort=()=>controller.abort();signal?.addEventListener('abort',abort,{once:true});
   const timer=setTimeout(abort,10000);last=now();
   try {
    const response=await fetcher(url,{signal:controller.signal,credentials:'omit',referrerPolicy:'strict-origin-when-cross-origin'});
    if(!response.ok)throw Error('routing');const value=await response.json();if(value?.code!=='Ok')throw Error('routing');
    if(!signal?.aborted){if(cache.size>=30)cache.delete(cache.keys().next().value);cache.set(url,{time:now(),value});}return value;
   } finally {clearTimeout(timer);signal?.removeEventListener('abort',abort);}
  };
  const result=tail.then(run,run);tail=result.catch(()=>{});return result;
 };
}
async function distances(request,origin,branches,signal) {
 const located=branches.filter(valid);let rows=[];
 try {
  for(let i=0;i<located.length;i+=40){const batch=located.slice(i,i+40);rows.push(...tableRows(await request(tableUrl(origin,batch),signal),batch));}
  return {rows:rank(rows),fallback:false};
 } catch(e) {
  if(signal?.aborted)throw e;
  return {rows:rank(located.map(b=>({...b,distance:haversine(origin,b),duration:null,mode:'straight'}))),fallback:true};
 }
}
async function showRoute(request,origin,branch,signal,apply) {
 const result=routeData(await request(routeUrl(origin,branch),signal));if(!signal.aborted)apply(result);return result;
}
const api={valid,haversine,tableUrl,routeUrl,tableRows,routeData,rank,client,distances,showRoute};
if(typeof module!=='undefined'&&module.exports)module.exports=api;
if(!global.document)return;
function init(root) {
 const $=s=>root.querySelector(s),t=(key,...args)=>global.kdL.get('Locator.'+key,key,...args);
 let branches;try{branches=JSON.parse($('[data-locator-data]').textContent);}catch(_){return;}
 const list=$('[data-locator-list]'),status=$('[data-locator-status]'),locate=$('[data-locator-locate]'),search=$('[data-locator-search]');
 const cards=new Map([...root.querySelectorAll('[data-branch-id]')].map(c=>[Number(c.dataset.branchId),c]));
 const request=client();let map,layer,userMarker,route,position=null,selected=null,generation=0,controller=new AbortController(),busy=false;
 const markers=new Map();
 const say=(key,error=false,...args)=>{status.textContent=t(key,...args);status.dataset.error=String(error);};
 const clearRoute=()=>{if(route&&map)map.removeLayer(route);route=null;};
 const newRequest=()=>{controller.abort();controller=new AbortController();generation++;clearRoute();return {version:generation,signal:controller.signal};};
 const fit=()=>{if(map){const points=branches.filter(valid).map(b=>[b.latitude,b.longitude]);if(position)points.push([position.latitude,position.longitude]);if(points.length)map.fitBounds(points,{padding:[30,30],maxZoom:14});else map.fitWorld();}};
 const google=(b)=>{const query=new URLSearchParams({api:'1',destination:valid(b)?`${b.latitude},${b.longitude}`:`${b.name} ${b.address}`,travelmode:'driving'});if(position)query.set('origin',`${position.latitude},${position.longitude}`);return 'https://www.google.com/maps/dir/?'+query;};
 const updateGoogle=()=>branches.forEach(b=>{const a=cards.get(b.id)?.querySelector('[data-google-map]');if(a)a.href=google(b);});
 const filter=()=>{const normalize=s=>s.normalize('NFD').replace(/[\u0300-\u036f]/g,'').replace(/đ/g,'d').replace(/Đ/g,'D').toLowerCase();const q=normalize(search.value.trim());let count=0;branches.forEach(b=>{const card=cards.get(b.id);card.hidden=!normalize(b.name+' '+b.address).includes(q);if(!card.hidden)count++;});$('[data-locator-empty]').hidden=count!==0;};
 const metric=(d,s,mode)=>`${(d/1000).toLocaleString(global.kdL.language,{maximumFractionDigits:1})} km${s==null?'':` · ${Math.ceil(s/60)} ${t('Minutes')}`} · ${t(mode==='straight'?'Straight':'Driving')}`;
 function renderRows(result) {
  const nearest=result.rows.find(r=>r.distance!==null)?.id;
  result.rows.forEach(b=>{const card=cards.get(b.id);card.querySelector('[data-distance]').textContent=b.distance===null?t('NoRoute'):metric(b.distance,b.duration,b.mode);card.classList.toggle('is-nearest',b.id===nearest);card.querySelector('[data-nearest]').hidden=b.id!==nearest||result.fallback;list.appendChild(card);});
  branches.filter(b=>!valid(b)).forEach(b=>list.appendChild(cards.get(b.id)));filter();
 }
 if(global.L) {
  try {
   map=global.L.map('store-map',{scrollWheelZoom:false});
   layer=global.L.tileLayer('https://tile.openstreetmap.org/{z}/{x}/{y}.png',{maxZoom:19,attribution:'&copy; <a href="https://www.openstreetmap.org/copyright">OpenStreetMap</a> contributors'}).addTo(map);
   let tileWarning=false;layer.on('tileerror',()=>{if(!tileWarning){tileWarning=true;say('TileError',true);}});
   branches.filter(valid).forEach(b=>{
    const popup=document.createElement('div'),name=document.createElement('strong'),address=document.createElement('span');name.textContent=b.name;address.textContent=b.address;popup.append(name,address);
    const button=document.createElement('button');button.type='button';button.className='btn btn-outline-secondary';button.textContent=t('ViewMap');button.addEventListener('click',()=>select(b));popup.append(button);
    const marker=global.L.marker([b.latitude,b.longitude],{title:b.name}).addTo(map).bindPopup(popup);marker.on('click',()=>select(b));markers.set(b.id,marker);
   });fit();
  } catch(_){map=null;say('MapError',true);}
 } else say('MapError',true);
 function select(b) {
  const active=newRequest();selected=b.id;
  branches.forEach(x=>cards.get(x.id).classList.toggle('is-selected',x.id===b.id));
  if(map&&valid(b)){map.setView([b.latitude,b.longitude],14);markers.get(b.id)?.openPopup();}
  if(!position){say('NeedLocation');return;}
  say('Routing');
  showRoute(request,position,b,active.signal,result=>{
   if(active.version!==generation||selected!==b.id)return;
   if(map){route=global.L.polyline(result.points,{color:'#b48a42',weight:5}).addTo(map);map.fitBounds(route.getBounds(),{padding:[30,30]});}
   say('RouteReady',false,b.name,metric(result.distance,result.duration,'road'));
  }).catch(()=>{if(active.version===generation&&!active.signal.aborted)say('RouteError',true);});
 }
 branches.forEach(b=>cards.get(b.id).querySelector('[data-locator-route]')?.addEventListener('click',()=>select(b)));
 locate.addEventListener('click',()=>{
  if(busy)return;
  if(!global.navigator.geolocation){say('Unsupported',true);return;}
  const active=newRequest();busy=true;locate.disabled=true;locate.setAttribute('aria-busy','true');say('Locating');
  const done=()=>{busy=false;locate.disabled=false;locate.removeAttribute('aria-busy');};
  global.navigator.geolocation.getCurrentPosition(async p=>{
   try {
    if(active.version!==generation)return;
    position={latitude:p.coords.latitude,longitude:p.coords.longitude};if(!valid(position)){say('LocationError',true);return;}
    if(map){if(userMarker)map.removeLayer(userMarker);userMarker=global.L.circleMarker([position.latitude,position.longitude],{radius:8,color:'#2574b0',fillOpacity:1}).addTo(map).bindPopup(t('YourLocation'));fit();}
    updateGoogle();say('Measuring');const result=await distances(request,position,branches,active.signal);
    if(active.version===generation){renderRows(result);say(result.rows.length===0?'NoCoordinates':result.fallback?'Fallback':'Measured',result.fallback);}
   } catch(_){if(active.version===generation)say('LocationError',true);}finally{done();}
  },e=>{if(active.version===generation)say(e.code===1?'Denied':e.code===3?'LocationTimeout':'LocationError',true);done();},{enableHighAccuracy:false,timeout:12000,maximumAge:60000});
 });
 $('[data-locator-reset]').addEventListener('click',()=>{
  newRequest();selected=null;position=null;search.value='';if(userMarker&&map)map.removeLayer(userMarker);userMarker=null;
  branches.forEach(b=>{const c=cards.get(b.id);list.appendChild(c);c.classList.remove('is-selected','is-nearest');c.querySelector('[data-nearest]').hidden=true;c.querySelector('[data-distance]').textContent=t(valid(b)?'DistancePending':'CoordinatesMissing');});filter();updateGoogle();fit();say('Ready');
 });
 search.addEventListener('input',filter);
 root.querySelectorAll('[data-locator-book]').forEach(form=>form.addEventListener('submit',async e=>{
  e.preventDefault();if(form.dataset.busy)return;form.dataset.busy='true';const button=form.querySelector('button');button.disabled=true;
  try{const response=await global.fetch(form.action,{method:'POST',body:new FormData(form),credentials:'same-origin',headers:{Accept:'application/json'}});if(!response.headers.get('content-type')?.includes('application/json'))throw Error('branch');const result=await response.json();if(!response.ok||!result.success){status.textContent=result.message||t('BookingError');status.dataset.error='true';status.scrollIntoView({block:'nearest'});return;}global.location.assign('/Cart');}
  catch(_){say('BookingError',true);}finally{delete form.dataset.busy;button.disabled=false;}
 }));
 filter();if(branches.length===0)say('Empty');else if(!branches.some(valid))say('NoCoordinates');
}
const start=()=>global.document.querySelectorAll('[data-store-locator]').forEach(init);
if(global.document.readyState==='loading')global.document.addEventListener('DOMContentLoaded',start);else start();
})(typeof window==='undefined'?globalThis:window);
