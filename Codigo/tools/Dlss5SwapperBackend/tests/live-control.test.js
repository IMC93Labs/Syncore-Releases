'use strict';
const test=require('node:test'),assert=require('node:assert/strict'),fs=require('fs'),path=require('path'),net=require('net');
const fixture=require('./fixture'),{HeadlessBridge,setFeeder,finishFeederVerification}=require('../live-control');
test('real named-pipe upstream hello/status/command/readback, fragmented packets and no pixels',async t=>{
  const f=fixture();t.after(f.clean);const bridge=await new HeadlessBridge().open(path.join(f.root,'profile'));
  t.after(()=>bridge.close());const client=net.connect(bridge.pipeName);await new Promise(r=>client.once('connect',r));t.after(()=>client.destroy());
  let enabled=false,receivedFrames=0;
  const status=()=>({epoch:1,effects:true,tools:[],nrAvailable:true,nrEnabled:true,nrReason:'',nrTools:Array.from({length:11},(_,i)=>({id:101+i,kind:[2,3,10].includes(i)?1:0,available:true,effect:'RenoDX',name:'Test',min:0,max:1,step:1,value:i===2&&enabled?1:0}))});
  const send=()=>{const body=Buffer.from(JSON.stringify(status())),head=Buffer.alloc(8);head.writeUInt32LE(0x31534c44,0);head.writeUInt32LE(body.length,4);client.write(head.subarray(0,3));client.write(Buffer.concat([head.subarray(3),body]));};
  client.on('data',data=>{assert.notEqual(data.readUInt32LE(0),0x31464c44);if(data.readUInt32LE(0)===0x31434c44){enabled=data.readFloatLE(20)===1;send();}else receivedFrames++;});
  send();await new Promise(r=>setTimeout(r,50));
  for(const value of [true,false,true,false])assert.equal((await bridge.set(value)).nrTools[2].value,value?1:0);
  assert.equal(receivedFrames,0);
});
test('real cfg writes and log readback keep receipt valid, no DLL swapping',async t=>{
  const f=fixture();t.after(f.clean);await f.engine('PrepareGame',f.args);
  const installed=await f.engine('GetInstalledRoute',f.args),dll=fs.readFileSync(path.join(f.gameDir,'nvngx_dlssnr.dll'));
  for(const enabled of [true,false]){
    const state=await setFeeder(f.gameDir,installed.manifest,installed.receipt,enabled,{acknowledge:async value=>{
      await new Promise(r=>setTimeout(r,20));fs.appendFileSync(path.join(f.gameDir,'dlss5-feed.log'),'config: enabled=1 mode='+(value?2:0)+'\n');}});
    assert.equal(state.requested,enabled);assert.equal(state.active,false);assert.equal((await f.engine('ValidatePreparation',f.args)).valid,true);
    if(enabled){
      assert.match(fs.readFileSync(path.join(f.gameDir,'dlss5-feed.cfg'),'utf8'),/log_frames=1000000000/);
      await finishFeederVerification(f.gameDir,installed.manifest,installed.receipt);
      assert.match(fs.readFileSync(path.join(f.gameDir,'dlss5-feed.cfg'),'utf8'),/mode=2/);
      assert.match(fs.readFileSync(path.join(f.gameDir,'dlss5-feed.cfg'),'utf8'),/log_frames=3/);
      assert.equal((await f.engine('ValidatePreparation',f.args)).valid,true);
    }
  }assert.deepEqual(fs.readFileSync(path.join(f.gameDir,'nvngx_dlssnr.dll')),dll);
  await assert.rejects(setFeeder(f.gameDir,installed.manifest,installed.receipt,true,{timeout:100}),{code:'ReadbackTimeout'});
  assert.match(fs.readFileSync(path.join(f.gameDir,'dlss5-feed.cfg'),'utf8'),/log_frames=1000000000/);
  await f.engine('PrepareGame',f.args);
  assert.match(fs.readFileSync(path.join(f.gameDir,'dlss5-feed.cfg'),'utf8'),/log_frames=3/);
});
