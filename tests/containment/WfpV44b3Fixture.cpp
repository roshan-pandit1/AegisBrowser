// V4.4B.3 disposable test fixture. This file neither installs nor removes WFP
// objects. Active socket modes are separate from default/self-test and require
// the same explicit disposable test opt-in used by the existing supervisor.
// Environment assertions and command-line acknowledgements are NOT proof of
// a disposable host or of operator authorization. Never run active modes until
// the operator separately approves the concrete isolated test and endpoints.
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include <userenv.h>
#include <sddl.h>
#include <rpc.h>
#include <cstdio>
#include <cwchar>
#include <string>
#include <vector>
#include "WfpV44bDenyOnlyPolicy.hpp"

#pragma comment(lib, "ws2_32.lib")
#pragma comment(lib, "userenv.lib")
#pragma comment(lib, "advapi32.lib")
#pragma comment(lib, "fwpuclnt.lib")
#pragma comment(lib, "rpcrt4.lib")

namespace {
constexpr wchar_t ScopeName[] = L"AegisV44B3.Test.ac0971a243c94870b6caed9a84bcca56";
constexpr wchar_t ControlName[] = L"AegisV44B3.Control.ac0971a243c94870b6caed9a84bcca56";
constexpr unsigned short Ports[] = {49751, 49752, 49753, 49754};
constexpr const char* Labels[] = {"tcp4", "tcp6", "udp4", "udp6"};

bool OptedIn()
{
    wchar_t value[32]{};
    const DWORD length = GetEnvironmentVariableW(L"AEGIS_DISPOSABLE_VM_NETWORK_TEST", value, ARRAYSIZE(value));
    return length > 0 && length < ARRAYSIZE(value) && std::wstring(value) == L"I_UNDERSTAND";
}

bool ValidMarker(const wchar_t* text)
{
    if (!text || wcslen(text) != 32) return false;
    for (const wchar_t* p = text; *p; ++p)
        if (!((*p >= L'0' && *p <= L'9') || (*p >= L'a' && *p <= L'f'))) return false;
    return true;
}

bool ValidPhase(const wchar_t* text)
{
    if (!text) return false;
    return std::wstring(text) == L"before" || std::wstring(text) == L"during" ||
        std::wstring(text) == L"control" || std::wstring(text) == L"after";
}

bool ValidPair(const wchar_t* role, const wchar_t* phase)
{
    if (!role || !ValidPhase(phase)) return false;
    if (std::wstring(role) == L"control") return std::wstring(phase) == L"control";
    return std::wstring(role) == L"scope" && std::wstring(phase) != L"control";
}

bool TokenMatches(const wchar_t* role)
{
    PSID expected = nullptr;
    const wchar_t* name = std::wstring(role) == L"scope" ? ScopeName : ControlName;
    if (FAILED(DeriveAppContainerSidFromAppContainerName(name, &expected)) || !expected) return false;
    HANDLE token = nullptr; bool result = false;
    if (OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token)) {
        DWORD app = 0, length = 0;
        if (GetTokenInformation(token, TokenIsAppContainer, &app, sizeof(app), &length) && app) {
            GetTokenInformation(token, TokenAppContainerSid, nullptr, 0, &length);
            if (GetLastError() == ERROR_INSUFFICIENT_BUFFER && length >= sizeof(TOKEN_APPCONTAINER_INFORMATION) && length <= 65536) {
                std::vector<BYTE> buffer(length);
                if (GetTokenInformation(token, TokenAppContainerSid, buffer.data(), length, &length)) {
                    const auto* info = reinterpret_cast<const TOKEN_APPCONTAINER_INFORMATION*>(buffer.data());
                    result = info->TokenAppContainer && IsValidSid(info->TokenAppContainer) && EqualSid(info->TokenAppContainer, expected);
                }
            }
        }
        CloseHandle(token);
    }
    FreeSid(expected);
    return result;
}

bool ParseFixedGuid(const wchar_t* text, GUID& value)
{
    return UuidFromStringW(reinterpret_cast<RPC_WSTR>(const_cast<wchar_t*>(text)), &value) == RPC_S_OK;
}

