'use strict';
const test=require('node:test'),assert=require('node:assert/strict'),fs=require('fs'),path=require('path'),os=require('os'),crypto=require('crypto');
const component=require('../component-payload'),provider=require('../payload');
const hash=b=>crypto.createHash('sha256').update(b).digest('hex');
function crc(b){let c=0xffffffff;for(const n of b){c^=n;for(let i=0;i<8;i++)c=(c>>>1)^((c&1)?0xedb88320:0);}return (c^0xffffffff)>>>0;}
function zip(entries){const local=[],central=[];let offset=0;
 for(const [name,content] of entries){const n=Buffer.from(name),b=Buffer.from(content),l=Buffer.alloc(30),c=Buffer.alloc(46);
  l.writeUInt32LE(0x04034b50);l.writeUInt16LE(20,4);l.writeUInt32LE(crc(b),14);l.writeUInt32LE(b.length,18);l.writeUInt32LE(b.length,22);l.writeUInt16LE(n.length,26);
  c.writeUInt32LE(0x02014b50);c.writeUInt16LE(20,4);c.writeUInt16LE(20,6);c.writeUInt32LE(crc(b),16);c.writeUInt32LE(b.length,20);c.writeUInt32LE(b.length,24);c.writeUInt16LE(n.length,28);c.writeUInt32LE(offset,42);
  local.push(l,n,b);central.push(c,n);offset+=l.length+n.length+b.length;
 }const end=Buffer.alloc(22),cd=Buffer.concat(central);end.writeUInt32LE(0x06054b50);end.writeUInt16LE(entries.length,8);end.writeUInt16LE(entries.length,10);end.writeUInt32LE(cd.length,12);end.writeUInt32LE(offset,16);return Buffer.concat([...local,cd,end]);}
function fixture(t){const root=fs.mkdtempSync(path.join(os.tmpdir(),'syncore-nr-components-'));t.after(()=>{assert.ok(path.resolve(root).startsWith(path.resolve(os.tmpdir())+path.sep));assert.ok(path.basename(root).startsWith('syncore-nr-components-'));fs.rmSync(root,{recursive:true,force:true});});return root;}
test('component sources: family selection never guesses a different adapter',()=>{
 assert.equal(provider.reviewedFamily([{name:'NVIDIA GeForce RTX 4070 Laptop GPU'},{name:'Virtual Display'}]),'rtx40');
 assert.equal(provider.reviewedFamily([{name:'NVIDIA GeForce RTX 5090'}]),'rtx50');
 for(const rows of [[],[{name:'RTX 3090'}],[{name:'GeForce RTX 4070'},{name:'GeForce RTX 5090'}]])assert.throws(()=>provider.reviewedFamily(rows),{code:'AmbiguousGpu'});
});
test('cold and hot acquisition uses pinned sources without the retired distribution',async t=>{
 const root=fixture(t),bytes=zip([['nested/runtime.dll','inert runtime']]),support=Buffer.from('inert shader');let requests=0;
 const manifest={sources:[{id:'runtime',url:'https://example.invalid/runtime.zip',sha256:hash(bytes),files:[{entry:'runtime.dll',target:'runtime.dll',sha256:hash(Buffer.from('inert runtime'))}]}],support:[{url:'https://example.invalid/shader',target:'shader.fx',sha256:hash(support)}]};
 const fetchVerified=async(url,expected,file)=>{requests++;const value=url.endsWith('.zip')?bytes:support;assert.equal(hash(value),expected);fs.mkdirSync(path.dirname(file),{recursive:true});fs.writeFileSync(file,value);};
 const first=await component.ensure(root,{family:'rtx40',manifest,fetchVerified});assert.equal(requests,2);
 const second=await component.ensure(root,{family:'rtx40',manifest,fetchVerified:async()=>assert.fail('hot acquisition must not download')});assert.equal(first.payload,second.payload);
 fs.writeFileSync(path.join(first.payload,'shader.fx'),'tampered');
 await component.ensure(root,{family:'rtx40',manifest,fetchVerified});assert.equal(requests,3);assert.equal(fs.readFileSync(path.join(first.payload,'runtime.dll'),'utf8'),'inert runtime');
});
test('interrupted acquisition resumes verified files without duplicate payloads',async t=>{
 const root=fixture(t),bytes=zip([['runtime.dll','inert']]);let fail=true,calls=0;
 const manifest={sources:[{id:'runtime',url:'https://example.invalid/archive',sha256:hash(bytes),files:[{entry:'runtime.dll',target:'runtime.dll',sha256:hash(Buffer.from('inert'))}]}],support:[{url:'https://example.invalid/shader',target:'shader.fx',sha256:hash(Buffer.from('shader'))}]};
 const fetchVerified=async(url,expected,file)=>{if(url.endsWith('shader')&&fail)throw Error('network interruption');calls++;fs.mkdirSync(path.dirname(file),{recursive:true});fs.writeFileSync(file,url.endsWith('archive')?bytes:'shader');};
 await assert.rejects(component.ensure(root,{family:'rtx40',manifest,fetchVerified}),/network interruption/);fail=false;
 await component.ensure(root,{family:'rtx40',manifest,fetchVerified});assert.equal(calls,2);assert.equal(fs.readdirSync(root).filter(n=>n.startsWith('independent-')).length,1);
});
test('archive checksum mismatch never becomes a usable component',async t=>{
 const root=fixture(t),manifest={sources:[{id:'runtime',url:'https://example.invalid/archive',sha256:'a'.repeat(64),files:[{entry:'runtime.dll',target:'runtime.dll',sha256:hash(Buffer.from('inert'))}]}],support:[]};
 await assert.rejects(component.ensure(root,{family:'rtx40',manifest,fetchVerified:async(u,h,file)=>{fs.mkdirSync(path.dirname(file),{recursive:true});fs.writeFileSync(file,'wrong');}}),/Archive verification failed/);
});
for(const kind of ['wrong hash','missing entry','duplicate entry','unsafe member'])test(`selected extraction rejects ${kind}`,async t=>{
 const root=fixture(t),entry={entry:'runtime.dll',target:'payload/runtime.dll',sha256:hash(Buffer.from('inert'))};
 const entries=kind==='missing entry'?[['other.dll','inert']]:kind==='duplicate entry'?[['a/runtime.dll','inert'],['b/runtime.dll','inert']]:kind==='unsafe member'?[['../runtime.dll','inert']]:[['runtime.dll','wrong']];
 const file=path.join(root,'input.zip');fs.writeFileSync(file,zip(entries));await assert.rejects(component.extractSelected(file,root,[entry]));
});
test('verified writes cannot escape the component directory',async t=>{
 const root=fixture(t),bytes=Buffer.from('inert');await assert.rejects(component.writeVerified(root,{target:'../escape.dll',sha256:hash(bytes)},bytes));assert.equal(fs.existsSync(path.join(root,'escape.dll')),false);
});
test('family is mandatory for independent payloads',async t=>{await assert.rejects(component.ensure(fixture(t)),/GPU family/);});

