// Fixed-scope research controller. Default, plan and self-test modes do not
// open WFP. --inspect opens an engine only for read-only lookups. No command
// installs or removes policy: the four-filter native implementation is
// compiled here, but a fresh identity, retained fixture job, independent
// authorization, durable ownership and safe recovery are not yet established.
// Never use the synthetic AppContainer SID to scope actual browser traffic.
#include "WfpV44bDenyOnlyPolicy.hpp"
#include <userenv.h>
#include <sddl.h>
#include <objbase.h>
#include <array>
#include <cstdio>
#include <memory>
#include <string>

#pragma comment(lib, "fwpuclnt.lib")
#pragma comment(lib, "userenv.lib")
#pragma comment(lib, "advapi32.lib")
#pragma comment(lib, "ole32.lib")
// Retain the research routines in the native executable so they are compiled
// and link-checked. They are not PE exports and no CLI path calls them. They
// must not be wired to untrusted requests without independent authorization.
#pragma comment(linker, "/include:AegisV44b3ResearchInstall")
#pragma comment(linker, "/include:AegisV44b3ResearchVerify")
#pragma comment(linker, "/include:AegisV44b3ResearchRemove")

extern "C" void AegisV44b3ResearchInstall(AegisV44bResearch::DenyOnlyPolicy& policy,
    const AegisV44bResearch::DenyKeys& keys, PSID sid)
{ policy.InstallResearchBlocks(keys, sid); }
extern "C" bool AegisV44b3ResearchVerify(AegisV44bResearch::DenyOnlyPolicy& policy, PSID sid)
{ return policy.Verify(sid); }
extern "C" void AegisV44b3ResearchRemove(AegisV44bResearch::DenyOnlyPolicy& policy,
    HANDLE retainedChild, HANDLE retainedJob, PSID sid)
{ policy.DeleteAfterFixtureExit(retainedChild, retainedJob, sid); }

