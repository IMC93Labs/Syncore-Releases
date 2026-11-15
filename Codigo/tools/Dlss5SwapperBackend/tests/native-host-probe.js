'use strict';
// Isolated real callback test. No game or production GPU guard bypass over IPC.
const fs=require('fs'),path=require('path'),{spawn}=require('child_process');
const {HeadlessBridge}=require('../live-control');
(async()=>{
 const dir=path.resolve(process.argv[2]);
 if(!dir.includes(path.join('artifacts','dlss5-swapper-integration','native-host')))throw Error('Isolated host only');
 let bridge=await new HeadlessBridge({strict:true}).open(path.join(dir,'profile'),'SynCoreNR');
 const host=spawn(path.join(dir,'host.exe'),[],{cwd:dir,windowsHide:true,stdio:['ignore','pipe','pipe']});
 let output='';host.stdout.on('data',d=>output+=d);host.stderr.on('data',d=>output+=d);
 const exit=new Promise(r=>host.on('exit',code=>r(code)));
 bridge.pid=host.pid;
 if(process.argv[3]==='attest')bridge.session={pid:host.pid,started:Date.now(),executable:path.join(dir,'host.exe'),components:Object.fromEntries(['renodx-dlss5.addon64','syncore-renodx-control.addon64','nvngx_dlssnr.dll'].map(name=>[name,require('../engine').hash(path.join(dir,name))]))};
 const report={pid:host.pid,physicalNR:false,transitions:[]};
 try {
   const deadline=Date.now()+20000;
   while(!bridge.status&&Date.now()<deadline)await new Promise(r=>setTimeout(r,100));
   report.initial=bridge.status;
   report.sessionEvidence=bridge.proof?{pid:bridge.proof.pid,executable:bridge.proof.executable,startedUnixMs:bridge.proof.startedUnixMs,components:bridge.proof.components}:null;
   if(process.argv[3]==='attest'&&!bridge.proof)throw Error('No authenticated native session');
   if(!bridge.status)throw Error('No native callback status');
   for(const enabled of [false,true,false]){
     const state=await bridge.set(enabled);report.transitions.push({enabled,time:new Date().toISOString(),readback:state.nrTools.find(t=>t.id===103).value,active:false});
   }
   if(process.argv[4]==='recover'){
     await bridge.set(true);const session=bridge.session;
     await bridge.close();await new Promise(r=>setTimeout(r,1200));
     bridge=await new HeadlessBridge({pid:host.pid,strict:true,session}).open(path.join(dir,'profile'),'SynCoreNR');
     const deadline=Date.now()+10000;
     while(!bridge.proof&&Date.now()<deadline)await new Promise(r=>setTimeout(r,100));
     const readback=bridge.status?.nrTools.find(t=>t.id===103)?.value;
     if(!bridge.proof||readback!==0)throw Error('Disconnect did not recover to OFF');
     report.disconnectRecovery={sessionVerified:true,readback,time:new Date().toISOString()};
   }
 }catch(e){report.error=e.message;report.expectedRejection=process.argv[3]==='reject'&&!bridge.status&&e.message==='No native callback status';if(!report.expectedRejection)process.exitCode=1;}
 finally{await bridge.close();report.exitCode=await exit;report.output=output;fs.writeFileSync(path.join(dir,'callback-result.json'),JSON.stringify(report,null,2));console.log(JSON.stringify(report));}
})().catch(e=>{console.error(e);process.exitCode=1;});
