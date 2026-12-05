using AegisBrowser.Core;

// Test-owned synthetic profiles only. Credentials are random and never printed.
// Retain the unique fixture root; no user or system paths are deleted.
var root = Path.Combine(Environment.CurrentDirectory, "artifacts", "synthetic-proxy-settings-tests", Guid.NewGuid().ToString("N"));
var a = Path.Combine(root, "a");
var b = Path.Combine(root, "b");
Directory.CreateDirectory(a); Directory.CreateDirectory(b);
var checks = 0;
void Check(bool value) { if (!value) throw new InvalidOperationException("Synthetic settings check failed: " + (checks + 1)); checks++; }
void Reject(Action action) { try { action(); } catch (Exception ex) when (ex is ArgumentException or IOException or ObjectDisposedException) { checks++; return; } throw new InvalidOperationException("Synthetic settings refusal missing: " + (checks + 1)); }
using var leaseA = new ProfileLease(a);
using var leaseB = new ProfileLease(b);
Reject(() => SyntheticProxySettings.Open(a, leaseB));
using var storeA = SyntheticProxySettings.Open(a, leaseA);
using var storeB = SyntheticProxySettings.Open(b, leaseB);
Check(storeA.Load() is null && storeB.Load() is null);
var draft = new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", 8081, false, null, "test", true);
var first = storeA.Save(draft, 0).Configuration;
Check(first.Revision == 1 && storeB.Load() is null);
Reject(() => storeA.Save(draft, 0));
var user = Guid.NewGuid().ToString("N");
var pass = Guid.NewGuid().ToString("N");
var authenticated = storeA.Save(draft with { AuthenticationRequired = true }, first.Revision, new ProxyCredentials(user, pass)).Configuration;
Check(authenticated.Settings.CredentialId is not null && authenticated.Revision == 2);
var read = storeA.ReadCredentials(authenticated);
Check(read.Username == user && read.Password == pass);
Reject(() => storeB.ReadCredentials(authenticated));
Reject(() => storeA.ReadCredentials(authenticated with { Revision = authenticated.Revision + 1 }));
Reject(() => storeA.ReadCredentials(authenticated with { Settings = authenticated.Settings with { Host = "127.0.0.2" } }));
Reject(() => storeA.Save(authenticated.Settings with { Port = 8082 }, authenticated.Revision));
var replacement = storeA.Save(authenticated.Settings with { Port = 8082 }, authenticated.Revision,
    new ProxyCredentials(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"))).Configuration;
Check(replacement.Settings.CredentialId != authenticated.Settings.CredentialId);
Reject(() => storeA.ReadCredentials(authenticated));
var removed = storeA.Save(new ProxyDraft(ProxyProtocol.Direct, "", 0, false, null, "", false), replacement.Revision).Configuration;
Check(removed.Settings.Protocol == ProxyProtocol.Direct && removed.Settings.CredentialId is null);
Reject(() => storeA.ReadCredentials(replacement));
leaseA.Dispose();
Reject(() => storeA.Load());
Reject(() => storeA.Save(draft, removed.Revision));
storeA.Dispose();
using var leaseReopen = new ProfileLease(a);
using var reopened = SyntheticProxySettings.Open(a, leaseReopen);
Check(reopened.Load()?.Revision == removed.Revision);
Console.WriteLine("SYNTHETIC_PROXY_SETTINGS_CHECKS=" + checks);