// This read-only additional guard checks selected fields in one transaction.
// IDs come from the returned objects, not a trusted ownership ledger. A match
// is not proof of ownership or of a packet decision. An unprivileged
// AppContainer may be unable to read BFE state; that leaves the probe BLOCKED.
bool ExactDuringReadback()
{
    AegisV44bResearch::DenyKeys keys{};
    if (!ParseFixedGuid(L"d5cf9be0-0bc8-43bd-aa8b-e53814be2aa0", keys.provider) ||
        !ParseFixedGuid(L"188b719b-5710-49ec-89ff-02195df234f7", keys.sublayer) ||
        !ParseFixedGuid(L"4b09455d-0000-43ad-af40-5d6b4442eaa4", keys.filters[0]) ||
        !ParseFixedGuid(L"8e5389bf-93d2-4e45-90f8-47285b5d666b", keys.filters[1]) ||
        !ParseFixedGuid(L"536fc2cf-0a27-48a4-8c95-8d9238ccd78b", keys.filters[2]) ||
        !ParseFixedGuid(L"9e876677-f054-42e0-8b2a-45ede68847eb", keys.filters[3])) return false;
    PSID sid = nullptr; HANDLE engine = nullptr; bool matches = false;
    if (FAILED(DeriveAppContainerSidFromAppContainerName(ScopeName, &sid)) || !sid) return false;
    FWPM_SESSION0 session{}; session.txnWaitTimeoutInMSec = 2000;
    if (FwpmEngineOpen0(nullptr, RPC_C_AUTHN_WINNT, nullptr, &session, &engine) == ERROR_SUCCESS) {
      if (FwpmTransactionBegin0(engine, FWPM_TXN_READ_ONLY) == ERROR_SUCCESS) {
        AegisTestPolicy::Keys base{keys.provider, keys.sublayer, keys.filters[0]};
        FWPM_PROVIDER0* provider = nullptr; FWPM_SUBLAYER0* sublayer = nullptr;
        const DWORD p = FwpmProviderGetByKey0(engine, &keys.provider, &provider);
        const DWORD s = FwpmSubLayerGetByKey0(engine, &keys.sublayer, &sublayer);
        matches = p == ERROR_SUCCESS && s == ERROR_SUCCESS &&
            AegisTestPolicy::ExactProvider(provider, base) && AegisTestPolicy::ExactSublayer(sublayer, base);
        if (provider) FwpmFreeMemory0(reinterpret_cast<void**>(&provider));
        if (sublayer) FwpmFreeMemory0(reinterpret_cast<void**>(&sublayer));
        for (size_t i = 0; i < keys.filters.size(); ++i) {
            FWPM_FILTER0* filter = nullptr;
            const DWORD status = FwpmFilterGetByKey0(engine, &keys.filters[i], &filter);
            const bool exact = status == ERROR_SUCCESS && filter &&
                AegisV44bResearch::ExactBlock(filter, keys, sid, i, filter->filterId);
            if (filter) FwpmFreeMemory0(reinterpret_cast<void**>(&filter));
            matches = matches && exact;
        }
        const DWORD committed = FwpmTransactionCommit0(engine);
        if (committed != ERROR_SUCCESS) {
            matches = false;
            FwpmTransactionAbort0(engine);
        }
      }
        if (FwpmEngineClose0(engine) != ERROR_SUCCESS) matches = false;
    }
    FreeSid(sid); return matches;
}

int PrintIdentityPlan()
{
    for (const wchar_t* name : {ScopeName, ControlName}) {
        PSID sid = nullptr; LPWSTR text = nullptr;
        if (FAILED(DeriveAppContainerSidFromAppContainerName(name, &sid)) || !sid ||
            !ConvertSidToStringSidW(sid, &text)) {
            if (sid) FreeSid(sid); if (text) LocalFree(text);
            std::fputs("BLOCKED: synthetic identity derivation failed.\n", stderr); return 3;
        }
        std::wprintf(L"PLAN identity=%ls sid=%ls (not created or verified unused)\n", name, text);
        LocalFree(text); FreeSid(sid);
    }
    return 0;
}

std::string Wire(const wchar_t* phase, const wchar_t* marker)
{
    std::string output;
    for (const wchar_t* p = phase; *p; ++p) output.push_back(static_cast<char>(*p));
    output.push_back(':');
    for (const wchar_t* p = marker; *p; ++p) output.push_back(static_cast<char>(*p));
    return output;
}

bool ValidWire(const char* bytes, int length)
{
    if (!bytes || length < 38 || length > 40) return false;
    const std::string value(bytes, static_cast<size_t>(length));
    const auto pos = value.find(':');
    if (pos == std::string::npos || value.size() != pos + 33) return false;
    const auto phase = value.substr(0, pos);
    if (phase != "before" && phase != "during" && phase != "control" && phase != "after") return false;
    for (size_t i = pos + 1; i < value.size(); ++i)
        if (!((value[i] >= '0' && value[i] <= '9') || (value[i] >= 'a' && value[i] <= 'f'))) return false;
    return true;
}

