#pragma once

// Dormant source-only extension of WfpSupervisorPolicy.hpp. No application,
// command-line mode or build wrapper invokes this class. It is NOT a kill
// switch, gateway allowlist, identity verifier, or production backend. It
// must not be activated on a host without separately authorized isolated
// testing, independently verified process scope and reviewed recovery.
//
// This deliberately installs only persistent SID-scoped BLOCK objects for
// TCP/UDP at ALE_AUTH_CONNECT v4 and v6; it never installs a permit. It does
// not cover all transports/layers, DNS broker or already-existing flows, prove
// arbitration, establish descendant SID propagation, or prevent provider/BFE
// restart gaps. A per-user AppContainer SID is not inherently a session ID.
// A caller must independently establish that the SID is a fresh synthetic
// identity, bound to the retained processes and unrelated to other programs.

#include "WfpSupervisorPolicy.hpp"
#include <array>
#include <cstring>

namespace AegisV44bResearch {

struct DenyKeys {
    GUID provider{};
    GUID sublayer{};
    std::array<GUID, 4> filters{};
};

inline bool NonNilAndDistinct(const DenyKeys& keys)
{
    const GUID zero{};
    const GUID* values[] = { &keys.provider, &keys.sublayer, &keys.filters[0],
                             &keys.filters[1], &keys.filters[2], &keys.filters[3] };
    for (size_t i = 0; i < ARRAYSIZE(values); ++i) {
        if (IsEqualGUID(*values[i], zero)) return false;
        for (size_t j = 0; j < i; ++j)
            if (IsEqualGUID(*values[i], *values[j])) return false;
    }
    return true;
}

inline bool AppContainerSid(PSID sid)
{
    if (!sid || !IsValidSid(sid)) return false;
    const SID_IDENTIFIER_AUTHORITY expected = SECURITY_APP_PACKAGE_AUTHORITY;
    const SID_IDENTIFIER_AUTHORITY* actual = GetSidIdentifierAuthority(sid);
    const UCHAR* count = GetSidSubAuthorityCount(sid);
    return actual && count && *count >= 2 &&
        std::memcmp(actual->Value, expected.Value, sizeof(expected.Value)) == 0 &&
        *GetSidSubAuthority(sid, 0) == SECURITY_APP_PACKAGE_BASE_RID;
}

inline const GUID& Layer(size_t index)
{
    return (index < 2) ? FWPM_LAYER_ALE_AUTH_CONNECT_V4 : FWPM_LAYER_ALE_AUTH_CONNECT_V6;
}

inline UINT8 Protocol(size_t index)
{
    return static_cast<UINT8>((index % 2 == 0) ? IPPROTO_TCP : IPPROTO_UDP);
}

inline bool ExactBlock(const FWPM_FILTER0* filter, const DenyKeys& keys,
                       PSID sid, size_t index, UINT64 runtimeId)
{
    if (index >= keys.filters.size() || !AppContainerSid(sid) || !runtimeId ||
        !filter || !filter->providerKey || !filter->filterCondition ||
        !IsEqualGUID(filter->filterKey, keys.filters[index]) ||
        !IsEqualGUID(*filter->providerKey, keys.provider) ||
        !IsEqualGUID(filter->subLayerKey, keys.sublayer) ||
        !IsEqualGUID(filter->layerKey, Layer(index)) ||
        filter->filterId != runtimeId || filter->action.type != FWP_ACTION_BLOCK ||
        !(filter->flags & FWPM_FILTER_FLAG_PERSISTENT) ||
        (filter->flags & ~(FWPM_FILTER_FLAG_PERSISTENT | FWPM_FILTER_FLAG_INDEXED)) != 0 ||
        filter->numFilterConditions != 2) return false;
    bool identity = false, protocol = false;
    for (UINT32 i = 0; i < filter->numFilterConditions; ++i) {
        const auto& c = filter->filterCondition[i];
        if (c.matchType != FWP_MATCH_EQUAL) return false;
        if (IsEqualGUID(c.fieldKey, FWPM_CONDITION_ALE_PACKAGE_ID)) {
            if (identity || c.conditionValue.type != FWP_SID || !c.conditionValue.sid ||
                !IsValidSid(c.conditionValue.sid) || !EqualSid(c.conditionValue.sid, sid)) return false;
            identity = true;
        } else if (IsEqualGUID(c.fieldKey, FWPM_CONDITION_IP_PROTOCOL)) {
            if (protocol || c.conditionValue.type != FWP_UINT8 ||
                c.conditionValue.uint8 != Protocol(index)) return false;
            protocol = true;
        } else return false;
    }
    return identity && protocol;
}

enum class PolicyState { NotStarted, TransactionOpen, InstallUncertain, Installed, RemovalUncertain, Removed };

class DenyOnlyPolicy {
    HANDLE engine_ = nullptr;
    bool transaction_ = false;
    bool committed_ = false;
    PolicyState state_ = PolicyState::NotStarted;
    DenyKeys keys_{};
    std::array<UINT64, 4> ids_{};

