'use strict';
// Opt-in diagnostics only, installed/restored by the existing game transaction.
const fs=require('fs'),path=require('path'),crypto=require('crypto');
const core=require('./upstream/src/core/apply');
const pin=JSON.parse(fs.readFileSync(path.join(__dirname,'native/diagnostics-pin.json'),'utf8').replace(/^\uFEFF/,''));
async function install(manifest,dir,exeDir,{preserveDepth=false}={}) {
  const source=path.join(__dirname,'native',pin.file);
  if(crypto.createHash('sha256').update(fs.readFileSync(source)).digest('hex')!==pin.sha256)
    throw Object.assign(new Error('Input diagnostic checksum mismatch'),{code:'IncompatibleDiagnostics'});
  await core.copyTracked(manifest,dir,source,path.join(exeDir,pin.file));
  await core.enableAddonInIni(exeDir,pin.file,()=>{},dir,manifest);
  if(preserveDepth){
    const ini=require('./upstream/src/core/feeder-config'),file=path.join(exeDir,'ReShade.ini');
    await core.writeTracked(manifest,dir,file,ini.setIni(ini.readText(file),'DEPTH','DepthCopyBeforeClears','1'),{kind:'config'});
  }
}
module.exports={install};
