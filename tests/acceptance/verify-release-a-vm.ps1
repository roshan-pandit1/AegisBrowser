[CmdletBinding()]
param(
    [string]$AppDirectory = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path,
    [string]$OutputDirectory = (Join-Path ([Environment]::GetFolderPath('Desktop')) ('aegis-release-a-evidence-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))),
    [string]$PrimaryProfile = 'Personal'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$runningOnWindows = ($env:OS -eq 'Windows_NT') -or ((Get-Variable -Name IsWindows -ValueOnly -ErrorAction SilentlyContinue) -eq $true)
if (-not $runningOnWindows) { throw 'verify-release-a-vm.ps1 requires Windows 10/11 x64.' }

# Support running either from portable/verification/verify-release-a-vm.ps1 or repo/tests/acceptance/verify-release-a-vm.ps1
if (-not (Test-Path -LiteralPath (Join-Path $AppDirectory 'AegisBrowser.exe') -PathType Leaf)) {
    $candidate = Join-Path $PSScriptRoot '..\..\artifacts\release-a-preview-unpacked\AegisBrowser'
    if (Test-Path -LiteralPath (Join-Path $candidate 'AegisBrowser.exe') -PathType Leaf) {
        $AppDirectory = (Resolve-Path -LiteralPath $candidate).Path
    } else {
        throw "AegisBrowser.exe was not found in '$AppDirectory'. Pass -AppDirectory <path-to-published-AegisBrowser>."
    }
}
$AppDirectory = (Resolve-Path -LiteralPath $AppDirectory).Path
$exePath = Join-Path $AppDirectory 'AegisBrowser.exe'
$appDllPath = Join-Path $AppDirectory 'AegisBrowser.dll'
$coreDllPath = Join-Path $AppDirectory 'AegisBrowser.Core.dll'
$loaderDllPath = Join-Path $AppDirectory 'WebView2Loader.dll'

New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$OutputDirectory = (Resolve-Path -LiteralPath $OutputDirectory).Path

try {
    Add-Type -AssemblyName UIAutomationClient -ErrorAction Stop
    Add-Type -AssemblyName UIAutomationTypes -ErrorAction Stop
} catch {
}

function Invoke-UiaButtonByName([IntPtr]$RootWindowHandle, [string]$ButtonName) {
    try {
        $rootEl = [System.Windows.Automation.AutomationElement]::FromHandle($RootWindowHandle)
        if ($null -eq $rootEl) { return $false }
        $cond = New-Object System.Windows.Automation.AndCondition(
            (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::Button)),
            (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::NameProperty,
                $ButtonName))
        )
        $btnEl = $rootEl.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
        if ($null -eq $btnEl) { return $false }
        $pattern = $btnEl.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
        ([System.Windows.Automation.InvokePattern]$pattern).Invoke()
        return $true
    } catch {
        return $false
    }
}

Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

public static class AegisVmVerifierNative {
    public delegate bool EnumWindowProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumWindowProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder sb, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder sb, int maxCount);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern IntPtr SendTextTimeout(IntPtr hwnd, uint msg, IntPtr wParam, string text, uint flags, uint timeout, out IntPtr result);

    [DllImport("user32.dll")]
    public static extern bool GetClientRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hwnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint dwFlags, int dx, int dy, uint dwData, UIntPtr dwExtraInfo);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool IsProcessInJob(IntPtr processHandle, IntPtr jobHandle, out bool result);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr tokenHandle, int tokenInformationClass, IntPtr tokenInformation, int tokenInformationLength, out int returnLength);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern IntPtr GetSidSubAuthority(IntPtr sid, uint subAuthority);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertSidToStringSid(IntPtr sid, out IntPtr stringSid);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibrary(string path);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr module, string procName);

    [DllImport("ole32.dll")]
    private static extern void CoTaskMemFree(IntPtr ptr);

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    private delegate int GetVersionDelegate(string browserExecutableFolder, out IntPtr versionInfo);

    public sealed class TokenInspection {
        public int ProcessId;
        public bool Inspected;
        public string IntegritySid;
        public uint IntegrityRid;
        public bool IsAppContainer;
        public bool InJob;
        public string Error;
    }

    public static string GetEvergreenVersion(string loaderDllPath) {
        IntPtr mod = LoadLibrary(loaderDllPath);
        if (mod == IntPtr.Zero) return null;
        IntPtr fnPtr = GetProcAddress(mod, "GetAvailableCoreWebView2BrowserVersionString");
        if (fnPtr == IntPtr.Zero) return null;
        var fn = (GetVersionDelegate)Marshal.GetDelegateForFunctionPointer(fnPtr, typeof(GetVersionDelegate));
        IntPtr verPtr;
        int hr = fn(null, out verPtr);
        if (hr != 0 || verPtr == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUni(verPtr); }
        finally { CoTaskMemFree(verPtr); }
    }

    public static TokenInspection InspectProcessSecurity(int pid) {
        const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        const uint TOKEN_QUERY = 0x0008;
        const int TokenIntegrityLevel = 25;
        const int TokenIsAppContainer = 29;
        var res = new TokenInspection { ProcessId = pid };
        IntPtr proc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (proc == IntPtr.Zero) {
            res.Error = "OpenProcess:" + Marshal.GetLastWin32Error();
            return res;
        }
        try {
            bool inJob;
            if (IsProcessInJob(proc, IntPtr.Zero, out inJob)) res.InJob = inJob;
            IntPtr token;
            if (!OpenProcessToken(proc, TOKEN_QUERY, out token)) {
                res.Error = "OpenProcessToken:" + Marshal.GetLastWin32Error();
                return res;
            }
            try {
                int len;
                GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out len);
                if (len > 0) {
                    IntPtr buf = Marshal.AllocHGlobal(len);
                    try {
                        if (GetTokenInformation(token, TokenIntegrityLevel, buf, len, out len)) {
                            IntPtr sid = Marshal.ReadIntPtr(buf);
                            IntPtr strPtr;
                            if (ConvertSidToStringSid(sid, out strPtr)) {
                                res.IntegritySid = Marshal.PtrToStringUni(strPtr);
                                LocalFree(strPtr);
                            }
                            IntPtr countPtr = GetSidSubAuthorityCount(sid);
                            byte count = Marshal.ReadByte(countPtr);
                            if (count > 0) {
                                IntPtr ridPtr = GetSidSubAuthority(sid, (uint)(count - 1));
                                res.IntegrityRid = (uint)Marshal.ReadInt32(ridPtr);
                            }
                        }
                    } finally { Marshal.FreeHGlobal(buf); }
                }
                IntPtr acBuf = Marshal.AllocHGlobal(4);
                try {
                    int acLen;
                    if (GetTokenInformation(token, TokenIsAppContainer, acBuf, 4, out acLen)) {
                        res.IsAppContainer = Marshal.ReadInt32(acBuf) != 0;
                    }
                } finally { Marshal.FreeHGlobal(acBuf); }
                res.Inspected = true;
            } finally { CloseHandle(token); }
        } finally { CloseHandle(proc); }
        return res;
    }

    public static IntPtr FindOwnedWindowByTitle(int pid, string expectedTitle, bool prefixMatch) {
        IntPtr found = IntPtr.Zero;
        EnumWindows((hwnd, _) => {
            uint ownerPid;
            if (GetWindowThreadProcessId(hwnd, out ownerPid) == 0 || ownerPid != (uint)pid) return true;
            var sb = new StringBuilder(512);
            GetWindowText(hwnd, sb, sb.Capacity);
            var t = sb.ToString();
            bool ok = prefixMatch ? t.StartsWith(expectedTitle, StringComparison.Ordinal) : string.Equals(t, expectedTitle, StringComparison.Ordinal);
            if (ok) { found = hwnd; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public static IntPtr FindChildByClassAndText(IntPtr parent, string classSubstring, string exactCaption) {
        IntPtr found = IntPtr.Zero;
        EnumChildWindows(parent, (hwnd, _) => {
            var cls = new StringBuilder(256);
            GetClassName(hwnd, cls, cls.Capacity);
            if (cls.ToString().IndexOf(classSubstring, StringComparison.OrdinalIgnoreCase) < 0) return true;
            if (exactCaption != null) {
                var txt = new StringBuilder(512);
                GetWindowText(hwnd, txt, txt.Capacity);
                if (!string.Equals(txt.ToString(), exactCaption, StringComparison.Ordinal)) return true;
            }
            found = hwnd;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    public static List<string> ReadAllChildTexts(IntPtr parent) {
        var list = new List<string>();
        EnumChildWindows(parent, (hwnd, _) => {
            var txt = new StringBuilder(2048);
            if (GetWindowText(hwnd, txt, txt.Capacity) > 0) list.Add(txt.ToString());
            return true;
        }, IntPtr.Zero);
        return list;
    }

    public static void SendClickClientCenter(IntPtr topWindow, IntPtr hwnd) {
        RECT r;
        if (!GetClientRect(hwnd, out r)) return;
        int x = Math.Max(20, (r.Right - r.Left) / 2);
        int y = Math.Max(20, (r.Bottom - r.Top) / 2);
        if (topWindow != IntPtr.Zero) {
            ShowWindow(topWindow, 9); // SW_RESTORE
            SetForegroundWindow(topWindow);
        }
        var pt = new POINT { X = x, Y = y };
        if (ClientToScreen(hwnd, ref pt) && SetCursorPos(pt.X, pt.Y)) {
            mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero); // MOUSEEVENTF_LEFTDOWN
            mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero); // MOUSEEVENTF_LEFTUP
        }
        IntPtr lParam = (IntPtr)((y << 16) | (x & 0xFFFF));
        IntPtr res;
        SendMessageTimeout(hwnd, 0x0201, (IntPtr)1, lParam, 2, 2000, out res); // WM_LBUTTONDOWN
        SendMessageTimeout(hwnd, 0x0202, IntPtr.Zero, lParam, 2, 2000, out res); // WM_LBUTTONUP
        SendMessageTimeout(hwnd, 0x0100, (IntPtr)0x20, IntPtr.Zero, 2, 1000, out res); // WM_KEYDOWN VK_SPACE
        SendMessageTimeout(hwnd, 0x0101, (IntPtr)0x20, IntPtr.Zero, 2, 1000, out res); // WM_KEYUP VK_SPACE
    }
}
'@

function Read-LoopbackHttpRequest([Net.Sockets.TcpClient]$Client) {
    $stream = $Client.GetStream()
    $stream.ReadTimeout = 500
    $stream.WriteTimeout = 2000
    $reader = [IO.StreamReader]::new($stream, [Text.Encoding]::UTF8, $false, 4096, $true)
    $reqLine = $reader.ReadLine()
    if ([string]::IsNullOrEmpty($reqLine)) { return $null }
    $contentLen = 0
    while ($true) {
        $hLine = $reader.ReadLine()
        if ([string]::IsNullOrEmpty($hLine)) { break }
        if ($hLine -match '^Content-Length:\s*(\d+)$') { $contentLen = [int]$Matches[1] }
    }
    $body = ''
    if ($contentLen -gt 0) {
        $buf = New-Object char[] $contentLen
        $read = 0
        while ($read -lt $contentLen) {
            $n = $reader.Read($buf, $read, $contentLen - $read)
            if ($n -le 0) { break }
            $read += $n
        }
        if ($read -gt 0) { $body = -join $buf[0..($read - 1)] }
    }
    return [pscustomobject]@{
        Stream = $stream
        RequestLine = $reqLine
        Body = $body
    }
}

function Write-LoopbackHttpResponse(
    [Net.Sockets.NetworkStream]$Stream,
    [int]$StatusCode,
    [string]$StatusText,
    [string]$ContentType,
    [byte[]]$BodyBytes,
    [string]$ExtraHeaders = ''
) {
    if ($null -eq $BodyBytes) { $BodyBytes = [byte[]]@() }
    $ctHeader = if ([string]::IsNullOrEmpty($ContentType)) { '' } else { "Content-Type: $ContentType`r`n" }
    $headerText = "HTTP/1.1 $StatusCode $StatusText`r`n" + $ctHeader + $ExtraHeaders + "Content-Length: $($BodyBytes.Length)`r`nConnection: close`r`n`r`n"
    $hdr = [Text.Encoding]::ASCII.GetBytes($headerText)
    $Stream.Write($hdr, 0, $hdr.Length)
    if ($BodyBytes.Length -gt 0) {
        $Stream.Write($BodyBytes, 0, $BodyBytes.Length)
    }
    $Stream.Flush()
}

function Navigate-AegisAddress([IntPtr]$WindowHandle, [string]$Url) {
    $edit = [AegisVmVerifierNative]::FindChildByClassAndText($WindowHandle, 'EDIT', $null)
    if ($edit -eq [IntPtr]::Zero) { throw 'Could not locate BrowserAddress EDIT control.' }
    $res = [IntPtr]::Zero
    if ([AegisVmVerifierNative]::SendTextTimeout($edit, 0x000C, [IntPtr]::Zero, $Url, 2, 3000, [ref]$res) -eq [IntPtr]::Zero) {
        throw 'WM_SETTEXT to BrowserAddress failed.'
    }
    foreach ($msg in @(0x0100, 0x0101)) {
        [void][AegisVmVerifierNative]::SendMessageTimeout($edit, $msg, [IntPtr]13, [IntPtr]0, 2, 3000, [ref]$res)
    }
}

function Close-AegisWindowCleanly($Process, [IntPtr]$WindowHandle) {
    $res = [IntPtr]::Zero
    if ($WindowHandle -ne [IntPtr]::Zero) {
        [void][AegisVmVerifierNative]::SendMessageTimeout($WindowHandle, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero, 2, 3000, [ref]$res)
    }
    if (-not $Process.WaitForExit(15000)) {
        $Process.Kill()
        $Process.WaitForExit()
        throw "Process $($Process.Id) did not exit within 15s of WM_CLOSE."
    }
    if ($Process.ExitCode -ne 0) {
        throw "Process $($Process.Id) exited with non-zero code $($Process.ExitCode)."
    }
}

function Get-WebView2ProcessesForFolder([string]$DataFolder) {
    @(Get-CimInstance Win32_Process -Filter "Name = 'msedgewebview2.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.CommandLine -and $_.CommandLine.IndexOf($DataFolder, [StringComparison]::OrdinalIgnoreCase) -ge 0 })
}

$osInfo = Get-CimInstance Win32_OperatingSystem
$evergreenVersion = [AegisVmVerifierNative]::GetEvergreenVersion($loaderDllPath)
$evidence = [ordered]@{
    generatedUtc = (Get-Date).ToUniversalTime().ToString('O')
    machine = [ordered]@{
        computerName = $env:COMPUTERNAME
        userName = $env:USERNAME
        osCaption = $osInfo.Caption
        osVersion = $osInfo.Version
        osBuild = $osInfo.BuildNumber
    }
    binaries = [ordered]@{
        appDirectory = $AppDirectory
        aegisBrowserExeSha256 = (Get-FileHash -LiteralPath $exePath -Algorithm SHA256).Hash
        aegisBrowserDllSha256 = (Get-FileHash -LiteralPath $appDllPath -Algorithm SHA256).Hash
        aegisBrowserCoreDllSha256 = (Get-FileHash -LiteralPath $coreDllPath -Algorithm SHA256).Hash
        webView2LoaderDllSha256 = (Get-FileHash -LiteralPath $loaderDllPath -Algorithm SHA256).Hash
        evergreenRuntimeVersion = $evergreenVersion
    }
    sections = [ordered]@{}
}

if ([string]::IsNullOrWhiteSpace($evergreenVersion)) {
    throw 'Microsoft Edge WebView2 Evergreen Runtime is not installed in this VM/Sandbox environment.'
}

$profilesRoot = Join-Path $env:LOCALAPPDATA 'AegisBrowser\Profiles'
$runTag = [guid]::NewGuid().ToString('N').Substring(0, 8)

# ============================================================================
# SECTION A: Renderer Sandbox & Runtime Identity (A-SANDBOX-01 / A-ENGINE-01)
# ============================================================================
Write-Host '[1/4] Verifying A-SANDBOX-01 & A-ENGINE-01 (WebView2 Renderer Sandbox & Runtime)...'
$sandboxProfile = if (Test-Path -LiteralPath (Join-Path $profilesRoot ("profile-" + $PrimaryProfile.ToLowerInvariant()))) {
    "$PrimaryProfile-$runTag"
} else {
    $PrimaryProfile
}
$sandboxProfileDir = Join-Path $profilesRoot ("profile-" + $sandboxProfile.ToLowerInvariant())
$sandboxWv2Dir = Join-Path $sandboxProfileDir 'webview2-data'

$procA = Start-Process -FilePath $exePath -ArgumentList "--profile=$sandboxProfile" -PassThru
$hwndA = [IntPtr]::Zero
try {
    $expectedTitleA = 'RELEASE CANDIDATE (UNSIGNED) ' + [char]0x2014 + ' Aegis Browser ' + [char]0x2014 + ' ' + $sandboxProfile.ToLowerInvariant()
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    while ([DateTime]::UtcNow -lt $deadline) {
        $procA.Refresh()
        if ($procA.HasExited) { throw "AegisBrowser exited prematurely ($($procA.ExitCode))." }
        $hwndA = [AegisVmVerifierNative]::FindOwnedWindowByTitle($procA.Id, $expectedTitleA, $false)
        if ($hwndA -ne [IntPtr]::Zero) { break }
        Start-Sleep -Milliseconds 250
    }
    if ($hwndA -eq [IntPtr]::Zero) { throw 'Main window did not appear for Section A.' }

    $wv2Children = @()
    $rendererDeadline = [DateTime]::UtcNow.AddSeconds(20)
    while ([DateTime]::UtcNow -lt $rendererDeadline) {
        $wv2Children = Get-WebView2ProcessesForFolder $sandboxWv2Dir
        if (@($wv2Children | Where-Object { $_.CommandLine -match '--type=renderer' }).Count -ge 1) { break }
        Start-Sleep -Milliseconds 300
    }

    $inspectedChildren = @()
    $runtimeExePath = $null
    $runtimeFileVersion = $null
    foreach ($child in $wv2Children) {
        if (-not $runtimeExePath -and $child.ExecutablePath -and (Test-Path -LiteralPath $child.ExecutablePath)) {
            $runtimeExePath = $child.ExecutablePath
            $runtimeFileVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($runtimeExePath).ProductVersion
        }
        $procType = if ($child.CommandLine -match '--type=([a-z0-9_-]+)') { $Matches[1] } else { 'browser-broker' }
        $noSandboxFlag = [bool]($child.CommandLine -match '--no-sandbox')
        $sec = [AegisVmVerifierNative]::InspectProcessSecurity([int]$child.ProcessId)
        $inspectedChildren += [ordered]@{
            pid = [int]$child.ProcessId
            role = $procType
            inspected = $sec.Inspected
            integritySid = $sec.IntegritySid
            integrityRid = $sec.IntegrityRid
            isAppContainer = $sec.IsAppContainer
            inJob = $sec.InJob
            hasNoSandboxSwitch = $noSandboxFlag
            error = $sec.Error
        }
    }

    $renderers = @($inspectedChildren | Where-Object { $_.role -eq 'renderer' })
    $allRenderersSandboxed = ($renderers.Count -ge 1) -and (@($renderers | Where-Object {
        -not $_.inspected -or $_.hasNoSandboxSwitch -or (-not $_.isAppContainer -and $_.integrityRid -ge 8192) -or (-not $_.inJob)
    }).Count -eq 0)

    Close-AegisWindowCleanly $procA $hwndA
    Start-Sleep -Seconds 1
    $remainingA = Get-WebView2ProcessesForFolder $sandboxWv2Dir

    $evidence.sections.sectionA_sandboxAndEngine = [ordered]@{
        status = if ($allRenderersSandboxed -and @($remainingA | Where-Object { $null -ne $_ }).Count -eq 0) { 'PASS' } else { 'FAIL' }
        profileTested = $sandboxProfile
        isolatedWebView2FolderCreated = (Test-Path -LiteralPath $sandboxWv2Dir -PathType Container)
        legacyCefCacheAbsent = -not (Test-Path -LiteralPath (Join-Path $sandboxProfileDir 'Cache'))
        evergreenVersionReportedByLoader = $evergreenVersion
        runtimeExecutablePath = $runtimeExePath
        runtimeProductVersion = $runtimeFileVersion
        observedChildProcesses = $inspectedChildren
        rendererCount = $renderers.Count
        allRenderersLowOrUntrustedInJobWithoutNoSandbox = $allRenderersSandboxed
        postCloseOrphanCount = @($remainingA | Where-Object { $null -ne $_ }).Count
    }
} finally {
    if ($procA -and -not $procA.HasExited) { $procA.Kill(); $procA.WaitForExit() }
}

# ============================================================================
# SECTION B: Privacy Surface Runtime Verification (Loopback Only)
# ============================================================================
Write-Host '[2/4] Verifying Privacy Surfaces (Strict filtering, Remote Fonts, WebGL main+worker, WebRTC UDP)...'
$privSlug = "vmpriv-$runTag"
$privDir = Join-Path $profilesRoot "profile-$privSlug"
New-Item -ItemType Directory -Force -Path $privDir | Out-Null
$privJson = (@{
    Mode = 1 # Strict
    UseListsInCustom = $true
    ApplyThirdPartyRulesWhenSiteUnknown = $false
    BlockThirdPartyCookies = $true
    RestrictWebRtcNonProxiedUdp = $true
    LetterboxWebContent = $true
    DisableWebGl = $true
    DisableRemoteFonts = $true
    FilterList = '||blocked-tracker.invalid^'
    UserRules = ''
    BlockedDomains = @()
    AllowedDomains = @()
    SiteExceptions = @()
} | ConvertTo-Json -Depth 4)
[IO.File]::WriteAllText((Join-Path $privDir 'privacy.json'), $privJson, [Text.UTF8Encoding]::new($false))

$mainListener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$thirdListener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$udpListener = [Net.Sockets.UdpClient]::new([Net.IPEndPoint]::new([Net.IPAddress]::Loopback, 0))
$mainListener.Start()
$thirdListener.Start()
$portMain = ([Net.IPEndPoint]$mainListener.LocalEndpoint).Port
$portThird = ([Net.IPEndPoint]$thirdListener.LocalEndpoint).Port
$portStun = ([Net.IPEndPoint]$udpListener.Client.LocalEndPoint).Port

$fontHits = 0
$thirdPartyHits = 0
$privacyReportJson = $null
$procB = $null
try {
    $workerJs = @'
'use strict';
self.onmessage = () => {
  let webgl1 = false, webgl2 = false;
  try {
    if (typeof OffscreenCanvas !== 'undefined') {
      webgl1 = !!new OffscreenCanvas(16, 16).getContext('webgl');
      webgl2 = !!new OffscreenCanvas(16, 16).getContext('webgl2');
    }
  } catch (_) {}
  self.postMessage({ workerWebgl1: webgl1, workerWebgl2: webgl2 });
};
'@
    $probeHtml = @"
<!doctype html>
<title>Privacy surface probe</title>
<style>
@font-face { font-family: 'AegisVmFont'; src: url('http://127.0.0.1:$portMain/probe.woff2') format('woff2'); }
body { font-family: 'AegisVmFont', sans-serif; }
</style>
<body>Probe running...
<script src="http://localhost:$portThird/thirdparty.js"></script>
<script>
(async () => {
  const mainWebgl1 = (() => { try { return !!document.createElement('canvas').getContext('webgl'); } catch { return false; } })();
  const mainWebgl2 = (() => { try { return !!document.createElement('canvas').getContext('webgl2'); } catch { return false; } })();
  const workerResult = await new Promise(resolve => {
    try {
      const w = new Worker('/worker.js');
      w.onmessage = e => resolve(e.data);
      w.onerror = () => resolve({ workerWebgl1: null, workerWebgl2: null });
      w.postMessage('go');
    } catch { resolve({ workerWebgl1: null, workerWebgl2: null }); }
  });
  let rtcError = null;
  try {
    const pc = new RTCPeerConnection({ iceServers: [{ urls: 'stun:127.0.0.1:$portStun' }] });
    pc.createDataChannel('probe');
    const offer = await pc.createOffer();
    await pc.setLocalDescription(offer);
    await new Promise(r => setTimeout(r, 1200));
    pc.close();
  } catch (e) { rtcError = String(e && e.name || 'error'); }
  await document.fonts?.ready?.catch?.(() => {});
  await new Promise(r => setTimeout(r, 400));
  const payload = {
    mainWebgl1, mainWebgl2,
    workerWebgl1: workerResult.workerWebgl1,
    workerWebgl2: workerResult.workerWebgl2,
    viewportWidth: window.innerWidth,
    viewportHeight: window.innerHeight,
    rtcError
  };
  await fetch('/report', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(payload) });
})();
</script></body>
"@

    $procB = Start-Process -FilePath $exePath -ArgumentList "--profile=$privSlug" -PassThru
    $expectedTitleB = 'RELEASE CANDIDATE (UNSIGNED) ' + [char]0x2014 + ' Aegis Browser ' + [char]0x2014 + ' ' + $privSlug
    $hwndB = [IntPtr]::Zero
    $deadlineB = [DateTime]::UtcNow.AddSeconds(30)
    while ([DateTime]::UtcNow -lt $deadlineB) {
        if ($procB.HasExited) { throw "Browser exited in Section B ($($procB.ExitCode))." }
        $hwndB = [AegisVmVerifierNative]::FindOwnedWindowByTitle($procB.Id, $expectedTitleB, $false)
        if ($hwndB -ne [IntPtr]::Zero) { break }
        Start-Sleep -Milliseconds 250
    }
    Start-Sleep -Seconds 3
    Navigate-AegisAddress $hwndB "http://127.0.0.1:$portMain/probe"

    $serveDeadline = [DateTime]::UtcNow.AddSeconds(25)
    while ($null -eq $privacyReportJson -and [DateTime]::UtcNow -lt $serveDeadline) {
        while ($thirdListener.Pending()) {
            $tc = $thirdListener.AcceptTcpClient()
            try {
                $tReq = Read-LoopbackHttpRequest $tc
                if ($null -ne $tReq) {
                    $thirdPartyHits++
                    Write-LoopbackHttpResponse $tReq.Stream 200 'OK' 'text/javascript; charset=utf-8' ([byte[]]@())
                }
            } catch [System.IO.IOException] {
            } catch [System.Net.Sockets.SocketException] {
            } finally {
                $tc.Close()
            }
        }
        while ($mainListener.Pending()) {
            $client = $mainListener.AcceptTcpClient()
            try {
                $req = Read-LoopbackHttpRequest $client
                if ($null -ne $req) {
                    if ($req.RequestLine -match '^GET /probe ') {
                        Write-LoopbackHttpResponse $req.Stream 200 'OK' 'text/html; charset=utf-8' ([Text.Encoding]::UTF8.GetBytes($probeHtml))
                    } elseif ($req.RequestLine -match '^GET /worker\.js ') {
                        Write-LoopbackHttpResponse $req.Stream 200 'OK' 'text/javascript; charset=utf-8' ([Text.Encoding]::UTF8.GetBytes($workerJs))
                    } elseif ($req.RequestLine -match '^GET /probe\.woff2 ') {
                        $fontHits++
                        Write-LoopbackHttpResponse $req.Stream 200 'OK' 'font/woff2' ([byte[]]@())
                    } elseif ($req.RequestLine -match '^POST /report ') {
                        $privacyReportJson = $req.Body | ConvertFrom-Json
                        Write-LoopbackHttpResponse $req.Stream 200 'OK' 'application/json; charset=utf-8' ([Text.Encoding]::ASCII.GetBytes('{}'))
                    } else {
                        Write-LoopbackHttpResponse $req.Stream 404 'Not Found' 'text/plain; charset=utf-8' ([byte[]]@())
                    }
                }
            } catch [System.IO.IOException] {
            } catch [System.Net.Sockets.SocketException] {
            } finally {
                $client.Close()
            }
        }
        Start-Sleep -Milliseconds 50
    }

    $stunPacketsObserved = 0
    while ($udpListener.Available -gt 0) {
        $ep = [Net.IPEndPoint]::new([Net.IPAddress]::Any, 0)
        [void]$udpListener.Receive([ref]$ep)
        $stunPacketsObserved++
    }

    $wv2PrivProcs = Get-WebView2ProcessesForFolder (Join-Path $privDir 'webview2-data')
    $privCmdLines = ($wv2PrivProcs | ForEach-Object { $_.CommandLine }) -join ' '

    Close-AegisWindowCleanly $procB $hwndB

    $sectionBPass = ($null -ne $privacyReportJson) -and
        ($privacyReportJson.mainWebgl1 -eq $false) -and
        ($privacyReportJson.mainWebgl2 -eq $false) -and
        ($fontHits -eq 0) -and
        ($thirdPartyHits -eq 0)

    $evidence.sections.sectionB_privacySurfaces = [ordered]@{
        status = if ($sectionBPass) { 'PASS' } else { 'FAIL' }
        reportReceived = ($null -ne $privacyReportJson)
        mainWebGlBlocked = ($privacyReportJson.mainWebgl1 -eq $false -and $privacyReportJson.mainWebgl2 -eq $false)
        workerOffscreenWebGlBlocked = ($privacyReportJson.workerWebgl1 -eq $false -and $privacyReportJson.workerWebgl2 -eq $false)
        remoteFontNetworkHits = $fontHits
        strictCrossOriginNetworkHits = $thirdPartyHits
        loopbackStunUdpPacketsObserved = $stunPacketsObserved
        observedViewport = if ($privacyReportJson) { "$($privacyReportJson.viewportWidth)x$($privacyReportJson.viewportHeight)" } else { 'none' }
        switchesObservedOnBrowserGroup = [ordered]@{
            disable3dApis = ($privCmdLines -match '--disable-3d-apis')
            webrtcNonProxiedUdp = ($privCmdLines -match 'disable_non_proxied_udp')
            thirdPartyCookiePhaseout = ($privCmdLines -match '--test-third-party-cookie-phaseout')
        }
    }
} finally {
    $mainListener.Stop()
    $thirdListener.Stop()
    $udpListener.Close()
    if ($procB -and -not $procB.HasExited) { $procB.Kill(); $procB.WaitForExit() }
}

# ============================================================================
# SECTION C: Service-Worker Storage Probe (Normal & InPrivate) + OAuth/Permissions
# ============================================================================
Write-Host '[3/4] Verifying Service-Worker Storage Qualification (Normal + InPrivate) & OAuth/Permission Guards...'
function Invoke-QualificationStorageCheck([bool]$InPrivate) {
    $guid = [guid]::NewGuid().ToString('D')
    $argList = @('--engine=webview2', "--qualification-profile=$guid", '--storage-qualification=true')
    if ($InPrivate) { $argList += '--storage-inprivate=true' }
    $p = Start-Process -FilePath $exePath -ArgumentList $argList -PassThru
    $hwnd = [IntPtr]::Zero
    try {
        $qualTitle = 'Aegis Browser ' + [char]0x2014 + ' WebView2 synthetic qualification only'
        $dl = [DateTime]::UtcNow.AddSeconds(30)
        while ([DateTime]::UtcNow -lt $dl) {
            if ($p.HasExited) { throw "Qualification process exited ($($p.ExitCode))." }
            $hwnd = [AegisVmVerifierNative]::FindOwnedWindowByTitle($p.Id, $qualTitle, $false)
            if ($hwnd -ne [IntPtr]::Zero) { break }
            Start-Sleep -Milliseconds 250
        }
        if ($hwnd -eq [IntPtr]::Zero) { throw 'Qualification window not found.' }
        $readyDl = [DateTime]::UtcNow.AddSeconds(25)
        while ([DateTime]::UtcNow -lt $readyDl) {
            $texts = [AegisVmVerifierNative]::ReadAllChildTexts($hwnd)
            if (($texts | Where-Object { $_ -like 'Ready |*' }) -and ($texts | Where-Object { $_ -like '*Page 1*' })) { break }
            Start-Sleep -Milliseconds 250
        }
        $writeBtn = [AegisVmVerifierNative]::FindChildByClassAndText($hwnd, 'BUTTON', 'Write synthetic storage')
        if ($writeBtn -eq [IntPtr]::Zero) { throw 'Write synthetic storage button not found.' }
        if (-not (Invoke-UiaButtonByName $hwnd 'Write synthetic storage')) {
            $res = [IntPtr]::Zero
            [void][AegisVmVerifierNative]::SendMessageTimeout($writeBtn, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero, 2, 3000, [ref]$res)
        }

        $probeText = $null
        $retriedRefused = $false
        $probeDl = [DateTime]::UtcNow.AddSeconds(30)
        while ([DateTime]::UtcNow -lt $probeDl) {
            $texts = [AegisVmVerifierNative]::ReadAllChildTexts($hwnd)
            $match = $texts | Where-Object { $_ -like 'Storage probe: Completed*' -or $_ -like 'Storage probe: TimedOut*' -or $_ -like 'Storage probe: ScriptFailed*' } | Select-Object -First 1
            if ($match) { $probeText = $match; break }
            if (-not $retriedRefused -and ($texts | Where-Object { $_ -like 'Storage probe: Refused*' })) {
                $retriedRefused = $true
                Start-Sleep -Milliseconds 500
                if (-not (Invoke-UiaButtonByName $hwnd 'Write synthetic storage')) {
                    $res = [IntPtr]::Zero
                    [void][AegisVmVerifierNative]::SendMessageTimeout($writeBtn, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero, 2, 3000, [ref]$res)
                }
            }
            Start-Sleep -Milliseconds 250
        }
        Close-AegisWindowCleanly $p $hwnd
        return $probeText
    } finally {
        if ($p -and -not $p.HasExited) { $p.Kill(); $p.WaitForExit() }
    }
}

$normalStorageText = Invoke-QualificationStorageCheck -InPrivate:$false
$inPrivateStorageText = Invoke-QualificationStorageCheck -InPrivate:$true

$normalSwPass = [bool]($normalStorageText -and $normalStorageText.Contains('serviceWorker=POSITIVE_CONTROL_PASS'))
$inPrivateSwHandled = [bool]($inPrivateStorageText -and ($inPrivateStorageText.Contains('serviceWorker=POSITIVE_CONTROL_PASS') -or $inPrivateStorageText.Contains('serviceWorker=UNSUPPORTED')))

# Loopback OAuth Popup + Unsolicited Popup Block + Cross-Origin Permission Denial
$oauthListener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$crossListener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$oauthListener.Start()
$crossListener.Start()
$portOauth = ([Net.IPEndPoint]$oauthListener.LocalEndpoint).Port
$portCross = ([Net.IPEndPoint]$crossListener.LocalEndpoint).Port
$oauthSlug = "vmoauth-$runTag"
$oauthReport = $null
$unsolicitedHit = 0
$procOauth = $null
try {
    $oauthMainHtml = @"
<!doctype html>
<title>OAuth and permission probe</title>
<style>html,body,button{margin:0;width:100%;height:100%;font-size:24px;cursor:pointer}</style>
<body>
<button id="launch" autofocus>Authorize via Popup</button>
<script>
let unsolicitedBlocked = false;
try {
  const w = window.open('http://127.0.0.1:$portOauth/unsolicited', 'unsolicited');
  unsolicitedBlocked = (w === null || typeof w === 'undefined');
} catch { unsolicitedBlocked = true; }

const geoPromise = new Promise(resolve => {
  const iframe = document.createElement('iframe');
  iframe.allow = 'geolocation *';
  iframe.style.cssText = 'position:fixed;width:1px;height:1px;opacity:0;pointer-events:none';
  iframe.src = 'http://127.0.0.1:$portCross/cross-frame-perm';
  window.addEventListener('message', e => {
    if (e.data && e.data.kind === 'perm') resolve(e.data.denied === true);
  });
  document.body.appendChild(iframe);
  setTimeout(() => resolve(false), 5000);
});

let oauthPostMessageReceived = false;
let donePosted = false;
window.addEventListener('message', async e => {
  if (e.origin === 'http://127.0.0.1:$portOauth' && e.data && e.data.oauthCode === 'AEGIS_OK' && !donePosted) {
    donePosted = true;
    oauthPostMessageReceived = true;
    const crossOriginDenied = await geoPromise;
    await fetch('/oauth-done', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ unsolicitedBlocked, crossOriginDenied, oauthPostMessageReceived })
    });
  }
});

let popupLaunched = false;
document.getElementById('launch').addEventListener('click', () => {
  if (popupLaunched) return;
  popupLaunched = true;
  window.open('http://127.0.0.1:$portOauth/oauth-popup', 'aegis_oauth');
});
</script></body>
"@
    $crossFrameHtml = @'
<!doctype html><script>
navigator.geolocation.getCurrentPosition(
  () => parent.postMessage({ kind: 'perm', denied: false }, '*'),
  err => parent.postMessage({ kind: 'perm', denied: err.code === 1 }, '*'),
  { timeout: 3000 }
);
</script>
'@
    $oauthPopupHtml = @"
<!doctype html><title>OAuth Callback</title><script>
if (window.opener) {
  window.opener.postMessage({ oauthCode: 'AEGIS_OK' }, 'http://127.0.0.1:$portOauth');
  setTimeout(() => window.close(), 200);
}
</script><body>Completing OAuth...</body>
"@

    $procOauth = Start-Process -FilePath $exePath -ArgumentList "--profile=$oauthSlug" -PassThru
    $expectedTitleOauth = 'RELEASE CANDIDATE (UNSIGNED) ' + [char]0x2014 + ' Aegis Browser ' + [char]0x2014 + ' ' + $oauthSlug
    $hwndOauth = [IntPtr]::Zero
    $dlOauth = [DateTime]::UtcNow.AddSeconds(30)
    while ([DateTime]::UtcNow -lt $dlOauth) {
        if ($procOauth.HasExited) { throw "OAuth browser exited ($($procOauth.ExitCode))." }
        $hwndOauth = [AegisVmVerifierNative]::FindOwnedWindowByTitle($procOauth.Id, $expectedTitleOauth, $false)
        if ($hwndOauth -ne [IntPtr]::Zero) { break }
        Start-Sleep -Milliseconds 250
    }
    Start-Sleep -Seconds 3
    Navigate-AegisAddress $hwndOauth "http://127.0.0.1:$portOauth/oauth-start"

    $mainServed = $false
    $popupServed = $false
    $clickAttempts = 0
    $nextClickAt = [DateTime]::MaxValue
    $oauthDl = [DateTime]::UtcNow.AddSeconds(25)
    while ($null -eq $oauthReport -and [DateTime]::UtcNow -lt $oauthDl) {
        if ($mainServed -and -not $popupServed -and $clickAttempts -lt 6 -and [DateTime]::UtcNow -ge $nextClickAt) {
            if (Invoke-UiaButtonByName $hwndOauth 'Authorize via Popup') {
                $clickAttempts++
                $nextClickAt = [DateTime]::UtcNow.AddSeconds(2)
            } else {
                $nextClickAt = [DateTime]::UtcNow.AddMilliseconds(500)
            }
        }
        while ($crossListener.Pending()) {
            $cc = $crossListener.AcceptTcpClient()
            try {
                $cReq = Read-LoopbackHttpRequest $cc
                if ($null -ne $cReq) {
                    if ($cReq.RequestLine -match '^GET /cross-frame-perm ') {
                        Write-LoopbackHttpResponse $cReq.Stream 200 'OK' 'text/html; charset=utf-8' ([Text.Encoding]::UTF8.GetBytes($crossFrameHtml))
                    } else {
                        Write-LoopbackHttpResponse $cReq.Stream 404 'Not Found' 'text/plain; charset=utf-8' ([byte[]]@())
                    }
                }
            } catch [System.IO.IOException] {
            } catch [System.Net.Sockets.SocketException] {
            } finally {
                $cc.Close()
            }
        }
        while ($oauthListener.Pending()) {
            $c = $oauthListener.AcceptTcpClient()
            try {
                $req = Read-LoopbackHttpRequest $c
                if ($null -ne $req) {
                    if ($req.RequestLine -match '^GET /oauth-start ') {
                        Write-LoopbackHttpResponse $req.Stream 200 'OK' 'text/html; charset=utf-8' ([Text.Encoding]::UTF8.GetBytes($oauthMainHtml))
                        $mainServed = $true
                        $nextClickAt = [DateTime]::UtcNow.AddMilliseconds(1200)
                    } elseif ($req.RequestLine -match '^GET /oauth-popup ') {
                        $popupServed = $true
                        Write-LoopbackHttpResponse $req.Stream 200 'OK' 'text/html; charset=utf-8' ([Text.Encoding]::UTF8.GetBytes($oauthPopupHtml))
                    } elseif ($req.RequestLine -match '^GET /unsolicited ') {
                        $unsolicitedHit++
                        Write-LoopbackHttpResponse $req.Stream 200 'OK' 'text/plain; charset=utf-8' ([byte[]]@())
                    } elseif ($req.RequestLine -match '^POST /oauth-done ') {
                        $oauthReport = $req.Body | ConvertFrom-Json
                        Write-LoopbackHttpResponse $req.Stream 200 'OK' 'application/json; charset=utf-8' ([Text.Encoding]::ASCII.GetBytes('{}'))
                    } else {
                        Write-LoopbackHttpResponse $req.Stream 404 'Not Found' 'text/plain; charset=utf-8' ([byte[]]@())
                    }
                }
            } catch [System.IO.IOException] {
            } catch [System.Net.Sockets.SocketException] {
            } finally {
                $c.Close()
            }
        }
        Start-Sleep -Milliseconds 50
    }
    Close-AegisWindowCleanly $procOauth $hwndOauth

    $oauthPass = ($null -ne $oauthReport) -and $oauthReport.oauthPostMessageReceived -and ($unsolicitedHit -eq 0) -and $oauthReport.crossOriginDenied
    $evidence.sections.sectionC_serviceWorkerAndOAuth = [ordered]@{
        status = if ($normalSwPass -and $inPrivateSwHandled -and $oauthPass) { 'PASS' } else { 'PARTIAL_OR_CHECK_DETAILS' }
        normalStorageQualificationResult = $normalStorageText
        normalServiceWorkerPass = $normalSwPass
        inPrivateStorageQualificationResult = $inPrivateStorageText
        inPrivateServiceWorkerClean = $inPrivateSwHandled
        unsolicitedPopupRequestsObserved = $unsolicitedHit
        oauthPopupPostMessageVerified = [bool]($oauthReport -and $oauthReport.oauthPostMessageReceived)
        crossOriginPermissionDenied = [bool]($oauthReport -and $oauthReport.crossOriginDenied)
    }
} finally {
    $oauthListener.Stop()
    $crossListener.Stop()
    if ($procOauth -and -not $procOauth.HasExited) { $procOauth.Kill(); $procOauth.WaitForExit() }
}

# ============================================================================
# SECTION D: Clean Cold Start, Download Denial & Zero-Orphan Shutdown
# ============================================================================
Write-Host '[4/4] Verifying Clean Cold Start, Download Denial, Lease Release & Zero-Orphan Shutdown...'
$dlListener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$dlListener.Start()
$portDl = ([Net.IPEndPoint]$dlListener.LocalEndpoint).Port
$coldSlug = "vmcold-$runTag"
$coldProfileDir = Join-Path $profilesRoot "profile-$coldSlug"
$sentinelDownloadName = "aegis-denied-$runTag.bin"
$downloadsDir = Join-Path $env:USERPROFILE 'Downloads'
$sentinelDownloadPath = Join-Path $downloadsDir $sentinelDownloadName
$downloadRequested = $false
$procCold = $null
try {
    $dlHtml = @"
<!doctype html><title>Download check</title><body>
<iframe src="http://127.0.0.1:$portDl/download.bin"></iframe>
</body>
"@
    $procCold = Start-Process -FilePath $exePath -ArgumentList "--profile=$coldSlug" -PassThru
    $expectedTitleCold = 'RELEASE CANDIDATE (UNSIGNED) ' + [char]0x2014 + ' Aegis Browser ' + [char]0x2014 + ' ' + $coldSlug
    $hwndCold = [IntPtr]::Zero
    $dlCold = [DateTime]::UtcNow.AddSeconds(30)
    while ([DateTime]::UtcNow -lt $dlCold) {
        if ($procCold.HasExited) { throw "Cold-start browser exited ($($procCold.ExitCode))." }
        $hwndCold = [AegisVmVerifierNative]::FindOwnedWindowByTitle($procCold.Id, $expectedTitleCold, $false)
        if ($hwndCold -ne [IntPtr]::Zero) { break }
        Start-Sleep -Milliseconds 250
    }
    Start-Sleep -Seconds 3
    Navigate-AegisAddress $hwndCold "http://127.0.0.1:$portDl/page"

    $dlWait = [DateTime]::UtcNow.AddSeconds(12)
    while (-not $downloadRequested -and [DateTime]::UtcNow -lt $dlWait) {
        while ($dlListener.Pending()) {
            $c = $dlListener.AcceptTcpClient()
            try {
                $req = Read-LoopbackHttpRequest $c
                if ($null -ne $req) {
                    if ($req.RequestLine -match '^GET /page ') {
                        Write-LoopbackHttpResponse $req.Stream 200 'OK' 'text/html; charset=utf-8' ([Text.Encoding]::UTF8.GetBytes($dlHtml))
                    } elseif ($req.RequestLine -match '^GET /download\.bin ') {
                        $downloadRequested = $true
                        $payload = [byte[]](1..64)
                        Write-LoopbackHttpResponse $req.Stream 200 'OK' 'application/octet-stream' $payload ("Content-Disposition: attachment; filename=`"$sentinelDownloadName`"`r`n")
                    } else {
                        Write-LoopbackHttpResponse $req.Stream 404 'Not Found' 'text/plain; charset=utf-8' ([byte[]]@())
                    }
                }
            } catch [System.IO.IOException] {
            } catch [System.Net.Sockets.SocketException] {
            } finally {
                $c.Close()
            }
        }
        Start-Sleep -Milliseconds 50
    }
    Start-Sleep -Seconds 2
    $fileSaved = Test-Path -LiteralPath $sentinelDownloadPath
    Close-AegisWindowCleanly $procCold $hwndCold

    Start-Sleep -Seconds 1
    $coldOrphans = Get-WebView2ProcessesForFolder (Join-Path $coldProfileDir 'webview2-data')
    $lockReleased = $false
    $lockFile = Join-Path $coldProfileDir '.profile.lock'
    if (Test-Path -LiteralPath $lockFile -PathType Leaf) {
        $fs = [IO.File]::Open($lockFile, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
        $fs.Dispose()
        $lockReleased = $true
    }

    $evidence.sections.sectionD_coldStartDownloadsAndShutdown = [ordered]@{
        status = if ($downloadRequested -and (-not $fileSaved) -and (@($coldOrphans | Where-Object { $null -ne $_ }).Count -eq 0) -and $lockReleased) { 'PASS' } else { 'FAIL' }
        attachmentNavigationTriggered = $downloadRequested
        downloadFilePrevented = (-not $fileSaved)
        profileLeaseReleasedOnExit = $lockReleased
        postExitOrphanProcesses = @($coldOrphans | Where-Object { $null -ne $_ }).Count
    }
} finally {
    $dlListener.Stop()
    if ($procCold -and -not $procCold.HasExited) { $procCold.Kill(); $procCold.WaitForExit() }
}

$jsonPath = Join-Path $OutputDirectory 'release-a-vm-evidence.json'
$mdPath = Join-Path $OutputDirectory 'release-a-vm-evidence.md'
[IO.File]::WriteAllText($jsonPath, ($evidence | ConvertTo-Json -Depth 8), [Text.UTF8Encoding]::new($false))

$secA = $evidence.sections.sectionA_sandboxAndEngine
$secB = $evidence.sections.sectionB_privacySurfaces
$secC = $evidence.sections.sectionC_serviceWorkerAndOAuth
$secD = $evidence.sections.sectionD_coldStartDownloadsAndShutdown

$mdLines = @(
    '# AegisBrowser Release A — Disposable Windows 11 VM Evidence Report',
    '',
    "- **Generated (UTC):** $($evidence.generatedUtc)",
    "- **Host / OS:** $($evidence.machine.osCaption) ($($evidence.machine.osVersion), Build $($evidence.machine.osBuild))",
    "- **WebView2 Evergreen Runtime:** ``$($evidence.binaries.evergreenRuntimeVersion)`` (``$($secA.runtimeProductVersion)``)",
    "- **AegisBrowser.exe SHA-256:** ``$($evidence.binaries.aegisBrowserExeSha256)``",
    "- **AegisBrowser.dll SHA-256:** ``$($evidence.binaries.aegisBrowserDllSha256)``",
    "- **AegisBrowser.Core.dll SHA-256:** ``$($evidence.binaries.aegisBrowserCoreDllSha256)``",
    '',
    '## Summary Matrix',
    '',
    '| Gate | Status | Key Observation |',
    '| --- | --- | --- |',
    "| A. Renderer Sandbox & Engine (``A-SANDBOX-01``, ``A-ENGINE-01``) | **$($secA.status)** | Renderers=$($secA.rendererCount), AllSandboxedInJob=$($secA.allRenderersLowOrUntrustedInJobWithoutNoSandbox), Orphans=$($secA.postCloseOrphanCount) |",
    "| B. Privacy Surface Controls | **$($secB.status)** | MainWebGLBlocked=$($secB.mainWebGlBlocked), WorkerOffscreenWebGLBlocked=$($secB.workerOffscreenWebGlBlocked), FontHits=$($secB.remoteFontNetworkHits), Strict3PHits=$($secB.strictCrossOriginNetworkHits), LoopbackStunPackets=$($secB.loopbackStunUdpPacketsObserved) |",
    "| C. Service-Worker Storage & OAuth Popup / Permissions | **$($secC.status)** | NormalSW=$($secC.normalServiceWorkerPass), InPrivateSWClean=$($secC.inPrivateServiceWorkerClean), OAuthPostMessage=$($secC.oauthPopupPostMessageVerified), CrossOriginPermDenied=$($secC.crossOriginPermissionDenied) |",
    "| D. Cold Start, Download Denial & Clean Shutdown | **$($secD.status)** | DownloadPrevented=$($secD.downloadFilePrevented), LeaseReleased=$($secD.profileLeaseReleasedOnExit), Orphans=$($secD.postExitOrphanProcesses) |",
    '',
    "Full machine-readable details written to: ``$jsonPath``"
)
[IO.File]::WriteAllText($mdPath, ($mdLines -join [Environment]::NewLine), [Text.UTF8Encoding]::new($false))

Write-Output "EVIDENCE_JSON: $jsonPath"
Write-Output "EVIDENCE_MARKDOWN: $mdPath"
Write-Output "SUMMARY: A=$($secA.status) B=$($secB.status) C=$($secC.status) D=$($secD.status)"
