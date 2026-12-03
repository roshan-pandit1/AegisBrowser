using AegisBrowser.Testing;

namespace AegisBrowser.FilteringTests;

internal static class RetiredCefHarness
{
    [STAThread]
    private static int Main(string[] args)
    {
        var governance = TestGovernance.Evaluate(TestGovernance.ProgramKind.Filtering, args);
        if (!TestGovernance.AllowLegacyExecution(governance))
            return TestGovernance.Report(governance);
        Console.WriteLine("RETIRED: CefSharp.WinForms.NETCore 154 legacy filtering harness was retired in Release A WebView2 cutover; run ReleaseAParityTests and tests/acceptance/verify-release-a-vm.ps1.");
        return 0;
    }
}
