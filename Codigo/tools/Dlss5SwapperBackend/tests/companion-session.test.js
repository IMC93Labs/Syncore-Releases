'use strict';
const test=require('node:test'),assert=require('node:assert/strict'),fs=require('fs'),path=require('path');
const fixture=require('./fixture'),{verifyAttestation}=require('../live-session');
const {registry,queue}=require('./vulkan-fixture');
test('x86 and x64 Vulkan share ownership without mistaking the architecture pair for duplicate layers',async t=>{
 const reg=registry(),lock=queue(),a=fixture({api:'vulkan',registryRunner:reg.runner,vulkanLock:lock});t.after(a.clean);
 const b=fixture({api:'vulkan',bitness:32,registryRunner:reg.runner,vulkanLock:lock,vulkanDirectory:path.join(a.root,'ReShade-Vulkan')});t.after(b.clean);
 await a.engine('PrepareGame',a.args);await b.engine('PrepareGame',b.args);assert.equal(reg.read().size,2);
 assert.equal((await a.engine('PrepareGame',a.args)).reused,true);await a.engine('RestoreOriginals',a.args);assert.equal(reg.read().size,2);
 assert.equal((await b.engine('ValidatePreparation',b.args)).valid,true);await b.engine('RestoreOriginals',b.args);assert.equal(reg.read().size,0);
});
test('x86 Vulkan reuses its two architecture registrations and prepares a matching launch plan',async t=>{
 const reg=registry(),f=fixture({api:'vulkan',bitness:32,registryRunner:reg.runner,vulkanLock:queue()});t.after(f.clean);
 await f.engine('PrepareGame',f.args);assert.equal(reg.read().size,2);assert.equal((await f.engine('PrepareGame',f.args)).reused,true);
 const plan=(await f.engine('GetLaunchEnvironment',f.args)).plan;assert.equal(plan.bitness,32);assert.ok(plan.files['VkLayer_feed_vk32.dll']);
 await f.engine('RestoreOriginals',f.args);assert.equal(reg.read().size,0);
});
function sample(){
 const root=path.resolve('isolated'),executable=path.join(root,'Game.exe'),host=path.join(root,'host64','dlss5-feed-host64.exe'),token='a'.repeat(32);
 const components={'renodx-dlss5.addon64':'b'.repeat(64),'syncore-renodx-control.addon64':'c'.repeat(64)};
 const expected={pid:123,started:10000,executable,components,companion:{executable:host,sha256:'d'.repeat(64),feederSha256:'e'.repeat(64)}};
 const proof={version:2,pid:123,startedUnixMs:10000,executable,token,consumerLog:'',feederLog:'',transport:{pid:456,parentPid:123,startedUnixMs:11000,executable:host,sha256:'d'.repeat(64),gameFeeder:{path:path.join(root,'dlss5-feed.addon32'),sha256:'e'.repeat(64)}},components:Object.entries(components).map(([name,sha256])=>({name,sha256,path:path.join(root,'host64',name)}))};return {expected,proof,token};
}
test('companion attests both original game and private host, preserving distinct identities',()=>{const s=sample();assert.equal(verifyAttestation(s.proof,s.expected,s.token),s.proof);});
for(const [name,change] of [
 ['parent',p=>p.transport.parentPid++],['host hash',p=>p.transport.sha256='f'.repeat(64)],['host path',p=>p.transport.executable+='other'],
 ['game addon',p=>p.transport.gameFeeder.sha256='f'.repeat(64)],['game addon path',p=>p.transport.gameFeeder.path+='other'],
 ['reused PID',p=>p.startedUnixMs+=2000],['host predates game',p=>p.transport.startedUnixMs=100],['host PID',p=>p.transport.pid=123],
 ['module outside host',p=>p.components[0].path=path.join(path.dirname(p.executable),'renodx-dlss5.addon64')]
])test('companion rejects wrong '+name,()=>{const s=sample();change(s.proof);assert.throws(()=>verifyAttestation(s.proof,s.expected,s.token));});
test('x86 installs consumer/control only in host64, resets OFF on reuse, restores originals',async t=>{
 const f=fixture({bitness:32});t.after(f.clean);await f.engine('PrepareGame',f.args);
 const host=path.join(f.gameDir,'host64');assert.ok(fs.existsSync(path.join(host,'syncore-renodx-control.addon64')));
 assert.equal(fs.existsSync(path.join(f.gameDir,'syncore-renodx-control.addon64')),false);assert.ok(fs.existsSync(path.join(f.gameDir,'dlss5-feed.addon32')));
 assert.match(fs.readFileSync(path.join(host,'ReShade.ini'),'utf8'),/NeuralUplift=0/);assert.equal((await f.engine('PrepareGame',f.args)).reused,true);
 assert.match(fs.readFileSync(path.join(host,'ReShade.ini'),'utf8'),/NeuralUplift=0/);assert.equal((await f.engine('RestoreOriginals',f.args)).restored,true);
 assert.equal(fs.existsSync(path.join(host,'syncore-renodx-control.addon64')),false);assert.equal(fs.readFileSync(path.join(f.gameDir,'nvngx_dlss.dll'),'utf8'),'original');
});
