'use strict';
const test=require('node:test'),assert=require('node:assert/strict'),path=require('path');
const fixture=require('./fixture'),{registry,queue}=require('./vulkan-fixture');
test('Vulkan launch plan contains only verified local layer data, never BAT execution',async t=>{
 const f=fixture({api:'vulkan',registryRunner:registry().runner,vulkanLock:queue()});t.after(f.clean);
 await f.engine('PrepareGame',f.args);const {plan}=await f.engine('GetLaunchEnvironment',f.args);
 assert.equal(plan.executable,f.exePath);assert.equal(plan.layerName,'VK_LAYER_feed_vk');assert.equal(plan.requiresUnelevatedProcess,true);
 assert.equal(plan.layerDirectory,path.join(f.gameDir,'dlss5-feed-vk-layer'));assert.deepEqual(Object.keys(plan.files),['VkLayer_feed_vk.json','VkLayer_feed_vk.dll']);
 await f.engine('RestoreOriginals',f.args);await assert.rejects(f.engine('GetLaunchEnvironment',f.args),/NotPrepared/);
});
test('changed Vulkan interop file cannot become a launch plan',async t=>{
 const f=fixture({api:'vulkan',registryRunner:registry().runner,vulkanLock:queue()});t.after(f.clean);
 await f.engine('PrepareGame',f.args);f.put('Game/dlss5-feed-vk-layer/VkLayer_feed_vk.dll','changed');
 await assert.rejects(f.engine('GetLaunchEnvironment',f.args),/NotPrepared/);
});
test('ordinary prepared DX11 does not acquire a Vulkan environment',async t=>{
 const f=fixture();t.after(f.clean);await f.engine('PrepareGame',f.args);assert.equal((await f.engine('GetLaunchEnvironment',f.args)).plan,null);
});
