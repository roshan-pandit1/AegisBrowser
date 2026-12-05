// Non-activating compiler/self-test harness. No command starts a child or WFP.
#include "WfpV44b3FixtureLaunch.hpp"
#include <cstdio>
#include <string>

// Keep the native method in the compiled binary without exposing a CLI path.
using Method = AegisV44b3FixtureLaunch::StartResult (AegisV44b3FixtureLaunch::Attempt::*)(const std::wstring&,
    AegisV44b3FixtureLaunch::Role, AegisV44b3FixtureLaunch::Phase, const std::wstring&);
volatile Method retainedLaunchMethod = &AegisV44b3FixtureLaunch::Attempt::Start;

int wmain(int argc, wchar_t** argv)
{
    if (argc != 2 || std::wstring(argv[1]) != L"--self-test") {
        std::fputs("BLOCKED: this development check exposes no process launch or WFP operation.\n", stderr); return 2;
    }
    using namespace AegisV44b3FixtureLaunch;
    const std::wstring marker = L"0123456789abcdef0123456789abcdef";
    if (!ValidRolePhase(Role::Scoped, Phase::Before) || ValidRolePhase(Role::Control, Phase::During) ||
        !ValidRolePhase(Role::Control, Phase::Control) || !ValidMarker(marker) || ValidMarker(L"invalid") ||
        retainedLaunchMethod == nullptr) return 1;
    std::puts("PASS: fixture launcher input guards; no process, token, socket, or WFP operation performed.");
    return 0;
}
