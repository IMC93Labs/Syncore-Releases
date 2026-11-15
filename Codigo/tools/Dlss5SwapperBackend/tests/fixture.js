'use strict';
// Non-executable data fixtures, unavailable from the shipped helper entrypoint.
const fs = require('fs'), path = require('path'), os = require('os');
const { writePe } = require('./pe');
const { createEngine } = require('../engine');
function fixture({native=false,api=null,bitness=64,nativeDx11=false,registryRunner=undefined,vulkanLock=undefined,vulkanDirectory=undefined}={}) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'syncore-swapper-'));
  const gameDir = path.join(root, 'Game'), payload = path.join(root, 'Payload');
  const put = (rel, text = 'fixture data, NOT executable') => {
    const file = path.join(root, rel); fs.mkdirSync(path.dirname(file), { recursive: true }); fs.writeFileSync(file, text); return file;
  };
  fs.mkdirSync(gameDir); const exePath = path.join(gameDir, 'Game.exe'); writePe(exePath, { bitness,text: api==='vulkan'?'vkCreateInstance':api==='opengl'?'wglCreateContext':api==='d3d9'?'Direct3DCreate9':native?'D3D12CreateDevice':'D3D11CreateDevice',imports:api==='vulkan'?['vulkan-1.dll']:api==='opengl'?['opengl32.dll']:api==='d3d9'?['d3d9.dll']:native?['d3d12.dll']:[] });
  put('Game/nvngx_dlss.dll', 'original');
  const setup = put('Payload/ReShade_Setup_6.8.0_Addon.exe');
  const shaderRoot = path.join(payload, 'feeder/reshade-shaders'), lumeniteRoot = path.join(root, 'LumeniteFX');
  for (const file of ['Shaders/DLSS5_Feed.fx','Shaders/vort_Motion.fx','Shaders/ReShade.fxh','Shaders/ReShadeUI.fxh','Shaders/Includes/vort_Defs.fxh','Textures/vort_BlueNoise.png']) put('Payload/feeder/reshade-shaders/' + file);
  for (const file of ['Shaders/lumenite_Kernel.fx','Shaders/include/lumenite_Helpers.fxh','Textures/lumenite_bluenoise256.png','LICENSE.md']) put('LumeniteFX/' + file);
  const source = { hasNeuralRendering: true, payload: [
    { name: 'nvngx_dlssnr.dll', path: put('Payload/nvngx_dlssnr.dll'), version: '310.8.0' },
    { name: 'nvngx_dlss.dll', path: put('Payload/nvngx_dlss.dll'), version: '310.8.0' }],
    feeder: { ok64: true, addon64: put('Payload/feeder/dlss5-feed.addon64'),
      feedShader: path.join(shaderRoot,'Shaders/DLSS5_Feed.fx'), shaderRoot,
      hostAddon: put('Payload/feeder/renodx-dlss5.addon64'), lumeniteRoot } };
  if(api==='vulkan'){
    source.feeder.vulkanLayerDir=path.join(payload,'reshade-vulkan');source.feeder.vulkanOk=true;
    for(const bits of [32,64]){writePe(put('Payload/reshade-vulkan/ReShade'+bits+'.dll'),{bitness:bits,text:'ReShade Searching for add-ons'});put('Payload/reshade-vulkan/ReShade'+bits+'.json',JSON.stringify({layer:{library_path:'old.dll'}}));}
    source.feeder.feedLayer64=path.join(payload,'feeder/layer-x64');
    source.feeder.feedLayer32=path.join(payload,'feeder/layer-x86');
    put('Payload/feeder/layer-x64/VkLayer_feed_vk.dll');
    put('Payload/feeder/layer-x64/VkLayer_feed_vk.json',JSON.stringify({layer:{name:'VK_LAYER_feed_vk',library_path:'.\\VkLayer_feed_vk.dll'}}));
    put('Payload/feeder/layer-x86/VkLayer_feed_vk32.dll');put('Payload/feeder/layer-x86/VkLayer_feed_vk32.json',JSON.stringify({layer:{name:'VK_LAYER_feed_vk',library_path:'.\\VkLayer_feed_vk32.dll'}}));
  }
  if(api==='d3d9'){source.feeder.dgVoodooDir=path.join(payload,'dgVoodoo');writePe(put('Payload/dgVoodoo/MS/x64/D3D9.dll'));put('Payload/dgVoodoo/dgVoodoo.conf');put('Payload/dgVoodoo/dgVoodooCpl.exe');}
  if(native||nativeDx11){source.addon=source.feeder.hostAddon;for(const item of source.payload)writePe(item.path);}
  if(nativeDx11)writePe(path.join(gameDir,'nvngx_dlss.dll'));
  if(bitness===32){source.feeder.ok32=true;source.feeder.addon32=put('Payload/feeder/dlss5-feed.addon32');source.feeder.host64=put('Payload/feeder/dlss5-feed-host64.exe');writePe(source.feeder.host64);}
  const assertSandbox = dir => {
    if (dir !== fs.realpathSync(gameDir)) throw Error('Outside isolated game');
    for (const e of fs.readdirSync(root, { withFileTypes: true })) if (e.isSymbolicLink()) throw Error('Reparse point');
  };
  let enabled = false, mismatch = false, failedSetup = false;
  const live = { read: async () => ({ epoch: 1, effects: true, tools: [], nrAvailable: true, nrEnabled: enabled, nrReason: '',
    nrTools: Array.from({ length:11 }, (_,i) => ({ id:101+i, kind:[2,3,10].includes(i)?1:0, available:true, effect:'RenoDX', name:'Test', min:0,max:1,step:1,value:i===2&&enabled?1:0 })) }),
    send: async packet => { if (!mismatch) enabled = packet.readFloatLE(20) === 1; } };
  const engine = createEngine({ assertSandbox, live, registryRunner,vulkanLock,vulkanDirectory, configuration: async (dir, analysis) => ({ gameDir:dir, exePath, api:analysis.chosen.api,vulkanLayerTarget:api==='vulkan'?(vulkanDirectory||path.join(root,'ReShade-Vulkan')):undefined,bitness:analysis.chosen.bitness,route:analysis.recommendedRoute,source,reshadeSetup:setup,installReShade:(!native&&!nativeDx11)||failedSetup,
    setupRunner: async (_,args) => { put(path.relative(root,path.join(path.dirname(args[0]),api==='opengl'?'opengl32.dll':'dxgi.dll')), 'ReShade Searching for add-ons'); if (failedSetup) throw Error('Injected setup failure'); return { code:0,output:'' }; } }) });
  return { root, gameDir, exePath, engine, args:{ gameDir }, put,
    mismatch: () => { mismatch = true; }, failSetup: () => { failedSetup = true; },
    clean: () => { if (!path.resolve(root).startsWith(path.resolve(os.tmpdir()) + path.sep) || !path.basename(root).startsWith('syncore-swapper-')) throw Error('Unsafe cleanup'); fs.rmSync(root,{recursive:true,force:true}); } };
}
module.exports = fixture;
