'use strict';
// Explicit integration experiment, not published. Real upstream files, inert game, no NR execution.
const fs=require('fs'),path=require('path'),assert=require('assert/strict');
const {createEngine,hash}=require('../engine'),provider=require('../payload'),scan=require('../upstream/src/core/scan');
const {writePe}=require('./pe');
(async()=>{
  const root=path.resolve(process.argv[2]),payload=path.resolve(process.argv[3]);
  if(!root.includes(path.join('artifacts','dlss5-swapper-integration'))||fs.existsSync(root))throw Error('Use a NEW isolated experiment path');
  const gameDir=path.join(root,'Game'),exe=path.join(gameDir,'Game.exe');writePe(exe,{text:process.argv[4]==='vulkan'?'vulkan-1.dll vkCreateInstance':'D3D11CreateDevice'});
  fs.writeFileSync(path.join(gameDir,'nvngx_dlss.dll'),'original user data');
  // Genuine pre-existing ReShade: original apply reuses it, no mock setup runner or executable is run.
  if(process.argv[4]!=='vulkan')fs.copyFileSync(path.join(payload,'reshade-vulkan','ReShade64.dll'),path.join(gameDir,'dxgi.dll'));
  const original=provider.inventory(gameDir),source=scan.scanSource(payload);
  assert.equal(source.feeder.releaseVerified,true);
  const engine=createEngine({assertSandbox:dir=>assert.equal(dir,gameDir),configuration:async(dir,analysis)=>{
    const config=await provider.configuration(dir,analysis,{root:path.join(root,'Components'),preparedPayload:{payload,source}});
    config.installReShade=false;return config;
  }}),args={gameDir};
  const analysis=await engine('AnalyzeGame',args);assert.equal(analysis.recommendedRoute,'feeder');
  const ready=await engine('PrepareGame',args);assert.equal(ready.state,'Ready');
  const installed=await engine('GetInstalledRoute',args);
  assert.equal(hash(path.join(gameDir,'renodx-dlss5.addon64')),'342341f669f1d64e0c70c8593a07a2fab5075e073dfae97c331c9a6776260a0a');
  assert.ok(fs.existsSync(path.join(gameDir,'syncore-renodx-control.addon64')));
  assert.equal(fs.existsSync(path.join(gameDir,'dlss5-lab-overlay.addon64')),false);
  if(process.argv[4]==='vulkan')assert.ok(installed.manifest.vulkanLayer?.manifest);
  const userFile=path.join(gameDir,'reshade-shaders','user-notes.txt');fs.writeFileSync(userFile,'external user file');
  const validate=await engine('ValidatePreparation',args);assert.equal(validate.valid,true);
  const restore=await engine('RestoreOriginals',args);assert.equal(restore.restored,true);
  for(const [relative,expected] of Object.entries(original))assert.equal(hash(path.join(gameDir,relative)),expected);
  assert.equal(fs.readFileSync(userFile,'utf8'),'external user file');
  assert.equal(fs.existsSync(path.join(gameDir,'dlss5-feed.addon64')),false);
  for(const name of ['syncore-renodx-control.addon64','syncore-renodx-bridge.ini','renodx-dlss5.addon64','dlss5-feed.cfg'])assert.equal(fs.existsSync(path.join(gameDir,name)),false);
  assert.equal(fs.existsSync(path.join(gameDir,'_DLSS5_Backup','manifest.json')),false);
  const after=provider.inventory(gameDir);
  fs.writeFileSync(path.join(root,'result.json'),JSON.stringify({analysis,ready,validate,restore,installed,original,after,realComponents:true,gameExecuted:false,nrExecuted:false},null,2));
  console.log(JSON.stringify({state:ready.state,route:installed.route,feeder:installed.manifest.feeder,restore,originalHashesEqual:true,userFilePreserved:true,root}));
})().catch(e=>{console.error(e);process.exitCode=1;});
