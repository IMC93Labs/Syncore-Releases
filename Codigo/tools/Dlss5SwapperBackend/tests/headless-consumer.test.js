'use strict';
const test=require('node:test'),assert=require('node:assert/strict'),fs=require('fs'),path=require('path'),net=require('net');
const fixture=require('./fixture'),{hash}=require('../engine'),{HeadlessBridge}=require('../live-control');
const pin=JSON.parse(fs.readFileSync(path.join(__dirname,'../native/pin.json'),'utf8').replace(/^\uFEFF/,''));
test('pinned native invisible bridge, consumer, tracked config, startup OFF and original restore',async t=>{
 const f=fixture();t.after(f.clean);
 const analysis=await f.engine('AnalyzeGame',f.args);
 assert.equal(analysis.routeCapabilities.feeder.supportsHotToggle,true);
 assert.equal(analysis.routeCapabilities.optiscaler.supportsHotToggle,false);
 await f.engine('PrepareGame',f.args);
 const installed=await f.engine('GetInstalledRoute',f.args);
 assert.ok(fs.existsSync(path.join(f.gameDir,'renodx-dlss5.addon64')));
 assert.equal(hash(path.join(f.gameDir,pin.file)),pin.sha256);
 assert.ok(installed.manifest.added.includes(pin.file));
 assert.ok(installed.manifest.added.includes('syncore-renodx-bridge.ini'));
 assert.equal(fs.existsSync(path.join(f.gameDir,'dlss5-lab-overlay.addon64')),false);
 assert.match(fs.readFileSync(path.join(f.gameDir,'ReShade.ini'),'utf8'),/NeuralUplift=0/);
 f.put('Game/reshade-shaders/user.txt','external');
 await f.engine('RestoreOriginals',f.args);
 for(const name of [pin.file,'syncore-renodx-bridge.ini','renodx-dlss5.addon64','dlss5-feed.addon64','dlss5-feed.cfg'])assert.equal(fs.existsSync(path.join(f.gameDir,name)),false,name);
 assert.equal(fs.readFileSync(path.join(f.gameDir,'reshade-shaders/user.txt'),'utf8'),'external');
});
test('repeat preparation resets runtime-saved NR ON without another backup or reinstall',async t=>{
 const f=fixture();t.after(f.clean);await f.engine('PrepareGame',f.args);
 let text=fs.readFileSync(path.join(f.gameDir,'ReShade.ini'),'utf8').replace('NeuralUplift=0','NeuralUplift=1');
 f.put('Game/ReShade.ini',text);assert.equal((await f.engine('ValidatePreparation',f.args)).valid,true);
 const before=(await f.engine('GetInstalledRoute',f.args)).manifest.replaced;
 assert.equal((await f.engine('PrepareGame',f.args)).reused,true);
 assert.match(fs.readFileSync(path.join(f.gameDir,'ReShade.ini'),'utf8'),/NeuralUplift=0/);
 assert.deepEqual((await f.engine('GetInstalledRoute',f.args)).manifest.replaced,before);
});
test('modified installed bridge blocks reuse/restore',async t=>{
 const f=fixture();t.after(f.clean);await f.engine('PrepareGame',f.args);f.put('Game/'+pin.file,'changed');
 assert.equal((await f.engine('ValidatePreparation',f.args)).valid,false);
 await assert.rejects(f.engine('PrepareGame',f.args),{code:'ExternalChange'});
});
for(const bad of [{bridgeProtocol:2},{consumer:'4.7'},{pid:999}])test('reject incompatible native status '+JSON.stringify(bad),async t=>{
 const f=fixture();t.after(f.clean);const bridge=await new HeadlessBridge({pid:123,strict:true}).open(path.join(f.root,'bridge'));t.after(()=>bridge.close());
 const socket=net.connect(bridge.pipeName);t.after(()=>socket.destroy());await new Promise(r=>socket.once('connect',r));
 const body=Buffer.from(JSON.stringify({bridgeProtocol:1,consumer:'6.5.3',pid:123,...bad})),h=Buffer.alloc(8);h.writeUInt32LE(0x31534c44);h.writeUInt32LE(body.length,4);
 const closed=new Promise(r=>socket.once('close',r));socket.write(Buffer.concat([h,body]));await closed;
 assert.equal(bridge.status,null);
});
test('readback timeout does not report command flag as enabled or runtime active',async t=>{
 const f=fixture();t.after(f.clean);const bridge=await new HeadlessBridge().open(path.join(f.root,'timeout'));t.after(()=>bridge.close());
 const socket=net.connect(bridge.pipeName);t.after(()=>socket.destroy());await new Promise(r=>socket.once('connect',r));
 while(!bridge.client)await new Promise(r=>setTimeout(r,5));
 bridge.status={epoch:1,nrAvailable:true,nrTools:[{id:103,kind:1,min:0,max:1,available:true,value:0}]};
 await assert.rejects(bridge.set(true,100),/Readback timeout/);assert.equal(bridge.status.nrTools[0].value,0);
});

test('set waits for the status stream to come back after the Feeder opens its session, but never commands a stale consumer',async t=>{
 const f=fixture();t.after(f.clean);const bridge=await new HeadlessBridge().open(path.join(f.root,'fresh-wait'));t.after(()=>bridge.close());
 const socket=net.connect(bridge.pipeName);t.after(()=>socket.destroy());await new Promise(r=>socket.once('connect',r));
 while(!bridge.client)await new Promise(r=>setTimeout(r,5));
 const status={epoch:1,nrAvailable:true,nrTools:[{id:103,kind:1,min:0,max:1,available:true,value:0}]};
 // Stale at first, fresh after 300 ms: the command is sent (and then times out waiting for a readback, which this fixture never gives).
 bridge.status=status;bridge.lastStatusAt=Date.now()-10000;setTimeout(()=>{bridge.lastStatusAt=Date.now();},300);
 const started=Date.now();await assert.rejects(bridge.set(true,100,{freshWait:2000}),/Readback timeout/);assert.ok(Date.now()-started>=250);
 // Never fresh: still refused, after the wait.
 bridge.lastStatusAt=Date.now()-10000;const waited=Date.now();
 await assert.rejects(bridge.set(true,100,{freshWait:400}),/No live consumer/);assert.ok(Date.now()-waited>=350);
 // Default behaviour is unchanged: refused immediately.
 const immediate=Date.now();await assert.rejects(bridge.set(true,100),/No live consumer/);assert.ok(Date.now()-immediate<200);
});
