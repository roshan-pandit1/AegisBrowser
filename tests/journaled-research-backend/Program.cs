using AegisBrowser.Core;

var checks = 0;
void Check(bool condition, string message)
{ if (!condition) throw new InvalidOperationException("FAIL " + message); checks++; }

var root = Path.GetFullPath(Path.Combine("artifacts", "journaled-backend-tests-" + Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(root); // Synthetic evidence is retained; never remove existing data.
var key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
var sid = "S-1-15-2-1234567";

(EnforcementOwnershipJournal Journal, NetworkAuthorizationPolicy Policy, FakeAnchor Anchor) Fixture()
{
    var browser = new EnforcementProcessClaim(101, 123456, Guid.NewGuid(), Path.GetFullPath("browser.exe"), sid);
    var gateway = new EnforcementProcessClaim(102, 123457, Guid.NewGuid(), Path.GetFullPath("gateway.exe"), "gateway-scope");
    var policy = new NetworkAuthorizationPolicy(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), browser, gateway,
        new("127.0.0.1", 32001, EnforcementTransport.Tcp), new("127.0.0.1", 32002, EnforcementTransport.Tcp));
    var id = new EnforcementOwnershipIdentity(policy.ProfileId, policy.BrowserSessionId, policy.ProxyGeneration, policy.FilterOwnerId,
        policy.OwnerInstanceId, browser.InstanceId, browser.Pid, browser.CreationTimeUtcTicks, browser.ExecutablePath, sid,
        gateway, policy.GatewayEndpoint, policy.UpstreamEndpoint,
        Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
    var journal = EnforcementOwnershipJournal.Create(root, id, key);
    return (journal, policy, new(new(journal.Snapshot.Sequence, journal.Snapshot.HeadSha256), journal));
}

{
    var (journal, policy, anchor) = Fixture(); using (journal)
    {
        var driver = new SimulatedJournalDriver(); var witness = new FakeWitness(true, true);
        var backend = new JournaledResearchBackend(journal, anchor, witness, driver, [1, 2, 3, 4]);
        var machine = new NetworkKillSwitch(backend);
        Check(machine.Prepare(policy).State == KillSwitchState.Armed, "simulated apply and verify");
        Check(journal.Snapshot.Phase == OwnershipPhase.Installed && anchor.Transitions.SequenceEqual([OwnershipPhase.InstallIntent, OwnershipPhase.Installed]), "intent anchored before simulated installed record");
        Check(!machine.Snapshot().AuthorizesProtectedBrowser, "simulation never authorizes protected browser");
        machine.BeginShutdown();
        Check(machine.CompleteShutdown(false, true).ReservationMustBeRetained && driver.RemovalCalls == 0, "incomplete process exit never removes");
        Check(machine.CompleteShutdown(true, true).State == KillSwitchState.Unarmed, "simulated verified teardown");
        Check(journal.Snapshot.Phase == OwnershipPhase.Removed && driver.RemovalCalls == 1 && anchor.Transitions.TakeLast(2).SequenceEqual([OwnershipPhase.RemovalIntent, OwnershipPhase.Removed]), "removal intent precedes simulated removal");
    }
}
{
    var (journal, policy, anchor) = Fixture(); using (journal)
    {
        anchor.FailAtSequence = 3;
        var driver = new SimulatedJournalDriver(); var backend = new JournaledResearchBackend(journal, anchor, new FakeWitness(true, true), driver, [1, 2, 3, 4]);
        var machine = new NetworkKillSwitch(backend);
        Check(machine.Prepare(policy).State == KillSwitchState.EnforcementFailed && driver.ApplyCalls == 1, "failed completion anchor makes simulated install indeterminate");
        Check(journal.Snapshot.Phase == OwnershipPhase.Installed && anchor.Current.Sequence == 2, "unanchored completion is not trusted");
        machine.BeginShutdown(); machine.CompleteShutdown(true, true);
        Check(driver.RemovalCalls == 0 && machine.Snapshot().ReservationMustBeRetained, "unanchored completion never triggers removal");
    }
}
{
    var (journal, policy, anchor) = Fixture(); using (journal)
    {
        var driver = new SimulatedJournalDriver(); var backend = new JournaledResearchBackend(journal, anchor, new FakeWitness(true, true), driver, [1, 2, 3, 4]);
        var machine = new NetworkKillSwitch(backend); machine.Prepare(policy); anchor.FailAtSequence = 4; machine.BeginShutdown();
        Check(machine.CompleteShutdown(true, true).State == KillSwitchState.EnforcementFailed && driver.RemovalCalls == 0, "unanchored removal intent never invokes driver");
        Check(journal.Snapshot.Phase == OwnershipPhase.RemovalIntent && machine.Snapshot().ReservationMustBeRetained, "unanchored removal intent retains reservation");
    }
}
{
    var (journal, policy, anchor) = Fixture(); using (journal)
    {
        var driver = new SimulatedJournalDriver(); var backend = new JournaledResearchBackend(journal, anchor, new FakeWitness(true, true), driver, [1, 2, 3, 4]);
        var machine = new NetworkKillSwitch(backend);
        var changedUpstream = policy with { UpstreamEndpoint = new("127.0.0.1", 32003, EnforcementTransport.Tcp) };
        Check(machine.Prepare(changedUpstream).State == KillSwitchState.EnforcementFailed && driver.ApplyCalls == 0, "changed upstream cannot invoke simulated driver");
    }
}
{
    var (journal, policy, anchor) = Fixture(); using (journal)
    {
        var driver = new SimulatedJournalDriver(); var backend = new JournaledResearchBackend(journal, anchor, new FakeWitness(true, true), driver, [1, 2, 3, 4]);
        var machine = new NetworkKillSwitch(backend);
        var changedGateway = policy with { Gateway = policy.Gateway with { Pid = 200 } };
        Check(machine.Prepare(changedGateway).State == KillSwitchState.EnforcementFailed && driver.ApplyCalls == 0, "changed gateway process cannot invoke simulated driver");
    }
}
{
    var (journal, policy, anchor) = Fixture(); using (journal)
    {
        var driver = new SimulatedJournalDriver(); var backend = new JournaledResearchBackend(journal, anchor, new FakeWitness(true, true), driver, [1, 2, 3, 4]);
        var machine = new NetworkKillSwitch(backend);
        var changedBrowser = policy with { Browser = policy.Browser with { ExecutablePath = Path.GetFullPath("other-browser.exe") } };
        Check(machine.Prepare(changedBrowser).State == KillSwitchState.EnforcementFailed && driver.ApplyCalls == 0, "changed browser path cannot invoke simulated driver");
    }
}
{
    var (journal, policy, anchor) = Fixture(); using (journal)
    {
        anchor.AllowAdvance = false;
        var driver = new SimulatedJournalDriver(); var backend = new JournaledResearchBackend(journal, anchor, new FakeWitness(true, true), driver, [1, 2, 3, 4]);
        var machine = new NetworkKillSwitch(backend);
        Check(machine.Prepare(policy).State == KillSwitchState.EnforcementFailed, "unanchored install is indeterminate");
        Check(driver.ApplyCalls == 0 && journal.Snapshot.Phase == OwnershipPhase.InstallIntent, "anchor failure precedes simulated action");
        machine.BeginShutdown();
        Check(machine.CompleteShutdown(true, true).ReservationMustBeRetained && driver.RemovalCalls == 0, "unanchored history retains reservation");
    }
}
{
    var (journal, policy, anchor) = Fixture(); using (journal)
    {
        var driver = new SimulatedJournalDriver(); var backend = new JournaledResearchBackend(journal, anchor, new FakeWitness(true, true), driver, [1, 2, 3, 4]);
        var machine = new NetworkKillSwitch(backend);
        var foreign = policy with { ProfileId = Guid.NewGuid() };
        Check(machine.Prepare(foreign).State == KillSwitchState.EnforcementFailed && driver.ApplyCalls == 0, "foreign profile cannot invoke driver");
    }
}
{
    var (journal, policy, anchor) = Fixture(); using (journal)
    {
        var driver = new SimulatedJournalDriver(verificationSucceeds: false);
        var backend = new JournaledResearchBackend(journal, anchor, new FakeWitness(true, true), driver, [1, 2, 3, 4]);
        var machine = new NetworkKillSwitch(backend);
        Check(machine.Prepare(policy).State == KillSwitchState.EnforcementFailed && journal.Snapshot.Phase == OwnershipPhase.InstallUncertain, "verification failure records uncertain install");
        machine.BeginShutdown();
        Check(machine.CompleteShutdown(true, true).ReservationMustBeRetained && driver.RemovalCalls == 0, "unknown install never removes");
    }
}
{
    var (journal, policy, anchor) = Fixture(); using (journal)
    {
        var driver = new SimulatedJournalDriver(); var witness = new FakeWitness(false, true);
        var backend = new JournaledResearchBackend(journal, anchor, witness, driver, [1, 2, 3, 4]);
        var machine = new NetworkKillSwitch(backend); machine.Prepare(policy); machine.BeginShutdown();
        Check(machine.CompleteShutdown(true, true).State == KillSwitchState.EnforcementFailed && driver.RemovalCalls == 0, "independent process claim required for simulated removal");
        Check(journal.Snapshot.Phase == OwnershipPhase.Installed, "no removal intent with missing witness");
    }
}
{
    var (journal, policy, anchor) = Fixture(); using (journal)
    {
        var driver = new SimulatedJournalDriver(); var backend = new JournaledResearchBackend(journal, anchor, new FakeWitness(true, false), driver, [1, 2, 3, 4]);
        var machine = new NetworkKillSwitch(backend); machine.Prepare(policy); machine.BeginShutdown(); machine.CompleteShutdown(true, true);
        Check(driver.RemovalCalls == 0 && machine.Snapshot().ReservationMustBeRetained, "foreign or unknown object scope retains reservation");
    }
}
{
    var (journal, policy, anchor) = Fixture(); using (journal)
    {
        var driver = new SimulatedJournalDriver(removalSucceeds: false);
        var backend = new JournaledResearchBackend(journal, anchor, new FakeWitness(true, true), driver, [1, 2, 3, 4]);
        var machine = new NetworkKillSwitch(backend); machine.Prepare(policy); machine.BeginShutdown();
        Check(machine.CompleteShutdown(true, true).State == KillSwitchState.EnforcementFailed && journal.Snapshot.Phase == OwnershipPhase.RemovalUncertain, "uncertain removal remains retained");
        Check(driver.RemovalCalls == 1 && machine.Snapshot().ReservationMustBeRetained, "failed simulated removal cannot release");
    }
}
{
    var (journal, policy, anchor) = Fixture(); using (journal)
    {
        var driver = new SimulatedJournalDriver(); var backend = new JournaledResearchBackend(journal, anchor, new FakeWitness(true, true), driver, [1, 2, 3, 4]);
        var machine = new NetworkKillSwitch(backend); machine.Prepare(policy);
        anchor.Current = new(999, new string('0', 64));
        machine.BeginShutdown(); machine.CompleteShutdown(true, true);
        Check(driver.RemovalCalls == 0 && machine.Snapshot().ReservationMustBeRetained, "stale independent anchor prevents simulated removal");
    }
}
Console.WriteLine($"JOURNALED_RESEARCH_BACKEND_CHECKS={checks}");

sealed class FakeAnchor(EnforcementJournalAnchor initial, EnforcementOwnershipJournal journal) : IEnforcementJournalAnchorStore
{
    public EnforcementJournalAnchor Current = initial;
    public bool AllowAdvance = true;
    public long FailAtSequence;
    public readonly List<OwnershipPhase> Transitions = [];
    public bool IsCurrent(EnforcementJournalAnchor expected) => Current == expected;
    public bool TryAdvance(EnforcementJournalAnchor expected, EnforcementJournalAnchor next)
    {
        if (!AllowAdvance || Current != expected || FailAtSequence == next.Sequence) return false;
        var snapshot = journal.Snapshot;
        if (snapshot.Sequence != next.Sequence || snapshot.HeadSha256 != next.HeadSha256) return false;
        Transitions.Add(snapshot.Phase);
        Current = next; return true;
    }
}
sealed class FakeWitness(bool exited, bool exact) : ISimulatedRecoveryWitness
{
    public bool ProcessTreeExitedAndScopeMatches(EnforcementOwnershipIdentity identity) => exited;
    public bool ExactOwnedObjectsObserved(EnforcementJournalSnapshot snapshot) => exact;
}
