// SPDX-License-Identifier: MIT
// Transport derived from Swapper 9fb0b7c3 overlay.cpp. No renderer/input/hotkeys.
#include <imgui.h>
#include <reshade.hpp>
#include <array>
#include <vector>
#include <deque>
#include <string>
#include <algorithm>
#include <cstring>
#include "live-controls.hpp"
#include "renodx-ui-bridge.hpp"
#include "session-attestation.hpp"
static_assert(IMGUI_VERSION_NUM == 19250);
extern "C" __declspec(dllexport) const char *NAME = "SYNCORE RenoDX Control";
extern "C" __declspec(dllexport) const char *DESCRIPTION = "Invisible pinned consumer control, no input handling";
namespace {
HMODULE self;
nr_live::controls nr;
HANDLE pipe = INVALID_HANDLE_VALUE;
OVERLAPPED read_op = {}, write_op = {};
bool reading = false, writing = false, negotiated = false, initialized = false;
std::array<unsigned char, 65536> read_buffer;
std::vector<unsigned char> incoming, write_buffer;
std::deque<std::vector<unsigned char>> outgoing;
ULONGLONG retry_at = 0, status_at = 0;
uint32_t epoch = 1;
std::string session_token;
nr_session::evidence session_evidence;
void disconnect() {
    if (pipe != INVALID_HANDLE_VALUE) {
        CancelIoEx(pipe, nullptr); DWORD count;
        if (reading) GetOverlappedResult(pipe, &read_op, &count, TRUE);
        if (writing) GetOverlappedResult(pipe, &write_op, &count, TRUE);
        CloseHandle(pipe); pipe = INVALID_HANDLE_VALUE;
    }
    reading = writing = negotiated = false; incoming.clear(); outgoing.clear();
    ++epoch; for (auto &f : nr.fields) f.pending = f.confirming = false;
    // Loss of the authenticated channel cannot leave unverified NR enabled.
    // Reapply OFF through the same original callback, never patch globals.
    initialized=false;
}
bool connect() {
    if (GetTickCount64() < retry_at) return false;
    retry_at = GetTickCount64() + 1000;
    wchar_t name[32768], endpoint[32768];
    if (!GetModuleFileNameW(self, name, 32768)) return false;
    std::wstring config(name); config = config.substr(0, config.find_last_of(L"\\/") + 1) + L"syncore-renodx-bridge.ini";
    if (!GetPrivateProfileStringW(L"SYNCORE", L"Endpoint", L"", endpoint, 32768, config.c_str())) return false;
    HANDLE file = CreateFileW(endpoint, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, OPEN_EXISTING, 0, nullptr);
    if (file == INVALID_HANDLE_VALUE) return false;
    char token[66] = {}; DWORD n = 0;
    bool valid = ReadFile(file, token, 66, &n, nullptr) && n == 65 && token[32]=='\n'; CloseHandle(file);
    if (!valid) return false;
    for(unsigned i=33;i<65;++i)if(!((token[i]>='0'&&token[i]<='9')||(token[i]>='a'&&token[i]<='f')))return false;
    session_token.assign(token+33,32);session_evidence.refreshed=0;
    std::wstring path = L"\\\\.\\pipe\\SynCoreNR-overlay-";
    for (unsigned i = 0; i < 32; ++i) {
        if (!((token[i] >= '0' && token[i] <= '9') || (token[i] >= 'a' && token[i] <= 'f'))) return false;
        path += wchar_t(token[i]);
    }
    pipe = CreateFileW(path.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, FILE_FLAG_OVERLAPPED | SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION, nullptr);
    if (pipe == INVALID_HANDLE_VALUE) return false;
    uint32_t hello[5] = {0x31494c44,0,0,0,0x4c414234};
    const auto bytes = reinterpret_cast<const unsigned char *>(hello);
    outgoing.emplace_back(bytes, bytes + sizeof(hello)); return true;
}
bool consume(DWORD count) {
    if (incoming.size() + count > 65536) return false;
    incoming.insert(incoming.end(), read_buffer.begin(), read_buffer.begin() + count);
    while (incoming.size() >= 24) {
        uint32_t h[6]; memcpy(h, incoming.data(), 24);
        if (h[0] == 0x31484c44 && h[1] == 1 && h[2] == 15 && !h[3] && !h[4] && !h[5]) negotiated = true;
        else if (negotiated && h[0] == 0x31434c44 && h[1] == 1 && h[3] >= 101 && h[3] <= 115 && initialized) {
            float value; memcpy(&value, &h[5], 4);
            // Use the existing callback validation: epoch, availability, kind,
            // finite/ranged values and integral choices. Never enable id 200.
            if (!nr.accept(epoch, {h[2],h[3],h[4],value})) return false;
        } else return false;
        incoming.erase(incoming.begin(), incoming.begin() + 24);
    } return true;
}
void poll() {
    if (pipe == INVALID_HANDLE_VALUE && !connect()) return;
    DWORD count;
    if (writing) {
        if (!GetOverlappedResult(pipe, &write_op, &count, FALSE)) {
            if (GetLastError() != ERROR_IO_INCOMPLETE) disconnect();
        } else { writing = false; if (count != write_buffer.size()) disconnect(); }
    }
    if (pipe == INVALID_HANDLE_VALUE) return;
    for (unsigned i = 0; i < 8 && !writing && !outgoing.empty(); ++i) {
        write_buffer = std::move(outgoing.front()); outgoing.pop_front(); ResetEvent(write_op.hEvent);
        if (!WriteFile(pipe, write_buffer.data(), DWORD(write_buffer.size()), &count, &write_op)) {
            if (GetLastError() == ERROR_IO_PENDING) writing = true; else { disconnect(); return; }
        } else if (count != write_buffer.size()) { disconnect(); return; }
    }
    for (unsigned i = 0; i < 8; ++i) {
        if (reading) {
            if (!GetOverlappedResult(pipe, &read_op, &count, FALSE)) {
                if (GetLastError() != ERROR_IO_INCOMPLETE) disconnect(); return;
            }
            reading = false; if (!count || !consume(count)) { disconnect(); return; }
        }
        DWORD available = 0;
        if (!PeekNamedPipe(pipe, nullptr, 0, nullptr, &available, nullptr)) { disconnect(); return; }
        if (!available) return;
        ResetEvent(read_op.hEvent);
        if (!ReadFile(pipe, read_buffer.data(), std::min<DWORD>(available, read_buffer.size()), &count, &read_op)) {
            if (GetLastError() == ERROR_IO_PENDING) reading = true; else disconnect(); return;
        }
        if (!count || !consume(count)) { disconnect(); return; }
    }
}
void tick(reshade::api::effect_runtime *runtime) {
    HMODULE consumer = GetModuleHandleW(L"renodx-dlss5.addon64");
    if (!consumer) return;
    // Do not accept upstream's historical 4.7 pin: only this reviewed 6.5.3.
    if (consumer != nr.checked) {
        nr.checked = consumer; nr.build = nr_probe::identify(consumer);
        if (nr.build && strcmp(nr.build->name, "6.5.3")) nr.build = nullptr;
    }
    nr.tick(runtime);
    if (!nr.active) return;
    if (!initialized) {
        auto &field = nr.fields[2]; field.requested = 0; field.pending = true;
        nr.tick(runtime); nr.tick(runtime);
        initialized = field.seen && !field.confirming && field.value == 0;
        if (!initialized) return;
        reshade::log::message(reshade::log::level::info, "SYNCORE_NR initial OFF callback readback confirmed");
    }
    poll();
    if (!negotiated || std::any_of(nr.fields.begin(), nr.fields.end(), [](const auto &f) { return f.pending || f.confirming; }) || GetTickCount64() < status_at || outgoing.size() > 8) return;
    status_at = GetTickCount64() + 100;
    auto attestation=session_evidence.collect(session_token);if(attestation.empty())return;
    std::string json = "{\"epoch\":" + std::to_string(epoch) + ",\"effects\":false,\"tools\":[],\"bridgeProtocol\":1,\"consumer\":\"6.5.3\",\"nrParameterWrites\":true,\"pid\":" + std::to_string(GetCurrentProcessId()) + ",\"session\":"+attestation+nr.json() + "}";
    uint32_t h[2] = {0x31534c44,uint32_t(json.size())};
    std::vector<unsigned char> packet(8 + json.size()); memcpy(packet.data(), h, 8); memcpy(packet.data()+8,json.data(),json.size()); outgoing.push_back(std::move(packet));
}
}
BOOL WINAPI DllMain(HMODULE module, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        self = module; if (!reshade::register_addon(module)) return FALSE;
        read_op.hEvent = CreateEventW(nullptr,TRUE,FALSE,nullptr); write_op.hEvent = CreateEventW(nullptr,TRUE,FALSE,nullptr);
        reshade::register_event<reshade::addon_event::reshade_overlay>(tick);
    } else if (reason == DLL_PROCESS_DETACH) {
        disconnect(); CloseHandle(read_op.hEvent); CloseHandle(write_op.hEvent); reshade::unregister_addon(module);
    } return TRUE;
}
