'use strict';
// Shared Vulkan registration participates in the existing game transaction.
// DLLs remain as verified cache after the last user; only active registration is removed.
const fs=require('fs'),path=require('path'),crypto=require('crypto'),{execFile}=require('child_process');
const journal=require('./file-journal'),{withMutex}=require('./vulkan-mutex');
const pe=require('./pe');
const KEY='HKCU\\Software\\Khronos\\Vulkan\\ImplicitLayers';
const defaultDirectory=()=>path.join(process.env.LOCALAPPDATA||require('os').homedir(),'SynCore','Dlss5','SwapperComponents','ReShade-Vulkan');
const hash=bytes=>crypto.createHash('sha256').update(bytes).digest('hex');
const samePath=(a,b)=>path.resolve(a).toLowerCase()===path.resolve(b).toLowerCase();
function problem(message){return Object.assign(Error(message),{code:'errVulkanRecovery'});}
function defaultRunner(file,args){return new Promise(resolve=>execFile(file,args,{windowsHide:true,encoding:'utf8'},(error,stdout,stderr)=>resolve({code:error?1:0,stdout:stdout||'',stderr:stderr||''})));}
function safeDirectory(dir){
 for(let current=path.resolve(dir);;current=path.dirname(current)){
  try{if(fs.lstatSync(current).isSymbolicLink())throw problem('Redirected Vulkan layer');}catch(error){if(error.code!=='ENOENT')throw error;}
  if(path.dirname(current)===current)break;
 }
}
function file(dir,name){return journal.safePath(dir,name);}
function users(dir){
 const target=file(dir,'installs.json');if(!fs.existsSync(target))return [];
 let data;try{data=JSON.parse(fs.readFileSync(target,'utf8'));}catch{throw problem('Invalid Vulkan ownership');}
 if(data.version!==1||!Array.isArray(data.games)||data.games.length>5000||data.games.some(game=>typeof game!=='string'||!path.isAbsolute(game)||game.length>32768))throw problem('Invalid Vulkan ownership');
 return data.games;
}
async function writeUsers(dir,games){
 file(dir,'installs.json.tmp');
 await journal.atomicJson(file(dir,'installs.json'),{version:1,games});
}
async function registry(runner){
 // .NET distinguishes a missing key from access denied; reg.exe's exit code alone does not.
 const script=`
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.Encoding]::UTF8
$v=@();$exists=$false
$roots=@(@{hive='HKCU';root=[Microsoft.Win32.Registry]::CurrentUser},@{hive='HKLM';root=[Microsoft.Win32.Registry]::LocalMachine},@{hive='HKLM';root=[Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine,[Microsoft.Win32.RegistryView]::Registry32);dispose=$true})
foreach($r in $roots){
 $k=$r.root.OpenSubKey('Software\\Khronos\\Vulkan\\ImplicitLayers')
 try{
  if($k){
   $exists=$true
   foreach($n in $k.GetValueNames()){
    $v+=@{hive=$r.hive;name=$n;kind=$k.GetValueKind($n).ToString();value=$k.GetValue($n,$null,[Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)}
   }
  }
 }finally{if($k){$k.Dispose()};if($r.dispose){$r.root.Dispose()}}
}
@{exists=$exists;values=$v}|ConvertTo-Json -Depth 4 -Compress
`;
 const result=await runner('powershell.exe',['-NoLogo','-NoProfile','-NonInteractive','-EncodedCommand',Buffer.from(script,'utf16le').toString('base64')]);
 if(result.code!==0)throw problem('Cannot read Vulkan registry');
 let data;try{data=JSON.parse(result.stdout.replace(/^\uFEFF/,''));}catch{throw problem('Invalid Vulkan registry response');}
 if(typeof data.exists!=='boolean'||!Array.isArray(data.values)||data.values.length>4096)throw problem('Invalid Vulkan registry response');
 return data.values;
}
function valueAt(values,target){
 const found=values.filter(value=>(!value.hive||value.hive==='HKCU')&&typeof value.name==='string'&&samePath(value.name,target));
 if(found.length>1)throw problem('Ambiguous Vulkan registry');
 if(!found.length)return null;
 if(found[0].kind!=='DWord'||found[0].value!==0)throw problem('Vulkan registration changed externally');
 return 0;
}
async function writeRegistry(runner,target,value,assertHeld){
 assertHeld();const result=await runner('reg.exe',value===null?['delete',KEY,'/v',target,'/f']:['add',KEY,'/v',target,'/t','REG_DWORD','/d','0','/f']);assertHeld();
 if(result.code!==0)throw problem('Vulkan registration write failed');
}
async function existing(runner=defaultRunner){
 const values=await registry(runner);
 return values.find(value=>value.kind==='DWord'&&value.value===0&&typeof value.name==='string'&&/reshade.*\.json$/i.test(value.name)&&fs.existsSync(value.name))?.name||null;
}
function validateUndo(action,gameDir,expectedDirectory=defaultDirectory()){
 if(action?.type!=='vulkan-membership'||!samePath(action.directory,expectedDirectory)||!samePath(action.gameDir,gameDir)||!['add','remove'].includes(action.operation)||typeof action.beforeMember!=='boolean'||!action.hashes||!Array.isArray(action.registry)||!action.registry.length||action.registry.length>2)throw problem('Invalid Vulkan rollback scope');
 safeDirectory(action.directory);
 const entries=Object.entries(action.hashes);
 if(entries.length<2||entries.length>4||entries.some(([name,digest])=>!/^ReShade(?:32|64)\.(?:dll|json)$/.test(name)||typeof digest!=='string'||!/^([a-f0-9]{64})$/.test(digest)))throw problem('Invalid Vulkan rollback assets');
 const seen=new Set();
 for(const item of action.registry){if(!/^ReShade(?:32|64)\.json$/.test(item.name)||seen.has(item.name)||(item.value!==null&&item.value!==0)||!action.hashes[item.name]||!action.hashes[item.name.replace('.json','.dll')])throw problem('Invalid Vulkan rollback registry');seen.add(item.name);}
}
function validateAssets(info,expectedDirectory=defaultDirectory()){
 if(!info?.owned)return true;
 try{if(!samePath(info.dir,expectedDirectory))return false;if(!info.hashes)return true; // Earlier manifests have no layer digest map.
 safeDirectory(info.dir);const entries=Object.entries(info.hashes);return entries.length>=2&&entries.length<=4&&entries.every(([name,digest])=>/^ReShade(?:32|64)\.(dll|json)$/.test(name)&&/^[a-f0-9]{64}$/.test(digest)&&hash(fs.readFileSync(file(info.dir,name)))===digest);}catch{return false;}
}
async function rollback(action,gameDir,{targetDir=defaultDirectory(),runner=defaultRunner,lock=withMutex}={}){
 validateUndo(action,gameDir,targetDir);
 return lock(targetDir,async assertHeld=>{
  const current=users(targetDir),had=current.some(game=>samePath(game,gameDir));
  let restored=current;
  if(action.beforeMember&&!had)restored=[...current,path.resolve(gameDir)];
  if(!action.beforeMember&&had)restored=current.filter(game=>!samePath(game,gameDir));
  if(!validateAssets({owned:true,dir:targetDir,hashes:action.hashes},targetDir))throw problem('Vulkan rollback assets changed');
  const values=await registry(runner);assertHeld();
  const changes=action.registry.map(item=>({name:item.name,current:valueAt(values,file(targetDir,item.name)),desired:restored.length?0:item.value}));
  // Preserve owners that committed after the interrupted transaction.
  if(JSON.stringify(restored)!==JSON.stringify(current)){assertHeld();await writeUsers(targetDir,restored);}
  for(const change of changes)if(change.current!==change.desired)await writeRegistry(runner,file(targetDir,change.name),change.desired,assertHeld);
 });
}
function recovery({targetDir=defaultDirectory(),runner=defaultRunner,lock=withMutex}={}){return {validate:(action,gameDir)=>validateUndo(action,gameDir,targetDir),rollback:(action,gameDir)=>rollback(action,gameDir,{targetDir,runner,lock})};}
async function register({sourceDir,targetDir,gameDir,bitness=64,runner=defaultRunner,lock=withMutex}){
 safeDirectory(targetDir);await fs.promises.mkdir(targetDir,{recursive:true});
 return lock(targetDir,async assertHeld=>{
  const values=await registry(runner);assertHeld();
  function architecture(name){
   try{const json=JSON.parse(fs.readFileSync(name,'utf8')),library=path.resolve(path.dirname(name),json.layer.library_path);const bits=pe.getBitness(library);if(bits)return bits;}catch{}
   return Number(path.basename(name).match(/^ReShade(32|64)\.json$/i)?.[1])||null;
  }
  const active=values.filter((value,index)=>value.kind==='DWord'&&value.value===0&&typeof value.name==='string'&&/reshade.*\.json$/i.test(value.name)&&fs.existsSync(value.name)&&
    (!architecture(value.name)||architecture(value.name)===bitness)&&values.findIndex(other=>other.hive===value.hive&&other.name===value.name)===index);
  if(active.length>1)throw problem('Multiple active ReShade layers');
  const foreign=active.find(value=>value.hive==='HKLM'||!samePath(path.dirname(value.name),targetDir));
  if(foreign){if(active.some(value=>samePath(path.dirname(value.name),targetDir)))throw problem('Multiple active ReShade layers');return {manifest:foreign.name,owned:false,global:true};}
  const names=bitness===32?['ReShade64.dll','ReShade64.json','ReShade32.dll','ReShade32.json']:['ReShade64.dll','ReShade64.json'];
  const assets=names.map(name=>{
   let bytes=fs.readFileSync(path.join(sourceDir,name));
   if(name.endsWith('.json')){const data=JSON.parse(bytes.toString('utf8'));data.layer=data.layer||{};data.layer.library_path='.\\'+name.replace('.json','.dll');bytes=Buffer.from(JSON.stringify(data,null,2));}
   return {name,bytes,sha256:hash(bytes)};
  });
  const before=users(targetDir),records=names.filter(name=>name.endsWith('.json')).map(name=>({name,value:valueAt(values,file(targetDir,name))}));
  if(active.length&&!fs.existsSync(file(targetDir,'installs.json')))throw problem('Unknown Vulkan ownership');
  // Shared cache is immutable: do not replace another game's active version.
  for(const asset of assets)if(fs.existsSync(file(targetDir,asset.name))&&hash(fs.readFileSync(file(targetDir,asset.name)))!==asset.sha256)throw problem('Shared Vulkan asset mismatch');
  for(const asset of assets)if(!fs.existsSync(file(targetDir,asset.name))){assertHeld();const temp=file(targetDir,asset.name+'.tmp-'+crypto.randomUUID());await fs.promises.writeFile(temp,asset.bytes);await fs.promises.rename(temp,file(targetDir,asset.name));}
  const hashes=Object.fromEntries(assets.map(asset=>[asset.name,asset.sha256]));
  const beforeMember=before.some(game=>samePath(game,gameDir));
  await journal.captureExternal(gameDir,{type:'vulkan-membership',directory:path.resolve(targetDir),gameDir:path.resolve(gameDir),operation:'add',beforeMember,hashes,registry:records});
  if(!beforeMember){assertHeld();await writeUsers(targetDir,[...before,path.resolve(gameDir)]);}
  for(const item of records)if(item.value!==0)await writeRegistry(runner,file(targetDir,item.name),0,assertHeld);
  return {manifest:file(targetDir,bitness===32?'ReShade32.json':'ReShade64.json'),owned:true,global:true,dir:path.resolve(targetDir),hashes};
 });
}
async function detach(info,gameDir,runner=defaultRunner,{lock=withMutex,targetDir:expectedDirectory=defaultDirectory()}={}){
 if(!info?.owned||!info.dir)return false;
 const targetDir=info.dir;if(!samePath(targetDir,expectedDirectory))throw problem('Invalid Vulkan detach scope');safeDirectory(targetDir);
 return lock(targetDir,async assertHeld=>{
  const before=users(targetDir);if(!before.some(game=>samePath(game,gameDir)))throw problem('Missing Vulkan ownership');
  const values=await registry(runner);assertHeld();
  const names=['ReShade64.json','ReShade32.json'].filter(name=>fs.existsSync(file(targetDir,name)));
  const hashes=Object.fromEntries(names.flatMap(name=>[name,name.replace('.json','.dll')]).map(name=>[name,hash(fs.readFileSync(file(targetDir,name)))]));
  if(info.hashes&&!validateAssets(info,targetDir))throw problem('Shared Vulkan assets changed');
  const records=names.map(name=>({name,value:valueAt(values,file(targetDir,name))}));
  await journal.captureExternal(gameDir,{type:'vulkan-membership',directory:path.resolve(targetDir),gameDir:path.resolve(gameDir),operation:'remove',beforeMember:true,hashes,registry:records});
  const remaining=before.filter(game=>!samePath(game,gameDir));assertHeld();await writeUsers(targetDir,remaining);
  if(remaining.length)return false;
  for(const item of records)if(item.value===0)await writeRegistry(runner,file(targetDir,item.name),null,assertHeld);
  return true;
 });
}
module.exports={KEY,defaultDirectory,register,detach,existing,defaultRunner,recovery,validateUndo,validateAssets};
