'use strict';
// Data-only plan: no BAT execution or permanent environment changes.
const fs=require('fs'),path=require('path'),crypto=require('crypto');
const journal=require('./upstream/src/core/file-journal');
const hash=file=>crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');
function plan(dir,manifest,receipt){
 if(manifest?.route!=='feeder'||manifest.game.api!=='vulkan')return null;
 const executable=journal.safePath(dir,manifest.game.exe),layerDirectory=path.join(path.dirname(executable),'dlss5-feed-vk-layer'),files={};
 const stem=manifest.game.bitness===32?'VkLayer_feed_vk32':'VkLayer_feed_vk';
 for(const name of [stem+'.json',stem+'.dll']){
  const file=journal.safePath(dir,path.relative(dir,path.join(layerDirectory,name))),expected=receipt.files[path.relative(dir,file)];
  if(!expected||hash(file)!==expected)throw Error('UnverifiedVulkanInterop');files[name]=expected;
 }
 const json=JSON.parse(fs.readFileSync(path.join(layerDirectory,stem+'.json'),'utf8'));
 if(json.layer?.name!=='VK_LAYER_feed_vk'||path.win32.normalize(json.layer.library_path||'').toLowerCase()!==(stem+'.dll').toLowerCase())throw Error('InvalidVulkanInteropManifest');
 return {executable,layerDirectory,files,bitness:manifest.game.bitness||64,layerName:'VK_LAYER_feed_vk',requiresUnelevatedProcess:true};
}
module.exports={plan};