test('cold provider selects independent acquisition and does not fetch the retired package',async t=>{
 const marker=Error('isolated acquisition reached');let called=false;
 await assert.rejects(provider.ensurePayload(fixture(t),{gpuRows:[{name:'NVIDIA GeForce RTX 4070'}],independent:async(root,options)=>{called=true;assert.equal(options.family,'rtx40');throw marker;}}),error=>error===marker);
 assert.equal(called,true);
});
test('GPU profiles use separate payloads and never share the wrong runtime',async t=>{
 const root=fixture(t),manifest={sources:['rtx40','rtx50'].map(family=>{const bytes=zip([['runtime.dll',family]]);return {id:'nr',family,url:'https://example.invalid/'+family,sha256:hash(bytes),files:[{entry:'runtime.dll',target:'runtime.dll',sha256:hash(Buffer.from(family))}]};}),support:[]};
 const fetchVerified=async(url,expected,file)=>{const bytes=zip([['runtime.dll',url.split('/').at(-1)]]);assert.equal(hash(bytes),expected);fs.mkdirSync(path.dirname(file),{recursive:true});fs.writeFileSync(file,bytes);};
 const a=await component.ensure(root,{family:'rtx40',manifest,fetchVerified}),b=await component.ensure(root,{family:'rtx50',manifest,fetchVerified});
 assert.notEqual(a.payload,b.payload);assert.equal(fs.readFileSync(path.join(a.payload,'runtime.dll'),'utf8'),'rtx40');assert.equal(fs.readFileSync(path.join(b.payload,'runtime.dll'),'utf8'),'rtx50');
});
test('setup archives are extracted with 7-Zip dependency, never executed',async t=>{
 const root=fixture(t),archive=Buffer.from('inert setup archive'),dll=Buffer.from('inert proxy');let extracted=false;
 const manifest={sources:[{id:'reshade',url:'https://example.invalid/setup.exe',sha256:hash(archive),files:[{entry:'ReShade64.dll',target:'reshade-vulkan/ReShade64.dll',sha256:hash(dll)}]}],support:[]};
 const result=await component.ensure(root,{family:'rtx40',manifest,fetchVerified:async(url,expected,file)=>{assert.equal(hash(archive),expected);fs.mkdirSync(path.dirname(file),{recursive:true});fs.writeFileSync(file,archive);},run:async(file,output,names)=>{assert.ok(file.endsWith('.exe'));assert.deepEqual(names,['ReShade64.dll']);extracted=true;fs.writeFileSync(path.join(output,'ReShade64.dll'),dll);}});
 assert.equal(extracted,true);assert.equal(fs.readFileSync(path.join(result.payload,'reshade-vulkan/ReShade64.dll'),'utf8'),'inert proxy');
});
