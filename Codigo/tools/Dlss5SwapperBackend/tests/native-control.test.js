'use strict';
const test=require('node:test'),assert=require('node:assert/strict'),fs=require('fs'),path=require('path');
const fixture=require('./fixture'),{writePe}=require('./pe');
test('Native uses common pinned bridge without Feeder, restores originals and keeps readback separate from NR',async t=>{
 const f=fixture({native:true});t.after(f.clean);
 const a=await f.engine('AnalyzeGame',f.args);assert.equal(a.recommendedRoute,'native');
 await f.engine('PrepareGame',f.args);
 const installed=await f.engine('GetInstalledRoute',f.args);assert.equal(installed.route,'native');
 for(const name of ['syncore-renodx-control.addon64','syncore-renodx-bridge.ini','renodx-dlss5.addon64'])assert.ok(fs.existsSync(path.join(f.gameDir,name)));
 for(const name of ['dlss5-feed.addon64','dlss5-feed.cfg','reshade-shaders'])assert.equal(fs.existsSync(path.join(f.gameDir,name)),false);
 for(const enabled of [true,false,true,false]){
  const state=await f.engine('SetNeuralRendering',{...f.args,enabled});assert.equal(state.controlReadback,true);assert.equal(state.active,false);
 }
 f.put('Game/ReShade.ini',fs.readFileSync(path.join(f.gameDir,'ReShade.ini'),'utf8').replace('NeuralUplift=0','NeuralUplift=1'));
 assert.equal((await f.engine('PrepareGame',f.args)).reused,true);
 assert.match(fs.readFileSync(path.join(f.gameDir,'ReShade.ini'),'utf8'),/NeuralUplift=0/);
 await f.engine('RestoreOriginals',f.args);assert.equal(fs.readFileSync(path.join(f.gameDir,'nvngx_dlss.dll'),'utf8'),'original');
 assert.equal(fs.existsSync(path.join(f.gameDir,'syncore-renodx-control.addon64')),false);
});
test('API-less bootstrap does not displace the scanner real DX12 executable',async t=>{
 const f=fixture({native:true});t.after(f.clean);const bootstrap=path.join(f.gameDir,'Bootstrap.exe');writePe(bootstrap,{size:32768});
 const a=await f.engine('AnalyzeGame',{...f.args,executable:bootstrap});assert.equal(a.chosen.path,f.exePath);assert.equal(a.recommendedRoute,'native');
});
test('failed Native setup rolls back original DLSS and never installs Feeder',async t=>{
 const f=fixture({native:true});t.after(f.clean);f.failSetup();await assert.rejects(f.engine('PrepareGame',f.args));
 assert.equal(fs.readFileSync(path.join(f.gameDir,'nvngx_dlss.dll'),'utf8'),'original');assert.equal(fs.existsSync(path.join(f.gameDir,'dlss5-feed.cfg')),false);
});
