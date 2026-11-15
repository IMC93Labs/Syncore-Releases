'use strict';
const test=require('node:test'),assert=require('node:assert/strict'),fs=require('fs'),os=require('os'),path=require('path');
const journal=require('../upstream/src/core/file-journal');
function fixture(t){const root=fs.mkdtempSync(path.join(os.tmpdir(),'syncore-atomic-'));t.after(()=>{assert.ok(path.basename(root).startsWith('syncore-atomic-'));assert.ok(path.resolve(root).startsWith(path.resolve(os.tmpdir())+path.sep));fs.rmSync(root,{recursive:true,force:true});});const file=path.join(root,'journal.json');fs.writeFileSync(file,'{"version":"old"}');return file;}
test('transient Windows replace denial retries atomically without deleting the original',async t=>{
 const file=fixture(t),delays=[];let calls=0;
 await journal.atomicJson(file,{version:'new'},{platform:'win32',delay:async ms=>delays.push(ms),rename:async(from,to)=>{calls++;assert.equal(fs.readFileSync(to,'utf8'),'{'+'"version":"old"}');if(calls<3)throw Object.assign(Error('controlled sharing denial'),{code:'EPERM'});await fs.promises.rename(from,to);}});
 assert.equal(calls,3);assert.deepEqual(delays,[20,40]);assert.equal(JSON.parse(fs.readFileSync(file,'utf8')).version,'new');
});
test('persistent denial remains an error with original and recovery bytes preserved',async t=>{
 const file=fixture(t);let calls=0;
 await assert.rejects(journal.atomicJson(file,{version:'new'},{platform:'win32',delay:async()=>{},rename:async()=>{calls++;throw Object.assign(Error('persistent denial'),{code:'EACCES'});}}),{code:'EACCES'});
 assert.equal(calls,4);assert.equal(JSON.parse(fs.readFileSync(file,'utf8')).version,'old');assert.equal(JSON.parse(fs.readFileSync(file+'.tmp','utf8')).version,'new');
});
test('unrelated filesystem errors are not hidden or retried',async t=>{
 const file=fixture(t);let calls=0;
 await assert.rejects(journal.atomicJson(file,{version:'new'},{platform:'win32',delay:async()=>assert.fail('must not delay'),rename:async()=>{calls++;throw Object.assign(Error('disk error'),{code:'ENOSPC'});}}),{code:'ENOSPC'});assert.equal(calls,1);
});