SOCKET OpenListener(size_t index)
{
    const bool ipv6 = index % 2 == 1, tcp = index < 2;
    SOCKET s = socket(ipv6 ? AF_INET6 : AF_INET, tcp ? SOCK_STREAM : SOCK_DGRAM, tcp ? IPPROTO_TCP : IPPROTO_UDP);
    if (s == INVALID_SOCKET) return INVALID_SOCKET;
    BOOL exclusive = TRUE;
    if (setsockopt(s, SOL_SOCKET, SO_EXCLUSIVEADDRUSE, reinterpret_cast<const char*>(&exclusive), sizeof(exclusive)) != 0) {
        closesocket(s); return INVALID_SOCKET;
    }
    int status;
    if (ipv6) {
        DWORD only = 1;
        if (setsockopt(s, IPPROTO_IPV6, IPV6_V6ONLY, reinterpret_cast<const char*>(&only), sizeof(only)) != 0) { closesocket(s); return INVALID_SOCKET; }
        sockaddr_in6 address{}; address.sin6_family = AF_INET6; address.sin6_addr = in6addr_loopback; address.sin6_port = htons(Ports[index]);
        status = bind(s, reinterpret_cast<sockaddr*>(&address), sizeof(address));
    } else {
        sockaddr_in address{}; address.sin_family = AF_INET; address.sin_addr.s_addr = htonl(INADDR_LOOPBACK); address.sin_port = htons(Ports[index]);
        status = bind(s, reinterpret_cast<sockaddr*>(&address), sizeof(address));
    }
    if (status != 0 || (tcp && listen(s, 8) != 0)) { closesocket(s); return INVALID_SOCKET; }
    return s;
}

int Receive()
{
    WSADATA wsa{}; if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0) return 3;
    SOCKET listeners[4]{INVALID_SOCKET, INVALID_SOCKET, INVALID_SOCKET, INVALID_SOCKET};
    for (size_t i = 0; i < 4; ++i) {
        listeners[i] = OpenListener(i);
        if (listeners[i] == INVALID_SOCKET) {
            for (SOCKET s : listeners) if (s != INVALID_SOCKET) closesocket(s);
            WSACleanup(); std::fputs("BLOCKED: fixed loopback receiver bind failed.\n", stderr); return 3;
        }
    }
    std::puts("READY: controlled fixed loopback receivers; observations are not WFP attribution."); std::fflush(stdout);
    const ULONGLONG end = GetTickCount64() + 120000;
    while (GetTickCount64() < end) {
        fd_set reads{}; FD_ZERO(&reads); for (SOCKET s : listeners) FD_SET(s, &reads);
        timeval wait{1, 0}; const int ready = select(0, &reads, nullptr, nullptr, &wait);
        if (ready == SOCKET_ERROR) { for (SOCKET s : listeners) closesocket(s); WSACleanup(); return 3; }
        for (size_t i = 0; i < 4; ++i) {
            if (!FD_ISSET(listeners[i], &reads)) continue;
            SOCKET input = listeners[i];
            if (i < 2) { input = accept(listeners[i], nullptr, nullptr); if (input == INVALID_SOCKET) continue; }
            DWORD timeout = 2000; setsockopt(input, SOL_SOCKET, SO_RCVTIMEO, reinterpret_cast<const char*>(&timeout), sizeof(timeout));
            char data[128]{};
            sockaddr_storage peer{}; int peerLength = sizeof(peer);
            const int count = i < 2 ? recv(input, data, sizeof(data), 0) :
                recvfrom(input, data, sizeof(data), 0, reinterpret_cast<sockaddr*>(&peer), &peerLength);
            if (count > 0 && ValidWire(data, count)) {
                SYSTEMTIME utc{}; GetSystemTime(&utc);
                std::printf("OBSERVED utc=%04u-%02u-%02uT%02u:%02u:%02u.%03uZ observerPid=%lu %s %.*s\n",
                    utc.wYear, utc.wMonth, utc.wDay, utc.wHour, utc.wMinute, utc.wSecond, utc.wMilliseconds,
                    static_cast<unsigned long>(GetCurrentProcessId()), Labels[i], count, data); std::fflush(stdout);
            } else { std::printf("REJECTED %s malformed-or-empty\n", Labels[i]); std::fflush(stdout); }
            if (i < 2) closesocket(input);
        }
    }
    for (SOCKET s : listeners) closesocket(s);
    WSACleanup(); std::puts("COMPLETE receiver window ended; no absence claim implied."); return 0;
}

