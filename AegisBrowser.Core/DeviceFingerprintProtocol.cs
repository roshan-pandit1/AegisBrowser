using System.Globalization;
using System.Text.Json;

namespace AegisBrowser.Core;

/// <summary>
/// Builds CDP overrides, browser startup flags, and deterministic anti-tamper bootstrap scripts
/// for per-profile device and browser fingerprint isolation across frames and Web Workers.
/// </summary>
public static class DeviceFingerprintProtocol
{
    public const string FetchEnableWorkerScripts =
        "{\"patterns\":[{\"urlPattern\":\"*\",\"resourceType\":\"Script\",\"requestStage\":\"Response\"},{\"urlPattern\":\"*\",\"resourceType\":\"Other\",\"requestStage\":\"Response\"}]}";

    public static string? AppendBrowserArguments(
        string? baseArguments,
        DeviceFingerprintProfile? fingerprint,
        string? runtimeVersionOrUserAgent = null,
        bool sanitizeWebViewBrands = false)
    {
        if (fingerprint is not { Enabled: true })
        {
            if (!sanitizeWebViewBrands)
                return WebView2ParityPolicy.ConsolidateDisableFeatures(baseArguments);

            var hostMajor = DeviceFingerprintProfile.ResolveMajorVersion(runtimeVersionOrUserAgent);
            var hostUa = BuildDefaultDesktopEdgeUserAgent(hostMajor);
            var hostBlink = WebView2ParityPolicy.ConsolidateDisableBlinkFeatures(baseArguments, "AutomationControlled");
            var hostConsolidated = WebView2ParityPolicy.ConsolidateDisableFeatures(hostBlink);
            var hostParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(hostConsolidated))
                hostParts.Add(hostConsolidated);
            hostParts.Add($"--user-agent=\"{hostUa}\"");
            return string.Join(" ", hostParts);
        }

        fingerprint.Validate();
        var major = DeviceFingerprintProfile.ResolveMajorVersion(runtimeVersionOrUserAgent);
        var ua = fingerprint.BuildUserAgent(major);

        var withBlink = fingerprint.UsesHardwareSpoofing
            ? WebView2ParityPolicy.ConsolidateDisableBlinkFeatures(baseArguments, "AutomationControlled", "WebGPU")
            : WebView2ParityPolicy.ConsolidateDisableBlinkFeatures(baseArguments, "AutomationControlled");

