using System.Net;
using System.Text;
using AegisBrowser.Core;

// Unique synthetic profiles only; retain the test directory and outputs.
var root = Path.Combine(Environment.CurrentDirectory, "artifacts", "synthetic-proxy-credentials-tests", Guid.NewGuid().ToString("N"));
var a = Path.Combine(root, "a"); var b = Path.Combine(root, "b");
Directory.CreateDirectory(a); Directory.CreateDirectory(b);
using var leaseA = new ProfileLease(a);
using var leaseB = new ProfileLease(b);
using var storeA = SyntheticProxySettings.Open(a, leaseA);
using var storeB = SyntheticProxySettings.Open(b, leaseB);
var checks = 0;
void Check(bool condition) { checks++; if (!condition) throw new InvalidOperationException($"Credential binding check {checks} failed."); }
void Reject(Action action) { try { action(); } catch (Exception e) when (e is ArgumentException or IOException or ObjectDisposedException) { checks++; return; } throw new InvalidOperationException($"Credential binding check {checks + 1} should refuse."); }
var user = Guid.NewGuid().ToString("N"); var password = Guid.NewGuid().ToString("N");
var draft = new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", 17771, true, null, "synthetic", true);
var saved = storeA.Save(draft, 0, new ProxyCredentials(user, password)).Configuration;
Check(saved.Settings.CredentialId is not null);
using var credentials = SyntheticProxyCredentialBinding.Create(storeA, saved);
Check(!credentials.ToString()!.Contains(user, StringComparison.Ordinal) && !credentials.ToString()!.Contains(password, StringComparison.Ordinal));
var files = Directory.GetFiles(a, "*.bin", SearchOption.AllDirectories);
Check(files.Length == 1);
var encrypted = File.ReadAllBytes(files[0]);
Check(!Encoding.UTF8.GetString(encrypted).Contains(user, StringComparison.Ordinal));
Check(!Encoding.UTF8.GetString(encrypted).Contains(password, StringComparison.Ordinal));
Reject(() => SyntheticProxyCredentialBinding.Create(storeB, saved));
Reject(() => SyntheticProxyCredentialBinding.Create(storeA, saved with { Revision = saved.Revision + 1 }));
Reject(() => SyntheticProxyCredentialBinding.Create(storeA, saved with { Settings = saved.Settings with { Port = 17772 } }));
Reject(() => SyntheticProxyCredentialBinding.Create(storeA, saved with { Settings = saved.Settings with { CredentialId = Guid.NewGuid() } }));
var destination = new IPEndPoint(IPAddress.Loopback, 17773);
Reject(() => LoopbackProxyGateway.StartBound(saved with { Revision = saved.Revision + 1 }, [destination], credentials));
await using (var gateway = LoopbackProxyGateway.StartBound(saved, [destination], credentials))
    Check(gateway.IsRunning && IPAddress.IsLoopback(gateway.Endpoint.Address));
var replacement = storeA.Save(saved.Settings, saved.Revision,
    new ProxyCredentials(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"))).Configuration;
Check(replacement.Settings.CredentialId != saved.Settings.CredentialId);
Reject(() => SyntheticProxyCredentialBinding.Create(storeA, saved));
Reject(() => LoopbackProxyGateway.StartBound(replacement, [destination], credentials));
using (var fresh = SyntheticProxyCredentialBinding.Create(storeA, replacement))
    Check(fresh is not null);
var removed = storeA.Save(new ProxyDraft(ProxyProtocol.Direct, "", 0, false, null, "", false), replacement.Revision).Configuration;
Check(removed.Settings.CredentialId is null);
Reject(() => SyntheticProxyCredentialBinding.Create(storeA, replacement));
leaseA.Dispose();
Reject(() => SyntheticProxyCredentialBinding.Create(storeA, replacement));
Console.WriteLine($"SYNTHETIC_CREDENTIAL_BINDING_CHECKS={checks}");
