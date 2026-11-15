'use strict';
// Native DX11 only. The existing consumer/transport remains the ON/OFF authority.
const fs=require('fs'),path=require('path');
const components=require('./upstream/src/core/runtime-components');
const core=require('./upstream/src/core/apply');
const pin=Object.freeze({version:'1.4.12',name:'dlss5-bridge.addon64',url:'https://github.com/NIGos/dlss5-bridge/releases/download/v1.4.12/dlss5-bridge.addon64',sha256:'4f2acecc1026ae89ac0b92767be66ceea2662ad0ef88710b89c7da7840d548d4'});
const config='# dlss5-bridge keep\nsource=off\nsynth=0\nvk_mirror=1\nstage=3\nmode=2\nskip_game=1\nskip_exe=2\nflags=-1\nngx_loader=1\n';
function applicable(analysis){const t=analysis.chosen;return t?.bitness===64&&((t.api==='dxgi'&&t.apiLabel==='DirectX 11')||t.api==='vulkan')&&analysis.primaryDlss?.bitness===64&&require('./upstream/src/shared/install-routes').nativeDlssPresent(analysis);}
async function acquire(root){
 const bundled=path.join(__dirname,'native',pin.name);
 if(components.cached(bundled,pin.sha256))return bundled;
 root=path.resolve(root);fs.mkdirSync(root,{recursive:true});
 if(fs.realpathSync(root).toLowerCase()!==root.toLowerCase())throw Error('Redirected component cache');
 const dir=path.join(root,'native-mirror-'+pin.version);
 fs.mkdirSync(dir,{recursive:true});if(fs.realpathSync(dir).toLowerCase()!==dir.toLowerCase())throw Error('Redirected mirror cache');
 const file=path.join(dir,pin.name);
 if(fs.existsSync(file)&&fs.lstatSync(file).isSymbolicLink())throw Error('Redirected mirror file');
 if(!components.cached(file,pin.sha256))await components.fetchVerified(pin.url,pin.sha256,file);
 return file;
}
async function install(manifest,gameDir,exePath,file){
 if(!components.cached(file,pin.sha256))throw Error('IncompatibleNativeMirror');
 const dir=path.dirname(exePath),addon=path.join(dir,pin.name),cfg=path.join(dir,'dlss5-bridge.cfg');
 const validConfig=()=>{const text=fs.readFileSync(cfg,'utf8');return text===config||(manifest.nativeMirror?.sha256===pin.sha256&&[config,config.replace('skip_exe=2\n','')].flatMap(value=>[value,value.replace('vk_mirror=1\n','')]).flatMap(value=>[value,value.replace('source=off','source=mirror')]).includes(text));};
 for(const [target,valid] of [[addon,()=>components.cached(addon,pin.sha256)],[cfg,validConfig]]){
  if(fs.existsSync(target)&&!valid())throw Error('ForeignNativeMirror');
 }
 await core.copyTracked(manifest,gameDir,file,addon);
 await core.writeTracked(manifest,gameDir,cfg,config,{kind:'config'});
 await core.enableAddonInIni(dir,pin.name,()=>{},gameDir,manifest);
 manifest.nativeMirror={version:pin.version,sha256:pin.sha256};
 await core.saveActiveManifest(gameDir,manifest);
}
async function setSource(gameDir,manifest,receipt,enabled){
 if(manifest.nativeMirror?.sha256!==pin.sha256)throw Error('UnverifiedNativeMirror');
 const file=path.join(path.dirname(path.join(gameDir,manifest.game.exe)),'dlss5-bridge.cfg');
 const text=fs.readFileSync(file,'utf8');if(!/^source=(off|mirror)\r?$/m.test(text))throw Error('InvalidNativeMirrorSource');
 await require('./live-control').writeConfiguration(gameDir,file,text.replace(/^source=(off|mirror)\r?$/m,'source='+(enabled?'mirror':'off')),receipt);
}
module.exports={pin,config,applicable,acquire,install,setSource};
