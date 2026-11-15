// SPDX-License-Identifier: MIT
// Read-only diagnostics through public ReShade events. Never selects/changes game resources.
#include <reshade.hpp>
#include <d3d11.h>
#include <map>
#include <vector>
#include <string>
#include <cmath>
#include <cstdio>
#include <algorithm>
#include <mutex>
extern "C" __declspec(dllexport) const char *NAME = "SYNCORE Input Diagnostics";
extern "C" __declspec(dllexport) const char *DESCRIPTION = "Read-only asynchronous D3D11 depth/motion samples";
namespace {
using namespace reshade::api;
std::recursive_mutex guard;
struct candidate { resource_desc desc; unsigned clears=0; float last_clear=0; };
std::map<uint64_t,candidate> candidates;
// MSVC/MinGW disagree on member functions returning small handle structs.
// Resolve through the public D3D11 view interface with an output pointer.
resource from_view(resource_view v) {
 if(!v.handle)return {};ID3D11Resource *r=nullptr;reinterpret_cast<ID3D11View *>(v.handle)->GetResource(&r);
 resource result={reinterpret_cast<uint64_t>(r)};if(r)r->Release();return result;
}
struct sample { ID3D11Texture2D *staging; uint64_t resource; DXGI_FORMAT format; unsigned width,height; std::string label; ULONGLONG tick; };
std::vector<sample> pending;
std::map<std::string,std::vector<float>> previous;
ULONGLONG sampled_at=0,clear_at=0,inventory_at=0;
uint64_t effect_frame=0,burst_frame=0;unsigned burst_remaining=0,burst_index=0;
uint64_t alternate=0,alternate_frame=0;unsigned alternate_remaining=0,alternate_index=0,alternate_serial=0;
ULONGLONG alternate_at=0;
uint64_t selected=0;
void log(const std::string &s) { reshade::log::message(reshade::log::level::info,("SYNCORE_INPUT "+s).c_str()); }
bool supported(DXGI_FORMAT f) {
 return f==DXGI_FORMAT_R32_FLOAT || f==DXGI_FORMAT_R32_TYPELESS || f==DXGI_FORMAT_D32_FLOAT ||
 f==DXGI_FORMAT_R24G8_TYPELESS || f==DXGI_FORMAT_D24_UNORM_S8_UINT || f==DXGI_FORMAT_R24_UNORM_X8_TYPELESS || f==DXGI_FORMAT_R16G16_FLOAT || f==DXGI_FORMAT_R32G8X24_TYPELESS || f==DXGI_FORMAT_D32_FLOAT_S8X24_UINT;
}
float half(uint16_t v) {
 int e=(v>>10)&31; float m=float(v&1023); float x=e==0?std::ldexp(m,-24):e==31?NAN:std::ldexp(1+m/1024,e-15);return v&32768?-x:x;
}
void poll(device *dev) {
 auto native=reinterpret_cast<ID3D11Device *>(dev->get_native()); ID3D11DeviceContext *ctx=nullptr;native->GetImmediateContext(&ctx);
 for(auto it=pending.begin();it!=pending.end();) {
  D3D11_MAPPED_SUBRESOURCE mapped={}; HRESULT hr=ctx->Map(it->staging,0,D3D11_MAP_READ,D3D11_MAP_FLAG_DO_NOT_WAIT,&mapped);
  if(hr==DXGI_ERROR_WAS_STILL_DRAWING && GetTickCount64()-it->tick<3000) {++it;continue;}
  if(SUCCEEDED(hr)) {
   std::vector<float> values; double sum=0,squares=0,delta=0;float lo=INFINITY,hi=-INFINITY;unsigned nonzero=0;
   bool motion=it->format==DXGI_FORMAT_R16G16_FLOAT;
   // Uniform grid including the edges; never infer camera convention from constant data.
   for(unsigned y=0;y<it->height;y+=std::max(1u,it->height/48))for(unsigned x=0;x<it->width;x+=std::max(1u,it->width/64)) {
    unsigned stride=it->format==DXGI_FORMAT_R32G8X24_TYPELESS||it->format==DXGI_FORMAT_D32_FLOAT_S8X24_UINT?8:4;
    const auto p=static_cast<const unsigned char *>(mapped.pData)+y*mapped.RowPitch+x*stride;float v;
    if(motion) {const auto h=reinterpret_cast<const uint16_t *>(p);float a=half(h[0]),b=half(h[1]);v=std::sqrt(a*a+b*b);}
    else if(it->format==DXGI_FORMAT_R24G8_TYPELESS||it->format==DXGI_FORMAT_D24_UNORM_S8_UINT||it->format==DXGI_FORMAT_R24_UNORM_X8_TYPELESS) v=float(*reinterpret_cast<const uint32_t *>(p)&0xffffff)/16777215;
    else v=*reinterpret_cast<const float *>(p);
    if(!std::isfinite(v))continue;values.push_back(v);sum+=v;squares+=double(v)*v;lo=std::min(lo,v);hi=std::max(hi,v);if(v>0.000001f)++nonzero;
   }
   ctx->Unmap(it->staging,0);
   auto &last=previous[it->label];if(last.size()==values.size())for(size_t i=0;i<values.size();++i)delta+=std::abs(values[i]-last[i]);
   char b[1024];double n=double(values.size()),mean=n?sum/n:0;
   snprintf(b,sizeof(b),"phase=%s resource=0x%llx format=%u size=%ux%u samples=%zu min=%.9g max=%.9g variance=%.9g temporal=%.9g nonzero=%.4f status=%s copy_tick=%llu read_tick=%llu",
    it->label.c_str(),(unsigned long long)it->resource,unsigned(it->format),it->width,it->height,values.size(),lo,hi,n?std::max(0.0,squares/n-mean*mean):0,n&&last.size()==values.size()?delta/n:-1,n?nonzero/n:0,
    values.empty()?"Unavailable":motion?(nonzero?"MotionValid":"MotionMissing"):(hi-lo>0.000001?"DepthValid":"DepthFlat"),(unsigned long long)it->tick,(unsigned long long)GetTickCount64());log(b);last=std::move(values);
  } else log("readback unavailable phase="+it->label+" hr="+std::to_string(hr));
  it->staging->Release();it=pending.erase(it);
 }
 ctx->Release();
}
void capture(device *dev,resource res,const std::string &label) {
 if(!res.handle||pending.size()>=4||dev->get_api()!=device_api::d3d11)return;
 auto source=reinterpret_cast<ID3D11Texture2D *>(res.handle);D3D11_TEXTURE2D_DESC d={};source->GetDesc(&d);
 if(d.SampleDesc.Count!=1||d.ArraySize!=1||!supported(d.Format)||d.Width>8192||d.Height>8192) {log("sampling unsupported phase="+label+" format="+std::to_string(d.Format)+" samples="+std::to_string(d.SampleDesc.Count));return;}
 d.Usage=D3D11_USAGE_STAGING;d.BindFlags=0;d.CPUAccessFlags=D3D11_CPU_ACCESS_READ;d.MiscFlags=0;
 auto native=reinterpret_cast<ID3D11Device *>(dev->get_native());ID3D11Texture2D *staging=nullptr;HRESULT hr=native->CreateTexture2D(&d,nullptr,&staging);
 if(FAILED(hr)) {log("staging unavailable phase="+label+" hr="+std::to_string(hr));return;}
 ID3D11DeviceContext *ctx=nullptr;native->GetImmediateContext(&ctx);ctx->CopyResource(staging,source);ctx->Release();
 pending.push_back({staging,res.handle,d.Format,d.Width,d.Height,label,GetTickCount64()});
}
void init(device *dev,const resource_desc &d,const subresource_data *,resource_usage,resource r) {
 std::lock_guard<std::recursive_mutex> lock(guard);
 if(dev->get_api()==device_api::d3d11 && d.type==resource_type::texture_2d && (d.usage&resource_usage::depth_stencil)!=resource_usage::undefined && candidates.size()<256)candidates[r.handle]={d};
}
void destroy(device *,resource r) {std::lock_guard<std::recursive_mutex> lock(guard);candidates.erase(r.handle);}
bool clear(command_list *cmd,resource_view view,const float *depth,const uint8_t *,uint32_t,const rect *) {
 std::lock_guard<std::recursive_mutex> lock(guard);
 auto dev=cmd->get_device();auto r=from_view(view);auto it=candidates.find(r.handle);
 if(it!=candidates.end()&&depth) {++it->second.clears;it->second.last_clear=*depth;}
 if(r.handle==selected && depth && dev->get_api()==device_api::d3d11 && reinterpret_cast<ID3D11DeviceContext *>(cmd->get_native())->GetType()==D3D11_DEVICE_CONTEXT_IMMEDIATE) {
  if(GetTickCount64()-clear_at>=1000){clear_at=GetTickCount64();burst_frame=effect_frame;burst_remaining=3;burst_index=0;}
  if(burst_frame==effect_frame&&burst_remaining){--burst_remaining;capture(dev,r,"selected-before-clear-"+std::to_string(++burst_index));}
 }
 if(r.handle==alternate&&depth&&dev->get_api()==device_api::d3d11&&reinterpret_cast<ID3D11DeviceContext *>(cmd->get_native())->GetType()==D3D11_DEVICE_CONTEXT_IMMEDIATE) {
  if(GetTickCount64()-alternate_at>=5000){alternate_at=GetTickCount64();alternate_frame=effect_frame;alternate_remaining=3;alternate_index=0;}
  if(alternate_frame==effect_frame&&alternate_remaining){--alternate_remaining;capture(dev,r,"candidate-"+std::to_string(r.handle)+"-before-clear-"+std::to_string(++alternate_index));}
 }
 return false;
}
void begin(effect_runtime *rt,command_list *,resource_view,resource_view) {
 std::lock_guard<std::recursive_mutex> lock(guard);
 ++effect_frame;
 if(rt->get_device()->get_api()!=device_api::d3d11)return;poll(rt->get_device());
 if(GetTickCount64()-sampled_at<1000)return;sampled_at=GetTickCount64();
 rt->enumerate_texture_variables("DLSS5_Feed.fx",[&](effect_runtime *runtime,effect_texture_variable v) {
  char name[128]={};runtime->get_texture_variable_name(v,name);if(std::string(name).find("DepthBuffer")==std::string::npos)return;
  resource_view srv={},srgb={};runtime->get_texture_binding(v,&srv,&srgb);auto r=from_view(srv);selected=r.handle;capture(runtime->get_device(),r,"selected-begin-effects");
 });
 if(GetTickCount64()-inventory_at>=5000) {
  inventory_at=GetTickCount64();
  uint32_t width=0,height=0;rt->get_screenshot_width_and_height(&width,&height);std::vector<uint64_t> alternatives;
  for(auto &[id,c]:candidates)if(id!=selected&&c.desc.texture.width==width&&c.desc.texture.height==height&&c.clears)alternatives.push_back(id);
  if(!alternatives.empty())alternate=alternatives[(alternate_serial++)%alternatives.size()];
  for(const char *definition:{"DLSS5_MV_PROVIDER","RESHADE_DEPTH_INPUT_IS_REVERSED","RESHADE_DEPTH_INPUT_IS_UPSIDE_DOWN","RESHADE_DEPTH_INPUT_IS_LOGARITHMIC"}) {char value[128]={};rt->get_preprocessor_definition_for_effect("DLSS5_Feed.fx",definition,value);log(std::string("definition=")+definition+" value="+(value[0]?value:"shader-default"));}
  for(auto &[id,c]:candidates) {if(c.desc.texture.width<400||c.desc.texture.height<300)continue;
   char b[256];snprintf(b,sizeof(b),"candidate=0x%llx format=%u size=%ux%u samples=%u clears=%u last_clear=%.9g selected=%d",(unsigned long long)id,unsigned(c.desc.texture.format),c.desc.texture.width,c.desc.texture.height,c.desc.texture.samples,c.clears,c.last_clear,id==selected);log(b);}
 }
}
void finish(effect_runtime *rt,command_list *,resource_view,resource_view) {
 std::lock_guard<std::recursive_mutex> lock(guard);
 if(rt->get_device()->get_api()!=device_api::d3d11||GetTickCount64()-sampled_at>100)return;
 // At most once for each diagnostic interval, after the provider/guide techniques.
 static ULONGLONG completed=0;if(completed==sampled_at)return;completed=sampled_at;
 rt->enumerate_texture_variables("DLSS5_Feed.fx",[&](effect_runtime *runtime,effect_texture_variable v) {
  char name[128]={};runtime->get_texture_variable_name(v,name);std::string n=name;
  if(n!="DLSS5_Depth"&&n!="DLSS5_MV")return;resource_view srv={},srgb={};runtime->get_texture_binding(v,&srv,&srgb);
  capture(runtime->get_device(),from_view(srv),n+"-finish-effects");
 });
}
void shutdown(effect_runtime *) {std::lock_guard<std::recursive_mutex> lock(guard);for(auto &s:pending)s.staging->Release();pending.clear();candidates.clear();previous.clear();selected=0;}
}
BOOL WINAPI DllMain(HMODULE module,DWORD reason,LPVOID) {
 if(reason==DLL_PROCESS_ATTACH) {
  if(!reshade::register_addon(module))return FALSE;
  reshade::register_event<reshade::addon_event::init_resource>(init);
  reshade::register_event<reshade::addon_event::destroy_resource>(destroy);
  reshade::register_event<reshade::addon_event::clear_depth_stencil_view>(clear);
  reshade::register_event<reshade::addon_event::reshade_begin_effects>(begin);
  reshade::register_event<reshade::addon_event::reshade_finish_effects>(finish);
  reshade::register_event<reshade::addon_event::destroy_effect_runtime>(shutdown);
 }else if(reason==DLL_PROCESS_DETACH)reshade::unregister_addon(module);return TRUE;
}
