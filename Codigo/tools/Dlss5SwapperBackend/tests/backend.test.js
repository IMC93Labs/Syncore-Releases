'use strict';
const test = require('node:test'), assert = require('node:assert/strict'), fs = require('fs'), path = require('path');
const fixture = require('./fixture');
const { createEngine } = require('../engine');
test('upstream scanner, routes, install, manifest, repeat, restart validation, readback and original restore', async t => {
  const f = fixture(); t.after(f.clean);
  const analyzed = await f.engine('AnalyzeGame', f.args);
  assert.equal(analyzed.chosen.bitness, 64); assert.equal(analyzed.chosen.api, 'dxgi'); assert.ok(analyzed.routes.length);
  assert.equal((await f.engine('PrepareGame',f.args)).state,'Ready');
  assert.match(fs.readFileSync(path.join(f.gameDir,'dlss5-feed.cfg'),'utf8'), /^mode=0/m);
  assert.equal((await f.engine('PrepareGame',f.args)).reused,true);
  assert.equal((await createEngine()('ValidatePreparation',f.args)).valid,true);
  for (const enabled of [true,false,true,false]) {
    const state = await f.engine('SetNeuralRendering',{...f.args,enabled});
    assert.equal(state.requested,enabled); assert.equal(state.active,false); assert.equal(state.simulated,true);
  }
  assert.equal((await f.engine('GetNeuralRenderingState',f.args)).requested,false);
  assert.equal((await f.engine('RestoreOriginals',f.args)).restored,true);
  assert.equal(fs.readFileSync(path.join(f.gameDir,'nvngx_dlss.dll'),'utf8'),'original');
  assert.equal(fs.existsSync(path.join(f.gameDir,'dxgi.dll')),false);
});
test('external changes block restore and repair without overwriting',async t => {
  const f=fixture();t.after(f.clean); await f.engine('PrepareGame',f.args); f.put('Game/nvngx_dlss.dll','external update');
  assert.equal((await f.engine('ValidatePreparation',f.args)).state,'NeedsRepair');
  for(const method of ['RestoreOriginals','RepairGame','UpdatePreparation']) await assert.rejects(f.engine(method,f.args),{code:'ExternalChange'});
  assert.equal(fs.readFileSync(path.join(f.gameDir,'nvngx_dlss.dll'),'utf8'),'external update');
});
test('original transaction rolls back setup failure',async t=>{
  const f=fixture();t.after(f.clean);f.failSetup();await assert.rejects(f.engine('PrepareGame',f.args));
  assert.equal(fs.readFileSync(path.join(f.gameDir,'nvngx_dlss.dll'),'utf8'),'original');
  assert.equal(fs.existsSync(path.join(f.gameDir,'dxgi.dll')),false);
});
test('anti-cheat hard block, no override, production cannot enable fixtures',async t=>{
  const f=fixture();t.after(f.clean);f.put('Game/vgc.exe');
  assert.equal((await f.engine('AnalyzeGame',f.args)).antiCheat,true);
  await assert.rejects(f.engine('PrepareGame',{...f.args,antiCheatAcknowledged:true}),{code:'BlockedAntiCheat'});
  await assert.rejects(createEngine()('PrepareGame',{...f.args,sandbox:true}),e=>['UnavailableGpu','BlockedAntiCheat'].includes(e.code));
});
test('readback mismatch is error, no requested flag is real NR proof',async t=>{
  const f=fixture();t.after(f.clean);f.mismatch();await assert.rejects(f.engine('SetNeuralRendering',{...f.args,enabled:true}),{code:'ReadbackMismatch'});
  assert.equal((await createEngine()('SetNeuralRendering',{...f.args,enabled:true})).active,false);
});
test('original route policy covers DX12, Vulkan, DX9, x86 and excludes DX10',()=>{
  const routes=require('../upstream/src/shared/install-routes');
  assert.deepEqual(routes.routesFor({bitness:64,api:'dxgi',apiLabel:'DirectX 12'}),['native','feeder','renodx']);
  assert.deepEqual(routes.routesFor({bitness:64,api:'vulkan'}),['feeder']);
  assert.deepEqual(routes.routesFor({bitness:64,api:'d3d9'}),['feeder','renodx']);
  assert.deepEqual(routes.routesFor({bitness:32,api:'dxgi'}),['feeder']);
  assert.deepEqual(routes.routesFor({bitness:64,api:'dxgi',apiLabel:'DirectX 10'}),[]);
});
test('upstream RDR2 profile reads both APIs and scanner ignores launcher',async t=>{
  const f=fixture();t.after(f.clean);const scan=require('../upstream/src/core/scan'),{writePe}=require('./pe');
  fs.renameSync(f.exePath,path.join(f.gameDir,'RDR2.exe'));writePe(path.join(f.gameDir,'Launcher.exe'),{text:'D3D11CreateDevice'});
  const xml=f.put('system.xml','<API>kSettingAPI_Vulkan</API>');
  assert.equal(scan.rdr2Renderer([xml]).api,'vulkan');assert.equal(scan.gameApiProfile(path.join(f.gameDir,'RDR2.exe'),()=>scan.rdr2Renderer([xml])).detected.api,'vulkan');
  fs.writeFileSync(xml,'<API>kSettingAPI_DX12</API>');assert.equal(scan.rdr2Renderer([xml]).api,'dxgi');
  const analyzed=await f.engine('AnalyzeGame',{...f.args,executable:path.join(f.gameDir,'Launcher.exe')});assert.equal(analyzed.chosen.name,'RDR2.exe');
});
test('original component downloader validates bytes and cached hash in isolation',async t=>{
  const f=fixture();t.after(f.clean);const components=require('../upstream/src/core/runtime-components'),crypto=require('crypto');
  const data=Buffer.from('isolated component fixture, never executable'),expected=crypto.createHash('sha256').update(data).digest('hex');
  const file=path.join(f.root,'download.data');
  await components.fetchVerified('https://example.invalid/fixture',expected,file,{fetchBytes:async()=>data});
  assert.equal(components.cached(file,expected),true);
  await assert.rejects(components.fetchVerified('https://example.invalid/fixture','0'.repeat(64),file,{fetchBytes:async()=>data}),{code:'componentChecksum'});
  assert.equal(components.cached(file,expected),true);
});
test('manifest or original-backup tampering prevents destructive restoration',async t=>{
  const f=fixture();t.after(f.clean);await f.engine('PrepareGame',f.args);
  const receipt=JSON.parse(fs.readFileSync(path.join(f.gameDir,'_DLSS5_Backup/syncore-receipt.json'),'utf8'));
  const backup=Object.keys(receipt.files).find(rel=>rel.toLowerCase().includes('_dlss5_backup')&&rel.endsWith('nvngx_dlss.dll'));
  assert.ok(backup);fs.writeFileSync(path.join(f.gameDir,backup),'modified backup');
  await assert.rejects(f.engine('RestoreOriginals',f.args),{code:'ExternalChange'});
});
test('game executable update with unchanged API revalidates without overwriting user bytes',async t=>{
  const f=fixture();t.after(f.clean);await f.engine('PrepareGame',f.args);
  const bytes=fs.readFileSync(f.exePath);bytes[bytes.length-1]=1;fs.writeFileSync(f.exePath,bytes);
  assert.equal((await f.engine('ValidatePreparation',f.args)).state,'NeedsRepair');
  assert.equal((await f.engine('RepairGame',f.args)).repaired,true);assert.deepEqual(fs.readFileSync(f.exePath),bytes);
  assert.equal((await f.engine('ValidatePreparation',f.args)).state,'Ready');
});
test('explicit update reuses original upstream backups and keeps restore possible',async t=>{
  const f=fixture();t.after(f.clean);await f.engine('PrepareGame',f.args);
  assert.equal((await f.engine('UpdatePreparation',f.args)).state,'Ready');
  await f.engine('RestoreOriginals',f.args);assert.equal(fs.readFileSync(path.join(f.gameDir,'nvngx_dlss.dll'),'utf8'),'original');
});