namespace {
constexpr wchar_t Name[] = L"AegisV44B3.Test.ac0971a243c94870b6caed9a84bcca56";
constexpr wchar_t ExpectedSid[] = L"S-1-15-2-3836372719-3576064815-3769352614-1239168640-3392673048-1510698627-1281591310";
constexpr const wchar_t* KeyTexts[] = {
    L"{d5cf9be0-0bc8-43bd-aa8b-e53814be2aa0}", L"{188b719b-5710-49ec-89ff-02195df234f7}",
    L"{4b09455d-0000-43ad-af40-5d6b4442eaa4}", L"{8e5389bf-93d2-4e45-90f8-47285b5d666b}",
    L"{536fc2cf-0a27-48a4-8c95-8d9238ccd78b}", L"{9e876677-f054-42e0-8b2a-45ede68847eb}"
};

AegisV44bResearch::DenyKeys FixedKeys()
{
    std::array<GUID, 6> keys{};
    for (size_t i = 0; i < keys.size(); ++i)
        if (FAILED(CLSIDFromString(KeyTexts[i], &keys[i]))) throw std::runtime_error("Invalid compiled key.");
    AegisV44bResearch::DenyKeys result{keys[0], keys[1], {keys[2], keys[3], keys[4], keys[5]}};
    if (!AegisV44bResearch::NonNilAndDistinct(result)) throw std::runtime_error("Compiled keys collide.");
    return result;
}

struct SidOwner {
    PSID value = nullptr;
    SidOwner()
    {
        if (FAILED(DeriveAppContainerSidFromAppContainerName(Name, &value)) || !value ||
            !AegisV44bResearch::AppContainerSid(value)) throw std::runtime_error("SID derivation failed.");
        LPWSTR text = nullptr;
        if (!ConvertSidToStringSidW(value, &text)) throw std::runtime_error("SID formatting failed.");
        bool exact = std::wstring(text) == ExpectedSid;
        LocalFree(text);
        if (!exact) throw std::runtime_error("Derived SID differs from compiled plan.");
    }
    ~SidOwner() { if (value) FreeSid(value); }
};

int Plan()
{
    const auto keys = FixedKeys(); (void)keys; SidOwner sid;
    std::wprintf(L"profile=%ls\nsid=%ls\nprovider=%ls\nsublayer=%ls\n", Name, ExpectedSid, KeyTexts[0], KeyTexts[1]);
    const wchar_t* labels[] = {L"v4-tcp", L"v4-udp", L"v6-tcp", L"v6-udp"};
    for (size_t i = 0; i < 4; ++i)
        std::wprintf(L"filter.%ls=%ls; action=BLOCK; condition=package-sid+protocol; remote=ANY\n", labels[i], KeyTexts[i+2]);
    std::puts("SCOPE: all destinations on TCP and UDP for the stated AppContainer SID; unrelated identity exclusion is not yet verified.");
    std::puts("STATUS: no profile creation, WFP engine call, activation or cleanup performed.");
    return 0;
}

int Inspect()
{
    const auto keys = FixedKeys(); SidOwner sid;
    HANDLE engine = nullptr;
    FWPM_SESSION0 session{}; session.txnWaitTimeoutInMSec = 2000;
    const DWORD opened = FwpmEngineOpen0(nullptr, RPC_C_AUTHN_WINNT, nullptr, &session, &engine);
    if (opened != ERROR_SUCCESS) { std::fprintf(stderr, "INCONCLUSIVE: read-only engine open failed (0x%08lX).\n", opened); return 2; }
    const DWORD begun = FwpmTransactionBegin0(engine, FWPM_TXN_READ_ONLY);
    if (begun != ERROR_SUCCESS) {
        FwpmEngineClose0(engine);
        std::fprintf(stderr, "INCONCLUSIVE: read-only transaction failed (0x%08lX).\n", begun); return 2;
    }
    bool exact = true, absent = true;
    AegisTestPolicy::Keys base{keys.provider, keys.sublayer, keys.filters[0]};
    FWPM_PROVIDER0* provider = nullptr;
    const DWORD p = FwpmProviderGetByKey0(engine, &keys.provider, &provider);
    exact &= p == ERROR_SUCCESS && AegisTestPolicy::ExactProvider(provider, base);
    absent &= p == static_cast<DWORD>(FWP_E_PROVIDER_NOT_FOUND);
    if (provider) FwpmFreeMemory0(reinterpret_cast<void**>(&provider));
    FWPM_SUBLAYER0* sublayer = nullptr;
    const DWORD s = FwpmSubLayerGetByKey0(engine, &keys.sublayer, &sublayer);
    exact &= s == ERROR_SUCCESS && AegisTestPolicy::ExactSublayer(sublayer, base);
    absent &= s == static_cast<DWORD>(FWP_E_SUBLAYER_NOT_FOUND);
    if (sublayer) FwpmFreeMemory0(reinterpret_cast<void**>(&sublayer));
    for (size_t i = 0; i < keys.filters.size(); ++i) {
        FWPM_FILTER0* filter = nullptr;
        const DWORD f = FwpmFilterGetByKey0(engine, &keys.filters[i], &filter);
        exact &= f == ERROR_SUCCESS && filter && AegisV44bResearch::ExactBlock(filter, keys, sid.value, i, filter->filterId);
        absent &= f == static_cast<DWORD>(FWP_E_FILTER_NOT_FOUND);
        if (filter) FwpmFreeMemory0(reinterpret_cast<void**>(&filter));
    }
    const DWORD committed = FwpmTransactionCommit0(engine);
    if (committed != ERROR_SUCCESS) FwpmTransactionAbort0(engine);
    const DWORD closed = FwpmEngineClose0(engine);
    if (committed != ERROR_SUCCESS || closed != ERROR_SUCCESS) {
        std::fprintf(stderr, "INCONCLUSIVE: read-only transaction or engine close failed.\n"); return 2;
    }
    if (absent) { std::puts("OBSERVED: six fixed keys absent. Other WFP objects and traffic were not inspected."); return 0; }
    if (exact) { std::puts("OBSERVED: fixed keys match selected fields. Ownership, effective filtering, extra objects and removal authorization are not established."); return 0; }
    std::puts("INCONCLUSIVE: fixed keys are partial, mismatched or unreadable; no change attempted.");
    return 2;
}

int SelfTest()
{
    auto keys = FixedKeys(); SidOwner sid;
    if (!AegisV44bResearch::NonNilAndDistinct(keys)) return 1;
    FWPM_FILTER_CONDITION0 conditions[2]{};
    conditions[0].fieldKey = FWPM_CONDITION_ALE_PACKAGE_ID; conditions[0].matchType = FWP_MATCH_EQUAL;
    conditions[0].conditionValue.type = FWP_SID; conditions[0].conditionValue.sid = static_cast<SID*>(sid.value);
    conditions[1].fieldKey = FWPM_CONDITION_IP_PROTOCOL; conditions[1].matchType = FWP_MATCH_EQUAL;
    conditions[1].conditionValue.type = FWP_UINT8;
    FWPM_FILTER0 f{}; f.providerKey = &keys.provider; f.subLayerKey = keys.sublayer;
    f.flags = FWPM_FILTER_FLAG_PERSISTENT; f.action.type = FWP_ACTION_BLOCK; f.filterId = 7;
    f.numFilterConditions = ARRAYSIZE(conditions); f.filterCondition = conditions;
    for (size_t i = 0; i < 4; ++i) {
        f.filterKey = keys.filters[i]; f.layerKey = AegisV44bResearch::Layer(i);
        conditions[1].conditionValue.uint8 = AegisV44bResearch::Protocol(i);
        if (!AegisV44bResearch::ExactBlock(&f, keys, sid.value, i, 7)) return 1;
        f.action.type = FWP_ACTION_PERMIT;
        if (AegisV44bResearch::ExactBlock(&f, keys, sid.value, i, 7)) return 1;
        f.action.type = FWP_ACTION_BLOCK;
    }
    keys.filters[1] = keys.filters[0]; if (AegisV44bResearch::NonNilAndDistinct(keys)) return 1;
    std::puts("PASS: fixed identity and four in-memory WFP block shapes; no engine, filters, profiles, processes or sockets used.");
    return 0;
}
} // namespace

int wmain(int argc, wchar_t** argv)
{
    try {
        if (argc == 1 || (argc == 2 && std::wstring(argv[1]) == L"--plan")) return Plan();
        if (argc == 2 && std::wstring(argv[1]) == L"--self-test") return SelfTest();
        if (argc == 2 && std::wstring(argv[1]) == L"--inspect") return Inspect();
        std::fputs("BLOCKED: only --plan, --self-test and read-only --inspect are available. Installation and cleanup require an independent authorization and ownership boundary.\n", stderr);
        return 2;
    } catch (const std::exception&) { std::fputs("INCONCLUSIVE: fixed-scope controller operation failed; no policy change was requested.\n", stderr); return 2; }
}
