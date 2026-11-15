'use strict';
const test=require('node:test'), assert=require('node:assert/strict'),fs=require('fs'),path=require('path');
const fixture=require('./fixture'),{writePe}=require('./pe'),scan=require('../upstream/src/core/scan');
function unity(t) {
  const f=fixture();t.after(f.clean);
  writePe(f.exePath,{imports:['UnityPlayer.dll','kernel32.dll']});
  writePe(path.join(f.gameDir,'UnityPlayer.dll'),{imports:['opengl32.dll'],text:'D3D11CreateDevice D3D12CreateDevice vkCreateInstance wglCreateContext'});
  f.put('Game/Game_Data/app.info','Studio\nProduct\n');
  const log=f.put('Logs/Studio/Product/Player.log',`Initialize engine version: 2022.3\n[Subsystems] Discovering subsystems at path ${path.join(f.gameDir,'Game_Data','UnitySubsystems')}\nGfxDevice: creating device client; threaded=1\nDirect3D:\n    Version: Direct3D 11.0 [level 11.1]\n`);
  fs.utimesSync(log,new Date(),new Date(Date.now()+2000));
  return {...f,log,options:{unityLogRoot:path.join(f.root,'Logs'),apiCacheRoot:path.join(f.root,'ApiEvidence')}};
}
test('YAZS-equivalent real PE imports falsely indicate OpenGL; bound Unity log selects D3D11 and original route',async t=>{
  const f=unity(t);
  assert.equal((await scan.scanGame(f.gameDir)).chosen.api,'opengl');
  const result=await scan.scanGame(f.gameDir,f.options);
  assert.equal(result.chosen.api,'dxgi');assert.equal(result.chosen.apiLabel,'DirectX 11');
  assert.equal(result.chosen.via,'unity-device-log');
  assert.equal(require('../upstream/src/shared/install-routes').recommendedRoute(result),'feeder');
  const cache=JSON.parse(fs.readFileSync(path.join(f.options.apiCacheRoot,fs.readdirSync(f.options.apiCacheRoot)[0])));
  assert.equal(cache.fingerprint,result.chosen.apiEvidence.executableFingerprint);
  assert.equal(cache.confidence,'confirmed-last-run');
});
test('unrelated, old, absent or ambiguous Unity logs never override imports',async t=>{
  const f=unity(t),original=fs.readFileSync(f.log,'utf8');
  for(const text of [original.replace(f.gameDir,'another-game'),original.replace('Direct3D 11.0','unknown renderer')]) {
    fs.writeFileSync(f.log,text);fs.utimesSync(f.log,new Date(),new Date(Date.now()+2000));
    assert.equal((await scan.scanGame(f.gameDir,f.options)).chosen.api,'opengl');
  }
  fs.writeFileSync(f.log,original);fs.utimesSync(f.log,new Date(0),new Date(0));
  assert.equal((await scan.scanGame(f.gameDir,f.options)).chosen.api,'opengl');
  fs.unlinkSync(f.log);assert.equal((await scan.scanGame(f.gameDir,f.options)).chosen.api,'opengl');
});
test('executable or engine fingerprint change invalidates unchanged cached log; a new run refreshes evidence',async t=>{
  const f=unity(t);
  await scan.scanGame(f.gameDir,f.options);
  const exeTime=fs.statSync(f.exePath).mtime;
  const bytes=fs.readFileSync(f.exePath);bytes[bytes.length-1]=1;fs.writeFileSync(f.exePath,bytes);fs.utimesSync(f.exePath,exeTime,exeTime);
  assert.equal((await scan.scanGame(f.gameDir,f.options)).chosen.api,'opengl');
  fs.utimesSync(f.log,new Date(),new Date(Date.now()+4000));
  assert.equal((await scan.scanGame(f.gameDir,f.options)).chosen.apiLabel,'DirectX 11');
  const engine=path.join(f.gameDir,'UnityPlayer.dll'),engineTime=fs.statSync(engine).mtime;
  const data=fs.readFileSync(engine);data[data.length-1]=1;fs.writeFileSync(engine,data);fs.utimesSync(engine,engineTime,engineTime);
  assert.equal((await scan.scanGame(f.gameDir,f.options)).chosen.api,'opengl');
});