void ProbeOne(size_t index, const std::string& payload)
{
    const bool ipv6 = index % 2 == 1, tcp = index < 2;
    SOCKET s = socket(ipv6 ? AF_INET6 : AF_INET, tcp ? SOCK_STREAM : SOCK_DGRAM, tcp ? IPPROTO_TCP : IPPROTO_UDP);
    if (s == INVALID_SOCKET) { std::printf("ATTEMPT %s socket-error=%d\n", Labels[index], WSAGetLastError()); return; }
    u_long nonblocking = 1; if (ioctlsocket(s, FIONBIO, &nonblocking) != 0) { closesocket(s); return; }
    sockaddr_storage storage{}; int length = 0;
    if (ipv6) {
        auto* address = reinterpret_cast<sockaddr_in6*>(&storage); address->sin6_family = AF_INET6;
        address->sin6_addr = in6addr_loopback; address->sin6_port = htons(Ports[index]); length = sizeof(*address);
    } else {
        auto* address = reinterpret_cast<sockaddr_in*>(&storage); address->sin_family = AF_INET;
        address->sin_addr.s_addr = htonl(INADDR_LOOPBACK); address->sin_port = htons(Ports[index]); length = sizeof(*address);
    }
    int error = 0;
    if (tcp) {
        if (connect(s, reinterpret_cast<sockaddr*>(&storage), length) == SOCKET_ERROR) {
            error = WSAGetLastError();
            if (error == WSAEWOULDBLOCK || error == WSAEINPROGRESS) {
                fd_set write{}, failed{}; FD_ZERO(&write); FD_ZERO(&failed); FD_SET(s, &write); FD_SET(s, &failed);
                timeval wait{3, 0}; int size = sizeof(error);
                if (select(0, nullptr, &write, &failed, &wait) <= 0 || getsockopt(s, SOL_SOCKET, SO_ERROR, reinterpret_cast<char*>(&error), &size) != 0)
                    error = WSAETIMEDOUT;
            }
        }
        if (!error && send(s, payload.data(), static_cast<int>(payload.size()), 0) != static_cast<int>(payload.size())) error = WSAGetLastError();
    } else if (sendto(s, payload.data(), static_cast<int>(payload.size()), 0, reinterpret_cast<sockaddr*>(&storage), length) != static_cast<int>(payload.size())) {
        error = WSAGetLastError();
    }
    std::printf("ATTEMPT %s local-error=%d (not a WFP decision)\n", Labels[index], error); std::fflush(stdout); closesocket(s);
}

int SelfTest()
{
    const wchar_t* good = L"0123456789abcdef0123456789abcdef";
    const auto wire = Wire(L"before", good);
    if (!ValidMarker(good) || ValidMarker(L"not-a-marker") || !ValidPair(L"scope", L"before") ||
        ValidPair(L"control", L"during") || !ValidPair(L"control", L"control") ||
        !ValidWire(wire.data(), static_cast<int>(wire.size())) || ValidWire("bad", 3)) return 1;
    std::puts("PASS: fixture parser self-test; no token, socket or WFP operations."); return 0;
}
}

int wmain(int argc, wchar_t** argv)
{
    if (argc == 2 && std::wstring(argv[1]) == L"--self-test") return SelfTest();
    if (argc == 2 && std::wstring(argv[1]) == L"--plan") {
        std::puts("PLAN ONLY: tcp4 127.0.0.1:49751, tcp6 [::1]:49752, udp4 127.0.0.1:49753, udp6 [::1]:49754; no identity or network activity."); return 0;
    }
    if (argc == 2 && std::wstring(argv[1]) == L"--identity-plan") return PrintIdentityPlan();
    if (!OptedIn()) { std::fputs("BLOCKED: disposable-host opt-in is absent; no socket opened.\n", stderr); return 2; }
    if (argc == 3 && std::wstring(argv[1]) == L"--receive" && std::wstring(argv[2]) == L"--acknowledge-isolated-fixture") return Receive();
    if (argc == 6 && std::wstring(argv[1]) == L"--probe" && ValidPair(argv[2], argv[3]) && ValidMarker(argv[4]) &&
        std::wstring(argv[5]) == L"--acknowledge-isolated-fixture") {
        if (!TokenMatches(argv[2])) { std::fputs("BLOCKED: actual process token does not match the named synthetic AppContainer.\n", stderr); return 2; }
        if (std::wstring(argv[3]) == L"during" && !ExactDuringReadback()) {
            std::fputs("BLOCKED: selected-field filter readback unavailable; no socket opened.\n", stderr); return 2;
        }
        std::wprintf(L"OBSERVED probePid=%lu role=%ls phase=%ls token-sid-matched\n", static_cast<unsigned long>(GetCurrentProcessId()), argv[2], argv[3]);
        WSADATA wsa{}; if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0) return 3;
        const auto payload = Wire(argv[3], argv[4]); for (size_t i = 0; i < 4; ++i) ProbeOne(i, payload);
        WSACleanup(); std::puts("COMPLETE: attempts only; receiver and policy evidence must be evaluated independently."); return 0;
    }
    std::fputs("BLOCKED: invalid fixture command; no socket opened.\n", stderr); return 2;
}
