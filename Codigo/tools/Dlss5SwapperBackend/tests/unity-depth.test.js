'use strict';
const test=require('node:test'),assert=require('node:assert/strict');
const {configure}=require('../unity-depth-config');
test('confirmed Unity D3D11 preserves selected depth before clears without a resource override',()=>{
 const target={via:'unity-device-log',api:'dxgi',apiLabel:'DirectX 11'};
 const original='[GENERAL]\nPreprocessorDefinitions=DLSS5_MV_PROVIDER=3\n';
 const changed=configure(original,target);
 assert.match(changed,/DepthCopyBeforeClears=1/);assert.equal(configure(changed,target),changed);
 assert.equal(configure(original+'[DEPTH]\nDepthCopyBeforeClears=0\n',target),original+'[DEPTH]\nDepthCopyBeforeClears=0\n');
 assert.equal(configure(original,{...target,via:'imports'}),original);
 assert.equal(configure(original,{...target,apiLabel:'DirectX 12'}),original);
 assert.equal(configure(original,{...target,api:'vulkan'}),original);
});
