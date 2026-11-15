'use strict';
const test=require('node:test'),assert=require('node:assert/strict'),fs=require('fs'),path=require('path');
const fixture=require('./fixture'),diagnostics=require('../input-diagnostics');
const core=require('../upstream/src/core/apply'),journal=require('../upstream/src/core/file-journal');
test('read-only input probe uses the existing tracked transaction and restore',async t=>{
 const f=fixture();t.after(f.clean);await f.engine('PrepareGame',f.args);
 const manifest=require('../upstream/src/core/backend-manager').readManifest(f.gameDir);
 await journal.transaction(f.gameDir,async()=>{await diagnostics.install(manifest,f.gameDir,f.gameDir,{preserveDepth:true});await core.saveActiveManifest(f.gameDir,manifest);});
 assert.ok(manifest.added.includes('syncore-input-diagnostics.addon64'));
 assert.ok(fs.existsSync(path.join(f.gameDir,'syncore-input-diagnostics.addon64')));
 assert.match(fs.readFileSync(path.join(f.gameDir,'ReShade.ini'),'utf8'),/\[DEPTH\]\s+DepthCopyBeforeClears=1/);
 await require('../upstream/src/core/backend-manager').restore(f.gameDir);
 assert.equal(fs.existsSync(path.join(f.gameDir,'syncore-input-diagnostics.addon64')),false);
 assert.equal(fs.readFileSync(path.join(f.gameDir,'nvngx_dlss.dll'),'utf8'),'original');
});
test('normal preparation never installs the opt-in diagnostic probe',async t=>{
 const f=fixture();t.after(f.clean);await f.engine('PrepareGame',f.args);
 assert.equal(fs.existsSync(path.join(f.gameDir,'syncore-input-diagnostics.addon64')),false);
});
