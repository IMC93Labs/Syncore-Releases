// SPDX-License-Identifier: MIT
#pragma once
#include <tlhelp32.h>
#include <shellapi.h>
#include <cwchar>
namespace nr_companion {
struct binding {bool companion=false,valid=false;DWORD pid=0;ULONGLONG started=0;std::wstring exe,feed_root;std::string transport;};
inline binding identify(const std::wstring &self,ULONGLONG self_started) {
    binding out;auto slash=self.find_last_of(L"\\/");
    if(slash==std::wstring::npos||_wcsicmp(self.substr(slash+1).c_str(),L"dlss5-feed-host64.exe")!=0)return out;
    out.companion=true;
    int argc=0;auto argv=CommandLineToArgvW(GetCommandLineW(),&argc);DWORD pid=0;
    if(argv){if(argc>=2){wchar_t *end=nullptr;auto number=wcstoul(argv[1],&end,10);if(number&&end&&*end==0)pid=number;}LocalFree(argv);}
    if(!pid||pid==GetCurrentProcessId())return out;
    HANDLE snapshot=CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS,0);DWORD parent=0;
    if(snapshot!=INVALID_HANDLE_VALUE){PROCESSENTRY32W entry={};entry.dwSize=sizeof(entry);if(Process32FirstW(snapshot,&entry))do{if(entry.th32ProcessID==GetCurrentProcessId()){parent=entry.th32ParentProcessID;break;}}while(Process32NextW(snapshot,&entry));CloseHandle(snapshot);}
    if(parent!=pid)return out;
    // Query identity/liveness only: no VM access, writes, permission changes or debug privilege.
    HANDLE game=OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION,FALSE,pid);if(!game)return out;
    FILETIME created,exited,kernel,user;DWORD state=0;BOOL wow=FALSE;wchar_t exe[32768];DWORD length=32768;
    bool valid=GetProcessTimes(game,&created,&exited,&kernel,&user)&&GetExitCodeProcess(game,&state)&&state==STILL_ACTIVE&&
        IsWow64Process(game,&wow)&&wow&&QueryFullProcessImageNameW(game,0,exe,&length);CloseHandle(game);
    if(!valid)return out;
    ULARGE_INTEGER start;start.LowPart=created.dwLowDateTime;start.HighPart=created.dwHighDateTime;
    out.started=start.QuadPart/10000-11644473600000ULL;out.exe.assign(exe,length);out.pid=pid;
    out.feed_root=out.exe.substr(0,out.exe.find_last_of(L"\\/")+1);
    if(self_started<out.started||_wcsicmp(self.c_str(),(out.feed_root+L"host64\\dlss5-feed-host64.exe").c_str())!=0)return out;
    std::wstring feeder;
    snapshot=CreateToolhelp32Snapshot(TH32CS_SNAPMODULE|TH32CS_SNAPMODULE32,pid);
    if(snapshot!=INVALID_HANDLE_VALUE){MODULEENTRY32W entry={};entry.dwSize=sizeof(entry);if(Module32FirstW(snapshot,&entry))do{if(_wcsicmp(entry.szModule,L"dlss5-feed.addon32")==0){feeder=entry.szExePath;break;}}while(Module32NextW(snapshot,&entry));CloseHandle(snapshot);}
    if(_wcsicmp(feeder.c_str(),(out.feed_root+L"dlss5-feed.addon32").c_str())!=0)return out;
    auto feeder_hash=nr_session::digest(feeder),host_hash=nr_session::digest(self);if(feeder_hash.empty()||host_hash.empty())return out;
    out.transport="{\"pid\":"+std::to_string(GetCurrentProcessId())+",\"startedUnixMs\":"+std::to_string(self_started)+
        ",\"executable\":"+nr_session::quote(nr_session::utf8(self))+",\"sha256\":"+nr_session::quote(host_hash)+",\"parentPid\":"+std::to_string(parent)+
        ",\"gameFeeder\":{\"path\":"+nr_session::quote(nr_session::utf8(feeder))+",\"sha256\":"+nr_session::quote(feeder_hash)+"}}";
    out.valid=true;return out;
}
}
