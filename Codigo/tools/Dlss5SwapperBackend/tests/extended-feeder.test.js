'use strict';
const test=require('node:test'),assert=require('node:assert/strict'),fs=require('fs'),path=require('path');
const fixture=require('./fixture');
for(const api of ['opengl','d3d9']){
 test(`${api} x64: existing Feeder preparation, OFF, repeat, verified readback and clean restore`,async t=>{
  const f=fixture({api});t.after(f.clean);
  const analysis=await f.engine('AnalyzeGame',f.args);assert.equal(analysis.chosen.api,api);assert.equal(analysis.productionPreparationAvailable,true);
  assert.equal(analysis.recommendedRoute,'feeder');
  assert.equal((await f.engine('PrepareGame',f.args)).state,'Ready');
  const installed=await f.engine('GetInstalledRoute',f.args);assert.equal(installed.manifest.game.api,api);
  assert.match(fs.readFileSync(path.join(f.gameDir,'dlss5-feed.cfg'),'utf8'),/^mode=0/m);
  for(const name of ['renodx-dlss5.addon64','syncore-renodx-control.addon64','syncore-renodx-bridge.ini'])assert.ok(fs.existsSync(path.join(f.gameDir,name)));
  assert.ok(fs.existsSync(path.join(f.gameDir,api==='opengl'?'opengl32.dll':'D3D9.dll')));
  if(api==='d3d9')assert.ok(fs.existsSync(path.join(f.gameDir,'dxgi.dll')));
  for(const enabled of [true,false,true,false]){
   const status=await f.engine('SetNeuralRendering',{...f.args,enabled});
   assert.equal(status.requested,enabled);assert.equal(status.active,false);assert.equal(status.simulated,true);
  }
  assert.equal((await f.engine('PrepareGame',f.args)).reused,true);
  assert.equal((await f.engine('ValidatePreparation',f.args)).valid,true);
  f.put('Game/user-notes.txt','preserve');
  assert.equal((await f.engine('RestoreOriginals',f.args)).restored,true);
  assert.equal(fs.readFileSync(path.join(f.gameDir,'nvngx_dlss.dll'),'utf8'),'original');
  assert.equal(fs.readFileSync(path.join(f.gameDir,'user-notes.txt'),'utf8'),'preserve');
  for(const name of ['syncore-renodx-control.addon64','dlss5-feed.addon64','dxgi.dll','opengl32.dll','D3D9.dll'])assert.equal(fs.existsSync(path.join(f.gameDir,name)),false);
 });
 test(`${api} x64: setup failure rolls back originals`,async t=>{
  const f=fixture({api});t.after(f.clean);f.failSetup();await assert.rejects(f.engine('PrepareGame',f.args));
  assert.equal(fs.readFileSync(path.join(f.gameDir,'nvngx_dlss.dll'),'utf8'),'original');
  for(const name of ['dxgi.dll','opengl32.dll','D3D9.dll'])assert.equal(fs.existsSync(path.join(f.gameDir,name)),false);
 });
}
