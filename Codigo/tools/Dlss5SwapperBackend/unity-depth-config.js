'use strict';
const ini=require('./upstream/src/core/feeder-config');
// Preserve the automatically selected depth before Unity reuses/clears it.
// Only confirmed Unity D3D11, and never override an explicit user setting.
function configure(text,target){
 if(target?.via!=='unity-device-log'||target.api!=='dxgi'||target.apiLabel!=='DirectX 11'||
    ini.getIni(text,'DEPTH','DepthCopyBeforeClears')!==null)return text;
 return ini.setIni(text,'DEPTH','DepthCopyBeforeClears','1');
}
module.exports={configure};