    bool Readback(PSID sid) const
    {
        if (!engine_ || !committed_) return false;
        AegisTestPolicy::Keys base{ keys_.provider, keys_.sublayer, keys_.filters[0] };
        FWPM_PROVIDER0* provider = nullptr;
        const DWORD p = FwpmProviderGetByKey0(engine_, &keys_.provider, &provider);
        bool exact = p == ERROR_SUCCESS && AegisTestPolicy::ExactProvider(provider, base);
        if (provider) FwpmFreeMemory0(reinterpret_cast<void**>(&provider));
        FWPM_SUBLAYER0* sublayer = nullptr;
        const DWORD s = FwpmSubLayerGetByKey0(engine_, &keys_.sublayer, &sublayer);
        exact = exact && s == ERROR_SUCCESS && AegisTestPolicy::ExactSublayer(sublayer, base);
        if (sublayer) FwpmFreeMemory0(reinterpret_cast<void**>(&sublayer));
        for (size_t i = 0; i < ids_.size(); ++i) {
            FWPM_FILTER0* filter = nullptr;
            const DWORD f = FwpmFilterGetByKey0(engine_, &keys_.filters[i], &filter);
            const bool match = f == ERROR_SUCCESS && ExactBlock(filter, keys_, sid, i, ids_[i]);
            if (filter) FwpmFreeMemory0(reinterpret_cast<void**>(&filter));
            exact = exact && match;
        }
        return exact;
    }

public:
    DenyOnlyPolicy() = default;
    DenyOnlyPolicy(const DenyOnlyPolicy&) = delete;
    DenyOnlyPolicy& operator=(const DenyOnlyPolicy&) = delete;
    ~DenyOnlyPolicy()
    {
        // Aborting an uncommitted transaction does not establish that a
        // previously committed policy still exists; no destructor removes it.
        if (engine_ && transaction_) FwpmTransactionAbort0(engine_);
        if (engine_) FwpmEngineClose0(engine_);
    }

    bool Committed() const { return committed_ && state_ == PolicyState::Installed; }
    PolicyState State() const { return state_; }
    bool Verify(PSID sid) const { return state_ == PolicyState::Installed && Readback(sid); }

