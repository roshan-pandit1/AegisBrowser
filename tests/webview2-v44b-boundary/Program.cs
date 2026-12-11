using AegisBrowser;
using AegisBrowser.Core;

var checks = 0;
void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    checks++;
}

try { _ = new DevelopmentNetworkBoundary(Guid.Empty); throw new Exception("Empty profile accepted."); }
catch (ArgumentException) { checks++; }
var profileA = Guid.NewGuid();
var profileB = Guid.NewGuid();
var generationA = Guid.NewGuid();
var generationB = Guid.NewGuid();
var first = new DevelopmentNetworkBoundary(profileA);
var second = new DevelopmentNetworkBoundary(profileB);
var a = first.Observe(generationA, true);
var b = second.Observe(generationB, false);
Check(a.ProfileId == profileA && b.ProfileId == profileB, "Profile observations crossed.");
Check(a.GatewayGeneration == generationA && b.GatewayGeneration == generationB, "Generation observation mismatch.");
Check(a.GatewayRunning && !b.GatewayRunning, "Gateway observations crossed.");
Check(a.GatewaySharesApplicationProcess && b.GatewaySharesApplicationProcess, "Gateway separation was misrepresented.");
Check(a.State == KillSwitchState.Unarmed && b.State == KillSwitchState.Unarmed, "Unavailable adapter was armed.");
Check(!a.OsEnforcementEstablished && !b.OsEnforcementEstablished, "A gateway observation implied OS enforcement.");
Check(!a.AuthorizesProtectedProfile && !b.AuthorizesProtectedProfile, "Protected profile was authorized.");
Check(a.StatusText.Contains("unavailable", StringComparison.OrdinalIgnoreCase), "Unavailability was not surfaced.");
var later = first.Observe(Guid.NewGuid(), false);
Check(!later.GatewayRunning && !later.OsEnforcementEstablished && !later.AuthorizesProtectedProfile,
    "A new gateway observation established enforcement.");
Console.WriteLine($"V44B_BOUNDARY_CHECKS={checks}");
