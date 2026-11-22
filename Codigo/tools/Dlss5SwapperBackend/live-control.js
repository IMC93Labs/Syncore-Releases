'use strict';
// No rendering, UI events, hotkeys or DLL swapping. Reuse upstream cfg and binary contract.
const fs=require('fs'),path=require('path'),net=require('net'),crypto=require('crypto');
const protocol=require('./upstream/src/overlay-protocol');
const ini=require('./upstream/src/core/feeder-config');
const journal=require('./upstream/src/core/file-journal');
async function writeConfiguration(gameDir,file,text,receipt){
  await journal.transaction(gameDir,async()=>{
    const receiptFile=path.join(gameDir,'_DLSS5_Backup/syncore-receipt.json'),temporary=file+'.syncore-new';
    for(const target of [file,receiptFile,temporary])await journal.capture(gameDir,target);
    fs.writeFileSync(temporary,text);fs.renameSync(temporary,file);
    receipt.files[path.relative(gameDir,file)]=crypto.createHash('sha256').update(text).digest('hex');
    await journal.atomicJson(receiptFile,receipt);
  },{join:true});
}
class HeadlessBridge {
  constructor({pid=null,strict=false,session=null}={}){this.client=null;this.status=null;this.serial=0;this.pid=pid;this.strict=strict;this.session=session;this.proof=null;}
  async open(userData,profile=path.basename(userData)){
    fs.mkdirSync(userData,{recursive:true});this.token=crypto.randomBytes(16).toString('hex');this.secret=crypto.randomBytes(16).toString('hex');
    this.endpoint=path.join(userData,'overlay-bridge.endpoint');
    this.pipeName='\\\\.\\pipe\\'+profile+'-overlay-'+this.token;
    this.server=net.createServer(socket=>{
      if(this.client){socket.destroy();return;}this.client=socket;let pending=Buffer.alloc(0);
      socket.on('error',()=>{});socket.on('close',()=>{if(this.client===socket){this.client=null;this.status=null;this.proof=null;}});
      socket.on('data',data=>{try{
        if(pending.length+data.length>128000)throw Error('Input limit');pending=Buffer.concat([pending,data]);
        while(pending.length>=8){
          if(pending.readUInt32LE(0)===0x31534c44){const n=pending.readUInt32LE(4);if(n>60000)throw Error('Status limit');if(pending.length<8+n)break;
            const raw=JSON.parse(pending.toString('utf8',8,8+n));
            if(this.strict&&(raw.bridgeProtocol!==1||raw.consumer!=='6.5.3'))throw Error('Incompatible consumer/bridge session');
            const proof=this.session?require('./live-session').verifyAttestation(raw.session,this.session,this.secret):null;
            if(this.strict&&raw.pid!==(proof?.transport?.pid??this.pid))throw Error('Incompatible renderer PID');
            const status=protocol.status(raw);this.proof=proof;this.status=status;this.lastStatusAt=Date.now();this.serial++;pending=pending.subarray(8+n);continue;}
          if(pending.length<20)break;const input=protocol.input(pending.subarray(0,20));pending=pending.subarray(20);
          if(input.action===0&&input.x===0&&input.y===0&&input.value===protocol.HELLO_VALUE)socket.write(protocol.helloReply(input.value));
          // Deliberately discard UI input. Never send pixels or open the upstream overlay.
        }
      }catch{this.status=null;this.proof=null;socket.destroy();}});
    });
    await new Promise((r,j)=>{this.server.once('error',j);this.server.listen(this.pipeName,r);});
    fs.writeFileSync(this.endpoint,this.token+'\n'+this.secret,{mode:0o600});return this;
  }
  // freshWait: right after the Feeder is switched on its first frame opens the D3D12/NGX session on the render thread,
  // which can silence the consumer's status stream for several seconds. Wait for it to come back (still requiring a fresh,
  // attested status before any command is sent) instead of failing and rolling back a perfectly healthy activation.
  async set(enabled,timeout=3000,{freshWait=0}={}){
    const live=()=>this.client&&this.status?.nrAvailable&&!(Date.now()-this.lastStatusAt>3000)&&!(this.session&&!this.proof);
    for(const limit=Date.now()+freshWait;!live()&&Date.now()<limit;)await new Promise(r=>setTimeout(r,50));
    if(!live())throw Error('No live consumer');
    const before=this.serial;this.client.write(protocol.command(this.status,{epoch:this.status.epoch,id:103,kind:1,value:enabled?1:0}));
    const deadline=Date.now()+timeout;
    while(Date.now()<deadline){if(!this.client)throw Error('Runtime disconnected');if(this.serial>before&&this.status.nrTools?.find(t=>t.id===103)?.value===(enabled?1:0))return this.status;await new Promise(r=>setTimeout(r,25));}
    throw Error('Readback timeout');
  }
  evidence(){if(!this.proof)return null;const {token,...value}=this.proof;return value;}
  async close(){this.client?.destroy();if(this.server)await new Promise(r=>this.server.close(r));
    if(this.endpoint&&fs.existsSync(this.endpoint)&&fs.readFileSync(this.endpoint,'utf8')===this.token+'\n'+this.secret)fs.unlinkSync(this.endpoint);}
}
async function setFeeder(gameDir,manifest,receipt,enabled,{timeout=10000,acknowledge=null}={}){
  const dir=path.dirname(path.join(gameDir,manifest.game.exe)),file=path.join(dir,'dlss5-feed.cfg'),log=path.join(dir,'dlss5-feed.log');
  const before=fs.existsSync(log)?fs.statSync(log).size:0,started=Date.now();
  const mode=enabled?2:manifest.game.bitness===32?1:0;
  let text=ini.configureFeed(ini.readText(file)).replace(/^mode\s*=.*$/m,'mode='+mode);
  // Actual deliveries are normally logged only every 1800 frames. Temporarily
  // request the original Feeder's delivery logs while the runtime is verified.
  if(enabled){
    if(receipt.verificationLogFramesPrevious===undefined)receipt.verificationLogFramesPrevious=Number(text.match(/^log_frames=(\d+)/m)?.[1]||3);
    // Feeder parses numbers via float: INT_MAX rounds above the signed range.
    text=text.replace(/^log_frames=.*$/m,'log_frames=1000000000');
  }else if(receipt.verificationLogFramesPrevious!==undefined){
    text=text.replace(/^log_frames=.*$/m,'log_frames='+receipt.verificationLogFramesPrevious);delete receipt.verificationLogFramesPrevious;
  }
  await writeConfiguration(gameDir,file,text,receipt);
  if(acknowledge)await acknowledge(enabled); // Test dependency only, never supplied over IPC.
  while(Date.now()-started<timeout){
    if(fs.existsSync(log)){
      // The Feeder keeps writing this log: Windows may refuse a read for a moment (EBUSY/EPERM/EACCES). Try again on the next tick.
      let stat,fd;try{stat=fs.statSync(log);if(stat.mtimeMs>=started)fd=fs.openSync(log,'r');}catch(error){if(!['EBUSY','EPERM','EACCES','ENOENT'].includes(error.code))throw error;stat=null;fd=undefined;}
      if(stat&&fd!==undefined){try{
        const offset=stat.size<before?Math.max(0,stat.size-65536):Math.max(before,stat.size-65536);
        const size=Math.min(stat.size-offset,65536),buffer=Buffer.alloc(size);fs.readSync(fd,buffer,0,size,offset);
        if(new RegExp('config: enabled=1 mode='+mode+'\\b').test(buffer.toString()))return {requested:enabled,controlReadback:true,active:false,confirmed:false};
      }catch(error){if(!['EBUSY','EPERM','EACCES'].includes(error.code))throw error;}finally{fs.closeSync(fd);}}
    }await new Promise(r=>setTimeout(r,100));
  }throw Object.assign(Error('No se confirmó el cfg reload'),{code:'ReadbackTimeout'});
}
async function finishFeederVerification(gameDir,manifest,receipt){
  if(receipt.verificationLogFramesPrevious===undefined)return;
  const file=path.join(gameDir,path.dirname(manifest.game.exe),'dlss5-feed.cfg');
  const text=ini.readText(file).replace(/^log_frames=.*$/m,'log_frames='+receipt.verificationLogFramesPrevious);
  delete receipt.verificationLogFramesPrevious;
  await writeConfiguration(gameDir,file,text,receipt);
}
module.exports={HeadlessBridge,setFeeder,finishFeederVerification,writeConfiguration};
