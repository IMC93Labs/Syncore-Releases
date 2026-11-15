'use strict';
// Explicit, inert-game integration. Real pinned components copied but never loaded/executed.
const fs=require('fs'),path=require('path'),assert=require('assert/strict'),os=require('os');
const {createEngine,hash}=require('../engine'),provider=require('../payload'),scan=require('../upstream/src/core/scan');
const {writePe}=require('./pe');
(async()=>{
 const root=path.resolve(process.argv[2]),componentRoot=path.resolve(process.argv[3]);
 const allowed=path.resolve(__dirname,'../../../artifacts/dlss5-extended-20261031');
 assert.ok(root.startsWith(allowed+path.sep));assert.equal(fs.existsSync(root),false);
 const receipt=JSON.parse(fs.readFileSync(path.join(componentRoot,'payload-hashes.json'),'utf8'));
 assert.equal(receipt.archive,provider.release.sha256);
 const payload=path.join(path.resolve(receipt.directory),'resources','payload');
 assert.ok(payload.startsWith(componentRoot+path.sep));
 assert.deepEqual(provider.inventory(payload),receipt.files);
 const api=process.argv[4];assert.ok(['opengl','d3d9'].includes(api));
 const gameDir=path.join(root,'Game'),exe=path.join(gameDir,'InertFixture.exe');
 writePe(exe,{imports:[api==='opengl'?'opengl32.dll':'d3d9.dll'],text:api==='opengl'?'wglCreateContext':'Direct3DCreate9'});
 fs.writeFileSync(path.join(gameDir,'nvngx_dlss.dll'),'inert original');
 const source=scan.scanSource(payload);assert.equal(source.feeder.releaseVerified,true);
 const proxy=api==='opengl'?'opengl32.dll':'dxgi.dll';
 fs.copyFileSync(path.join(source.feeder.vulkanLayerDir,'ReShade64.dll'),path.join(gameDir,proxy));
 const original=provider.inventory(gameDir);
 const engine=createEngine({assertSandbox:dir=>assert.equal(dir,gameDir),configuration:async(dir,analysis)=>{
  const config=await provider.configuration(dir,analysis,{root:path.join(root,'Components'),preparedPayload:{payload,source}});
  config.installReShade=false;return config;
 }});
 const args={gameDir};const analysis=await engine('AnalyzeGame',args);assert.equal(analysis.productionPreparationAvailable,true);
 const ready=await engine('PrepareGame',args);assert.equal(ready.valid,true);
 const installed=await engine('GetInstalledRoute',args);
 assert.equal(hash(path.join(gameDir,'renodx-dlss5.addon64')),'342341f669f1d64e0c70c8593a07a2fab5075e073dfae97c331c9a6776260a0a');
 assert.equal((await engine('PrepareGame',args)).reused,true);
 const restore=await engine('RestoreOriginals',args);assert.equal(restore.restored,true);
 for(const [name,digest] of Object.entries(original))assert.equal(hash(path.join(gameDir,name)),digest);
 for(const name of ['syncore-renodx-control.addon64','syncore-renodx-bridge.ini','dlss5-feed.addon64','renodx-dlss5.addon64','D3D9.dll'])assert.equal(fs.existsSync(path.join(gameDir,name)),false);
 const result={api,realComponents:true,inertGame:true,gameExecuted:false,nrExecuted:false,analysis,ready,installed,restore,originalHashesVerified:true};
 fs.writeFileSync(path.join(root,'result.json'),JSON.stringify(result,null,2));
 console.log(JSON.stringify({api,prepared:ready.valid,restored:restore.restored,originalHashesVerified:true,nrExecuted:false}));
})().catch(e=>{console.error(e);process.exitCode=1;});
