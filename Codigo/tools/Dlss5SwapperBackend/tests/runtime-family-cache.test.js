'use strict';
const test=require('node:test'),assert=require('node:assert/strict'),fs=require('fs'),os=require('os'),path=require('path');
const payload=require('../payload'),components=require('../upstream/src/core/runtime-components');
const fixture=require('./fixture'),{writePe}=require('./pe'),{hash}=require('../engine'),pe=require('../upstream/src/core/pe');
for(const original of [false,true])test('same-version NR variant update '+(original?'preserves unmanaged original':'replaces only managed bytes'),async t=>{
 const f=fixture({native:true});t.after(f.clean);const name='nvngx_dlssnr.dll',target=path.join(f.gameDir,name),source=path.join(f.root,'Payload',name);
 const prior=pe.getFileVersion;t.mock.method(pe,'getFileVersion',file=>path.basename(file).toLowerCase()===name?'310.8.0':prior(file));
 if(original)writePe(target,{text:'unmanaged original NR'});
 const originalHash=original?hash(target):null;await f.engine('PrepareGame',f.args);const first=hash(target);
 writePe(source,{text:'verified alternative NR fixture, same numeric version'});await f.engine('UpdatePreparation',f.args);
 assert.equal(hash(target),original?originalHash:hash(source));if(!original)assert.notEqual(hash(target),first);
 await f.engine('RestoreOriginals',f.args);if(original)assert.equal(hash(target),originalHash);else assert.equal(fs.existsSync(target),false);
});
test('RTX50 never reuses a historical family-unspecified Swapper archive',async t=>{
 const root=fs.mkdtempSync(path.join(os.tmpdir(),'syncore-nr-family-'));t.after(()=>fs.rmSync(root,{recursive:true,force:true}));
 const prior=components.cached;t.mock.method(components,'cached',(file,hash)=>file.endsWith('Swapper-2.2.9.exe')?true:prior(file,hash));
 let selected=false;
 await assert.rejects(payload.ensurePayload(root,{gpuRows:[{name:'NVIDIA GeForce RTX 5090'}],independent:async(_,options)=>{selected=true;assert.equal(options.family,'rtx50');throw Error('Verified RTX50 acquisition selected');}}),/Verified RTX50 acquisition selected/);
 assert.equal(selected,true);
});
test('ambiguous RTX40 plus RTX50 cannot bypass family selection using a legacy cache',async t=>{
 const root=fs.mkdtempSync(path.join(os.tmpdir(),'syncore-nr-family-'));t.after(()=>fs.rmSync(root,{recursive:true,force:true}));
 t.mock.method(components,'cached',()=>true);let called=false;
 await assert.rejects(payload.ensurePayload(root,{gpuRows:[{name:'NVIDIA GeForce RTX 4090'},{name:'NVIDIA GeForce RTX 5090'}],independent:async()=>{called=true;}}));
 assert.equal(called,false);
});
