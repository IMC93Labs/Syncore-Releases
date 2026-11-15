'use strict';
// Real pinned components; inert non-executable PE. No mocked runtime success.
const fs=require('fs'),path=require('path'),assert=require('assert/strict');
const {createEngine,hash}=require('../engine'),provider=require('../payload'),scan=require('../upstream/src/core/scan'),{writePe}=require('./pe');
(async()=>{
 const root=path.resolve(process.argv[2]);if(!root.includes(path.join('artifacts','dlss5-metal-gear-native'))||fs.existsSync(root))throw Error('Use a new isolated artifact directory');
 const payload=path.resolve(process.argv[3]),gameDir=path.join(root,'Game'),exe=path.join(gameDir,'Game.exe');
 writePe(exe,{imports:['d3d12.dll']});writePe(path.join(gameDir,'nvngx_dlss.dll'));
 fs.copyFileSync(path.join(payload,'reshade-vulkan','ReShade64.dll'),path.join(gameDir,'dxgi.dll'));
 const original=provider.inventory(gameDir),source=scan.scanSource(payload);
 const engine=createEngine({assertSandbox:dir=>assert.equal(dir,gameDir),configuration:async(dir,a)=>({...await provider.configuration(dir,a,{root:path.join(root,'Components'),preparedPayload:{payload,source}}),installReShade:false})});
 const args={gameDir},analysis=await engine('AnalyzeGame',args);assert.equal(analysis.recommendedRoute,'native');
 const ready=await engine('PrepareGame',args);assert.equal(ready.valid,true);
 assert.equal(hash(path.join(gameDir,'renodx-dlss5.addon64')),'342341f669f1d64e0c70c8593a07a2fab5075e073dfae97c331c9a6776260a0a');
 assert.ok(fs.existsSync(path.join(gameDir,'syncore-renodx-control.addon64')));
 assert.equal(fs.existsSync(path.join(gameDir,'dlss5-feed.cfg')),false);
 assert.equal(fs.existsSync(path.join(gameDir,'dlss5-feed.addon64')),false);
 assert.equal(fs.existsSync(path.join(gameDir,'reshade-shaders')),false);
 const installed=await engine('GetInstalledRoute',args);await engine('RestoreOriginals',args);
 for(const [file,digest] of Object.entries(original))assert.equal(hash(path.join(gameDir,file)),digest);
 fs.writeFileSync(path.join(root,'result.json'),JSON.stringify({analysis,ready,installed,originalHashesEqual:true,nrExecuted:false,gameExecuted:false},null,2));
 console.log(JSON.stringify({route:installed.route,valid:true,restoreHashes:true,nrExecuted:false}));
})().catch(e=>{console.error(e);process.exitCode=1;});
