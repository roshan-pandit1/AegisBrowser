using AegisBrowser.Testing;

namespace AegisBrowser.BrowserTests;

internal static class RetiredCefHarness
{
    [STAThread]
    private static int Main(string[] args)
    {
        var governance = TestGovernance.Evaluate(TestGovernance.ProgramKind.Browser, args);
        if (!TestGovernance.AllowLegacyExecution(governance))
            return TestGovernance.Report(governance);
        Console.WriteLine("RETIRED: CefSharp.WinForms.NETCore 154 legacy browser harness was retired in Release A WebView2 cutover; run ReleaseAParityTests and tests/acceptance/verify-release-a-vm.ps1.");
        return 0;
    }
}
