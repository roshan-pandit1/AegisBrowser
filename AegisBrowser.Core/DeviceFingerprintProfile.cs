using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AegisBrowser.Core;

public enum FingerprintIsolationMode
{
    Off = 0,
    CdpOnlyClean = 1,
    FullDeterministic = 2
}

public sealed record DeviceClientHintBrand(string Brand, string Version);

/// <summary>
/// Persistent, deterministic Windows 10/11 x64 desktop device and browser environment profile.
/// Keyed by a 256-bit cryptographic ProfileSeed generated once per profile.
/// </summary>
public sealed record DeviceFingerprintProfile
{
    public const int CurrentFormatVersion = 1;
    public const int DefaultFallbackMajorVersion = 134;

    public static Func<string?>? LiveRuntimeVersionProvider { get; set; }

    private FingerprintIsolationMode mode = FingerprintIsolationMode.FullDeterministic;

    public int FormatVersion { get; init; } = CurrentFormatVersion;

    public bool Enabled
    {
        get => mode != FingerprintIsolationMode.Off;
        init
        {
            if (!value)
                mode = FingerprintIsolationMode.Off;
            else if (mode == FingerprintIsolationMode.Off)
                mode = FingerprintIsolationMode.FullDeterministic;
        }
    }

    public FingerprintIsolationMode Mode
    {
        get => mode;
        init => mode = value;
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool UsesJsRealmHooks => mode == FingerprintIsolationMode.FullDeterministic;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool UsesHardwareSpoofing => mode == FingerprintIsolationMode.FullDeterministic;

    public string ProfileSeed { get; init; } = "";

    // Screen & Display Metrics
    public int ScreenWidth { get; init; } = 1920;
    public int ScreenHeight { get; init; } = 1080;
    public int AvailWidth { get; init; } = 1920;
    public int AvailHeight { get; init; } = 1032;
    public int ColorDepth { get; init; } = 24;
    public int PixelDepth { get; init; } = 24;
    public double DeviceScaleFactor { get; init; } = 1.0;

    // Desktop Hardware Metrics
    public int HardwareConcurrency { get; init; } = 8;
    public int DeviceMemoryGb { get; init; } = 8;
    public int MaxTouchPoints { get; init; } = 0;

    // Windows 10/11 x64 Platform & Client Hints
    public string WindowsReleaseLabel { get; init; } = "Windows 11 23H2";
    public string Platform { get; init; } = "Win32";
    public string ClientHintPlatform { get; init; } = "Windows";
    public string PlatformVersion { get; init; } = "15.0.0";
    public string Architecture { get; init; } = "x86";
    public string Bitness { get; init; } = "64";
    public string BrowserBrandName { get; init; } = "Microsoft Edge";
    public int BrowserBuildNumber { get; init; } = 4370;
    public int BrowserPatchNumber { get; init; } = 61;
    public string GreaseBrand { get; init; } = "Not/A)Brand";
    public string GreaseMajorVersion { get; init; } = "8";
    public int BrandOrderVariant { get; init; } = 0;

    // WebGL / WebGL2 ANGLE Direct3D11 GPU Profile
    public string WebGlVendor { get; init; } = "Google Inc. (Intel)";
    public string WebGlRenderer { get; init; } = "ANGLE (Intel, Intel(R) Iris(R) Xe Graphics (0x00009A49) Direct3D11 vs_5_0 ps_5_0, D3D11)";
    public string WebGlShortName { get; init; } = "Intel Iris Xe Graphics";
    public int WebGlMaxTextureSize { get; init; } = 16384;
    public int WebGlMaxCubeMapTextureSize { get; init; } = 16384;
    public int WebGlMaxRenderbufferSize { get; init; } = 16384;
    public int WebGlMaxViewportDim { get; init; } = 16384;

    // Per-profile allowed optional Windows desktop fonts (in addition to core Windows 10/11 baseline fonts)
    public IReadOnlyList<string> OptionalWindowsFonts { get; init; } = Array.Empty<string>();

    public void Validate()
    {
        if (FormatVersion != CurrentFormatVersion)
            throw new ArgumentException("Unsupported device fingerprint profile format version.");
        if (!Enum.IsDefined(Mode))
            throw new ArgumentException("Unsupported device fingerprint isolation mode.");
        if (string.IsNullOrEmpty(ProfileSeed) || ProfileSeed.Length != 64 ||
            !ProfileSeed.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f')))
            throw new ArgumentException("ProfileSeed must be a 64-character lowercase hexadecimal string.");
        if (ScreenWidth is < 1024 or > 7680 || ScreenHeight is < 600 or > 4320)
            throw new ArgumentException("Invalid desktop screen dimensions.");
        if (AvailWidth <= 0 || AvailWidth > ScreenWidth || AvailHeight <= 0 || AvailHeight > ScreenHeight)
            throw new ArgumentException("Invalid available screen dimensions.");
        if (ColorDepth is not (24 or 30 or 32) || PixelDepth != ColorDepth)
            throw new ArgumentException("Invalid desktop screen color depth.");
        if (!double.IsFinite(DeviceScaleFactor) || DeviceScaleFactor is < 1.0 or > 3.0)
            throw new ArgumentException("Invalid desktop device scale factor.");
        if (HardwareConcurrency is not (4 or 6 or 8 or 12 or 16))
            throw new ArgumentException("Invalid desktop hardware concurrency.");
        if (DeviceMemoryGb is not (4 or 8))
            throw new ArgumentException("Invalid desktop device memory.");
        if (MaxTouchPoints != 0)
            throw new ArgumentException("Desktop profile maxTouchPoints must be 0.");
        if (Platform != "Win32" || ClientHintPlatform != "Windows" || Architecture != "x86" || Bitness != "64")
            throw new ArgumentException("Device profile must target Windows x64 desktop.");
        if (string.IsNullOrWhiteSpace(PlatformVersion) || PlatformVersion.Any(c => !char.IsAsciiDigit(c) && c != '.'))
            throw new ArgumentException("Invalid Client Hints platformVersion.");
        if (BrowserBrandName is not ("Microsoft Edge" or "Google Chrome"))
            throw new ArgumentException("Unsupported desktop browser brand.");
        if (BrowserBuildNumber is < 1000 or > 99999 || BrowserPatchNumber is < 0 or > 9999)
            throw new ArgumentException("Invalid browser build/patch numbers.");
        if (string.IsNullOrWhiteSpace(GreaseBrand) || string.IsNullOrWhiteSpace(GreaseMajorVersion))
            throw new ArgumentException("Invalid Client Hints GREASE brand.");
        if (string.IsNullOrWhiteSpace(WebGlVendor) || string.IsNullOrWhiteSpace(WebGlRenderer))
            throw new ArgumentException("Invalid WebGL vendor or renderer.");
        if (WebGlMaxTextureSize is < 4096 or > 65536 ||
            WebGlMaxCubeMapTextureSize is < 4096 or > 65536 ||
            WebGlMaxRenderbufferSize is < 4096 or > 65536 ||
            WebGlMaxViewportDim is < 4096 or > 65536)
            throw new ArgumentException("Invalid WebGL parameter ceiling.");
        if (OptionalWindowsFonts is null || OptionalWindowsFonts.Count > 64 ||
            OptionalWindowsFonts.Any(f => string.IsNullOrWhiteSpace(f) || f.Length > 80 || f.Any(char.IsControl)))
            throw new ArgumentException("Invalid optional Windows font subset.");
    }

    public static bool TryParseMajorVersion(string? runtimeVersionOrUserAgent, out int majorVersion)
    {
        majorVersion = 0;
        if (string.IsNullOrWhiteSpace(runtimeVersionOrUserAgent))
            return false;

        var trimmed = runtimeVersionOrUserAgent.Trim();
        var dotIdx = trimmed.IndexOf('.');
        if (dotIdx > 0 && int.TryParse(trimmed[..dotIdx], NumberStyles.None, CultureInfo.InvariantCulture, out var directMajor) &&
            directMajor is >= 100 and <= 999)
        {
            majorVersion = directMajor;
            return true;
        }

        foreach (var marker in new[] { "Edg/", "Chrome/" })
        {
            var idx = trimmed.IndexOf(marker, StringComparison.Ordinal);
            if (idx >= 0)
            {
                var after = trimmed[(idx + marker.Length)..];
                var end = after.IndexOf('.');
                if (end > 0 && int.TryParse(after[..end], NumberStyles.None, CultureInfo.InvariantCulture, out var uaMajor) &&
                    uaMajor is >= 100 and <= 999)
                {
                    majorVersion = uaMajor;
                    return true;
                }
            }
        }

        return false;
    }

    public static int ResolveMajorVersion(string? runtimeVersionOrUserAgent)
    {
        if (TryParseMajorVersion(runtimeVersionOrUserAgent, out var explicitMajor))
            return explicitMajor;

        if (LiveRuntimeVersionProvider is { } provider)
        {
            try
            {
                if (TryParseMajorVersion(provider(), out var liveMajor))
                    return liveMajor;
            }
            catch
            {
            }
        }

        return DefaultFallbackMajorVersion;
    }

    public (int MaxWidth, int MaxHeight) ComputeClampedWindowMaximumSize(double hostDpiScale = 1.0)
    {
        var sanitizedHostScale = double.IsFinite(hostDpiScale) && hostDpiScale > 0 ? hostDpiScale : 1.0;
        var effectiveScale = Math.Max(1.0, Math.Min(sanitizedHostScale, DeviceScaleFactor));
        var maxWidth = Math.Max(480, (int)Math.Floor(ScreenWidth * effectiveScale));
        var maxHeight = Math.Max(320, (int)Math.Floor(AvailHeight * effectiveScale));
        return (maxWidth, maxHeight);
    }

    public string BuildFullVersion(int majorVersion) =>
        string.Create(CultureInfo.InvariantCulture, $"{majorVersion}.0.{BrowserBuildNumber}.{BrowserPatchNumber}");

    public string BuildUserAgent(int majorVersion)
    {
        var baseUa = string.Create(
            CultureInfo.InvariantCulture,
            $"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{majorVersion}.0.0.0 Safari/537.36");
        return BrowserBrandName == "Microsoft Edge"
            ? string.Create(CultureInfo.InvariantCulture, $"{baseUa} Edg/{majorVersion}.0.0.0")
            : baseUa;
    }

    public IReadOnlyList<DeviceClientHintBrand> BuildLowEntropyBrands(int majorVersion)
    {
        var major = majorVersion.ToString(CultureInfo.InvariantCulture);
        var grease = new DeviceClientHintBrand(GreaseBrand, GreaseMajorVersion);
        var chromium = new DeviceClientHintBrand("Chromium", major);
        var primary = new DeviceClientHintBrand(BrowserBrandName, major);
        return (BrandOrderVariant % 3) switch
        {
            1 => [chromium, primary, grease],
            2 => [primary, grease, chromium],
            _ => [grease, chromium, primary]
        };
    }

    public IReadOnlyList<DeviceClientHintBrand> BuildFullVersionBrands(int majorVersion)
    {
        var full = BuildFullVersion(majorVersion);
        var greaseFull = $"{GreaseMajorVersion}.0.0.0";
        var grease = new DeviceClientHintBrand(GreaseBrand, greaseFull);
        var chromium = new DeviceClientHintBrand("Chromium", full);
        var primary = new DeviceClientHintBrand(BrowserBrandName, full);
        return (BrandOrderVariant % 3) switch
        {
            1 => [chromium, primary, grease],
            2 => [primary, grease, chromium],
            _ => [grease, chromium, primary]
        };
    }

    public uint DeriveDomainUInt32(string domain)
    {
        var seedBytes = Convert.FromHexString(ProfileSeed);
        var mac = HMACSHA256.HashData(seedBytes, Encoding.UTF8.GetBytes(domain));
        var value = BitConverter.ToUInt32(mac, 0);
        return value == 0 ? 0x9E3779B9u : value;
    }

    public string DeriveDomainHex(string domain, int hexChars = 64)
    {
        var seedBytes = Convert.FromHexString(ProfileSeed);
        var mac = HMACSHA256.HashData(seedBytes, Encoding.UTF8.GetBytes(domain));
        var hex = Convert.ToHexString(mac).ToLowerInvariant();
        return hexChars >= hex.Length ? hex : hex[..hexChars];
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string SummaryText
    {
        get
        {
            var scalePct = (int)Math.Round(DeviceScaleFactor * 100.0);
            return Mode switch
            {
                FingerprintIsolationMode.Off =>
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Disabled \u00b7 {ScreenWidth}\u00d7{ScreenHeight} ({scalePct}%) \u00b7 {HardwareConcurrency} cores / {DeviceMemoryGb} GB \u00b7 {WindowsReleaseLabel} \u00b7 {WebGlShortName}"),
                FingerprintIsolationMode.CdpOnlyClean =>
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CDP-only clean \u00b7 {ScreenWidth}\u00d7{ScreenHeight} ({scalePct}%) \u00b7 {HardwareConcurrency} cores \u00b7 {WindowsReleaseLabel} \u00b7 Native GPU"),
                _ =>
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Enabled (Full deterministic) \u00b7 {ScreenWidth}\u00d7{ScreenHeight} ({scalePct}%) \u00b7 {HardwareConcurrency} cores / {DeviceMemoryGb} GB \u00b7 {WindowsReleaseLabel} \u00b7 {WebGlShortName}")
            };
        }
    }
}

public static class DeviceFingerprintGenerator
{
    private sealed record ScreenPreset(int Width, int Height, int TaskbarWin10, int TaskbarWin11, double ScaleFactor);
    private sealed record HardwarePreset(int Cores, int MemoryGb);
    private sealed record OsPreset(string Label, string PlatformVersion, bool IsWindows11);
    private sealed record GpuPreset(string Vendor, string Renderer, string ShortName, int MaxViewportDim);
    private sealed record GreasePreset(string Brand, string MajorVersion);

    private static readonly ScreenPreset[] ScreenPresets =
    [
        new(1920, 1080, 40, 48, 1.0),
        new(1366, 768, 40, 48, 1.0),
        new(1536, 864, 40, 48, 1.25),
        new(1440, 900, 40, 48, 1.0),
        new(2560, 1440, 40, 48, 1.25),
        new(1600, 900, 40, 48, 1.0),
        new(1920, 1200, 40, 48, 1.0),
        new(1680, 1050, 40, 48, 1.0),
        new(1920, 1080, 40, 48, 1.25),
        new(2560, 1440, 40, 48, 1.0),
        new(2048, 1152, 40, 48, 1.25),
        new(1280, 720, 40, 48, 1.25)
    ];

    // Plausible desktop pairings strictly within {4, 6, 8, 12, 16} cores and {4, 8} GB deviceMemory.
    private static readonly HardwarePreset[] HardwarePresets =
    [
        new(8, 8),
        new(4, 4),
        new(12, 8),
        new(6, 8),
        new(16, 8),
        new(4, 8),
        new(8, 4),
        new(6, 4)
    ];

    // Real Chromium UniversalApiContract platformVersion strings for Windows 10 & Windows 11 x64.
    private static readonly OsPreset[] OsPresets =
    [
        new("Windows 11 23H2", "15.0.0", true),
        new("Windows 10 22H2", "10.0.0", false),
        new("Windows 11 24H2", "19.0.0", true),
        new("Windows 11 21H2", "13.0.0", true)
    ];

    private static readonly GpuPreset[] GpuPresets =
    [
        new("Google Inc. (Intel)", "ANGLE (Intel, Intel(R) Iris(R) Xe Graphics (0x00009A49) Direct3D11 vs_5_0 ps_5_0, D3D11)", "Intel Iris Xe", 16384),
        new("Google Inc. (NVIDIA)", "ANGLE (NVIDIA, NVIDIA GeForce RTX 3060 (0x00002504) Direct3D11 vs_5_0 ps_5_0, D3D11)", "NVIDIA RTX 3060", 32767),
        new("Google Inc. (Intel)", "ANGLE (Intel, Intel(R) UHD Graphics 630 (0x00003E9B) Direct3D11 vs_5_0 ps_5_0, D3D11)", "Intel UHD 630", 16384),
        new("Google Inc. (AMD)", "ANGLE (AMD, AMD Radeon(TM) Graphics (0x00001638) Direct3D11 vs_5_0 ps_5_0, D3D11)", "AMD Radeon Graphics", 16384),
        new("Google Inc. (NVIDIA)", "ANGLE (NVIDIA, NVIDIA GeForce GTX 1660 SUPER (0x000021C4) Direct3D11 vs_5_0 ps_5_0, D3D11)", "NVIDIA GTX 1660 SUPER", 32767),
        new("Google Inc. (Intel)", "ANGLE (Intel, Intel(R) UHD Graphics 770 (0x00004680) Direct3D11 vs_5_0 ps_5_0, D3D11)", "Intel UHD 770", 16384),
        new("Google Inc. (NVIDIA)", "ANGLE (NVIDIA, NVIDIA GeForce RTX 4060 (0x00002882) Direct3D11 vs_5_0 ps_5_0, D3D11)", "NVIDIA RTX 4060", 32767),
        new("Google Inc. (AMD)", "ANGLE (AMD, AMD Radeon RX 6600 (0x000073FF) Direct3D11 vs_5_0 ps_5_0, D3D11)", "AMD Radeon RX 6600", 16384),
        new("Google Inc. (Intel)", "ANGLE (Intel, Intel(R) UHD Graphics 620 (0x00005917) Direct3D11 vs_5_0 ps_5_0, D3D11)", "Intel UHD 620", 16384),
        new("Google Inc. (NVIDIA)", "ANGLE (NVIDIA, NVIDIA GeForce RTX 3070 (0x00002484) Direct3D11 vs_5_0 ps_5_0, D3D11)", "NVIDIA RTX 3070", 32767)
    ];

    private static readonly GreasePreset[] GreasePresets =
    [
        new("Not/A)Brand", "8"),
        new("Not(A:Brand", "99"),
        new("Not;A=Brand", "24"),
        new("Not A(Brand", "8")
    ];

    public static readonly IReadOnlyList<string> BaselineWindowsFonts =
    [
        "Arial", "Arial Black", "Bahnschrift", "Calibri", "Cambria", "Cambria Math", "Candara",
        "Comic Sans MS", "Consolas", "Constantia", "Corbel", "Courier New", "Ebrima",
        "Franklin Gothic Medium", "Gabriola", "Gadugi", "Georgia", "Impact", "Ink Free",
        "Javanese Text", "Leelawadee UI", "Lucida Console", "Lucida Sans Unicode", "Malgun Gothic",
        "Microsoft Himalaya", "Microsoft JhengHei", "Microsoft New Tai Lue", "Microsoft PhagsPa",
        "Microsoft Sans Serif", "Microsoft Tai Le", "Microsoft YaHei", "Microsoft Yi Baiti",
        "MingLiU-ExtB", "Mongolian Baiti", "MS Gothic", "MV Boli", "Myanmar Text", "Nirmala UI",
        "Palatino Linotype", "Segoe MDL2 Assets", "Segoe Print", "Segoe Script", "Segoe UI",
        "Segoe UI Emoji", "Segoe UI Historic", "Segoe UI Symbol", "SimSun", "Sitka Text",
        "Sylfaen", "Symbol", "Tahoma", "Times New Roman", "Trebuchet MS", "Verdana",
        "Webdings", "Wingdings", "Yu Gothic"
    ];

    private static readonly string[] OptionalFontPool =
    [
        "Aptos", "Cascadia Code", "Cascadia Mono", "Century Gothic", "Book Antiqua",
        "Bookman Old Style", "Garamond", "Gill Sans MT", "Rockwell", "Tw Cen MT",
        "Franklin Gothic Book", "Lucida Bright", "Calisto MT", "Perpetua",
        "MS Reference Sans Serif", "Bell MT"
    ];

    public static string GenerateCryptographicSeed()
    {
        Span<byte> bytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public static DeviceFingerprintProfile CreateFromSeed(
        string profileSeed,
        bool enabled = true,
        int? slotHint = null,
        FingerprintIsolationMode? mode = null)
    {
        if (string.IsNullOrEmpty(profileSeed) || profileSeed.Length != 64)
            throw new ArgumentException("A 64-character lowercase hex seed is required.", nameof(profileSeed));

        var seedBytes = Convert.FromHexString(profileSeed);
        uint HashSlot(string tag) => BitConverter.ToUInt32(HMACSHA256.HashData(seedBytes, Encoding.UTF8.GetBytes(tag)), 0);

        var screenIdx = slotHint is int s ? Math.Abs(s) % ScreenPresets.Length : (int)(HashSlot("screen") % (uint)ScreenPresets.Length);
        var hwIdx = slotHint is int h ? Math.Abs(h) % HardwarePresets.Length : (int)(HashSlot("hardware") % (uint)HardwarePresets.Length);
        var osIdx = slotHint is int o ? Math.Abs(o) % OsPresets.Length : (int)(HashSlot("os") % (uint)OsPresets.Length);
        var gpuIdx = slotHint is int g ? Math.Abs(g) % GpuPresets.Length : (int)(HashSlot("gpu") % (uint)GpuPresets.Length);
        var brandIsChrome = slotHint is int b ? (Math.Abs(b) % 2 == 1) : ((HashSlot("brand") & 1u) == 1u);

        var screen = ScreenPresets[screenIdx];
        var hw = HardwarePresets[hwIdx];
        var os = OsPresets[osIdx];
        var gpu = GpuPresets[gpuIdx];
        var grease = GreasePresets[(int)(HashSlot("grease") % (uint)GreasePresets.Length)];

        var taskbar = os.IsWindows11 ? screen.TaskbarWin11 : screen.TaskbarWin10;
        var buildNumber = brandIsChrome
            ? 6998 + (int)(HashSlot("chrome-build") % 90u)
            : 4350 + (int)(HashSlot("edge-build") % 60u);
        var patchNumber = 25 + (int)(HashSlot("patch") % 120u);
        var brandOrder = (int)(HashSlot("brand-order") % 3u);

        var optionalFonts = new List<string>();
        if (os.IsWindows11)
            optionalFonts.Add("Segoe Fluent Icons");

        var fontMask = HashSlot("fonts");
        // Guarantee a non-empty, profile-distinct subset of 4..11 optional Windows fonts.
        for (var i = 0; i < OptionalFontPool.Length; i++)
        {
            if (((fontMask >> (i % 24)) & 1u) == 1u)
                optionalFonts.Add(OptionalFontPool[i]);
        }
        if (optionalFonts.Count < 3)
        {
            var start = (int)(fontMask % (uint)OptionalFontPool.Length);
            for (var k = 0; k < 4; k++)
            {
                var candidate = OptionalFontPool[(start + k * 3) % OptionalFontPool.Length];
                if (!optionalFonts.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                    optionalFonts.Add(candidate);
            }
        }

        var effectiveMode = mode ?? (enabled ? FingerprintIsolationMode.FullDeterministic : FingerprintIsolationMode.Off);
        var profile = new DeviceFingerprintProfile
        {
            Enabled = effectiveMode != FingerprintIsolationMode.Off,
            Mode = effectiveMode,
            ProfileSeed = profileSeed,
            ScreenWidth = screen.Width,
            ScreenHeight = screen.Height,
            AvailWidth = screen.Width,
            AvailHeight = screen.Height - taskbar,
            ColorDepth = 24,
            PixelDepth = 24,
            DeviceScaleFactor = screen.ScaleFactor,
            HardwareConcurrency = hw.Cores,
            DeviceMemoryGb = hw.MemoryGb,
            MaxTouchPoints = 0,
            WindowsReleaseLabel = os.Label,
            Platform = "Win32",
            ClientHintPlatform = "Windows",
            PlatformVersion = os.PlatformVersion,
            Architecture = "x86",
            Bitness = "64",
            BrowserBrandName = brandIsChrome ? "Google Chrome" : "Microsoft Edge",
            BrowserBuildNumber = buildNumber,
            BrowserPatchNumber = patchNumber,
            GreaseBrand = grease.Brand,
            GreaseMajorVersion = grease.MajorVersion,
            BrandOrderVariant = brandOrder,
            WebGlVendor = gpu.Vendor,
            WebGlRenderer = gpu.Renderer,
            WebGlShortName = gpu.ShortName,
            WebGlMaxTextureSize = 16384,
            WebGlMaxCubeMapTextureSize = 16384,
            WebGlMaxRenderbufferSize = 16384,
            WebGlMaxViewportDim = gpu.MaxViewportDim,
            OptionalWindowsFonts = optionalFonts.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray()
        };
        profile.Validate();
        return profile;
    }

    /// <summary>
    /// Creates a cryptographically seeded Windows desktop device profile while avoiding collisions
    /// with existing sibling profiles (or a previous profile during regeneration).
    /// </summary>
    public static DeviceFingerprintProfile CreateUnique(
        IReadOnlyCollection<DeviceFingerprintProfile> existingProfiles,
        bool enabled = true,
        DeviceFingerprintProfile? avoidPrevious = null,
        FingerprintIsolationMode? mode = null)
    {
        var usedSeeds = existingProfiles.Select(p => p.ProfileSeed).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (avoidPrevious is not null)
            usedSeeds.Add(avoidPrevious.ProfileSeed);

        string seed;
        do
        {
            seed = GenerateCryptographicSeed();
        }
        while (usedSeeds.Contains(seed));

        // Pick unused presets first across sibling profiles so consecutive profiles (including 10 bulk-created
        // profiles or fp-alpha vs fp-beta) receive distinct screen, hardware, OS/CH, GPU, and font combinations.
        var usedScreens = existingProfiles.Select(p => (p.ScreenWidth, p.ScreenHeight, p.DeviceScaleFactor)).ToHashSet();
        var usedHw = existingProfiles.Select(p => (p.HardwareConcurrency, p.DeviceMemoryGb)).ToHashSet();
        var usedGpus = existingProfiles.Select(p => p.WebGlRenderer).ToHashSet(StringComparer.Ordinal);
        var usedOsBrand = existingProfiles.Select(p => (p.PlatformVersion, p.BrowserBrandName)).ToHashSet();
        var usedFontSets = existingProfiles.Select(p => string.Join("|", p.OptionalWindowsFonts)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (avoidPrevious is not null)
        {
            usedScreens.Add((avoidPrevious.ScreenWidth, avoidPrevious.ScreenHeight, avoidPrevious.DeviceScaleFactor));
            usedHw.Add((avoidPrevious.HardwareConcurrency, avoidPrevious.DeviceMemoryGb));
            usedGpus.Add(avoidPrevious.WebGlRenderer);
            usedOsBrand.Add((avoidPrevious.PlatformVersion, avoidPrevious.BrowserBrandName));
            usedFontSets.Add(string.Join("|", avoidPrevious.OptionalWindowsFonts));
        }

        var seedBytes = Convert.FromHexString(seed);
        int PickIndex(int length, string tag, Func<int, bool> isUsed)
        {
            var offset = (int)(BitConverter.ToUInt32(HMACSHA256.HashData(seedBytes, Encoding.UTF8.GetBytes(tag)), 0) % (uint)length);
            for (var i = 0; i < length; i++)
            {
                var idx = (offset + i) % length;
                if (!isUsed(idx)) return idx;
            }
            return offset;
        }

        var screenIdx = PickIndex(ScreenPresets.Length, "screen", i =>
            usedScreens.Contains((ScreenPresets[i].Width, ScreenPresets[i].Height, ScreenPresets[i].ScaleFactor)));
        var hwIdx = PickIndex(HardwarePresets.Length, "hardware", i =>
            usedHw.Contains((HardwarePresets[i].Cores, HardwarePresets[i].MemoryGb)));
        var gpuIdx = PickIndex(GpuPresets.Length, "gpu", i =>
            usedGpus.Contains(GpuPresets[i].Renderer));

        var osBrandComboCount = OsPresets.Length * 2;
        var osBrandIdx = PickIndex(osBrandComboCount, "os-brand", i =>
        {
            var osCandidate = OsPresets[i % OsPresets.Length];
            var brandCandidate = (i / OsPresets.Length) == 1 ? "Google Chrome" : "Microsoft Edge";
            return usedOsBrand.Contains((osCandidate.PlatformVersion, brandCandidate));
        });

        var screen = ScreenPresets[screenIdx];
        var hw = HardwarePresets[hwIdx];
        var gpu = GpuPresets[gpuIdx];
        var os = OsPresets[osBrandIdx % OsPresets.Length];
        var brandName = (osBrandIdx / OsPresets.Length) == 1 ? "Google Chrome" : "Microsoft Edge";
        var grease = GreasePresets[(int)(BitConverter.ToUInt32(HMACSHA256.HashData(seedBytes, "grease"u8), 0) % (uint)GreasePresets.Length)];
        var taskbar = os.IsWindows11 ? screen.TaskbarWin11 : screen.TaskbarWin10;

        var usedPatches = existingProfiles.Select(p => (p.BrowserBuildNumber, p.BrowserPatchNumber)).ToHashSet();
        if (avoidPrevious is not null)
            usedPatches.Add((avoidPrevious.BrowserBuildNumber, avoidPrevious.BrowserPatchNumber));

        var buildBase = brandName == "Google Chrome" ? 6998 : 4350;
        var buildNumber = buildBase + (int)(BitConverter.ToUInt32(HMACSHA256.HashData(seedBytes, "build"u8), 0) % 75u);
        var patchNumber = 20 + (int)(BitConverter.ToUInt32(HMACSHA256.HashData(seedBytes, "patch"u8), 0) % 140u);
        while (usedPatches.Contains((buildNumber, patchNumber)))
            patchNumber = 20 + ((patchNumber + 7) % 140);

        // Select a unique optional font subset so two profiles on the same host never share identical font-list hashes.
        string[] selectedFonts = [];
        for (var attempt = 0; attempt < 32; attempt++)
        {
            var mask = BitConverter.ToUInt32(HMACSHA256.HashData(seedBytes, Encoding.UTF8.GetBytes("fonts-" + attempt)), 0);
            var list = new List<string>();
            if (os.IsWindows11)
                list.Add("Segoe Fluent Icons");
            for (var i = 0; i < OptionalFontPool.Length; i++)
            {
                if (((mask >> i) & 1u) == 1u)
                    list.Add(OptionalFontPool[i]);
            }
            if (list.Count < 3)
            {
                var start = (int)((mask + (uint)attempt) % (uint)OptionalFontPool.Length);
                for (var k = 0; k < 4; k++)
                {
                    var f = OptionalFontPool[(start + k * 3 + attempt) % OptionalFontPool.Length];
                    if (!list.Contains(f, StringComparer.OrdinalIgnoreCase))
                        list.Add(f);
                }
            }
            selectedFonts = list.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
            if (!usedFontSets.Contains(string.Join("|", selectedFonts)))
                break;
        }

        var effectiveMode = mode ?? (enabled ? FingerprintIsolationMode.FullDeterministic : FingerprintIsolationMode.Off);
        var result = new DeviceFingerprintProfile
        {
            Enabled = effectiveMode != FingerprintIsolationMode.Off,
            Mode = effectiveMode,
            ProfileSeed = seed,
            ScreenWidth = screen.Width,
            ScreenHeight = screen.Height,
            AvailWidth = screen.Width,
            AvailHeight = screen.Height - taskbar,
            ColorDepth = 24,
            PixelDepth = 24,
            DeviceScaleFactor = screen.ScaleFactor,
            HardwareConcurrency = hw.Cores,
            DeviceMemoryGb = hw.MemoryGb,
            MaxTouchPoints = 0,
            WindowsReleaseLabel = os.Label,
            Platform = "Win32",
            ClientHintPlatform = "Windows",
            PlatformVersion = os.PlatformVersion,
            Architecture = "x86",
            Bitness = "64",
            BrowserBrandName = brandName,
            BrowserBuildNumber = buildNumber,
            BrowserPatchNumber = patchNumber,
            GreaseBrand = grease.Brand,
            GreaseMajorVersion = grease.MajorVersion,
            BrandOrderVariant = (int)(BitConverter.ToUInt32(HMACSHA256.HashData(seedBytes, "brand-order"u8), 0) % 3u),
            WebGlVendor = gpu.Vendor,
            WebGlRenderer = gpu.Renderer,
            WebGlShortName = gpu.ShortName,
            WebGlMaxTextureSize = 16384,
            WebGlMaxCubeMapTextureSize = 16384,
            WebGlMaxRenderbufferSize = 16384,
            WebGlMaxViewportDim = gpu.MaxViewportDim,
            OptionalWindowsFonts = selectedFonts
        };
        result.Validate();
        return result;
    }

    public static string Serialize(DeviceFingerprintProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        profile.Validate();
        return JsonSerializer.Serialize(profile);
    }

    public static DeviceFingerprintProfile Deserialize(string json)
    {
        var profile = JsonSerializer.Deserialize<DeviceFingerprintProfile>(json)
            ?? throw new InvalidDataException("Device fingerprint profile payload is empty.");
        profile.Validate();
        return profile;
    }
}
