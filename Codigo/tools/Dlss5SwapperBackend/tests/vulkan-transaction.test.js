'use strict';
const test=require('node:test'),assert=require('node:assert/strict'),fs=require('fs'),path=require('path'),os=require('os'),{spawnSync}=require('child_process');
const fixture=require('./fixture'),layer=require('../upstream/src/core/vulkan-layer'),journal=require('../upstream/src/core/file-journal'),{registry,queue}=require('./vulkan-fixture');
function area(t){const root=fs.mkdtempSync(path.join(os.tmpdir(),'syncore-vk-test-'));t.after(()=>{assert.ok(path.resolve(root).startsWith(path.resolve(os.tmpdir())+path.sep));assert.ok(path.basename(root).startsWith('syncore-vk-test-'));fs.rmSync(root,{recursive:true,force:true});});return root;}
function make(t,{root=area(t),reg=registry(),lock=queue()}={}){
 const target=path.join(root,'ReShade-Vulkan'),f=fixture({api:'vulkan',vulkanDirectory:target,registryRunner:reg.runner,vulkanLock:lock});t.after(f.clean);
 return {...f,target,reg,lock,recovery:layer.recovery({targetDir:target,runner:reg.runner,lock})};
}
const owners=f=>JSON.parse(fs.readFileSync(path.join(f.target,'installs.json'),'utf8')).games;
test('Vulkan x64 integrates preparation, reuse, readback and complete Restore without real registry writes',async t=>{
 const f=make(t);assert.equal((await f.engine('AnalyzeGame',f.args)).productionPreparationAvailable,true);
 assert.equal((await f.engine('PrepareGame',f.args)).valid,true);assert.equal(f.reg.read().size,1);assert.deepEqual(owners(f),[f.gameDir]);
 assert.equal((await f.engine('PrepareGame',f.args)).reused,true);assert.deepEqual(owners(f),[f.gameDir]);
 for(const enabled of [true,false,true,false]){const result=await f.engine('SetNeuralRendering',{...f.args,enabled});assert.equal(result.requested,enabled);assert.equal(result.active,false);}
 assert.equal((await f.engine('RestoreOriginals',f.args)).restored,true);assert.equal(f.reg.read().size,0);assert.deepEqual(owners(f),[]);
 assert.equal(fs.readFileSync(path.join(f.gameDir,'nvngx_dlss.dll'),'utf8'),'original');assert.equal(fs.existsSync(path.join(f.gameDir,'syncore-renodx-control.addon64')),false);
 assert.ok(fs.existsSync(path.join(f.target,'ReShade64.dll')),'retained verified cache is not an active layer');
});
test('failure after Vulkan registration rolls back registry and game together',async t=>{
 const f=make(t);fs.mkdirSync(path.join(f.gameDir,'syncore-renodx-control.addon64'));
 await assert.rejects(f.engine('PrepareGame',f.args));assert.equal(f.reg.read().size,0);assert.deepEqual(owners(f),[]);
 assert.equal(fs.existsSync(path.join(f.gameDir,'_DLSS5_Backup/manifest.json')),false);assert.equal(fs.readFileSync(path.join(f.gameDir,'nvngx_dlss.dll'),'utf8'),'original');
});
test('a failed registry command that already changed Windows is also rolled back',async t=>{
 const f=make(t);f.reg.fail('add');await assert.rejects(f.engine('PrepareGame',f.args));assert.equal(f.reg.read().size,0);assert.deepEqual(owners(f),[]);
});
test('two games share a layer; restoring one cannot disable the other',async t=>{
 const root=area(t),reg=registry(),lock=queue(),a=make(t,{root,reg,lock}),b=make(t,{root,reg,lock});
 await Promise.all([a.engine('PrepareGame',a.args),b.engine('PrepareGame',b.args)]);assert.equal(reg.read().size,1);assert.equal(owners(a).length,2);
 await a.engine('RestoreOriginals',a.args);assert.equal(reg.read().size,1);assert.deepEqual(owners(a),[b.gameDir]);assert.equal((await b.engine('ValidatePreparation',b.args)).valid,true);
 await b.engine('RestoreOriginals',b.args);assert.equal(reg.read().size,0);
});
test('rollback preserves a different game that committed after this transaction started',async t=>{
 const root=area(t),reg=registry(),lock=queue(),a=make(t,{root,reg,lock}),b=make(t,{root,reg,lock});
 const sourceDir=path.join(a.root,'Payload/reshade-vulkan');
 await assert.rejects(journal.transaction(a.gameDir,async()=>{
  await layer.register({sourceDir,targetDir:a.target,gameDir:a.gameDir,runner:reg.runner,lock});
  await b.engine('PrepareGame',b.args);throw Error('controlled failure');
 },{externalRecovery:a.recovery}),/controlled failure/);
 assert.deepEqual(owners(a),[b.gameDir]);assert.equal(reg.read().size,1);assert.equal((await b.engine('ValidatePreparation',b.args)).valid,true);
 await b.engine('RestoreOriginals',b.args);assert.equal(reg.read().size,0);
});
test('last-owner Restore failure restores registration and ownership transactionally',async t=>{
 const f=make(t);await f.engine('PrepareGame',f.args);f.reg.fail('delete');await assert.rejects(f.engine('RestoreOriginals',f.args));
 assert.equal(f.reg.read().size,1);assert.deepEqual(owners(f),[f.gameDir]);assert.equal((await f.engine('ValidatePreparation',f.args)).valid,true);
 await f.engine('RestoreOriginals',f.args);assert.equal(f.reg.read().size,0);
});
test('external disabled registration is preserved, never reenabled to force success',async t=>{
 const f=make(t);await f.engine('PrepareGame',f.args);const key=[...f.reg.read().keys()][0];f.reg.put(key,1);
 await assert.rejects(f.engine('RestoreOriginals',f.args));assert.equal(f.reg.read().get(key),1);assert.deepEqual(owners(f),[f.gameDir]);
});
test('changed layer DLL blocks reuse and Restore without overwriting it',async t=>{
 const f=make(t);await f.engine('PrepareGame',f.args);fs.writeFileSync(path.join(f.target,'ReShade64.dll'),'external');
 assert.equal((await f.engine('ValidatePreparation',f.args)).valid,false);await assert.rejects(f.engine('RestoreOriginals',f.args),{code:'ExternalChange'});assert.equal(fs.readFileSync(path.join(f.target,'ReShade64.dll'),'utf8'),'external');
});
test('an external ReShade registration is reused without owning or deleting it',async t=>{
 const f=make(t),external=path.join(path.dirname(f.target),'external-ReShade.json');fs.writeFileSync(external,'{}');f.reg.put(external,0);
 await f.engine('PrepareGame',f.args);assert.equal((await f.engine('GetInstalledRoute',f.args)).manifest.vulkanLayer.owned,false);
 await f.engine('RestoreOriginals',f.args);assert.equal(f.reg.read().get(external),0);assert.equal(fs.readFileSync(external,'utf8'),'{}');
});
test('corrupt ownership never discards the other games references',async t=>{
 const root=area(t),reg=registry(),lock=queue(),a=make(t,{root,reg,lock}),b=make(t,{root,reg,lock});await a.engine('PrepareGame',a.args);
 fs.writeFileSync(path.join(a.target,'installs.json'),'corrupt');await assert.rejects(b.engine('PrepareGame',b.args));assert.equal(reg.read().size,1);assert.equal(fs.readFileSync(path.join(a.target,'installs.json'),'utf8'),'corrupt');
});
test('journal rejects a foreign layer rollback scope before modifying registry',async t=>{
 const f=make(t);await f.engine('PrepareGame',f.args);const installed=await f.engine('GetInstalledRoute',f.args);
 const pending={version:1,folder:'_DLSS5_Backup/.transactions/abc-123',files:[],dirs:[],external:[{type:'vulkan-membership',directory:path.join(f.target,'foreign'),gameDir:f.gameDir,operation:'add',beforeMember:false,hashes:installed.manifest.vulkanLayer.hashes,registry:[{name:'ReShade64.json',value:null}]}]};
 fs.writeFileSync(journal.pendingPath(f.gameDir),JSON.stringify(pending));await assert.rejects(f.engine('RecoverPreparation',f.args));assert.equal(f.reg.read().size,1);assert.ok(fs.existsSync(journal.pendingPath(f.gameDir)));
});
test('crashed process recovery is durable and idempotent',async t=>{
 const root=area(t),state=path.join(root,'fake-registry.json'),reg=registry(state),lock=queue(),f=make(t,{root,reg,lock});
 const script=path.join(root,'crash.js');
 fs.writeFileSync(script,`const j=require(${JSON.stringify(require.resolve('../upstream/src/core/file-journal'))}),l=require(${JSON.stringify(require.resolve('../upstream/src/core/vulkan-layer'))}),{registry,queue}=require(${JSON.stringify(require.resolve('./vulkan-fixture'))});const reg=registry(${JSON.stringify(state)}),lock=queue();const runner=async(file,args)=>{const result=await reg.runner(file,args);if(file==='reg.exe'&&args[0]==='add')process.exit(23);return result;};j.transaction(${JSON.stringify(f.gameDir)},()=>l.register({sourceDir:${JSON.stringify(path.join(f.root,'Payload/reshade-vulkan'))},targetDir:${JSON.stringify(f.target)},gameDir:${JSON.stringify(f.gameDir)},runner,lock}));`);
 const result=spawnSync(process.execPath,[script],{windowsHide:true,encoding:'utf8'});assert.equal(result.status,23,result.stderr);assert.equal(reg.read().size,1);assert.ok(fs.existsSync(journal.pendingPath(f.gameDir)));assert.equal(JSON.parse(fs.readFileSync(journal.pendingPath(f.gameDir),'utf8')).version,2);
 assert.equal((await f.engine('RecoverPreparation',f.args)).recovered,true);assert.equal(reg.read().size,0);assert.deepEqual(owners(f),[]);assert.equal((await f.engine('RecoverPreparation',f.args)).recovered,false);
});
test('Windows mutex serializes holders without elevation or permanent permissions',{skip:process.platform!=='win32'},async t=>{
 const {withMutex}=require('../upstream/src/core/vulkan-mutex'),root=area(t),order=[];
 const first=withMutex(root,async held=>{held();order.push('first');await new Promise(resolve=>setTimeout(resolve,80));order.push('release');});
 await new Promise(resolve=>setTimeout(resolve,40));const second=withMutex(root,async held=>{held();order.push('second');});await Promise.all([first,second]);
 // Startup scheduling may let either holder acquire first, but their work must not overlap.
 assert.ok(order.indexOf('second')<order.indexOf('first')||order.indexOf('second')>order.indexOf('release'));
});