    void InstallResearchBlocks(const DenyKeys& keys, PSID sid)
    {
        if (engine_ || !NonNilAndDistinct(keys) || !AppContainerSid(sid))
            throw std::runtime_error("Invalid deny-only research scope.");
        keys_ = keys;
        using AegisTestPolicy::Check;
        Check(FwpmEngineOpen0(nullptr, RPC_C_AUTHN_WINNT, nullptr, nullptr, &engine_), "WFP engine unavailable.");
        Check(FwpmTransactionBegin0(engine_, 0), "WFP transaction unavailable.");
        transaction_ = true;
        state_ = PolicyState::TransactionOpen;
        FWPM_PROVIDER0 provider{};
        provider.providerKey = keys_.provider;
        provider.flags = FWPM_PROVIDER_FLAG_PERSISTENT;
        provider.displayData.name = const_cast<wchar_t*>(L"Aegis isolated deny-only research provider");
        Check(FwpmProviderAdd0(engine_, &provider, nullptr), "WFP provider creation failed.");
        FWPM_SUBLAYER0 sublayer{};
        sublayer.subLayerKey = keys_.sublayer;
        sublayer.providerKey = &keys_.provider;
        sublayer.flags = FWPM_SUBLAYER_FLAG_PERSISTENT;
        sublayer.weight = 0x100;
        sublayer.displayData.name = const_cast<wchar_t*>(L"Aegis isolated deny-only research sublayer");
        Check(FwpmSubLayerAdd0(engine_, &sublayer, nullptr), "WFP sublayer creation failed.");
        for (size_t i = 0; i < ids_.size(); ++i) {
            FWPM_FILTER_CONDITION0 c[2]{};
            c[0].fieldKey = FWPM_CONDITION_ALE_PACKAGE_ID; c[0].matchType = FWP_MATCH_EQUAL;
            c[0].conditionValue.type = FWP_SID; c[0].conditionValue.sid = static_cast<SID*>(sid);
            c[1].fieldKey = FWPM_CONDITION_IP_PROTOCOL; c[1].matchType = FWP_MATCH_EQUAL;
            c[1].conditionValue.type = FWP_UINT8; c[1].conditionValue.uint8 = Protocol(i);
            FWPM_FILTER0 filter{};
            filter.filterKey = keys_.filters[i]; filter.providerKey = &keys_.provider;
            filter.flags = FWPM_FILTER_FLAG_PERSISTENT;
            filter.displayData.name = const_cast<wchar_t*>(L"Aegis isolated deny-only research block");
            filter.layerKey = Layer(i); filter.subLayerKey = keys_.sublayer;
            filter.weight.type = FWP_EMPTY; filter.action.type = FWP_ACTION_BLOCK;
            filter.numFilterConditions = ARRAYSIZE(c); filter.filterCondition = c;
            Check(FwpmFilterAdd0(engine_, &filter, nullptr, &ids_[i]), "WFP filter creation failed.");
        }
        // A failed commit call must not be interpreted as proof of absence.
        // Recovery must inspect only the pre-recorded owned keys; this source
        // does not implement the durable ledger or privileged recovery owner.
        state_ = PolicyState::InstallUncertain;
        Check(FwpmTransactionCommit0(engine_), "WFP transaction commit failed; installation outcome is uncertain.");
        transaction_ = false;
        committed_ = true;
        state_ = PolicyState::Installed;
        if (!Readback(sid)) throw std::runtime_error("Committed deny-only objects did not match; retain them for recovery.");
    }

    // Research helper for the exact, single-job disposable fixture only.
    // Job emptiness is not proof that browser descendants or brokers outside
    // the job are gone. Never call this for a WebView2 profile until an
    // independently verified complete process boundary exists.
    void DeleteAfterFixtureExit(HANDLE child, HANDLE job, PSID sid)
    {
        JOBOBJECT_BASIC_ACCOUNTING_INFORMATION accounting{};
        if (!engine_ || !committed_ || state_ != PolicyState::Installed || !child || !job ||
            WaitForSingleObject(child, 0) != WAIT_OBJECT_0 ||
            !QueryInformationJobObject(job, JobObjectBasicAccountingInformation, &accounting, sizeof(accounting), nullptr) ||
            accounting.ActiveProcesses != 0)
            throw std::runtime_error("Refusing cleanup before confirmed fixture exit.");
        AegisTestPolicy::Check(FwpmTransactionBegin0(engine_, 0), "Cannot start WFP cleanup transaction.");
        transaction_ = true;
        if (!Readback(sid)) throw std::runtime_error("Refusing cleanup of changed or unverified WFP objects.");
        for (const auto& key : keys_.filters)
            AegisTestPolicy::Check(FwpmFilterDeleteByKey0(engine_, &key), "Cannot remove owned WFP filter.");
        AegisTestPolicy::Check(FwpmSubLayerDeleteByKey0(engine_, &keys_.sublayer), "Cannot remove owned WFP sublayer.");
        AegisTestPolicy::Check(FwpmProviderDeleteByKey0(engine_, &keys_.provider), "Cannot remove owned WFP provider.");
        state_ = PolicyState::RemovalUncertain;
        AegisTestPolicy::Check(FwpmTransactionCommit0(engine_), "Cannot commit WFP cleanup; removal outcome is uncertain.");
        transaction_ = false;
        committed_ = false;
        state_ = PolicyState::Removed;
    }
};
} // namespace AegisV44bResearch
