'use strict';
const test=require('node:test'),assert=require('node:assert/strict');
const fixture=require('./fixture'),{writePe}=require('./pe');
// Exercise the actual scanner and SYNCORE capability boundary, not just upstream's route list.
for(const [name,bitness,imports,text,available] of [
 ['DX11 x64',64,['d3d11.dll'],'D3D11CreateDevice',true],
 ['DX12 x64',64,['d3d12.dll'],'D3D12CreateDevice',true],
 ['Vulkan x64',64,['vulkan-1.dll'],'vkCreateInstance',true],
 ['OpenGL x64',64,['opengl32.dll'],'wglCreateContext',true],
 ['DX9 x64',64,['d3d9.dll'],'Direct3DCreate9',true],
 ['DX11 x86',32,['d3d11.dll'],'D3D11CreateDevice',true],
 ['DX12 x86',32,['d3d12.dll'],'D3D12CreateDevice',false],
 ['DX10 x64',64,['d3d10.dll'],'D3D10CreateDevice',false],
 ['Unknown x64',64,[],'UnknownEngine',false]
])test(`integrated NR coverage: ${name}`,async t=>{
 const f=fixture();t.after(f.clean);writePe(f.exePath,{bitness,imports,text});
 const result=await f.engine('AnalyzeGame',f.args);
 assert.equal(result.productionPreparationAvailable,available);
 for(const route of ['native','feeder','renodx','optiscaler']){
  const capability=result.routeCapabilities[route];
  assert.equal(capability.physicalNRVerified,false);
  if(!available||['renodx','optiscaler'].includes(route)){
   assert.equal(capability.supportsHotToggle,false);
   assert.equal(capability.supportsRuntimeReadback,false);
  }
 }
});
