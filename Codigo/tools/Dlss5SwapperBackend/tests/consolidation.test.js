'use strict';
const test=require('node:test'),assert=require('node:assert/strict'),fs=require('fs'),path=require('path'),os=require('os'),{spawnSync}=require('child_process');
const fixture=require('./fixture'),{createEngine}=require('../engine'),{writePe}=require('./pe');
for(const native of [false,true])test(`${native?'Native':'Feeder'} post-install failure rolls back installer, bridge, config and receipt together`,async t=>{
 const f=fixture({native});t.after(f.clean);
 const analysis=await f.engine('AnalyzeGame',f.args);assert.equal(analysis.routeCapabilities.native.supportsHotToggle,native);assert.equal(analysis.routeCapabilities.feeder.supportsHotToggle,true);
 fs.mkdirSync(path.join(f.gameDir,'syncore-renodx-control.addon64'));
 await assert.rejects(f.engine('PrepareGame',f.args));
 assert.equal(fs.readFileSync(path.join(f.gameDir,'nvngx_dlss.dll'),'utf8'),'original');
 for(const file of ['dxgi.dll','renodx-dlss5.addon64','dlss5-feed.cfg','ReShade.ini','_DLSS5_Backup/manifest.json','_DLSS5_Backup/syncore-receipt.json'])assert.equal(fs.existsSync(path.join(f.gameDir,file)),false,file);
 assert.ok(fs.statSync(path.join(f.gameDir,'syncore-renodx-control.addon64')).isDirectory());
});
test('interrupted full preparation is recovered by the original journal before a relaunch',async()=>{
 const script=`const f=require(${JSON.stringify(require.resolve('./fixture'))})({native:true});console.log(f.root);const j=require(${JSON.stringify(require.resolve('../upstream/src/core/file-journal'))});const write=j.atomicJson;j.atomicJson=async(file,value)=>{await write(file,value);if(file.endsWith('syncore-receipt.json'))process.exit(71);};f.engine('PrepareGame',f.args).catch(e=>{console.error(e);process.exit(72)});`;
 const child=spawnSync(process.execPath,['-e',script],{encoding:'utf8',windowsHide:true,timeout:10000});assert.equal(child.status,71,child.stderr);
 const root=child.stdout.trim(),dir=path.join(root,'Game');assert.ok(root.startsWith(os.tmpdir()+path.sep)&&path.basename(root).startsWith('syncore-swapper-'));
 try{
  assert.ok(fs.existsSync(path.join(dir,'_DLSS5_Backup/pending-switch.json')));
  const engine=createEngine({assertSandbox:actual=>assert.equal(actual,fs.realpathSync(dir))});
  assert.equal((await engine('RecoverPreparation',{gameDir:dir})).recovered,true);
  assert.equal(fs.readFileSync(path.join(dir,'nvngx_dlss.dll'),'utf8'),'original');
  for(const file of ['dxgi.dll','renodx-dlss5.addon64','syncore-renodx-control.addon64','_DLSS5_Backup/manifest.json','_DLSS5_Backup/syncore-receipt.json'])assert.equal(fs.existsSync(path.join(dir,file)),false,file);
  assert.equal((await engine('ValidatePreparation',{gameDir:dir})).state,'NotPrepared');
 }finally{fs.rmSync(root,{recursive:true,force:true});}
});
test('backend fingerprint invalidates reuse and repair retains original backups',async t=>{
 const f=fixture({native:true});t.after(f.clean);await f.engine('PrepareGame',f.args);
 const file=path.join(f.gameDir,'_DLSS5_Backup/syncore-receipt.json'),receipt=JSON.parse(fs.readFileSync(file));receipt.backendHash='0'.repeat(64);fs.writeFileSync(file,JSON.stringify(receipt));
 assert.deepEqual((await f.engine('ValidatePreparation',f.args)).changes,['BackendVersion']);
 assert.equal((await f.engine('RepairGame',f.args)).valid,true);assert.equal((await f.engine('PrepareGame',f.args)).reused,true);
 await f.engine('RestoreOriginals',f.args);assert.equal(fs.readFileSync(path.join(f.gameDir,'nvngx_dlss.dll'),'utf8'),'original');
});
test('interrupted Restore returns to a valid preparation before retrying restoration',async t=>{
 const f=fixture({native:true});t.after(f.clean);await f.engine('PrepareGame',f.args);
 const apply=require('../upstream/src/core/apply'),original=apply.restore;
 apply.restore=async(dir)=>{await original(dir);throw Error('Interrupted after restoring files and retiring manifest');};
 try{await assert.rejects(f.engine('RestoreOriginals',f.args),/Interrupted/);}finally{apply.restore=original;}
 assert.equal((await f.engine('ValidatePreparation',f.args)).valid,true);
 assert.equal((await f.engine('RestoreOriginals',f.args)).restored,true);
 assert.equal(fs.readFileSync(path.join(f.gameDir,'nvngx_dlss.dll'),'utf8'),'original');
 assert.equal(fs.existsSync(path.join(f.gameDir,'syncore-renodx-control.addon64')),false);
});
test('Vulkan implementation requires a controlled layer target and never claims physical validation',async t=>{
 const f=fixture();t.after(f.clean);writePe(f.exePath,{text:'vkCreateInstance',imports:['vulkan-1.dll']});
 const analysis=await f.engine('AnalyzeGame',f.args);assert.equal(analysis.chosen.api,'vulkan');assert.equal(analysis.recommendedRoute,'feeder');assert.equal(analysis.productionPreparationAvailable,true);assert.equal(analysis.routeCapabilities.feeder.physicalNRVerified,false);
 assert.equal(analysis.routeCapabilities.feeder.supportsHotToggle,true);assert.equal(analysis.routeCapabilities.optiscaler.supportsHotToggle,false);assert.equal(analysis.routeCapabilities.renodx.supportsHotToggle,false);
 await assert.rejects(f.engine('PrepareGame',f.args),{code:'UnsafeVulkanLayer'});assert.equal(fs.existsSync(path.join(f.gameDir,'dxgi.dll')),false);
});
