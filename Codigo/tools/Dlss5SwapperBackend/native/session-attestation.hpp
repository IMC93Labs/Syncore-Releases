// SPDX-License-Identifier: MIT
// Renderer evidence; companion mode queries its parent identity/modules read-only.
#pragma once
#include <bcrypt.h>
#include <map>
namespace nr_session {
inline std::string utf8(const std::wstring &value) {
    int n=WideCharToMultiByte(CP_UTF8,0,value.data(),int(value.size()),nullptr,0,nullptr,nullptr);
    std::string out(n,'\0');if(n)WideCharToMultiByte(CP_UTF8,0,value.data(),int(value.size()),out.data(),n,nullptr,nullptr);return out;
}
inline std::string quote(const std::string &value) {
    std::string out="\"";for(unsigned char c:value){if(c=='"'||c=='\\'){out+='\\';out+=c;}else if(c=='\n')out+="\\n";else if(c=='\r')out+="\\r";else if(c=='\t')out+="\\t";else if(c>=32)out+=c;}return out+'"';
}
inline std::wstring module_path(HMODULE module) {wchar_t value[32768]={};DWORD n=GetModuleFileNameW(module,value,32768);return n&&n<32768?std::wstring(value,n):L"";}
inline std::string digest(const std::wstring &file) {
    HANDLE f=CreateFileW(file.c_str(),GENERIC_READ,FILE_SHARE_READ|FILE_SHARE_WRITE|FILE_SHARE_DELETE,nullptr,OPEN_EXISTING,0,nullptr);
    if(f==INVALID_HANDLE_VALUE)return "";
    BCRYPT_ALG_HANDLE alg=nullptr;BCRYPT_HASH_HANDLE hash=nullptr;std::string result;
    if(BCryptOpenAlgorithmProvider(&alg,BCRYPT_SHA256_ALGORITHM,nullptr,0)>=0&&BCryptCreateHash(alg,&hash,nullptr,0,nullptr,0,0)>=0){
        unsigned char buffer[65536],bytes[32];DWORD count=0;bool ok=true;
        for(;;){if(!ReadFile(f,buffer,sizeof(buffer),&count,nullptr)){ok=false;break;}if(!count)break;if(BCryptHashData(hash,buffer,count,0)<0){ok=false;break;}}
        if(ok&&BCryptFinishHash(hash,bytes,32,0)>=0){const char hex[]="0123456789abcdef";for(auto b:bytes){result+=hex[b>>4];result+=hex[b&15];}}
    }
    if(hash)BCryptDestroyHash(hash);if(alg)BCryptCloseAlgorithmProvider(alg,0);CloseHandle(f);return result;
}
inline std::string bounded(const std::wstring &file,unsigned head,unsigned tail) {
    HANDLE f=CreateFileW(file.c_str(),GENERIC_READ,FILE_SHARE_READ|FILE_SHARE_WRITE|FILE_SHARE_DELETE,nullptr,OPEN_EXISTING,0,nullptr);
    if(f==INVALID_HANDLE_VALUE)return "";
    LARGE_INTEGER size;std::string out;if(GetFileSizeEx(f,&size)){
        std::vector<char> data(head);DWORD n=0;if(ReadFile(f,data.data(),head,&n,nullptr))out.assign(data.data(),n);
        if(size.QuadPart>n){LARGE_INTEGER at;at.QuadPart=std::max<LONGLONG>(n,size.QuadPart-tail);SetFilePointerEx(f,at,nullptr,FILE_BEGIN);data.resize(tail);if(ReadFile(f,data.data(),tail,&n,nullptr)){out+='\n';out.append(data.data(),n);}}
    }CloseHandle(f);return out;
}
}
#include "companion-attestation.hpp"
namespace nr_session {
struct evidence {
    ULONGLONG refreshed=0;std::string cached,creation;std::map<std::wstring,std::pair<HMODULE,std::string>> hashes;
    std::string collect(const std::string &token) {
        if(GetTickCount64()<refreshed)return cached;
        refreshed=GetTickCount64()+1000;
        FILETIME created,exited,kernel,user;if(!GetProcessTimes(GetCurrentProcess(),&created,&exited,&kernel,&user))return "";
        ULARGE_INTEGER started;started.LowPart=created.dwLowDateTime;started.HighPart=created.dwHighDateTime;
        auto exe=module_path(nullptr),root=exe.substr(0,exe.find_last_of(L"\\/")+1);
        const auto self_started=started.QuadPart/10000-11644473600000ULL;
        auto owner=nr_companion::identify(exe,self_started);if(owner.companion&&!owner.valid)return "";
        std::string components="[";bool first=true;
        for(const auto name:{L"renodx-dlss5.addon64",L"syncore-renodx-control.addon64",L"nvngx_dlssnr.dll",L"dlss5-feed.addon64",L"dlss5-bridge.addon64"}){
            HMODULE module=GetModuleHandleW(name);if(!module)continue;auto file=module_path(module);
            auto &item=hashes[file];if(item.first!=module||item.second.empty())item={module,digest(file)};
            if(!first)components+=',';first=false;
            components+="{\"name\":"+quote(utf8(name))+",\"path\":"+quote(utf8(file))+",\"sha256\":"+quote(item.second)+"}";
        }components+=']';
        // The existing consumer writes real feature/evaluation telemetry. Relay
        // bounded source lines, never infer a counter from elapsed time/readback.
        std::string source;WIN32_FIND_DATAW found;HANDLE search=FindFirstFileW((root+L"ReShade.log*").c_str(),&found);
        if(search!=INVALID_HANDLE_VALUE){do{
            std::wstring name=found.cFileName;if(name.substr(0,11)!=L"ReShade.log"||name.find_first_not_of(L"0123456789",11)!=std::wstring::npos)continue;
            auto candidate=bounded(root+name,4096,65536);auto end=candidate.find('\n');
            FILETIME local;SYSTEMTIME start;FileTimeToLocalFileTime(&created,&local);FileTimeToSystemTime(&local,&start);
            unsigned h=0,m=0,s=0,ms=0;
            bool ownTime=sscanf(candidate.c_str(),"%u:%u:%u:%u",&h,&m,&s,&ms)==4&&
                h*3600000+m*60000+s*1000+ms>=start.wHour*3600000+start.wMinute*60000+start.wSecond*1000+start.wMilliseconds;
            if(ownTime&&candidate.substr(0,end).find("into '"+utf8(exe)+"'")!=std::string::npos){source=std::move(candidate);break;}
        }while(FindNextFileW(search,&found));FindClose(search);}
        std::string header=source.substr(0,source.find('\n')),lines;size_t at=0;
        while(at<source.size()){auto end=source.find('\n',at);if(end==std::string::npos)end=source.size();auto line=source.substr(at,end-at);at=end+1;
            if(line.find("feature 18 created via the signed snippet")!=std::string::npos)creation=line;
            if(line.find("inline feature 18 evaluation succeeded")!=std::string::npos||line.find("telemetry ")!=std::string::npos||line.find("NR-VERDICT")!=std::string::npos||
                (line.find("feature 18")!=std::string::npos&&(line.find("failed")!=std::string::npos||line.find("FAILED")!=std::string::npos))){
                if(line.size()<4096)lines+=line+'\n';while(lines.size()>14000){auto cut=lines.find('\n');if(cut==std::string::npos){lines.clear();break;}lines.erase(0,cut+1);}
            }
        }
        std::string consumer=header+'\n'+creation+'\n'+lines;
        cached="{\"version\":"+std::to_string(owner.companion?2:1)+",\"token\":"+quote(token)+",\"pid\":"+std::to_string(owner.companion?owner.pid:GetCurrentProcessId())+
            ",\"startedUnixMs\":"+std::to_string(owner.companion?owner.started:self_started)+",\"executable\":"+quote(utf8(owner.companion?owner.exe:exe))+
            (owner.companion?",\"transport\":"+owner.transport:"")+
            ",\"components\":"+components+",\"consumerLog\":"+quote(consumer)+",\"feederLog\":"+quote(bounded((owner.companion?owner.feed_root:root)+L"dlss5-feed.log",2048,8192))+"}";
        return cached;
    }
};
}