        var consolidated = fingerprint.UsesHardwareSpoofing
            ? WebView2ParityPolicy.ConsolidateDisableFeatures(withBlink, "WebGPU", "WebGPUService")
            : WebView2ParityPolicy.ConsolidateDisableFeatures(withBlink);

        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(consolidated))
            parts.Add(consolidated);
        parts.Add($"--user-agent=\"{ua}\"");
        return string.Join(" ", parts);
    }

    public static string BuildDefaultDesktopEdgeUserAgent(int majorVersion) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{majorVersion}.0.0.0 Safari/537.36 Edg/{majorVersion}.0.0.0");

    public static string BuildCleanSecChUaHeader(int majorVersion, DeviceFingerprintProfile? fingerprint = null)
    {
        if (fingerprint is { Enabled: true })
        {
            return string.Join(", ", fingerprint.BuildLowEntropyBrands(majorVersion)
                .Select(b => $"\"{b.Brand}\";v=\"{b.Version}\""));
        }
        var major = majorVersion.ToString(CultureInfo.InvariantCulture);
        return $"\"Not/A)Brand\";v=\"8\", \"Chromium\";v=\"{major}\", \"Microsoft Edge\";v=\"{major}\"";
    }

    public static string BuildCleanSecChUaFullVersionListHeader(
        int majorVersion,
        string? liveBrowserVersion = null,
        DeviceFingerprintProfile? fingerprint = null)
    {
        if (fingerprint is { Enabled: true })
        {
            return string.Join(", ", fingerprint.BuildFullVersionBrands(majorVersion)
                .Select(b => $"\"{b.Brand}\";v=\"{b.Version}\""));
        }
        var fullVersion = ResolveCleanFullVersion(majorVersion, liveBrowserVersion);
        return $"\"Not/A)Brand\";v=\"8.0.0.0\", \"Chromium\";v=\"{fullVersion}\", \"Microsoft Edge\";v=\"{fullVersion}\"";
    }

    public static string ResolveCleanFullVersion(int majorVersion, string? liveBrowserVersion)
    {
        if (!string.IsNullOrWhiteSpace(liveBrowserVersion))
        {
            var trimmed = liveBrowserVersion.Trim();
            var parts = trimmed.Split('.');
            if (parts.Length == 4 &&
                parts.All(p => p.Length is >= 1 and <= 6 && p.All(char.IsAsciiDigit)) &&
                int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var parsedMajor) &&
                parsedMajor == majorVersion)
            {
                return trimmed;
            }
        }
        return string.Create(CultureInfo.InvariantCulture, $"{majorVersion}.0.0.0");
    }

    public static string BuildCleanDesktopUserAgentOverrideJson(
        int majorVersion,
        string? liveBrowserVersion = null,
        string? acceptLanguageTags = null)
    {
        var ua = BuildDefaultDesktopEdgeUserAgent(majorVersion);
        var major = majorVersion.ToString(CultureInfo.InvariantCulture);
        var fullVersion = ResolveCleanFullVersion(majorVersion, liveBrowserVersion);
        var lowBrands = new[]
        {
            new { brand = "Not/A)Brand", version = "8" },
            new { brand = "Chromium", version = major },
            new { brand = "Microsoft Edge", version = major }
        };
        var fullBrands = new[]
        {
            new { brand = "Not/A)Brand", version = "8.0.0.0" },
            new { brand = "Chromium", version = fullVersion },
            new { brand = "Microsoft Edge", version = fullVersion }
        };
        var metadata = new
        {
            brands = lowBrands,
            fullVersionList = fullBrands,
            fullVersion,
            platform = "Windows",
            platformVersion = "15.0.0",
            architecture = "x86",
            model = "",
            mobile = false,
            bitness = "64",
            wow64 = false
        };

        return acceptLanguageTags is not null
            ? JsonSerializer.Serialize(new
            {
                userAgent = ua,
                acceptLanguage = acceptLanguageTags,
                platform = "Win32",
                userAgentMetadata = metadata
            })
            : JsonSerializer.Serialize(new
            {
                userAgent = ua,
                platform = "Win32",
                userAgentMetadata = metadata
            });
    }

    /// <summary>
    /// Removes WebView2's embedded-host marker (window.chrome.webview) on external HTTP/HTTPS documents
    /// and child/sandboxed frames without touching internal diagnostics, invoking lazy WebView2 native getters,
    /// or throwing in strict-mode or frozen/opaque-origin realms.
    /// </summary>
    public static string BuildHideWebViewMarkersScript() =>
        """
        (() => {
            "use strict";
            try {
                let host = '';
                try {
                    const loc = typeof window !== 'undefined' ? window.location : null;
                    host = loc && typeof loc.hostname === 'string' ? loc.hostname.toLowerCase() : '';
                } catch {}
                if (host === 'aegis-diagnostics.invalid') return;

                let ch = null;
                try { ch = typeof window !== 'undefined' ? window.chrome : null; } catch {}
                if (!ch || (typeof ch !== 'object' && typeof ch !== 'function')) return;

                let hasMarker = false;
                try { hasMarker = ('webview' in ch); } catch {}
                if (!hasMarker) return;

                let desc = null;
                try { desc = Object.getOwnPropertyDescriptor(ch, 'webview'); } catch {}
                if (desc && desc.configurable) {
                    try {
                        if (typeof Reflect !== 'undefined' && typeof Reflect.deleteProperty === 'function') {
                            Reflect.deleteProperty(ch, 'webview');
                        } else {
                            delete ch.webview;
                        }
                    } catch {}
                    try {
                        if ('webview' in ch) {
                            Reflect.defineProperty(ch, 'webview', {
                                value: undefined,
                                writable: false,
                                enumerable: false,
                                configurable: true
                            });
                            delete ch.webview;
                        }
                    } catch {}
                }

                let stillPresent = false;
                try { stillPresent = ('webview' in ch); } catch {}
                if (stillPresent) {
                    try {
                        const winDesc = Object.getOwnPropertyDescriptor(window, 'chrome');
                        if (!winDesc || winDesc.configurable) {
                            const cleanChrome = Object.create(Object.prototype);
                            const keys = Reflect.ownKeys(ch);
                            for (let i = 0; i < keys.length; i++) {
                                const k = keys[i];
                                if (k === 'webview') continue;
                                try {
                                    const kd = Object.getOwnPropertyDescriptor(ch, k);
                                    if (kd) Reflect.defineProperty(cleanChrome, k, kd);
                                } catch {}
                            }
                            Reflect.defineProperty(window, 'chrome', {
                                value: cleanChrome,
                                writable: winDesc ? !!winDesc.writable : true,
                                enumerable: winDesc ? !!winDesc.enumerable : true,
                                configurable: true
                            });
                        } else if (desc && desc.writable) {
                            Reflect.set(ch, 'webview', undefined);
                        }
                    } catch {}
                }
            } catch {}
        })();
        """;

    public static string BuildAutomationOverrideJson() => "{\"enabled\":false}";

    public static string BuildHardwareConcurrencyOverrideJson(DeviceFingerprintProfile fingerprint) =>
        JsonSerializer.Serialize(new { hardwareConcurrency = fingerprint.HardwareConcurrency });

    public static string BuildDeviceMetricsOverrideJson(DeviceFingerprintProfile fingerprint) =>
        JsonSerializer.Serialize(new
        {
            width = 0,
            height = 0,
            deviceScaleFactor = fingerprint.UsesJsRealmHooks ? fingerprint.DeviceScaleFactor : 0.0,
            mobile = false,
            screenWidth = fingerprint.ScreenWidth,
            screenHeight = fingerprint.ScreenHeight,
            positionX = 0,
            positionY = 0,
            dontSetVisibleSize = true,
            screenOrientation = new { type = "landscapePrimary", angle = 0 }
        });

    public static string BuildUserAgentOverrideJson(
        DeviceFingerprintProfile fingerprint,
        int majorVersion,
        string? acceptLanguageTags = null)
    {
        var ua = fingerprint.BuildUserAgent(majorVersion);
        var lowBrands = fingerprint.BuildLowEntropyBrands(majorVersion)
            .Select(b => new { brand = b.Brand, version = b.Version })
            .ToArray();
        var fullBrands = fingerprint.BuildFullVersionBrands(majorVersion)
            .Select(b => new { brand = b.Brand, version = b.Version })
            .ToArray();
        var fullVersion = fingerprint.BuildFullVersion(majorVersion);

        var metadata = new
        {
            brands = lowBrands,
            fullVersionList = fullBrands,
            fullVersion,
            platform = fingerprint.ClientHintPlatform,
            platformVersion = fingerprint.PlatformVersion,
            architecture = fingerprint.Architecture,
            model = "",
            mobile = false,
            bitness = fingerprint.Bitness,
            wow64 = false
        };

        return acceptLanguageTags is not null
            ? JsonSerializer.Serialize(new
            {
                userAgent = ua,
                acceptLanguage = acceptLanguageTags,
                platform = fingerprint.Platform,
                userAgentMetadata = metadata
            })
            : JsonSerializer.Serialize(new
            {
                userAgent = ua,
                platform = fingerprint.Platform,
                userAgentMetadata = metadata
            });
    }

    public static string BuildAddScriptParametersJson(
        DeviceFingerprintProfile fingerprint,
        int majorVersion,
        IReadOnlyList<string>? allowedVoiceLanguageTags = null) =>
        JsonSerializer.Serialize(new { source = BuildWindowBootstrapScript(fingerprint, majorVersion, allowedVoiceLanguageTags) });

    public static string BuildRuntimeEvaluateParametersJson(string scriptSource) =>
        JsonSerializer.Serialize(new { expression = scriptSource, returnByValue = false });

    private static string BuildConfigJson(
        DeviceFingerprintProfile fp,
        int majorVersion,
        IReadOnlyList<string>? allowedVoiceLanguageTags = null)
    {
        var allowedFonts = DeviceFingerprintGenerator.BaselineWindowsFonts
            .Concat(fp.OptionalWindowsFonts)
            .Select(f => f.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToArray();
        var voiceTags = (allowedVoiceLanguageTags ?? Array.Empty<string>())
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var ua = fp.BuildUserAgent(majorVersion);
        var payload = new
        {
            ua,
            appVer = ua.StartsWith("Mozilla/", StringComparison.Ordinal) ? ua["Mozilla/".Length..] : ua,
            platform = fp.Platform,
            chPlatform = fp.ClientHintPlatform,
            platformVersion = fp.PlatformVersion,
            architecture = fp.Architecture,
            bitness = fp.Bitness,
            uaFullVersion = fp.BuildFullVersion(majorVersion),
            brands = fp.BuildLowEntropyBrands(majorVersion).Select(b => new { brand = b.Brand, version = b.Version }).ToArray(),
            fullVersionList = fp.BuildFullVersionBrands(majorVersion).Select(b => new { brand = b.Brand, version = b.Version }).ToArray(),
            sw = fp.ScreenWidth,
            sh = fp.ScreenHeight,
            aw = fp.AvailWidth,
            ah = fp.AvailHeight,
            cd = fp.ColorDepth,
            pd = fp.PixelDepth,
            dpr = fp.DeviceScaleFactor,
            hc = fp.HardwareConcurrency,
            dm = fp.DeviceMemoryGb,
            mtp = fp.MaxTouchPoints,
            glVendor = fp.WebGlVendor,
            glRenderer = fp.WebGlRenderer,
            glMaxTex = fp.WebGlMaxTextureSize,
            glMaxCube = fp.WebGlMaxCubeMapTextureSize,
            glMaxRb = fp.WebGlMaxRenderbufferSize,
            glMaxVp = fp.WebGlMaxViewportDim,
            kCanvasA = fp.DeriveDomainUInt32("canvas-a"),
            kCanvasB = fp.DeriveDomainUInt32("canvas-b"),
            kWebGlA = fp.DeriveDomainUInt32("webgl-a"),
            kWebGlB = fp.DeriveDomainUInt32("webgl-b"),
            kAudioA = fp.DeriveDomainUInt32("audio-a"),
            kAudioB = fp.DeriveDomainUInt32("audio-b"),
            kFontA = fp.DeriveDomainUInt32("font-a"),
            kRectA = fp.DeriveDomainUInt32("rect-a"),
            mediaAudioIn = fp.DeriveDomainHex("media-audioinput-id", 64),
            mediaVideoIn = fp.DeriveDomainHex("media-videoinput-id", 64),
            mediaAudioOut = fp.DeriveDomainHex("media-audiooutput-id", 64),
            mediaGroupAudio = fp.DeriveDomainHex("media-group-audio", 64),
            mediaGroupVideo = fp.DeriveDomainHex("media-group-video", 64),
            allowedFonts,
            voiceTags
        };
        return JsonSerializer.Serialize(payload);
    }

    public static string BuildWorkerBootstrapScript(
        DeviceFingerprintProfile fingerprint,
        int majorVersion,
        IReadOnlyList<string>? allowedVoiceLanguageTags = null)
    {
        fingerprint.Validate();
        var cfgJson = BuildConfigJson(fingerprint, majorVersion, allowedVoiceLanguageTags);
        return "(function(){\"use strict\";try{const CFG=" + cfgJson + ";" + CoreRealmInstallerJs + "installWorkerRealm(self);}catch{}})();";
    }

    public static string BuildWindowBootstrapScript(
        DeviceFingerprintProfile fingerprint,
        int majorVersion,
        IReadOnlyList<string>? allowedVoiceLanguageTags = null)
    {
        fingerprint.Validate();
        var cfgJson = BuildConfigJson(fingerprint, majorVersion, allowedVoiceLanguageTags);
        return "(function(){\"use strict\";try{const CFG=" + cfgJson + ";" + CoreRealmInstallerJs + "installWindowRealm(window);}catch{}})();";
    }

    private const string CoreRealmInstallerJs = """
        const patchedRealms = new WeakSet();
        const wsHas = WeakSet.prototype.has;
        const wsAdd = WeakSet.prototype.add;
        const wmGet = WeakMap.prototype.get;
        const wmSet = WeakMap.prototype.set;
        const wmHas = WeakMap.prototype.has;
        const realmGuardToken = 'aegis:' + CFG.kCanvasA + ':' + CFG.kWebGlA + ':' + CFG.kAudioA;

        function isRealmAlreadyPatched(g) {
            if (wsHas.call(patchedRealms, g)) return true;
            try {
                const fnProto = g.Function && g.Function.prototype;
                if (fnProto && typeof fnProto.toString === 'function' &&
                    fnProto.toString.call(fnProto.toString, realmGuardToken) === realmGuardToken) {
                    wsAdd.call(patchedRealms, g);
                    return true;
                }
            } catch {}
            return false;
        }

        function mix32(h) {
            h = Math.imul(h ^ (h >>> 16), 0x85ebca6b);
            h = Math.imul(h ^ (h >>> 13), 0xc2b2ae35);
            return (h ^ (h >>> 16)) >>> 0;
        }

        function hashStr(seed, s) {
            let h = seed >>> 0;
            for (let i = 0; i < s.length; i++) {
                h = Math.imul(h ^ s.charCodeAt(i), 0x01000193) >>> 0;
            }
            return mix32(h);
        }

        const genericFamilies = new Set([
            'serif', 'sans-serif', 'monospace', 'cursive', 'fantasy', 'system-ui',
            'ui-serif', 'ui-sans-serif', 'ui-monospace', 'ui-rounded', 'emoji', 'math', 'fangsong',
            '-apple-system', 'blinkmacsystemfont', 'inherit', 'initial', 'unset', 'revert'
        ]);
        const allowedFontSet = new Set(CFG.allowedFonts);

        function createRealmToolkit(g) {
            const Obj = g.Object;
            const Fn = g.Function;
            const defProp = Obj.defineProperty;
            const getOwnDesc = Obj.getOwnPropertyDescriptor;
            const origToString = Fn.prototype.toString;
            const nativeMap = new g.WeakMap();

            function makeMethod(name, len, impl) {
                const fn = ({ [name](...args) { return impl(this, args, new.target); } })[name];
                try { defProp(fn, 'length', { value: len, writable: false, enumerable: false, configurable: true }); } catch {}
                wmSet.call(nativeMap, fn, 'function ' + name + '() { [native code] }');
                return fn;
            }

            function makeGetter(propName, impl) {
                const gName = 'get ' + propName;
                const fn = ({ [gName]() { return impl(this); } })[gName];
                try { defProp(fn, 'length', { value: 0, writable: false, enumerable: false, configurable: true }); } catch {}
                wmSet.call(nativeMap, fn, 'function ' + gName + '() { [native code] }');
                return fn;
            }

            function makeSetter(propName, impl) {
                const sName = 'set ' + propName;
                const fn = ({ [sName](v) { return impl(this, v); } })[sName];
                try { defProp(fn, 'length', { value: 1, writable: false, enumerable: false, configurable: true }); } catch {}
                wmSet.call(nativeMap, fn, 'function ' + sName + '() { [native code] }');
                return fn;
            }

            const wrappedToString = ({ toString() {
                if (this === wrappedToString && arguments.length === 1 && arguments[0] === realmGuardToken) {
                    return realmGuardToken;
                }
                if (typeof this === 'function' && wmHas.call(nativeMap, this)) {
                    return wmGet.call(nativeMap, this);
                }
                return origToString.call(this);
            } }).toString;
            wmSet.call(nativeMap, wrappedToString, 'function toString() { [native code] }');
            try {
                defProp(Fn.prototype, 'toString', {
                    value: wrappedToString,
                    writable: true,
                    enumerable: false,
                    configurable: true
                });
            } catch {}

            function patchGetter(proto, prop, compute) {
                if (!proto) return;
                let desc = null;
                try { desc = getOwnDesc(proto, prop); } catch { return; }
                if (desc && desc.configurable === false) return;
                const origGet = desc && desc.get;
                const getter = makeGetter(prop, (self) => {
                    const origVal = origGet ? origGet.call(self) : undefined;
                    return compute(self, origVal);
                });
                try {
                    defProp(proto, prop, {
                        get: getter,
                        set: desc ? desc.set : undefined,
                        enumerable: desc ? desc.enumerable : true,
                        configurable: desc ? desc.configurable : true
                    });
                } catch {}
            }

            function patchMethod(proto, name, len, wrap) {
                if (!proto) return;
                let desc = null;
                try { desc = getOwnDesc(proto, name); } catch { return; }
                if (!desc || desc.configurable === false || typeof desc.value !== 'function') return;
                const orig = desc.value;
                const fn = makeMethod(name, len, (self, args) => wrap(orig, self, args));
                try {
                    defProp(proto, name, {
                        value: fn,
                        writable: desc.writable,
                        enumerable: desc.enumerable,
                        configurable: desc.configurable
                    });
                } catch {}
            }

            return { defProp, getOwnDesc, makeMethod, makeGetter, makeSetter, patchGetter, patchMethod };
        }

        function patchNavigatorCommon(g, tk, navProto) {
            if (!navProto) return;
            tk.patchGetter(navProto, 'hardwareConcurrency', () => CFG.hc);
            if ('deviceMemory' in navProto) {
                tk.patchGetter(navProto, 'deviceMemory', () => CFG.dm);
            }
            if ('maxTouchPoints' in navProto) {
                tk.patchGetter(navProto, 'maxTouchPoints', () => CFG.mtp);
            }
            if ('webdriver' in navProto) {
                tk.patchGetter(navProto, 'webdriver', () => false);
            }
            tk.patchGetter(navProto, 'platform', () => CFG.platform);
            tk.patchGetter(navProto, 'userAgent', () => CFG.ua);
            if ('appVersion' in navProto) {
                tk.patchGetter(navProto, 'appVersion', () => CFG.appVer);
            }
            if (Array.isArray(CFG.voiceTags) && CFG.voiceTags.length > 0) {
                const frozenLangs = g.Object.freeze(CFG.voiceTags.slice());
                tk.patchGetter(navProto, 'language', () => frozenLangs[0]);
                tk.patchGetter(navProto, 'languages', () => frozenLangs);
            }

            const UAData = g.NavigatorUAData;
            if (UAData && UAData.prototype) {
                tk.patchGetter(UAData.prototype, 'brands', () => CFG.brands.map(b => ({ brand: b.brand, version: b.version })));
                tk.patchGetter(UAData.prototype, 'mobile', () => false);
                tk.patchGetter(UAData.prototype, 'platform', () => CFG.chPlatform);
                tk.patchMethod(UAData.prototype, 'toJSON', 0, (orig, self) => {
                    orig.call(self);
                    return {
                        brands: CFG.brands.map(b => ({ brand: b.brand, version: b.version })),
                        mobile: false,
                        platform: CFG.chPlatform
                    };
                });
                tk.patchMethod(UAData.prototype, 'getHighEntropyValues', 1, (orig, self, args) => {
                    const hints = args[0];
                    return orig.call(self, hints).then((res) => {
                        const out = {
                            brands: CFG.brands.map(b => ({ brand: b.brand, version: b.version })),
                            mobile: false,
                            platform: CFG.chPlatform
                        };
                        if (Array.isArray(hints)) {
                            for (let i = 0; i < hints.length; i++) {
                                const h = String(hints[i]);
                                if (h === 'architecture') out.architecture = CFG.architecture;
                                else if (h === 'bitness') out.bitness = CFG.bitness;
                                else if (h === 'model') out.model = '';
                                else if (h === 'platformVersion') out.platformVersion = CFG.platformVersion;
                                else if (h === 'uaFullVersion') out.uaFullVersion = CFG.uaFullVersion;
                                else if (h === 'fullVersionList') out.fullVersionList = CFG.fullVersionList.map(b => ({ brand: b.brand, version: b.version }));
                                else if (h === 'wow64') out.wow64 = false;
                                else if (h === 'formFactors') out.formFactors = ['Desktop'];
                                else if (res && h in res) out[h] = res[h];
                            }
                        }
                        return out;
                    });
                });
            }
        }

        function normalizeRgbaPixels(data, width, height, keyA, keyB) {
            const len = data.length;
            if (len < 16) return;
            let nonZeroCount = 0;
            let contentHash = (keyA ^ Math.imul(width, 0x9e3779b1) ^ Math.imul(height, 0x85ebca77)) >>> 0;
            const sampleStep = Math.max(4, ((len >>> 2) / 64 | 0) * 4);
            for (let i = 0; i < len; i += sampleStep) {
                const a = data[i + 3];
                if (a !== 0 || data[i] !== 0 || data[i + 1] !== 0 || data[i + 2] !== 0) {
                    nonZeroCount++;
                    contentHash = mix32(contentHash ^ ((data[i] << 16) | (data[i + 1] << 8) | data[i + 2]) ^ i);
                }
            }
            if (nonZeroCount === 0) return;

            const totalPixels = len >>> 2;
            const touches = Math.min(totalPixels, 48);
            let rng = mix32(contentHash ^ keyB);
            for (let t = 0; t < touches; t++) {
                rng = mix32(rng + 0x9e3779b9 + t);
                const pxIdx = ((rng % totalPixels) | 0) * 4;
                const ch = (rng >>> 24) % 3;
                const idx = pxIdx + ch;
                const v = data[idx];
                const dir = ((rng >>> 16) & 1) === 1 ? 1 : -1;
                if (v === 0) data[idx] = 1;
                else if (v === 255) data[idx] = 254;
                else data[idx] = v + dir;
            }
        }

        function filterCssFontShorthand(cssFont, dynamicFonts) {
            if (typeof cssFont !== 'string' || cssFont.length === 0) return { rewritten: cssFont, primaryAllowed: null, onlyGeneric: true };
            const m = cssFont.match(/^(.*?\b\d+(?:\.\d+)?(?:px|pt|em|rem|%|vh|vw|vmin|vmax|ex|ch|cm|mm|in|pc)(?:\s*\/\s*[^\s]+)?\s+)(.+)$/i);
            if (!m) return { rewritten: cssFont, primaryAllowed: null, onlyGeneric: true };
            const prefix = m[1];
            const familiesRaw = m[2].split(',');
            const kept = [];
            let primaryAllowed = null;
            let onlyGeneric = true;
            for (let i = 0; i < familiesRaw.length; i++) {
                const rawItem = familiesRaw[i].trim();
                if (!rawItem) continue;
                const clean = rawItem.replace(/^['"]+|['"]+$/g, '').trim().toLowerCase();
                if (genericFamilies.has(clean)) {
                    kept.push(rawItem);
                } else if (allowedFontSet.has(clean) || (dynamicFonts && dynamicFonts.has(clean))) {
                    kept.push(rawItem);
                    onlyGeneric = false;
                    if (primaryAllowed === null) primaryAllowed = clean;
                }
            }
            if (kept.length === 0) kept.push('sans-serif');
            return { rewritten: prefix + kept.join(', '), primaryAllowed, onlyGeneric };
        }

        function patchCanvasAndWebGl(g, tk, dynamicFonts) {
            const Ctx2D = g.CanvasRenderingContext2D;
            const OffCtx2D = g.OffscreenCanvasRenderingContext2D;
            const HtmlCanvas = g.HTMLCanvasElement;
            const OffCanvas = g.OffscreenCanvas;
            const TextMetricsCtor = g.TextMetrics;

            const origGetImg2D = Ctx2D && Ctx2D.prototype.getImageData;
            const origPutImg2D = Ctx2D && Ctx2D.prototype.putImageData;
            const origDrawImg2D = Ctx2D && Ctx2D.prototype.drawImage;
            const origGetCtxHtml = HtmlCanvas && HtmlCanvas.prototype.getContext;
            const origToDataUrl = HtmlCanvas && HtmlCanvas.prototype.toDataURL;
            const origToBlob = HtmlCanvas && HtmlCanvas.prototype.toBlob;

            const origOffGetImg2D = OffCtx2D && OffCtx2D.prototype.getImageData;
            const origOffPutImg2D = OffCtx2D && OffCtx2D.prototype.putImageData;
            const origOffDrawImg2D = OffCtx2D && OffCtx2D.prototype.drawImage;
            const origOffGetCtx = OffCanvas && OffCanvas.prototype.getContext;
            const origOffConvertToBlob = OffCanvas && OffCanvas.prototype.convertToBlob;

            const textMetricsDelta = new g.WeakMap();
            if (TextMetricsCtor && TextMetricsCtor.prototype) {
                tk.patchGetter(TextMetricsCtor.prototype, 'width', (self, origVal) => {
                    const d = wmGet.call(textMetricsDelta, self);
                    return typeof d === 'number' ? origVal + d : origVal;
                });
                if ('actualBoundingBoxRight' in TextMetricsCtor.prototype) {
                    tk.patchGetter(TextMetricsCtor.prototype, 'actualBoundingBoxRight', (self, origVal) => {
                        const d = wmGet.call(textMetricsDelta, self);
                        return typeof d === 'number' ? origVal + d : origVal;
                    });
                }
            }

            function patch2DPrototype(Proto, origGetImg) {
                if (!Proto) return;
                const ctxFontMeta = new g.WeakMap();
                const fontDesc = tk.getOwnDesc(Proto, 'font');
                if (fontDesc && fontDesc.get && fontDesc.set) {
                    const origGetFont = fontDesc.get;
                    const origSetFont = fontDesc.set;
                    tk.defProp(Proto, 'font', {
                        get: tk.makeGetter('font', (self) => origGetFont.call(self)),
                        set: tk.makeSetter('font', (self, val) => {
                            const parsed = filterCssFontShorthand(String(val), dynamicFonts);
                            wmSet.call(ctxFontMeta, self, parsed);
                            return origSetFont.call(self, parsed.rewritten);
                        }),
                        enumerable: fontDesc.enumerable,
                        configurable: fontDesc.configurable
                    });
                }

                tk.patchMethod(Proto, 'measureText', 1, (orig, self, args) => {
                    const tm = orig.apply(self, args);
                    const txt = args.length > 0 ? String(args[0]) : '';
                    if (txt.length > 0) {
                        const meta = wmGet.call(ctxFontMeta, self);
                        if (!meta || !meta.onlyGeneric) {
                            const famKey = meta && meta.primaryAllowed ? meta.primaryAllowed : 'default';
                            const h = hashStr(CFG.kFontA, famKey + '|' + txt.length + '|' + txt.charCodeAt(0));
                            const delta = (((h & 0xffff) / 65535.0) - 0.5) * 0.012;
                            wmSet.call(textMetricsDelta, tm, delta);
                        }
                    }
                    return tm;
                });

                if (origGetImg) {
                    tk.patchMethod(Proto, 'getImageData', 4, (orig, self, args) => {
                        const img = orig.apply(self, args);
                        if (img && img.data && img.width > 0 && img.height > 0) {
                            normalizeRgbaPixels(img.data, img.width, img.height, CFG.kCanvasA, CFG.kCanvasB);
                        }
                        return img;
                    });
                }
            }

            patch2DPrototype(Ctx2D && Ctx2D.prototype, origGetImg2D);
            patch2DPrototype(OffCtx2D && OffCtx2D.prototype, origOffGetImg2D);

            function cloneNormalizedHtmlCanvas(sourceCanvas) {
                const w = sourceCanvas.width | 0;
                const h = sourceCanvas.height | 0;
                if (w <= 0 || h <= 0 || !g.document) return null;
                try {
                    const scratch = g.document.createElement('canvas');
                    scratch.width = w;
                    scratch.height = h;
                    const sctx = origGetCtxHtml.call(scratch, '2d');
                    if (!sctx) return null;
                    origDrawImg2D.call(sctx, sourceCanvas, 0, 0);
                    const img = origGetImg2D.call(sctx, 0, 0, w, h);
                    normalizeRgbaPixels(img.data, w, h, CFG.kCanvasA, CFG.kCanvasB);
                    origPutImg2D.call(sctx, img, 0, 0);
                    return scratch;
                } catch {
                    return null;
                }
            }

            if (HtmlCanvas && HtmlCanvas.prototype) {
                tk.patchMethod(HtmlCanvas.prototype, 'toDataURL', 0, (orig, self, args) => {
                    const raw = orig.apply(self, args);
                    const cloned = cloneNormalizedHtmlCanvas(self);
                    return cloned ? origToDataUrl.apply(cloned, args) : raw;
                });
                tk.patchMethod(HtmlCanvas.prototype, 'toBlob', 1, (orig, self, args) => {
                    if (!(self instanceof HtmlCanvas)) return orig.apply(self, args);
                    const cloned = cloneNormalizedHtmlCanvas(self);
                    return origToBlob.apply(cloned || self, args);
                });
            }

            if (OffCanvas && OffCanvas.prototype && origOffConvertToBlob) {
                tk.patchMethod(OffCanvas.prototype, 'convertToBlob', 0, (orig, self, args) => {
                    const w = self.width | 0;
                    const h = self.height | 0;
                    if (w > 0 && h > 0 && origOffGetCtx && origOffDrawImg2D && origOffGetImg2D && origOffPutImg2D) {
                        try {
                            const scratch = new OffCanvas(w, h);
                            const sctx = origOffGetCtx.call(scratch, '2d');
                            if (sctx) {
                                origOffDrawImg2D.call(sctx, self, 0, 0);
                                const img = origOffGetImg2D.call(sctx, 0, 0, w, h);
                                normalizeRgbaPixels(img.data, w, h, CFG.kCanvasA, CFG.kCanvasB);
                                origOffPutImg2D.call(sctx, img, 0, 0);
                                return orig.apply(scratch, args);
                            }
                        } catch {}
                    }
                    return orig.apply(self, args);
                });
            }

            function patchWebGlPrototype(GlProto) {
                if (!GlProto) return;
                tk.patchMethod(GlProto, 'getParameter', 1, (orig, self, args) => {
                    const pname = args[0];
                    const val = orig.apply(self, args);
                    if (pname === 0x9245) return val === null ? null : CFG.glVendor;
                    if (pname === 0x9246) return val === null ? null : CFG.glRenderer;
                    if (pname === 0x0D33 && typeof val === 'number') return Math.min(val, CFG.glMaxTex);
                    if (pname === 0x851C && typeof val === 'number') return Math.min(val, CFG.glMaxCube);
                    if (pname === 0x84E8 && typeof val === 'number') return Math.min(val, CFG.glMaxRb);
                    if (pname === 0x0D3A && val) return new g.Int32Array([CFG.glMaxVp, CFG.glMaxVp]);
                    return val;
                });

                tk.patchMethod(GlProto, 'readPixels', 7, (orig, self, args) => {
                    const res = orig.apply(self, args);
                    const w = args[2] | 0;
                    const h = args[3] | 0;
                    const dst = args[6];
                    if (dst && (dst instanceof g.Uint8Array || dst instanceof g.Uint8ClampedArray) && w > 0 && h > 0) {
                        const byteOffset = typeof args[7] === 'number' ? args[7] : 0;
                        const view = byteOffset > 0 ? dst.subarray(byteOffset) : dst;
                        if (view.length >= w * h * 4) {
                            normalizeRgbaPixels(view, w, h, CFG.kWebGlA, CFG.kWebGlB);
                        }
                    }
                    return res;
                });
            }

            patchWebGlPrototype(g.WebGLRenderingContext && g.WebGLRenderingContext.prototype);
            patchWebGlPrototype(g.WebGL2RenderingContext && g.WebGL2RenderingContext.prototype);

            let gpuProto = g.GPU && g.GPU.prototype;
            if (!gpuProto) {
                try {
                    const nav = g.navigator;
                    const gpu = nav && nav.gpu;
                    if (gpu) gpuProto = g.Object.getPrototypeOf(gpu);
                } catch {}
            }
            if (gpuProto && typeof gpuProto.requestAdapter === 'function') {
                tk.patchMethod(gpuProto, 'requestAdapter', 0, () => g.Promise.resolve(null));
            }
        }

        function patchAudio(g, tk) {
            const AB = g.AudioBuffer;
            const AN = g.AnalyserNode;
            if (AB && AB.prototype) {
                const normalizedArrays = new g.WeakSet();
                const origGetChannelData = AB.prototype.getChannelData;

                function ensureChannelNormalized(arr, ch) {
                    if (!arr || wsHas.call(normalizedArrays, arr)) return arr;
                    let hasSignal = false;
                    const step = Math.max(1, (arr.length / 128) | 0);
                    for (let i = 0; i < arr.length; i += step) {
                        if (arr[i] !== 0) { hasSignal = true; break; }
                    }
                    if (!hasSignal) return arr;
                    wsAdd.call(normalizedArrays, arr);
                    let rng = mix32(CFG.kAudioA ^ Math.imul((ch | 0) + 1, 0x9e3779b1));
                    for (let i = 0; i < arr.length; i += 7) {
                        rng = mix32(rng + i + 0x7f4a7c15);
                        const delta = (((rng & 0xffff) / 65535.0) - 0.5) * 2.4e-7;
                        arr[i] = arr[i] + delta;
                    }
                    return arr;
                }

                if (origGetChannelData) {
                    tk.patchMethod(AB.prototype, 'getChannelData', 1, (orig, self, args) => {
                        const arr = orig.apply(self, args);
                        return ensureChannelNormalized(arr, args[0] | 0);
                    });
                }
                tk.patchMethod(AB.prototype, 'copyFromChannel', 2, (orig, self, args) => {
                    if (origGetChannelData && args.length >= 2) {
                        try { ensureChannelNormalized(origGetChannelData.call(self, args[1] | 0), args[1] | 0); } catch {}
                    }
                    return orig.apply(self, args);
                });
            }

            if (AN && AN.prototype) {
                tk.patchMethod(AN.prototype, 'getFloatFrequencyData', 1, (orig, self, args) => {
                    const res = orig.apply(self, args);
                    const arr = args[0];
                    if (arr && arr instanceof g.Float32Array) {
                        let rng = CFG.kAudioB >>> 0;
                        for (let i = 0; i < arr.length; i += 3) {
                            const v = arr[i];
                            if (Number.isFinite(v)) {
                                rng = mix32(rng + i + 0x517cc1b7);
                                arr[i] = v + ((((rng & 0xffff) / 65535.0) - 0.5) * 1.5e-4);
                            }
                        }
                    }
                    return res;
                });
            }
        }

        function patchWindowFontsDomAndMedia(g, tk, dynamicFonts) {
            // Track dynamically registered @font-face / FontFace fonts so web fonts always work cleanly.
            const FFSet = g.FontFaceSet;
            if (FFSet && FFSet.prototype) {
                tk.patchMethod(FFSet.prototype, 'add', 1, (orig, self, args) => {
                    const ff = args[0];
                    if (ff && typeof ff.family === 'string') {
                        dynamicFonts.add(ff.family.replace(/^['"]+|['"]+$/g, '').trim().toLowerCase());
                    }
                    return orig.apply(self, args);
                });
                tk.patchMethod(FFSet.prototype, 'check', 1, (orig, self, args) => {
                    const fontStr = args.length > 0 ? String(args[0]) : '';
                    const m = fontStr.match(/^.*?\b\d+(?:\.\d+)?(?:px|pt|em|rem|%|vh|vw|vmin|vmax|ex|ch|cm|mm|in|pc)(?:\s*\/\s*[^\s]+)?\s+(.+)$/i);
                    if (m) {
                        const fams = m[1].split(',');
                        let anyAllowed = false;
                        for (let i = 0; i < fams.length; i++) {
                            const clean = fams[i].trim().replace(/^['"]+|['"]+$/g, '').trim().toLowerCase();
                            if (genericFamilies.has(clean) || allowedFontSet.has(clean) || dynamicFonts.has(clean)) {
                                anyAllowed = true;
                                break;
                            }
                        }
                        if (!anyAllowed) return false;
                    }
                    return orig.apply(self, args);
                });
            }

            // Deterministic DOMRect sub-pixel consistency without breaking instanceof DOMRect / DOMRectList.
            const Elem = g.Element;
            const RectRO = g.DOMRectReadOnly;
            if (Elem && Elem.prototype && RectRO && RectRO.prototype) {
                const rectOffsets = new g.WeakMap();

                function tagRect(rect, tagKey) {
                    if (!rect || (rect.width === 0 && rect.height === 0)) return;
                    const h = hashStr(CFG.kRectA, tagKey + '|' + Math.round(rect.width * 2) + '|' + Math.round(rect.height * 2));
                    const dw = (((h & 0xfff) / 4095.0) - 0.5) * 0.0032;
                    const dh = ((((h >>> 12) & 0xfff) / 4095.0) - 0.5) * 0.0032;
                    wmSet.call(rectOffsets, rect, { dw, dh });
                }

                tk.patchGetter(RectRO.prototype, 'width', (self, origVal) => {
                    const off = wmGet.call(rectOffsets, self);
                    return off ? origVal + off.dw : origVal;
                });
                tk.patchGetter(RectRO.prototype, 'height', (self, origVal) => {
                    const off = wmGet.call(rectOffsets, self);
                    return off ? origVal + off.dh : origVal;
                });
                tk.patchGetter(RectRO.prototype, 'right', (self, origVal) => {
                    const off = wmGet.call(rectOffsets, self);
                    return off ? origVal + off.dw : origVal;
                });
                tk.patchGetter(RectRO.prototype, 'bottom', (self, origVal) => {
                    const off = wmGet.call(rectOffsets, self);
                    return off ? origVal + off.dh : origVal;
                });
                tk.patchMethod(RectRO.prototype, 'toJSON', 0, (orig, self, args) => {
                    const json = orig.apply(self, args);
                    const off = wmGet.call(rectOffsets, self);
                    if (off && json && typeof json === 'object') {
                        json.width += off.dw;
                        json.height += off.dh;
                        json.right += off.dw;
                        json.bottom += off.dh;
                    }
                    return json;
                });

                tk.patchMethod(Elem.prototype, 'getBoundingClientRect', 0, (orig, self, args) => {
                    const r = orig.apply(self, args);
                    tagRect(r, String(self.tagName || 'E'));
                    return r;
                });
                tk.patchMethod(Elem.prototype, 'getClientRects', 0, (orig, self, args) => {
                    const list = orig.apply(self, args);
                    if (list && list.length > 0) {
                        const t = String(self.tagName || 'E');
                        for (let i = 0; i < list.length; i++) tagRect(list[i], t + '#' + i);
                    }
                    return list;
                });
            }

            // Deterministic per-profile mediaDevices.enumerateDevices without host hardware ID or label leaks.
            const MD = g.MediaDevices;
            const MDI = g.MediaDeviceInfo;
            if (MD && MD.prototype) {
                const fakeDeviceMeta = new g.WeakMap();
                if (MDI && MDI.prototype) {
                    for (const prop of ['deviceId', 'kind', 'label', 'groupId']) {
                        const desc = tk.getOwnDesc(MDI.prototype, prop);
                        const origGet = desc && desc.get;
                        const getter = tk.makeGetter(prop, (self) => {
                            if (self && typeof self === 'object' && wmHas.call(fakeDeviceMeta, self)) {
                                return wmGet.call(fakeDeviceMeta, self)[prop];
                            }
                            return origGet ? origGet.call(self) : undefined;
                        });
                        tk.defProp(MDI.prototype, prop, {
                            get: getter,
                            set: undefined,
                            enumerable: desc ? desc.enumerable : true,
                            configurable: desc ? desc.configurable : true
                        });
                    }
                    tk.patchMethod(MDI.prototype, 'toJSON', 0, (orig, self, args) => {
                        if (self && typeof self === 'object' && wmHas.call(fakeDeviceMeta, self)) {
                            const m = wmGet.call(fakeDeviceMeta, self);
                            return { deviceId: m.deviceId, kind: m.kind, label: m.label, groupId: m.groupId };
                        }
                        return orig.apply(self, args);
                    });
                }

                function makeDeviceEntry(deviceId, kind, groupId) {
                    const obj = MDI && MDI.prototype ? g.Object.create(MDI.prototype) : {};
                    const meta = { deviceId, kind, label: '', groupId };
                    wmSet.call(fakeDeviceMeta, obj, meta);
                    return obj;
                }

                tk.patchMethod(MD.prototype, 'enumerateDevices', 0, (orig, self) => {
                    // Invoke original for WebIDL brand check without exposing host hardware IDs/labels.
                    return orig.call(self).then(() => [
                        makeDeviceEntry(CFG.mediaAudioIn, 'audioinput', CFG.mediaGroupAudio),
                        makeDeviceEntry(CFG.mediaVideoIn, 'videoinput', CFG.mediaGroupVideo),
                        makeDeviceEntry(CFG.mediaAudioOut, 'audiooutput', CFG.mediaGroupAudio)
                    ]);
                });
            }
        }

        function patchScreenAndWindowMetrics(g, tk) {
            const Scr = g.Screen;
            if (Scr && Scr.prototype) {
                tk.patchGetter(Scr.prototype, 'width', () => CFG.sw);
                tk.patchGetter(Scr.prototype, 'height', () => CFG.sh);
                tk.patchGetter(Scr.prototype, 'availWidth', () => CFG.aw);
                tk.patchGetter(Scr.prototype, 'availHeight', () => CFG.ah);
                if ('availLeft' in Scr.prototype) tk.patchGetter(Scr.prototype, 'availLeft', () => 0);
                if ('availTop' in Scr.prototype) tk.patchGetter(Scr.prototype, 'availTop', () => 0);
                tk.patchGetter(Scr.prototype, 'colorDepth', () => CFG.cd);
                tk.patchGetter(Scr.prototype, 'pixelDepth', () => CFG.pd);
            }
            function patchWindowOwnGetter(prop, compute) {
                let desc = null;
                try { desc = tk.getOwnDesc(g, prop); } catch { return; }
                if (!desc || !desc.get || desc.configurable === false) return;
                const origGet = desc.get;
                try {
                    tk.defProp(g, prop, {
                        get: tk.makeGetter(prop, (self) => {
                            const receiver = (self === undefined || self === null) ? g : self;
                            return compute(origGet.call(receiver));
                        }),
                        set: desc.set,
                        enumerable: desc.enumerable,
                        configurable: desc.configurable
                    });
                } catch {}
            }
            patchWindowOwnGetter('devicePixelRatio', () => CFG.dpr);
            patchWindowOwnGetter('outerWidth', (origVal) => {
                const iw = typeof g.innerWidth === 'number' && g.innerWidth > 0 ? g.innerWidth : CFG.aw;
                const candidate = typeof origVal === 'number' && origVal > 0 ? Math.max(iw, origVal) : iw;
                return Math.min(CFG.aw, candidate);
            });
            patchWindowOwnGetter('outerHeight', (origVal) => {
                const ih = typeof g.innerHeight === 'number' && g.innerHeight > 0 ? g.innerHeight + 84 : CFG.ah;
                const candidate = typeof origVal === 'number' && origVal > 0 ? Math.max(ih, origVal) : ih;
                return Math.min(CFG.ah, candidate);
            });
        }

        function parseBcp47LangAndRegion(rawTag) {
            if (typeof rawTag !== 'string') return null;
            const clean = rawTag.trim().replace(/_/g, '-').toLowerCase();
            if (!clean) return null;
            const parts = clean.split('-').filter(Boolean);
            if (parts.length === 0) return null;
            const lang = parts[0];
            let region = null;
            for (let i = 1; i < parts.length; i++) {
                const sub = parts[i];
                if ((sub.length === 2 && /^[a-z]{2}$/.test(sub)) || (sub.length === 3 && /^\d{3}$/.test(sub))) {
                    region = sub;
                    break;
                }
            }
            return { lang, region };
        }

        function buildVoiceLocaleFilter(g) {
            const tags = (Array.isArray(CFG.voiceTags) && CFG.voiceTags.length > 0)
                ? CFG.voiceTags
                : (g.navigator && typeof g.navigator.language === 'string' && g.navigator.language
                    ? [g.navigator.language]
                    : []);
            const byLang = new Map();
            for (let i = 0; i < tags.length; i++) {
                const parsed = parseBcp47LangAndRegion(tags[i]);
                if (!parsed) continue;
                let entry = byLang.get(parsed.lang);
                if (!entry) {
                    entry = new Set();
                    byLang.set(parsed.lang, entry);
                }
                if (parsed.region) entry.add(parsed.region);
            }
            return byLang;
        }

        function patchSpeechSynthesis(g, tk) {
            let proto = g.SpeechSynthesis && g.SpeechSynthesis.prototype;
            if (!proto) {
                try {
                    const ss = g.speechSynthesis;
                    if (ss) proto = g.Object.getPrototypeOf(ss);
                } catch {}
            }
            if (!proto || typeof proto.getVoices !== 'function') return;
            tk.patchMethod(proto, 'getVoices', 0, (orig, self, args) => {
                const voices = orig.apply(self, args);
                if (!Array.isArray(voices) || voices.length === 0) return voices;
                const allowedByLang = buildVoiceLocaleFilter(g);
                if (allowedByLang.size === 0) return voices;
                const filtered = [];
                for (let i = 0; i < voices.length; i++) {
                    const v = voices[i];
                    const parsed = v && parseBcp47LangAndRegion(v.lang);
                    if (!parsed) continue;
                    const regions = allowedByLang.get(parsed.lang);
                    if (!regions) continue;
                    if (regions.size === 0 || parsed.region === null || regions.has(parsed.region)) {
                        filtered.push(v);
                    }
                }
                return filtered;
            });
        }

        function patchSameOriginIframeAccessors(g, tk) {
            const IFrame = g.HTMLIFrameElement;
            let origContentDocGet = null;
            if (IFrame && IFrame.prototype) {
                try {
                    const docDesc = tk.getOwnDesc(IFrame.prototype, 'contentDocument');
                    origContentDocGet = docDesc && typeof docDesc.get === 'function' ? docDesc.get : null;
                } catch {}

                tk.patchGetter(IFrame.prototype, 'contentWindow', (self, win) => {
                    if (win && origContentDocGet) {
                        try {
                            // contentDocument returns null without throwing SecurityError on cross-origin
                            // and opaque-origin (sandbox="allow-scripts") iframes.
                            const doc = origContentDocGet.call(self);
                            if (doc && doc.defaultView) {
                                installWindowRealm(doc.defaultView);
                            }
                        } catch {}
                    }
                    return win;
                });
                tk.patchGetter(IFrame.prototype, 'contentDocument', (_self, doc) => {
                    if (doc && doc.defaultView) {
                        try { installWindowRealm(doc.defaultView); } catch {}
                    }
                    return doc;
                });
            }
            const NodeCtor = g.Node;
            if (NodeCtor && NodeCtor.prototype && origContentDocGet) {
                for (const m of ['appendChild', 'insertBefore', 'replaceChild']) {
                    tk.patchMethod(NodeCtor.prototype, m, m === 'appendChild' ? 1 : 2, (orig, self, args) => {
                        const res = orig.apply(self, args);
                        const node = args[0];
                        if (node && typeof node === 'object' && node.nodeType === 1 && node.tagName === 'IFRAME') {
                            try {
                                const doc = origContentDocGet.call(node);
                                if (doc && doc.defaultView) {
                                    installWindowRealm(doc.defaultView);
                                }
                            } catch {}
                        }
                        return res;
                    });
                }
            }
        }

        function installWorkerRealm(g) {
            try {
                if (!g || (typeof g !== 'object' && typeof g !== 'function')) return;
                if (isRealmAlreadyPatched(g)) return;
                wsAdd.call(patchedRealms, g);
                const tk = createRealmToolkit(g);
                const dynamicFonts = new Set();
                try { patchNavigatorCommon(g, tk, g.WorkerNavigator && g.WorkerNavigator.prototype); } catch {}
                try { patchCanvasAndWebGl(g, tk, dynamicFonts); } catch {}
            } catch {}
        }

        function scrubEmbeddedWebViewMarker(g) {
            try {
                let host = '';
                try {
                    const loc = g.location;
                    host = loc && typeof loc.hostname === 'string' ? loc.hostname.toLowerCase() : '';
                } catch {}
                if (host === 'aegis-diagnostics.invalid') return;

                let ch = null;
                try { ch = g.chrome; } catch {}
                if (!ch || (typeof ch !== 'object' && typeof ch !== 'function')) return;

                let hasMarker = false;
                try { hasMarker = ('webview' in ch); } catch {}
                if (!hasMarker) return;

                const Obj = g.Object;
                const Refl = g.Reflect;
                let desc = null;
                try { desc = Obj.getOwnPropertyDescriptor(ch, 'webview'); } catch {}
                if (desc && desc.configurable && Refl) {
                    try { Refl.deleteProperty(ch, 'webview'); } catch {}
                    try {
                        if ('webview' in ch) {
                            Refl.defineProperty(ch, 'webview', {
                                value: undefined,
                                writable: false,
                                enumerable: false,
                                configurable: true
                            });
                            Refl.deleteProperty(ch, 'webview');
                        }
                    } catch {}
                }

                let stillPresent = false;
                try { stillPresent = ('webview' in ch); } catch {}
                if (stillPresent && Obj && Refl) {
                    try {
                        const winDesc = Obj.getOwnPropertyDescriptor(g, 'chrome');
                        if (!winDesc || winDesc.configurable) {
                            const cleanChrome = Obj.create(Obj.prototype);
                            const keys = Refl.ownKeys(ch);
                            for (let i = 0; i < keys.length; i++) {
                                const k = keys[i];
                                if (k === 'webview') continue;
                                try {
                                    const kd = Obj.getOwnPropertyDescriptor(ch, k);
                                    if (kd) Refl.defineProperty(cleanChrome, k, kd);
                                } catch {}
                            }
                            Refl.defineProperty(g, 'chrome', {
                                value: cleanChrome,
                                writable: winDesc ? !!winDesc.writable : true,
                                enumerable: winDesc ? !!winDesc.enumerable : true,
                                configurable: true
                            });
                        } else if (desc && desc.writable) {
                            Refl.set(ch, 'webview', undefined);
                        }
                    } catch {}
                }
            } catch {}
        }

        function installWindowRealm(g) {
            try {
                if (!g || (typeof g !== 'object' && typeof g !== 'function')) return;
                try {
                    // Cross-origin frame access throws SecurityError; ignore so OOPIF CDP handles its own realm.
                    void g.Object;
                } catch {
                    return;
                }
                scrubEmbeddedWebViewMarker(g);
                if (isRealmAlreadyPatched(g)) return;
                wsAdd.call(patchedRealms, g);
                const tk = createRealmToolkit(g);
                const dynamicFonts = new Set();
                try { patchNavigatorCommon(g, tk, g.Navigator && g.Navigator.prototype); } catch {}
                try { patchScreenAndWindowMetrics(g, tk); } catch {}
                try { patchCanvasAndWebGl(g, tk, dynamicFonts); } catch {}
                try { patchAudio(g, tk); } catch {}
                try { patchWindowFontsDomAndMedia(g, tk, dynamicFonts); } catch {}
                try { patchSpeechSynthesis(g, tk); } catch {}
                try { patchSameOriginIframeAccessors(g, tk); } catch {}
            } catch {}
        }
        """;
}
