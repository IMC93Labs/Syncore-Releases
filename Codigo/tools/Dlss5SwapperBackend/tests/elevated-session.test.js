'use strict';
const test=require('node:test'),assert=require('node:assert/strict'),path=require('path'),net=require('net');
const fixture=require('./fixture'),{assertSession,verifyAttestation}=require('../live-session'),{HeadlessBridge}=require('../live-control');
function sample(root){
 const executable=path.join(root,'Game.exe'),token='a'.repeat(32),components={'renodx-dlss5.addon64':'b'.repeat(64),'syncore-renodx-control.addon64':'c'.repeat(64),'nvngx_dlssnr.dll':'d'.repeat(64)};
 const expected={pid:731,started:Date.now()-1000,executable,components};
 const proof={version:1,pid:731,startedUnixMs:expected.started,executable,token,components:Object.entries(components).map(([name,sha256])=>({name,sha256,path:path.join(root,name)})),consumerLog:'real source lines',feederLog:''};
 return {expected,proof,token};
}
test('elevated session uses renderer identity without querying foreign processes',async t=>{
 const f=fixture();t.after(f.clean);const args={pid:731,started:new Date().toISOString()};
 const expected=await assertSession(args,f.gameDir,{game:{exe:'Game.exe'}});
 assert.equal(expected.executable,path.join(f.gameDir,'Game.exe'));assert.equal(expected.pid,731);
 await assert.rejects(assertSession({...args,pid:0},f.gameDir,{game:{exe:'Game.exe'}}));
 await assert.rejects(assertSession(args,f.gameDir,{game:{exe:'../escape.exe'}}));
});
for(const [name,change] of [
 ['PID',p=>p.pid++],['PID reuse/start time',p=>p.startedUnixMs-=2000],['executable',p=>p.executable+='other'],
 ['nonce',p=>p.token='f'.repeat(32)],['consumer hash',p=>p.components[0].sha256='0'.repeat(64)],
 ['module path',p=>p.components[0].path+='other'],['missing control',p=>p.components.splice(1,1)],
 ['duplicate module',p=>p.components[1]=p.components[0]],['oversized evidence',p=>p.consumerLog='x'.repeat(25000)]
])test('rejects elevated renderer evidence with incorrect '+name,t=>{
 const f=fixture();t.after(f.clean);const s=sample(f.gameDir);change(s.proof);assert.throws(()=>verifyAttestation(s.proof,s.expected,s.token));
});
test('authenticated pipe accepts OFF/ON readback, relays source evidence, rejects stale session and clears on disconnect',async t=>{
 const f=fixture();t.after(f.clean);const s=sample(f.gameDir);
 const bridge=await new HeadlessBridge({pid:s.expected.pid,strict:true,session:s.expected}).open(path.join(f.root,'elevated'),'SynCoreNR');t.after(()=>bridge.close());
 s.proof.token=bridge.secret;assert.notEqual(bridge.secret,bridge.token);const socket=net.connect(bridge.pipeName);await new Promise(r=>socket.once('connect',r));t.after(()=>socket.destroy());
 let enabled=false;
 const send=()=>{const raw={epoch:1,effects:false,tools:[],bridgeProtocol:1,consumer:'6.5.3',pid:s.expected.pid,session:s.proof,nrAvailable:true,nrEnabled:true,nrReason:'',nrTools:Array.from({length:11},(_,i)=>({id:101+i,kind:[2,3,10].includes(i)?1:0,available:true,effect:'RenoDX',name:'fixture',min:0,max:1,step:1,value:i===2&&enabled?1:0}))};const body=Buffer.from(JSON.stringify(raw)),h=Buffer.alloc(8);h.writeUInt32LE(0x31534c44);h.writeUInt32LE(body.length,4);socket.write(Buffer.concat([h,body]));};
 socket.on('data',data=>{if(data.readUInt32LE(0)===0x31434c44){enabled=data.readFloatLE(20)===1;send();}});
 send();await new Promise(r=>setTimeout(r,50));assert.equal(bridge.proof.executable,s.expected.executable);
 for(const value of [false,true,false])assert.equal((await bridge.set(value)).nrTools[2].value,value?1:0);
 assert.equal(bridge.proof.consumerLog,'real source lines');
 s.proof.startedUnixMs-=3000;const closed=new Promise(r=>socket.once('close',r));send();await closed;await new Promise(r=>setTimeout(r,20));
 assert.equal(bridge.proof,null);await assert.rejects(bridge.set(true),/No live consumer/);
});