test('machine-wide ReShade is readonly and is never adopted as our registration',async t=>{
 const root=area(t),external=path.join(root,'machine-ReShade64.json');fs.writeFileSync(external,'{}');const base=registry();
 const reg={...base,runner:async(file,args)=>{const result=await base.runner(file,args);if(file==='powershell.exe'){const data=JSON.parse(result.stdout);data.values.push({hive:'HKLM',name:external,kind:'DWord',value:0});result.stdout=JSON.stringify(data);}return result;}};
 const f=make(t,{root,reg});await f.engine('PrepareGame',f.args);assert.equal((await f.engine('GetInstalledRoute',f.args)).manifest.vulkanLayer.owned,false);
 await f.engine('RestoreOriginals',f.args);assert.equal(base.calls.some(([file])=>file==='reg.exe'),false);assert.equal(fs.readFileSync(external,'utf8'),'{}');
});

test('Windows registry reader script parses without accessing live registry',{skip:process.platform!=='win32'},async()=>{
 await layer.existing(async(file,args)=>{
  assert.equal(file,'powershell.exe');const encoded=args.at(-1);assert.match(encoded,/^[A-Za-z0-9+/=]+$/);
  const script="[ScriptBlock]::Create([Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('"+encoded+"')))|Out-Null";
  const result=spawnSync('powershell.exe',['-NoLogo','-NoProfile','-NonInteractive','-EncodedCommand',Buffer.from(script,'utf16le').toString('base64')],{windowsHide:true,encoding:'utf8'});
  assert.equal(result.status,0,result.stderr);return {code:0,stdout:'{"exists":false,"values":[]}',stderr:''};
 });
});
