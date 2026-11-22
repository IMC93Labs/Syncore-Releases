'use strict';
// Rebuild the reviewed payload from pinned component sources; never execute downloaded installers.
const fs=require('fs'),path=require('path'),crypto=require('crypto'),yauzl=require('yauzl');
const {execFile}=require('child_process');
const components=require('./upstream/src/core/runtime-components'),journal=require('./upstream/src/core/file-journal');
const pins=require('./component-sources.json');
const digest=value=>crypto.createHash('sha256').update(value).digest('hex');
function destination(root,relative){return journal.safePath(root,relative);}
async function writeVerified(root,item,bytes){
 if(digest(bytes)!==item.sha256)throw Object.assign(Error('Component file checksum: '+item.target),{code:'componentChecksum'});
 const file=destination(root,item.target);await fs.promises.mkdir(path.dirname(file),{recursive:true});
 const temporary=destination(root,item.target+'.tmp-'+crypto.randomUUID());
 await fs.promises.writeFile(temporary,bytes);await fs.promises.rename(temporary,file);
}
function verified(root,item){try{return components.cached(destination(root,item.target),item.sha256);}catch{return false;}}
async function extractSelected(archive,root,files){
 // Only explicitly pinned entries are read; zip paths never become destination paths.
 const pending=new Map(files.map(item=>[item.target,item])),seen=new Set();
 await new Promise((resolve,reject)=>yauzl.open(archive,{lazyEntries:true},(error,zip)=>{
  if(error)return reject(error);let entries=0,settled=false;
  const fail=cause=>{if(!settled){settled=true;zip.close();reject(cause);}};
  zip.on('error',fail);zip.on('end',()=>{if(!settled){settled=true;resolve();}});
  zip.on('entry',entry=>{
   if(++entries>20000)return fail(Error('Archive entry limit'));
   const name=entry.fileName.replace(/\\/g,'/');
   if(name.startsWith('/')||name.split('/').includes('..')||name.includes(':'))return fail(Error('Unsafe archive member'));
   const matching=files.filter(item=>name===item.entry||name.endsWith('/'+item.entry));
   if(!matching.length){zip.readEntry();return;}
   if(entry.uncompressedSize>200000000||entry.isEncrypted())return fail(Error('Unsupported archive member'));
   for(const item of matching){if(seen.has(item.target))return fail(Error('Ambiguous archive member'));seen.add(item.target);}
   zip.openReadStream(entry,(cause,stream)=>{
    if(cause)return fail(cause);const chunks=[];let size=0;
    stream.on('error',fail);stream.on('data',chunk=>{size+=chunk.length;if(size>200000000){stream.destroy();fail(Error('Archive size limit'));}else chunks.push(chunk);});
    stream.on('end',()=>{if(settled)return;const bytes=Buffer.concat(chunks);
     Promise.all(matching.map(item=>writeVerified(root,item,bytes))).then(()=>{for(const item of matching)pending.delete(item.target);zip.readEntry();},fail);
    });
   });
  });zip.readEntry();
 }));
 if(pending.size)throw Error('Missing pinned archive members: '+[...pending.keys()].join(', '));
}
async function runSeven(archive,output,names){
 const seven=path.join(__dirname,'runtime','7zip','7z.exe');
 await new Promise((resolve,reject)=>execFile(seven,['x',archive,'-o'+output,'-y',...names],{windowsHide:true,timeout:120000,maxBuffer:1024*1024},error=>error?reject(error):resolve()));
}
async function ensure(root,{family,manifest=pins,fetchVerified=components.fetchVerified,run=runSeven}={}){
 if(!['rtx40','rtx50'].includes(family))throw Error('Missing unambiguous GPU family');
 const sources=manifest.sources.filter(source=>!source.family||source.family===family);
 root=path.resolve(root);await fs.promises.mkdir(root,{recursive:true});
 if(fs.realpathSync(root).toLowerCase()!==root.toLowerCase())throw Error('Redirected component root');
 const revision=digest(JSON.stringify({manifest,family}));
 const payload=destination(root,'independent-'+revision.slice(0,16)+'/payload');await fs.promises.mkdir(payload,{recursive:true});
 for(const source of sources){
  const setup=source.id==='reshade'?{target:'ReShade_Setup_6.8.0_Addon.exe',sha256:source.sha256}:null;
  if(source.files.every(item=>verified(payload,item))&&(!setup||verified(payload,setup)))continue;
  const archive=destination(root,'component-archives/'+source.sha256+(setup?'.exe':'.zip'));
  destination(root,path.relative(root,archive)+'.part');
  if(!components.cached(archive,source.sha256))await fetchVerified(source.url,source.sha256,archive);
  if(!components.cached(archive,source.sha256))throw Error('Archive verification failed');
  if(setup){
   await writeVerified(payload,setup,await fs.promises.readFile(archive));
   const output=destination(root,'extract-'+source.sha256);await fs.promises.mkdir(output,{recursive:true});
   for(const item of source.files)destination(output,item.entry);
   // Fixed member names and fixed output root; this is 7-Zip, not the setup executable.
   await run(archive,output,source.files.map(item=>item.entry));
   for(const item of source.files)await writeVerified(payload,item,await fs.promises.readFile(destination(output,item.entry)));
  }else await extractSelected(archive,payload,source.files);
 }
 for(const item of manifest.support){
  if(verified(payload,item))continue;
  const file=destination(payload,item.target);destination(payload,item.target+'.part');await fetchVerified(item.url,item.sha256,file);
  if(!verified(payload,item))throw Error('Support file verification failed');
 }
 for(const item of sources.flatMap(source=>source.files).concat(manifest.support))if(!verified(payload,item))throw Error('Incomplete component payload');
 return {payload,revision};
}
// Only the pinned Feeder release, extracted and verified on its own. Used to refresh the Feeder inside a payload
// whose other components (NR runtime, consumer) must stay exactly as they are.
async function ensureFeeder(root,{manifest=pins,fetchVerified=components.fetchVerified}={}){
 const source=manifest.sources.find(item=>item.id==='feeder');
 if(!source)throw Error('Pinned Feeder source is missing');
 root=path.resolve(root);await fs.promises.mkdir(root,{recursive:true});
 if(fs.realpathSync(root).toLowerCase()!==root.toLowerCase())throw Error('Redirected component root');
 const directory=destination(root,'feeder-'+source.sha256.slice(0,16));await fs.promises.mkdir(directory,{recursive:true});
 if(source.files.every(item=>verified(directory,item)))return directory;
 const archive=destination(root,'component-archives/'+source.sha256+'.zip');
 if(!components.cached(archive,source.sha256))await fetchVerified(source.url,source.sha256,archive);
 if(!components.cached(archive,source.sha256))throw Error('Archive verification failed');
 await extractSelected(archive,directory,source.files);
 if(!source.files.every(item=>verified(directory,item)))throw Error('Incomplete Feeder payload');
 return directory;
}
module.exports={ensure,ensureFeeder,extractSelected,writeVerified,verified};
