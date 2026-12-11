#pragma once

// Source-only V4.4B.3 fixture launch primitive. This header opens no WFP
// engine and is not called by the browser or controller. No function here
// resumes or terminates a child. Explicit operator authorization, a freshly
// created identity, independent ownership, and complete process-scope proof
// are still required before any policy or child can be activated.
#include "WfpTestProcess.hpp"
#include <userenv.h>
#include <algorithm>
#include <array>
#include <memory>
#include <string>

#pragma comment(lib, "userenv.lib")

namespace AegisV44b3FixtureLaunch {
using AegisTestProcess::Require;

enum class Role { Scoped, Control };
enum class Phase { Before, During, After, Control };
enum class StartResult { ObservedInOwnedJob, RejectedBeforeStart, IncompleteRetain };

inline bool ValidRolePhase(Role role, Phase phase)
{
    return (role == Role::Scoped && (phase == Phase::Before || phase == Phase::During || phase == Phase::After)) ||
        (role == Role::Control && phase == Phase::Control);
}
inline bool ValidMarker(const std::wstring& marker)
{
    if (marker.size() != 32) return false;
    for (const auto c : marker) if (!((c >= L'0' && c <= L'9') || (c >= L'a' && c <= L'f'))) return false;
    return true;
}
inline const wchar_t* RoleName(Role role) { return role == Role::Scoped ? L"scope" : L"control"; }
inline const wchar_t* PhaseName(Phase phase)
{
    switch (phase) { case Phase::Before: return L"before"; case Phase::During: return L"during";
        case Phase::After: return L"after"; case Phase::Control: return L"control"; }
    throw std::runtime_error("Invalid fixture phase.");
}
inline const wchar_t* ContainerName(Role role)
{
    return role == Role::Scoped ? L"AegisV44B3.Test.ac0971a243c94870b6caed9a84bcca56" :
        L"AegisV44B3.Control.ac0971a243c94870b6caed9a84bcca56";
}

inline bool ExpectedFixtureDigest(const std::vector<unsigned char>& actual)
{
    constexpr unsigned char expected[32] = {
        0x13,0x79,0xb5,0x68,0x52,0x3e,0xa2,0x7f,0x83,0x6c,0xe8,0xc9,0xbd,0xac,0xfe,0xc3,
        0x27,0x7f,0x79,0x3d,0x45,0xa1,0x9c,0x5b,0x2b,0xd6,0x51,0xa6,0x7b,0xd7,0x50,0xa5
    };
    return actual.size() == sizeof(expected) && std::equal(actual.begin(), actual.end(), std::begin(expected));
}

// Retain each ancestor without delete sharing and the final image without
// delete/write sharing, reject reparse points and compare resolved paths. This is not a substitute for a
// privileged trusted directory ACL, verified image signature, or filesystem
// qualification against a same-user administrator or kernel attacker.
inline AegisTestProcess::VerifiedImage HoldFixture(const std::wstring& supplied)
{
    Require(supplied.size() >= 4 && supplied.size() < 32767 && supplied[1] == L':' && supplied[2] == L'\\' &&
        supplied.find(L'/', 0) == std::wstring::npos && supplied.find(L':', 2) == std::wstring::npos &&
        supplied.find(L'"') == std::wstring::npos, "Invalid fixture path.");
    wchar_t full[32768]{}; const DWORD n = GetFullPathNameW(supplied.c_str(), static_cast<DWORD>(std::size(full)), full, nullptr);
    Require(n > 3 && n < std::size(full) && _wcsicmp(full, supplied.c_str()) == 0, "Fixture path is not canonical.");
    AegisTestProcess::VerifiedImage result; result.path.assign(full, n);
    const size_t last = result.path.find_last_of(L'\\');
    Require(last != std::wstring::npos && _wcsicmp(result.path.c_str() + last + 1, L"WfpV44b3Fixture.exe") == 0,
        "Unexpected fixture executable.");
    auto checkFinal = [](HANDLE h, const std::wstring& path) {
        wchar_t resolved[32768]{}; DWORD size = GetFinalPathNameByHandleW(h, resolved, static_cast<DWORD>(std::size(resolved)), FILE_NAME_NORMALIZED);
        if (size < 5 || size >= std::size(resolved) || wcsncmp(resolved, L"\\\\?\\", 4) != 0) return false;
        std::wstring a = resolved + 4, b = path;
        while (a.size() > 3 && a.back() == L'\\') a.pop_back();
        while (b.size() > 3 && b.back() == L'\\') b.pop_back();
        return _wcsicmp(a.c_str(), b.c_str()) == 0;
    };
    auto holdDirectory = [&](const std::wstring& directory) {
        HANDLE h = CreateFileW(directory.c_str(), FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
        Require(h != INVALID_HANDLE_VALUE, "Cannot hold fixture ancestor.");
        if (!AegisTestProcess::IsRegularNonReparse(h, true) || !checkFinal(h, directory)) {
            CloseHandle(h); throw std::runtime_error("Invalid fixture ancestor.");
        }
        result.directories.push_back(h);
    };
    holdDirectory(result.path.substr(0, 3));
    for (size_t pos = 3; pos < last; ) {
        size_t next = result.path.find(L'\\', pos);
        if (next == std::wstring::npos || next > last) break;
        holdDirectory(result.path.substr(0, next)); pos = next + 1;
    }
    result.file = CreateFileW(result.path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
    Require(result.file != INVALID_HANDLE_VALUE && AegisTestProcess::IsRegularNonReparse(result.file, false) &&
        checkFinal(result.file, result.path), "Cannot hold reviewed fixture.");
    BY_HANDLE_FILE_INFORMATION information{};
    Require(GetFileInformationByHandle(result.file, &information) && information.nNumberOfLinks == 1, "Fixture hard links are not supported.");
    IMAGE_DOS_HEADER dos{}; DWORD got = 0;
    Require(ReadFile(result.file, &dos, sizeof(dos), &got, nullptr) && got == sizeof(dos) && dos.e_magic == IMAGE_DOS_SIGNATURE &&
        dos.e_lfanew >= 0 && dos.e_lfanew < 1024 * 1024, "Invalid fixture DOS header.");
    LARGE_INTEGER offset{}; offset.QuadPart = dos.e_lfanew;
    Require(SetFilePointerEx(result.file, offset, nullptr, FILE_BEGIN), "Invalid fixture PE offset.");
    DWORD signature = 0; IMAGE_FILE_HEADER pe{};
    Require(ReadFile(result.file, &signature, sizeof(signature), &got, nullptr) && got == sizeof(signature) && signature == IMAGE_NT_SIGNATURE &&
        ReadFile(result.file, &pe, sizeof(pe), &got, nullptr) && got == sizeof(pe) && pe.Machine == IMAGE_FILE_MACHINE_AMD64,
        "Fixture must be native x64 PE.");
    result.digest = AegisTestProcess::Sha256(result.file);
    Require(ExpectedFixtureDigest(result.digest), "Fixture digest does not match reviewed r3 artifact.");
    return result;
}

// Owns the exact handles returned at creation. It deliberately has no resume,
// terminate, filter or cleanup authority. Destruction while the process may be
// alive leaks the held resources until the owner exits rather than closing a
// KILL_ON_JOB_CLOSE job and thereby terminating a process implicitly.
class Attempt {
    std::unique_ptr<AegisTestProcess::VerifiedImage> image_;
    AegisTestProcess::Child child_;
    bool associationVerified_ = false;
public:
    Attempt() = default;
    Attempt(const Attempt&) = delete;
    Attempt& operator=(const Attempt&) = delete;
    ~Attempt()
    {
        if (child_.process && WaitForSingleObject(child_.process, 0) != WAIT_OBJECT_0) (void)image_.release();
        else if (child_.process) (void)AegisTestProcess::CloseAfterExit(child_);
        else AegisTestProcess::Close(child_.job);
    }
    HANDLE Process() const { return child_.process; }
    HANDLE Job() const { return child_.job; }
    bool AssociationObservedBeforeResumeByThisLauncher() const { return associationVerified_; }

    StartResult Start(const std::wstring& executable, Role role, Phase phase, const std::wstring& marker)
    {
        if (child_.process || child_.job || !ValidRolePhase(role, phase) || !ValidMarker(marker))
            return StartResult::RejectedBeforeStart;
        PSID sid = nullptr; LPPROC_THREAD_ATTRIBUTE_LIST attrs = nullptr; bool initialized = false;
        std::vector<unsigned char> buffer;
        try {
            image_ = std::make_unique<AegisTestProcess::VerifiedImage>(HoldFixture(executable));
            Require(SUCCEEDED(DeriveAppContainerSidFromAppContainerName(ContainerName(role), &sid)) && sid && IsValidSid(sid),
                "Cannot derive fixture SID.");
            alignas(DWORD) BYTE capability[SECURITY_MAX_SID_SIZE]{}; DWORD capabilitySize = sizeof(capability);
            Require(CreateWellKnownSid(static_cast<WELL_KNOWN_SID_TYPE>(87), nullptr, capability, &capabilitySize),
                "Private network capability unavailable.");
            SID_AND_ATTRIBUTES capabilityEntry{capability, SE_GROUP_ENABLED}; SECURITY_CAPABILITIES security{sid, &capabilityEntry, 1, 0};
            SIZE_T bytes = 0; InitializeProcThreadAttributeList(nullptr, 1, 0, &bytes); Require(bytes > 0, "Cannot size attributes.");
            buffer.resize(bytes); attrs = reinterpret_cast<LPPROC_THREAD_ATTRIBUTE_LIST>(buffer.data());
            Require(InitializeProcThreadAttributeList(attrs, 1, 0, &bytes), "Cannot initialize attributes."); initialized = true;
            Require(UpdateProcThreadAttribute(attrs, 0, PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES, &security, sizeof(security), nullptr, nullptr),
                "Cannot set fixture token.");
            child_.job = CreateJobObjectW(nullptr, nullptr); Require(child_.job != nullptr, "Cannot create fixture job.");
            JOBOBJECT_EXTENDED_LIMIT_INFORMATION limits{};
            limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE | JOB_OBJECT_LIMIT_ACTIVE_PROCESS;
            limits.BasicLimitInformation.ActiveProcessLimit = 1;
            Require(SetInformationJobObject(child_.job, JobObjectExtendedLimitInformation, &limits, sizeof(limits)), "Cannot scope fixture job.");
            std::wstring command = L"\"" + image_->path + L"\" --probe " + RoleName(role) + L" " + PhaseName(phase) + L" " + marker + L" --acknowledge-isolated-fixture";
            wchar_t windows[MAX_PATH]{}; const DWORD n = GetWindowsDirectoryW(windows, MAX_PATH);
            Require(n > 0 && n < MAX_PATH, "Cannot locate Windows directory.");
            // Deliberately omit the fixture opt-in: no trusted authorization
            // mechanism is available here. Even an erroneously resumed child
            // must reject its active socket mode. A future reviewed launcher
            // must bind any opt-in to separate operator authorization.
            std::wstring env = L"SystemRoot="; env += windows; env.push_back(L'\0');
            env += L"WINDIR="; env += windows; env.push_back(L'\0'); env.push_back(L'\0');
            STARTUPINFOEXW startup{}; startup.StartupInfo.cb = sizeof(startup); startup.lpAttributeList = attrs; PROCESS_INFORMATION created{};
            const BOOL started = CreateProcessW(image_->path.c_str(), command.data(), nullptr, nullptr, FALSE,
                CREATE_SUSPENDED | CREATE_NO_WINDOW | EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT,
                env.data(), nullptr, &startup.StartupInfo, &created);
            if (initialized) { DeleteProcThreadAttributeList(attrs); initialized = false; }
            Require(started, "Cannot create suspended fixture.");
            child_.process = created.hProcess; child_.thread = created.hThread; child_.pid = created.dwProcessId;
            Require(AssignProcessToJobObject(child_.job, child_.process), "Fixture job assignment failed."); child_.jobAssigned = true;
            FILETIME exit{}, kernel{}, user{}; Require(GetProcessTimes(child_.process, &child_.creation, &exit, &kernel, &user), "Cannot identify fixture instance.");
            associationVerified_ = AegisTestProcess::VerifySuspended(child_, *image_, sid);
            if (sid) { FreeSid(sid); sid = nullptr; }
            return associationVerified_ ? StartResult::ObservedInOwnedJob : StartResult::IncompleteRetain;
        } catch (...) {
            if (initialized && attrs) DeleteProcThreadAttributeList(attrs);
            if (sid) FreeSid(sid);
            if (child_.process) return StartResult::IncompleteRetain;
            AegisTestProcess::Close(child_.job); image_.reset(); return StartResult::RejectedBeforeStart;
        }
    }
    bool ConfirmedExitAndEmptyJob() const
    {
        JOBOBJECT_BASIC_ACCOUNTING_INFORMATION accounting{};
        return associationVerified_ && child_.process && child_.job &&
            WaitForSingleObject(child_.process, 0) == WAIT_OBJECT_0 &&
            QueryInformationJobObject(child_.job, JobObjectBasicAccountingInformation, &accounting, sizeof(accounting), nullptr) &&
            accounting.ActiveProcesses == 0;
    }
};
}
