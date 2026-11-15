'use strict';
// A process-owned Windows mutex: abandoned ownership is released by Windows.
// PowerShell is a transient mutex holder only; it accepts no commands from stdin.
const {spawn}=require('child_process'),crypto=require('crypto'),path=require('path');
async function withMutex(directory,work){
 const suffix=crypto.createHash('sha256').update(path.resolve(directory).toLowerCase()).digest('hex');
 const script=`$ErrorActionPreference='Stop';$m=[Threading.Mutex]::new($false,'Global\\SYNCORE.NR.Vulkan.${suffix}');$held=$false;try{try{$held=$m.WaitOne(10000)}catch [Threading.AbandonedMutexException]{$held=$true};if(-not $held){exit 2};[Console]::Out.WriteLine('LOCKED');[Console]::Out.Flush();[Console]::ReadLine()|Out-Null}finally{if($held){$m.ReleaseMutex()};$m.Dispose()}`;
 const child=spawn('powershell.exe',['-NoLogo','-NoProfile','-NonInteractive','-EncodedCommand',Buffer.from(script,'utf16le').toString('base64')],{windowsHide:true,stdio:['pipe','pipe','pipe']});
 child.stdin.on('error',()=>{});child.stderr.on('data',()=>{});let output='',ready=false;
 const exited=new Promise(resolve=>{child.once('exit',resolve);child.once('error',resolve);});
 try{
  await new Promise((resolve,reject)=>{
   const timer=setTimeout(()=>reject(Error('Vulkan mutex timeout')),15000);
   child.once('error',error=>{clearTimeout(timer);reject(error);});
   child.once('exit',()=>{clearTimeout(timer);if(!ready)reject(Error('Vulkan mutex unavailable'));});
   child.stdout.on('data',data=>{output+=data.toString();if(output.length>512){clearTimeout(timer);reject(Error('Invalid mutex response'));}else if(output.includes('LOCKED')){ready=true;clearTimeout(timer);resolve();}});
  });
  const assertHeld=()=>{if(child.exitCode!==null||child.signalCode)throw Error('Vulkan mutex lost');};
  return await work(assertHeld);
 }finally{
  child.stdin.end('RELEASE\n');
  let timer;await Promise.race([exited,new Promise(resolve=>{timer=setTimeout(()=>{child.kill();resolve();},2000);})]);clearTimeout(timer);
 }
}
module.exports={withMutex};
