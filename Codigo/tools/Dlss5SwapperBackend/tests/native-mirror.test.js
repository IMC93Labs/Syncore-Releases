'use strict';
const test=require('node:test'),assert=require('node:assert/strict'),fs=require('fs'),path=require('path');
const fixture=require('./fixture'),mirror=require('../native-mirror'),{hash}=require('../engine');
const {verifyAttestation}=require('../live-session');
const {registry,queue}=require('./vulkan-fixture');
test('Vulkan original DLSS uses native mirror and transactional layer without a local DXGI proxy',async t=>{
 const reg=registry(),f=fixture({api:'vulkan',nativeDx11:true,registryRunner:reg.runner,vulkanLock:queue()});t.after(f.clean);
 assert.equal((await f.engine('AnalyzeGame',f.args)).recommendedRoute,'native');await f.engine('PrepareGame',f.args);
 assert.equal(reg.read().size,1);assert.equal(fs.existsSync(path.join(f.gameDir,'dxgi.dll')),false);
 assert.equal(fs.existsSync(path.join(f.gameDir,'dlss5-feed.addon64')),false);assert.equal((await f.engine('GetLaunchEnvironment',f.args)).plan,null);
 assert.match(fs.readFileSync(path.join(f.gameDir,'dlss5-bridge.cfg'),'utf8'),/vk_mirror=1/);
 assert.equal((await f.engine('PrepareGame',f.args)).reused,true);await f.engine('RestoreOriginals',f.args);assert.equal(reg.read().size,0);
});
test('native Vulkan failure after registration reverses its own layer and preserves foreign config',async t=>{
 const reg=registry(),f=fixture({api:'vulkan',nativeDx11:true,registryRunner:reg.runner,vulkanLock:queue()});t.after(f.clean);
 f.put('Game/dlss5-bridge.cfg','foreign');await assert.rejects(f.engine('PrepareGame',f.args),/ForeignNativeMirror/);
 assert.equal(reg.read().size,0);assert.equal(fs.readFileSync(path.join(f.gameDir,'dlss5-bridge.cfg'),'utf8'),'foreign');
});
test('DX11 original x64 DLSS automatically chooses native mirror, starts OFF and restores exact originals',async t=>{
 const f=fixture({nativeDx11:true});t.after(f.clean);const original=hash(path.join(f.gameDir,'nvngx_dlss.dll'));
 const analysis=await f.engine('AnalyzeGame',f.args);assert.equal(analysis.recommendedRoute,'native');assert.equal(analysis.productionPreparationAvailable,true);
 assert.equal((await f.engine('PrepareGame',f.args)).valid,true);
 assert.equal(hash(path.join(f.gameDir,mirror.pin.name)),mirror.pin.sha256);
 const cfg=fs.readFileSync(path.join(f.gameDir,'dlss5-bridge.cfg'),'utf8');assert.match(cfg,/ngx_loader=1/);assert.match(cfg,/synth=0/);
 const manifest=JSON.parse(fs.readFileSync(path.join(f.gameDir,'_DLSS5_Backup/manifest.json')));assert.equal(manifest.nativeMirror.sha256,mirror.pin.sha256);
 assert.match(fs.readFileSync(path.join(f.gameDir,'ReShade.ini'),'utf8'),/NeuralUplift=0/);
 assert.equal((await f.engine('PrepareGame',f.args)).reused,true);
 for(const enabled of [true,false])assert.equal((await f.engine('SetNeuralRendering',{...f.args,enabled})).controlReadback,true);
 assert.equal((await f.engine('RestoreOriginals',f.args)).restored,true);
 assert.equal(hash(path.join(f.gameDir,'nvngx_dlss.dll')),original);assert.equal(fs.existsSync(path.join(f.gameDir,mirror.pin.name)),false);assert.equal(fs.existsSync(path.join(f.gameDir,'dlss5-bridge.cfg')),false);
});
test('non-native DX11 remains Feeder; same-name unverified DLL does not enable native mirror',async t=>{
 const f=fixture();t.after(f.clean);assert.equal((await f.engine('AnalyzeGame',f.args)).recommendedRoute,'feeder');
});
test('foreign mirror configuration is preserved and all preparation rolled back',async t=>{
 const f=fixture({nativeDx11:true});t.after(f.clean);f.put('Game/dlss5-bridge.cfg','foreign config');const original=hash(path.join(f.gameDir,'nvngx_dlss.dll'));
 await assert.rejects(f.engine('PrepareGame',f.args),/ForeignNativeMirror/);
 assert.equal(fs.readFileSync(path.join(f.gameDir,'dlss5-bridge.cfg'),'utf8'),'foreign config');assert.equal(hash(path.join(f.gameDir,'nvngx_dlss.dll')),original);assert.equal(fs.existsSync(path.join(f.gameDir,mirror.pin.name)),false);
});
test('modified deployed mirror prevents reuse or silent overwrite',async t=>{
 const f=fixture({nativeDx11:true});t.after(f.clean);await f.engine('PrepareGame',f.args);f.put('Game/'+mirror.pin.name,'external modification');
 assert.equal((await f.engine('ValidatePreparation',f.args)).valid,false);await assert.rejects(f.engine('PrepareGame',f.args),/dlss5-bridge/);
});
test('a new backend process reuses the verified native mirror and restores without duplicates',async t=>{
 const f=fixture({nativeDx11:true});t.after(f.clean);await f.engine('PrepareGame',f.args);
 const {createEngine}=require('../engine');
 const engine=createEngine({assertSandbox:dir=>assert.equal(dir,f.gameDir),configuration:()=>{throw Error('Reuse must not install again');}});
 assert.equal((await engine('PrepareGame',f.args)).reused,true);
 assert.equal((await engine('RestoreOriginals',f.args)).restored,true);assert.equal(fs.existsSync(path.join(f.gameDir,mirror.pin.name)),false);
});
test('mirror starts bypassed, journals source changes and resets bypass before a second launch',async t=>{
 const f=fixture({nativeDx11:true});t.after(f.clean);await f.engine('PrepareGame',f.args);
 const cfg=path.join(f.gameDir,'dlss5-bridge.cfg'),manifest=JSON.parse(fs.readFileSync(path.join(f.gameDir,'_DLSS5_Backup/manifest.json'))),receipt=JSON.parse(fs.readFileSync(path.join(f.gameDir,'_DLSS5_Backup/syncore-receipt.json')));
 assert.match(fs.readFileSync(cfg,'utf8'),/^source=off$/m);assert.match(fs.readFileSync(cfg,'utf8'),/^skip_exe=2$/m);
 await mirror.setSource(f.gameDir,manifest,receipt,true);assert.match(fs.readFileSync(cfg,'utf8'),/^source=mirror$/m);assert.equal((await f.engine('ValidatePreparation',f.args)).valid,true);
 await f.engine('PrepareGame',f.args);assert.match(fs.readFileSync(cfg,'utf8'),/^source=off$/m);assert.equal((await f.engine('ValidatePreparation',f.args)).valid,true);
});
test('session rejects omitted mirror even when consumer and control attest correctly',()=>{
 const token='a'.repeat(32),root=path.resolve('isolated'),exe=path.join(root,'Game.exe'),components={'renodx-dlss5.addon64':'b'.repeat(64),'syncore-renodx-control.addon64':'c'.repeat(64),[mirror.pin.name]:mirror.pin.sha256};
 const expected={pid:123,started:1000,executable:exe,components,requiredComponents:[mirror.pin.name]};
 const proof={version:1,pid:123,startedUnixMs:1000,executable:exe,token,consumerLog:'',feederLog:'',components:Object.entries(components).map(([name,sha256])=>({name,sha256,path:path.join(root,name)}))};
 assert.equal(verifyAttestation(proof,expected,token),proof);proof.components.pop();assert.throws(()=>verifyAttestation(proof,expected,token),/Missing required/);
});
