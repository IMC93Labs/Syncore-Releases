'use strict';
// The complete, hashed upstream distribution is the payload source, not a new NR catalog.
const fs=require('fs'),path=require('path'),{execFile}=require('child_process');
const components=require('./upstream/src/core/runtime-components');
const scan=require('./upstream/src/core/scan'),guards=require('./upstream/src/core/install-guards');
const opti=require('./upstream/src/core/optiscaler');
const release=Object.freeze({version:'2.2.9',url:'https://github.com/rakanki911/DLSS5-Swapper/releases/download/v2.2.9/DLSS5-Swapper-2.2.9-portable.exe',sha256:'6b064ecba6e487a87302c1d75c3fd2d8189e78fdf3c91e705eee3d4539ae23c8'});
const defaultRoot=()=>path.join(process.env.LOCALAPPDATA||require('os').homedir(),'SynCore','Dlss5','SwapperComponents');
const run=(file,args)=>new Promise((resolve,reject)=>execFile(file,args,{windowsHide:true,timeout:120000,maxBuffer:1024*1024},(e,out)=>e?reject(e):resolve(out)));
async function assertGpu(){
  const rows=await guards.gpuInfo();
  if(!rows?.some(r=>/\bGeForce\s+RTX\s+(?:40|50)\d{2}\b/i.test(r.name)))throw Object.assign(Error('No disponible en esta GPU'),{code:'UnavailableGpu'});
}
function inventory(root){
  const result={};
  function walk(dir){for(const e of fs.readdirSync(dir,{withFileTypes:true})){
    const file=path.join(dir,e.name);if(e.isSymbolicLink())throw Error('Redirected payload');
    if(e.isDirectory())walk(file);else result[path.relative(root,file)]=components.digest(file);
  }}walk(root);return result;
}
function reviewedFamily(rows){
  const families=new Set((rows||[]).map(row=>/\bGeForce\s+RTX\s+(40|50)\d{2}\b/i.exec(row.name||'')?.[1]).filter(Boolean));
  if(families.size!==1)throw Object.assign(Error('No se pudo determinar una única familia GPU para el runtime NR'),{code:'AmbiguousGpu'});
  return 'rtx'+[...families][0];
}
// The historical Swapper distribution ships an older Feeder. Keep its NR runtime and consumer untouched and replace only the
// Feeder files with the pinned, hash-verified release in a derived payload (unchanged files are hard links, never edited in place).
function mirror(from,to){
  for(const e of fs.readdirSync(from,{withFileTypes:true})){
    const source=path.join(from,e.name),target=path.join(to,e.name);if(e.isSymbolicLink())throw Error('Redirected payload');
    if(e.isDirectory()){fs.mkdirSync(target,{recursive:true});mirror(source,target);}
    else{try{fs.linkSync(source,target);}catch{fs.copyFileSync(source,target);}}
  }
}
async function overlayPinnedFeeder(payload,root,ensureFeeder){
  const pinnedRoot=await ensureFeeder(root),pinned=path.join(pinnedRoot,'feeder'),pinnedInventory=inventory(pinned);
  const key=require('crypto').createHash('sha256').update(path.resolve(payload)+'|'+JSON.stringify(pinnedInventory)).digest('hex').slice(0,16);
  const base=path.join(root,'overlay-'+key),target=path.join(base,'payload'),receipt=path.join(base,'receipt.json');
  try{const prior=JSON.parse(fs.readFileSync(receipt,'utf8'));if(JSON.stringify(prior.files)===JSON.stringify(inventory(target)))return target;}catch{}
  fs.rmSync(base,{recursive:true,force:true});fs.mkdirSync(target,{recursive:true});
  mirror(payload,target);
  for(const rel of Object.keys(pinnedInventory)){
    const destination=path.join(target,'feeder',rel);fs.mkdirSync(path.dirname(destination),{recursive:true});
    fs.rmSync(destination,{force:true});fs.copyFileSync(path.join(pinned,rel),destination);
  }
  fs.writeFileSync(receipt,JSON.stringify({files:inventory(target)}));
  return target;
}
async function ensurePayload(root=defaultRoot(),{gpuRows=null,independent=null,feeder=null}={}){
  root=path.resolve(root);fs.mkdirSync(root,{recursive:true});
  if(fs.realpathSync(root).toLowerCase()!==root.toLowerCase())throw Error('Redirected component cache');
  const archive=path.join(root,'Swapper-'+release.version+'.exe'),outer=path.join(root,'distribution');
  const family=reviewedFamily(gpuRows||await guards.gpuInfo());
  if(family==='rtx50'||!components.cached(archive,release.sha256)){
    // The historical distribution is no longer public. Acquire reviewed components,
    // never an unreviewed mirror or an arbitrary latest consumer.
    const result=await (independent||require('./component-payload').ensure)(root,{family});
    const source=scan.scanSource(result.payload);
    if(!source.ok||!source.hasNeuralRendering||!source.feeder.releaseVerified)throw Object.assign(Error('Payload de componentes incompleto'),{code:'MissingPayload'});
    return {payload:result.payload,source,root,release:{...release,source:'independent-components',family,revision:result.revision}};
  }
  let inner=path.join(root,'application'),payload=path.join(inner,'resources','payload');const receipt=path.join(root,'payload-hashes.json');
  let valid=false;
  try{const prior=JSON.parse(fs.readFileSync(receipt,'utf8'));if(prior.directory){inner=path.resolve(prior.directory);if(!inner.startsWith(root+path.sep))throw Error('Invalid payload root');payload=path.join(inner,'resources','payload');}valid=prior.archive===release.sha256&&JSON.stringify(prior.files)===JSON.stringify(inventory(payload));}catch{}
  if(!valid){
    inner=path.join(root,'application-'+require('crypto').randomUUID());payload=path.join(inner,'resources','payload');
    // Extract data only: never run the NSIS/Electron program. Re-extract trusted bytes after any cache change.
    const seven=path.join(__dirname,'runtime','7zip','7z.exe');
    await run(seven,['x',archive,'-o'+outer,'-y','$PLUGINSDIR/app-64.7z']);
    await run(seven,['x',path.join(outer,'$PLUGINSDIR','app-64.7z'),'-o'+inner,'-y','resources/payload/*']);
    fs.writeFileSync(receipt,JSON.stringify({archive:release.sha256,directory:inner,files:inventory(payload)}));
  }
  let source=scan.scanSource(payload);
  if(!source.ok||!source.hasNeuralRendering)throw Object.assign(Error('Payload upstream incompleto'),{code:'MissingPayload'});
  if(!source.feeder.releaseVerified){
    payload=await overlayPinnedFeeder(payload,root,feeder||(r=>require('./component-payload').ensureFeeder(r)));source=scan.scanSource(payload);
    if(!source.ok||!source.hasNeuralRendering||!source.feeder.releaseVerified)throw Object.assign(Error('Payload upstream incompleto'),{code:'MissingPayload'});
    return {payload,source,root,release:{...release,feederOverlay:source.feeder.version}};
  }
  return {payload,source,root,release};
}
async function configuration(gameDir,analysis,{root=defaultRoot(),preparedPayload=null}={}){
  const target=analysis.chosen,route=analysis.recommendedRoute;
  if(!target||!route)throw Object.assign(Error('Juego no compatible'),{code:'Unsupported'});
  await guards.assertGameClosed(gameDir,target.path);
  const data=preparedPayload||await ensurePayload(root),source=data.source;
  const config={gameDir,exePath:target.path,api:target.api,apiLabel:target.apiLabel,bitness:target.bitness,route,source,installReShade:true};
  if(target.api==='vulkan')config.vulkanLayerTarget=path.join(root,'ReShade-Vulkan');
  const setup=fs.readdirSync(data.payload).find(n=>/^ReShade_Setup_.*_Addon\.exe$/i.test(n));
  if(setup)config.reshadeSetup=path.join(data.payload,setup);
  if(route==='feeder'){
    if(!(target.bitness===32?source.feeder.ok32:source.feeder.ok64))throw Object.assign(Error('Feeder upstream incompleto'),{code:'MissingPayload'});
    const missing=components.missingVCRuntime(target.bitness,path.dirname(target.path));
    if(target.bitness===32)missing.push(...components.missingVCRuntime(64,path.join(path.dirname(target.path),'host64')));
    if(missing.length)throw Object.assign(Error('Runtime Microsoft Visual C++ ausente: '+missing.join(', ')),{code:'MissingVCRuntime'});
    if(['d3d8','d3d9','ddraw'].includes(target.api))source.feeder.dgVoodooDir=await components.ensureDgVoodoo(root);
    try{source.feeder.lumeniteRoot=await components.ensureLumenite(root);}catch{source.feeder.lumeniteRoot=null;} // Original VORT fallback.
  }
  if(route==='optiscaler')config.optiRoot=await opti.ensureOptiScaler(root,opti.RELEASE.version);
  return config;
}
module.exports={release,defaultRoot,assertGpu,ensurePayload,overlayPinnedFeeder,configuration,inventory,reviewedFamily};
