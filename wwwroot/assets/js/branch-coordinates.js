/* Only Admin Branch Create/Edit; monetary/date binding and global validators remain unchanged. */
(function(global){
 'use strict';
 function parse(value,max) {
  const raw=String(value??'').trim();if(!raw)return {empty:true,valid:true,value:null};
  const number=Number(raw.replace(',','.'));
  return {empty:false,valid:/^[+-]?\d+(?:[.,]\d+)?$/.test(raw)&&Number.isFinite(number)&&Math.abs(number)<=max,value:number};
 }
 function errors(latitude,longitude) {
  const lat=parse(latitude,90),lon=parse(longitude,180),pair='Nhập đủ Latitude và Longitude hoặc để trống cả hai.';
  return [!lat.valid?'Latitude phải là số hữu hạn từ -90 đến 90.':lat.empty!==lon.empty?pair:'',!lon.valid?'Longitude phải là số hữu hạn từ -180 đến 180.':lat.empty!==lon.empty?pair:''];
 }
 if(typeof module!=='undefined'&&module.exports)module.exports={parse,errors};
 if(!global.document)return;
 global.document.querySelectorAll('[data-branch-coordinates]').forEach(group=>{
  if(group.dataset.bound)return;group.dataset.bound='true';
  const lat=group.querySelector('[data-branch-coordinate="latitude"]'),lon=group.querySelector('[data-branch-coordinate="longitude"]');
  const fields=[lat,lon],form=group.closest('form');
  const validate=()=>{const messages=errors(lat.value,lon.value);fields.forEach((field,i)=>field.setCustomValidity(messages[i]));return messages.every(m=>!m);};
  fields.forEach(field=>field.addEventListener('input',validate));
  form.addEventListener('submit',event=>{if(!validate()){event.preventDefault();event.stopImmediatePropagation();form.reportValidity();}},true);
  if(global.jQuery?.validator) {
   const $=global.jQuery;
   // Run after the existing unobtrusive ready callback has created the form validator.
   $(function(){
    $.validator.addMethod('branchcoordinate',function(value,element){return !errors(lat.value,lon.value)[element===lat?0:1];},function(_,element){return errors(lat.value,lon.value)[element===lat?0:1];});
    fields.forEach(field=>{$(field).rules('remove','number range');$(field).rules('add',{branchcoordinate:true});});
   });
  }
 });
})(typeof window==='undefined'?globalThis:window);
