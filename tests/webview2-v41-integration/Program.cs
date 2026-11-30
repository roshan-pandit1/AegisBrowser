using AegisBrowser.Core;
using L = AegisBrowser.Core.WebView2Lifecycle;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

int count = 0;
void Check(bool b) { count++; if (!b) throw new Exception("Check " + count + " failed"); }
void Reject(string[] args) { try { _ = BrowserEngineSelection.Parse(args); Check(false); } catch (ArgumentException) { Check(true); } }
var id = Guid.Parse("11111111-1111-1111-1111-111111111111");
Check(BrowserEngineSelection.Parse([]).Engine == BrowserEngine.CefSharp);
Check(BrowserEngineSelection.Parse(["--profile=default"]).Engine == BrowserEngine.CefSharp);
var chosen = BrowserEngineSelection.Parse(["--engine=webview2", "--qualification-profile=" + id]);
Check(chosen.Engine == BrowserEngine.WebView2Qualification && chosen.QualificationProfile == id);
Reject(["--engine=webview2"]);
Reject(["--engine=webview2", "--profile=protected"]);
Reject(["--engine=webview2", "--qualification-profile=" + id, "--profile=protected"]);
Reject(["--engine=cefsharp"]);
Reject(["--engine=webview2", "--qualification-profile=" + Guid.Empty]);
Check(WebView2QualificationPolicy.IsAllowedNavigation(WebView2QualificationPolicy.First));
Check(WebView2QualificationPolicy.IsAllowedNavigation(WebView2QualificationPolicy.Second));
Check(!WebView2QualificationPolicy.IsAllowedNavigation("https://example.com/"));
Check(!WebView2QualificationPolicy.IsAllowedNavigation("file:///test"));
Check(!WebView2QualificationPolicy.IsAllowedNavigation(WebView2QualificationPolicy.First + "?x"));
foreach (var feature in new[] { "downloads", "permissions", "popups", "external-protocols" }) Check(!WebView2QualificationPolicy.IsCapabilityAllowed(feature));
WebView2QualificationPolicy.RejectRuntimeOverrides(["PATH", "TEMP"]); Check(true);
try { WebView2QualificationPolicy.RejectRuntimeOverrides(["WebView2_User_Data_Folder"]); Check(false); } catch (InvalidOperationException) { Check(true); }
var root = Path.Combine(Path.GetTempPath(), "aegis-qualified-root");
var one = WebView2ProfilePaths.FolderFor(root, id);
var two = WebView2ProfilePaths.FolderFor(root, Guid.Parse("22222222-2222-2222-2222-222222222222"));
Check(one != two);
Check(one == WebView2ProfilePaths.FolderFor(root, chosen.QualificationProfile));
WebView2ProfilePaths.RequireDistinct([one, two]); Check(true);
var host = new L();
Check(host.BeginInitialization());
Check(host.BeginClose());
Check(!host.BeginClose());
Check(await host.WaitForDrainAsync(TimeSpan.Zero) == L.DrainResult.TimedOut);
Check(!host.TryBeginDisposal());
Check(host.FinishInitialization(false));
Check(!host.FinishInitialization(false));
Check(host.State == L.Phase.Closing);
Check(await host.WaitForDrainAsync(TimeSpan.Zero) == L.DrainResult.Drained);
Check(host.TryBeginDisposal());
host.FinishDisposal(true);
Check(host.State == L.Phase.Closed && !host.BeginClose());
var deferrals = new L();
Check(deferrals.BeginInitialization() && deferrals.FinishInitialization(true));
var pending = deferrals.TryBeginWork(L.WorkKind.ResourceDeferral)!;
Check(deferrals.BeginClose());
Check(deferrals.TryBeginWork(L.WorkKind.ApplicationOperation) is null);
Check(await deferrals.WaitForDrainAsync(TimeSpan.Zero) == L.DrainResult.TimedOut);
pending.Dispose(); pending.Dispose();
Check(await deferrals.WaitForDrainAsync(TimeSpan.Zero) == L.DrainResult.Drained);
Check(deferrals.TryBeginDisposal());
deferrals.FinishDisposal(true);
Check(!deferrals.TryBeginDisposal());
if (args.Length == 2)
{
    using var appStream = File.OpenRead(args[0]);
    using var pe = new PEReader(appStream);
    var metadata = pe.GetMetadataReader();
    var types = metadata.TypeDefinitions.Select(h => metadata.GetString(metadata.GetTypeDefinition(h).Name)).ToHashSet();
    var references = metadata.AssemblyReferences.Select(h => metadata.GetString(metadata.GetAssemblyReference(h).Name)).ToHashSet();
    Check(types.Contains("WebView2QualificationHost"));
    Check(types.Contains("WebView2QualificationForm"));
    Check(references.Contains("Microsoft.Web.WebView2.Core") && references.Contains("Microsoft.Web.WebView2.WinForms"));
    using var coreStream = File.OpenRead(args[1]);
    using var corePe = new PEReader(coreStream);
    var coreMetadata = corePe.GetMetadataReader();
    var coreTypes = coreMetadata.TypeDefinitions.Select(h => coreMetadata.GetString(coreMetadata.GetTypeDefinition(h).Name)).ToHashSet();
    Check(coreTypes.Contains("BrowserEngineSelection") && coreTypes.Contains("WebView2Lifecycle"));
}
Console.WriteLine("V41_INTEGRATION_POLICY=" + count);
