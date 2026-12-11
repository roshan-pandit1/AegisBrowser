namespace AegisBrowser.Core;

public sealed record ProxyBulkPreview(ProfileDefinition Profile, ProxyConfiguration? Configuration,
    ProfileOperationOutcome Outcome, string Message)
{
    public override string ToString() => $"Proxy preview for {Profile.Slug}: {Outcome}";
}

public enum ProxyBulkRowDisposition
{
    Ready,
    Unassigned,
    InvalidLine,
    ProfileBusyOrFailed
}

/// <summary>Parsed single non-empty line in a 1-to-1 bulk proxy list. Never exposes secrets in ToString.</summary>
public sealed class ProxyBulkLineEntry
{
    public ProxyBulkLineEntry(int lineNumber, bool isValid, ProxyQuickPasteResult? parsed, string error)
    {
        LineNumber = lineNumber;
        IsValid = isValid;
        Parsed = parsed;
        Error = error ?? "";
    }

    public int LineNumber { get; }
    public bool IsValid { get; }
    public ProxyQuickPasteResult? Parsed { get; }
    public string Error { get; }

    public override string ToString() =>
        IsValid && Parsed is not null
            ? $"Line {LineNumber}: {Parsed.Protocol} {FormatHostPort(Parsed.Host, Parsed.Port)} (auth={(Parsed.Credentials is not null ? "present" : "none")})"
            : $"Line {LineNumber}: Invalid ({Error})";

    internal static string FormatHostPort(string host, int port) =>
        host.Contains(':') ? $"[{host}]:{port}" : $"{host}:{port}";
}

/// <summary>Live 1-to-1 preview row mapping a target profile to its parsed proxy line without exposing credentials.</summary>
public sealed class ProxyBulkProfileMapping
{
    public ProxyBulkProfileMapping(
        ProfileDefinition profile,
        ProxyBulkPreview? profilePreview,
        ProxyBulkLineEntry? line,
        ProxyBulkRowDisposition disposition,
        string modeDisplay,
        string endpointDisplay,
        string authDisplay,
        string statusDisplay)
    {
        Profile = profile;
        ProfilePreview = profilePreview;
        Line = line;
        Disposition = disposition;
        ModeDisplay = modeDisplay;
        EndpointDisplay = endpointDisplay;
        AuthDisplay = authDisplay;
        StatusDisplay = statusDisplay;
    }

    public ProfileDefinition Profile { get; }
    public ProxyBulkPreview? ProfilePreview { get; }
    public ProxyBulkLineEntry? Line { get; }
    public ProxyBulkRowDisposition Disposition { get; }
    public string ModeDisplay { get; }
    public string EndpointDisplay { get; }
    public string AuthDisplay { get; }
    public string StatusDisplay { get; }

    public override string ToString() =>
        $"{Profile.Slug} -> {ModeDisplay} {EndpointDisplay} (auth: {AuthDisplay}) [{StatusDisplay}]";
}

/// <summary>Validated 1-to-1 assignment plan pairing non-empty proxy lines to selected profiles.</summary>
public sealed class ProxyBulkListPlan
{
    public ProxyBulkListPlan(
        IReadOnlyList<ProfileDefinition> profiles,
        IReadOnlyList<ProxyBulkLineEntry> lines,
        IReadOnlyList<ProxyBulkProfileMapping> mappings,
        string summaryMessage)
    {
        Profiles = profiles;
        Lines = lines;
        Mappings = mappings;
        SummaryMessage = summaryMessage;
        InvalidLineCount = lines.Count(l => !l.IsValid);
        ExtraLineCount = Math.Max(0, lines.Count - profiles.Count);
        UnassignedProfileCount = Math.Max(0, profiles.Count - lines.Count);
    }

    public IReadOnlyList<ProfileDefinition> Profiles { get; }
    public IReadOnlyList<ProxyBulkLineEntry> Lines { get; }
    public IReadOnlyList<ProxyBulkProfileMapping> Mappings { get; }
    public int InvalidLineCount { get; }
    public int ExtraLineCount { get; }
    public int UnassignedProfileCount { get; }
    public bool HasCountMismatch => Lines.Count != Profiles.Count;
    public bool HasErrors => Lines.Count == 0 || InvalidLineCount > 0;
    public string SummaryMessage { get; }

    public override string ToString() => SummaryMessage;
}

/// <summary>Applies shared or 1-to-1 proxy configurations independently across selected profiles.</summary>
public sealed class ProxyBulkDrafts
{
    private readonly IProxyConfigurationEditor editor;
    private readonly string? activeProfileSlug;
    private readonly IProxyConfigurationEditor? activeProfileEditor;
    private readonly Action<ProfileDefinition, ProxyConfiguration>? onActiveProfileApplied;

    public ProxyBulkDrafts(
        IProxyConfigurationEditor editor,
        string? activeProfileSlug = null,
        IProxyConfigurationEditor? activeProfileEditor = null,
        Action<ProfileDefinition, ProxyConfiguration>? onActiveProfileApplied = null)
    {
        ArgumentNullException.ThrowIfNull(editor);
        this.editor = editor;
        this.activeProfileSlug = activeProfileSlug;
        this.activeProfileEditor = activeProfileEditor;
        this.onActiveProfileApplied = onActiveProfileApplied;
    }

    private bool IsHeldActiveProfile(ProfileDefinition profile) =>
        activeProfileEditor is not null &&
        !string.IsNullOrEmpty(activeProfileSlug) &&
        string.Equals(profile.Slug, activeProfileSlug, StringComparison.OrdinalIgnoreCase);

    private IProxyConfigurationEditor EditorFor(ProfileDefinition profile) =>
        IsHeldActiveProfile(profile) ? activeProfileEditor! : editor;

    public IReadOnlyList<ProxyBulkPreview> Preview(IReadOnlyList<ProfileDefinition> profiles, CancellationToken cancellation)
    {
        ValidateProfiles(profiles);
        var results = new List<ProxyBulkPreview>(profiles.Count);
        foreach (var profile in profiles)
        {
            if (cancellation.IsCancellationRequested)
            {
                results.Add(new(profile, null, ProfileOperationOutcome.Canceled, "Not previewed."));
                continue;
            }
            try
            {
                var targetEditor = EditorFor(profile);
                var current = targetEditor.Load(profile);
                var message = IsHeldActiveProfile(profile)
                    ? (current?.Settings.AuthenticationRequired == true
                        ? "Active window (held lease); contains credentials."
                        : "Ready (active window — applies live).")
                    : (current?.Settings.AuthenticationRequired == true
                        ? "Contains credentials; edit individually."
                        : "Ready.");
                results.Add(new(profile, current, ProfileOperationOutcome.Succeeded, message));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
                results.Add(new(profile, null, ProfileOperationOutcome.Failed, ex.Message));
            }
        }
        return results;
    }

    public static ProxyBulkListPlan BuildOneToOnePlan(
        IReadOnlyList<ProfileDefinition> profiles,
        string? rawMultilineInput,
        IReadOnlyList<ProxyBulkPreview>? previews = null)
    {
        ValidateProfiles(profiles);

        var rawLines = string.IsNullOrWhiteSpace(rawMultilineInput)
            ? []
            : rawMultilineInput
                .Split(["\r\n", "\n", "\r"], StringSplitOptions.None)
                .Select(line => line.Trim())
                .Where(line => line.Length > 0)
                .ToArray();

        var parsedLines = new List<ProxyBulkLineEntry>(rawLines.Length);
        for (var i = 0; i < rawLines.Length; i++)
        {
            var ok = ProxyQuickPaste.TryParse(rawLines[i], out var parsed, out var error);
            parsedLines.Add(new ProxyBulkLineEntry(i + 1, ok && parsed is not null, parsed, error));
        }

        var previewByProfileId = previews?.ToDictionary(p => p.Profile.Id);
        var mappings = new List<ProxyBulkProfileMapping>(profiles.Count);
        for (var i = 0; i < profiles.Count; i++)
        {
            var profile = profiles[i];
            ProxyBulkPreview? profilePreview = null;
            previewByProfileId?.TryGetValue(profile.Id, out profilePreview);

            if (i >= parsedLines.Count)
            {
                var unassignedStatus = profilePreview is { Outcome: not ProfileOperationOutcome.Succeeded }
                    ? $"Skipped ({profilePreview.Message})"
                    : "No proxy line (will remain unchanged)";
                mappings.Add(new ProxyBulkProfileMapping(
                    profile,
                    profilePreview,
                    null,
                    ProxyBulkRowDisposition.Unassigned,
                    "\u2014",
                    "\u2014",
                    "\u2014",
                    unassignedStatus));
                continue;
            }

            var line = parsedLines[i];
            if (!line.IsValid || line.Parsed is null)
            {
                mappings.Add(new ProxyBulkProfileMapping(
                    profile,
                    profilePreview,
                    line,
                    ProxyBulkRowDisposition.InvalidLine,
                    "Invalid",
                    "\u2014",
                    "\u2014",
                    $"Line {line.LineNumber}: {line.Error}"));
                continue;
            }

            var protoText = ProtocolDisplayName(line.Parsed.Protocol);
            var endpointText = ProxyBulkLineEntry.FormatHostPort(line.Parsed.Host, line.Parsed.Port);
            var authText = line.Parsed.Credentials is not null ? "Present" : "None";

            if (profilePreview is { Outcome: not ProfileOperationOutcome.Succeeded })
            {
                mappings.Add(new ProxyBulkProfileMapping(
                    profile,
                    profilePreview,
                    line,
                    ProxyBulkRowDisposition.ProfileBusyOrFailed,
                    protoText,
                    endpointText,
                    authText,
                    $"Skipped: {profilePreview.Message}"));
                continue;
            }

            var readyDetail = profilePreview?.Configuration?.Settings.AuthenticationRequired == true
                ? (line.Parsed.Credentials is not null ? "Ready (replaces saved DPAPI credentials)" : "Ready (clears saved DPAPI credentials)")
                : (profilePreview?.Message.Contains("applies live", StringComparison.OrdinalIgnoreCase) == true
                    ? "Ready (applies live)"
                    : "Ready");
            mappings.Add(new ProxyBulkProfileMapping(
                profile,
                profilePreview,
                line,
                ProxyBulkRowDisposition.Ready,
                protoText,
                endpointText,
                authText,
                readyDetail));
        }

        var invalidCount = parsedLines.Count(l => !l.IsValid);
        string summary;
        if (parsedLines.Count == 0)
        {
            summary = $"Paste one proxy per line ({profiles.Count} profile(s) selected).";
        }
        else if (invalidCount > 0)
        {
            summary = $"Error: {invalidCount} proxy line(s) failed validation. Fix invalid lines before applying.";
        }
        else if (parsedLines.Count < profiles.Count)
        {
            var rem = profiles.Count - parsedLines.Count;
            summary = $"Warning: {parsedLines.Count} proxy line(s) for {profiles.Count} selected profiles \u2014 applying assigns the first {parsedLines.Count} profile(s) and leaves {rem} unchanged.";
        }
        else if (parsedLines.Count > profiles.Count)
        {
            var extra = parsedLines.Count - profiles.Count;
            summary = $"Warning: {parsedLines.Count} proxy lines for {profiles.Count} selected profiles \u2014 {extra} extra line(s) exceed selection and will be ignored.";
        }
        else
        {
            summary = $"Matched {parsedLines.Count} proxy line(s) 1-to-1 across {profiles.Count} selected profile(s).";
        }

        return new ProxyBulkListPlan(profiles, parsedLines, mappings, summary);
    }

    public IReadOnlyList<ProfileOperationResult> Apply(IReadOnlyList<ProxyBulkPreview> previews, ProxyDraft draft,
        CancellationToken cancellation, IProgress<ProfileOperationProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(previews);
        ValidateProfiles(previews.Select(item => item?.Profile!).ToArray());
        ArgumentNullException.ThrowIfNull(draft);
        if (draft.AuthenticationRequired || draft.CredentialId is not null)
            throw new ArgumentException("Bulk proxy drafts cannot include or share credentials.");
        ProxyValidation.Validate(draft);
        var results = new List<ProfileOperationResult>(previews.Count);
        foreach (var preview in previews)
        {
            var profile = preview.Profile;
            if (cancellation.IsCancellationRequested || preview.Outcome == ProfileOperationOutcome.Canceled)
                results.Add(new(profile.Id, profile.Slug, ProfileOperationOutcome.Canceled, "Not started."));
            else if (preview.Outcome != ProfileOperationOutcome.Succeeded)
                results.Add(new(profile.Id, profile.Slug, ProfileOperationOutcome.Failed, preview.Message));
            else
            {
                try
                {
                    var targetEditor = EditorFor(profile);
                    var current = targetEditor.Load(profile);
                    if (current != preview.Configuration) throw new IOException("Proxy settings changed after preview; refresh and retry.");
                    if (current?.Settings.AuthenticationRequired == true)
                        throw new IOException("This profile has protected credentials. Edit it individually to avoid deleting or sharing them.");
                    var saved = targetEditor.Save(profile, draft, current?.Revision ?? 0, null);
                    if (IsHeldActiveProfile(profile))
                        onActiveProfileApplied?.Invoke(profile, saved.Configuration);
                    results.Add(new(profile.Id, profile.Slug, ProfileOperationOutcome.Succeeded,
                        saved.CleanupWarning ?? (draft.Protocol == ProxyProtocol.Direct
                            ? "Saved browser-default networking." : "Saved Standard application proxy \u2014 no OS kill switch.")));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
                { results.Add(new(profile.Id, profile.Slug, ProfileOperationOutcome.Failed, ex.Message)); }
            }
            progress?.Report(new(results.Count, previews.Count));
        }
        return results;
    }

    /// <summary>Applies one proxy across all selected profiles, storing a distinct DPAPI secret per profile when credentials are provided.</summary>
    public IReadOnlyList<ProfileOperationResult> ApplyShared(
        IReadOnlyList<ProxyBulkPreview> previews,
        ProxyDraft draft,
        ProxyCredentials? credentials,
        CancellationToken cancellation,
        IProgress<ProfileOperationProgress>? progress = null)
    {
        if (credentials is null)
            return Apply(previews, draft, cancellation, progress);

        ArgumentNullException.ThrowIfNull(previews);
        ValidateProfiles(previews.Select(item => item?.Profile!).ToArray());
        ArgumentNullException.ThrowIfNull(draft);
        if (draft.Protocol == ProxyProtocol.Direct)
            throw new ArgumentException("Direct mode cannot include proxy credentials.");

        ProxyValidation.ValidateCredentialsForProtocol(draft.Protocol, credentials);
        var templateDraft = draft with { AuthenticationRequired = true, CredentialId = null, RequireProxy = true };
        ProxyValidation.Validate(templateDraft with { CredentialId = Guid.NewGuid() });

        var results = new List<ProfileOperationResult>(previews.Count);
        foreach (var preview in previews)
        {
            var profile = preview.Profile;
            if (cancellation.IsCancellationRequested || preview.Outcome == ProfileOperationOutcome.Canceled)
            {
                results.Add(new(profile.Id, profile.Slug, ProfileOperationOutcome.Canceled, "Not started."));
            }
            else if (preview.Outcome != ProfileOperationOutcome.Succeeded)
            {
                results.Add(new(profile.Id, profile.Slug, ProfileOperationOutcome.Failed, preview.Message));
            }
            else
            {
                try
                {
                    var targetEditor = EditorFor(profile);
                    var current = targetEditor.Load(profile);
                    if (current != preview.Configuration)
                        throw new IOException("Proxy settings changed after preview; refresh and retry.");
                    var saved = targetEditor.Save(profile, templateDraft, current?.Revision ?? 0, credentials);
                    if (IsHeldActiveProfile(profile))
                        onActiveProfileApplied?.Invoke(profile, saved.Configuration);
                    results.Add(new(profile.Id, profile.Slug, ProfileOperationOutcome.Succeeded,
                        saved.CleanupWarning ?? "Saved Standard application proxy \u2014 no OS kill switch (DPAPI credentials stored)."));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
                {
                    results.Add(new(profile.Id, profile.Slug, ProfileOperationOutcome.Failed, ex.Message));
                }
            }
            progress?.Report(new(results.Count, previews.Count));
        }
        return results;
    }

    /// <summary>Applies a 1-to-1 proxy assignment plan, saving each profile's credentials individually via DPAPI.</summary>
    public IReadOnlyList<ProfileOperationResult> ApplyOneToOne(
        IReadOnlyList<ProxyBulkPreview> previews,
        ProxyBulkListPlan plan,
        string label = "",
        bool allowCountMismatch = false,
        CancellationToken cancellation = default,
        IProgress<ProfileOperationProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(previews);
        ArgumentNullException.ThrowIfNull(plan);
        var previewProfiles = previews.Select(item => item?.Profile!).ToArray();
        ValidateProfiles(previewProfiles);
        if (plan.Profiles.Count != previews.Count ||
            !plan.Profiles.Select(p => p.Id).SequenceEqual(previewProfiles.Select(p => p.Id)))
        {
            throw new ArgumentException("The 1-to-1 proxy plan does not match the previewed profile selection; refresh preview and retry.");
        }

        var normalizedLabel = (label ?? "").Trim();
        if (normalizedLabel.Length > 120 || normalizedLabel.Any(char.IsControl))
            throw new ArgumentException("Proxy label must be at most 120 characters without control characters.");

        if (plan.Lines.Count == 0)
            throw new ArgumentException("Paste at least one proxy line before applying.");

        if (plan.InvalidLineCount > 0)
        {
            var firstInvalid = plan.Lines.First(l => !l.IsValid);
            throw new ArgumentException($"Line {firstInvalid.LineNumber} is invalid: {firstInvalid.Error}");
        }

        if (plan.HasCountMismatch && !allowCountMismatch)
        {
            throw new ArgumentException(
                $"Proxy line count ({plan.Lines.Count}) does not match selected profile count ({previews.Count}). " +
                "Match the counts or confirm assigning the first N profiles.");
        }

        var results = new List<ProfileOperationResult>(previews.Count);
        for (var i = 0; i < previews.Count; i++)
        {
            var preview = previews[i];
            var profile = preview.Profile;

            if (cancellation.IsCancellationRequested || preview.Outcome == ProfileOperationOutcome.Canceled)
            {
                results.Add(new(profile.Id, profile.Slug, ProfileOperationOutcome.Canceled, "Not started."));
            }
            else if (i >= plan.Lines.Count)
            {
                results.Add(new(profile.Id, profile.Slug, ProfileOperationOutcome.Canceled, "Skipped (no proxy line assigned \u2014 unchanged)."));
            }
            else if (preview.Outcome != ProfileOperationOutcome.Succeeded)
            {
                results.Add(new(profile.Id, profile.Slug, ProfileOperationOutcome.Failed, preview.Message));
            }
            else
            {
                var parsed = plan.Lines[i].Parsed!;
                try
                {
                    var targetEditor = EditorFor(profile);
                    var current = targetEditor.Load(profile);
                    if (current != preview.Configuration)
                        throw new IOException("Proxy settings changed after preview; refresh and retry.");

                    var hasCreds = parsed.Credentials is not null;
                    var draft = new ProxyDraft(
                        parsed.Protocol,
                        parsed.Host,
                        parsed.Port,
                        hasCreds,
                        null,
                        normalizedLabel,
                        true);
                    var saved = targetEditor.Save(profile, draft, current?.Revision ?? 0, parsed.Credentials);
                    if (IsHeldActiveProfile(profile))
                        onActiveProfileApplied?.Invoke(profile, saved.Configuration);

                    var endpointSummary = $"{ProtocolDisplayName(parsed.Protocol)} {ProxyBulkLineEntry.FormatHostPort(parsed.Host, parsed.Port)}";
                    var authNote = hasCreds ? " (DPAPI credentials stored)" : "";
                    results.Add(new(
                        profile.Id,
                        profile.Slug,
                        ProfileOperationOutcome.Succeeded,
                        saved.CleanupWarning ?? $"Assigned {endpointSummary}{authNote} \u2014 Standard application proxy \u2014 no OS kill switch."));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
                {
                    results.Add(new(profile.Id, profile.Slug, ProfileOperationOutcome.Failed, ex.Message));
                }
            }

            progress?.Report(new(results.Count, previews.Count));
        }

        return results;
    }

    private static string ProtocolDisplayName(ProxyProtocol protocol) => protocol switch
    {
        ProxyProtocol.Http => "HTTP",
        ProxyProtocol.Https => "HTTPS",
        ProxyProtocol.Socks5 => "SOCKS5h",
        _ => "Direct"
    };

    private static void ValidateProfiles(IReadOnlyList<ProfileDefinition> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        if (profiles.Count is < 1 or > 1000 || profiles.Any(profile => profile is null || profile.Id == Guid.Empty) ||
            profiles.Select(profile => profile.Id).Distinct().Count() != profiles.Count)
            throw new ArgumentException("Select 1\u20131000 distinct registered profiles.");
        foreach (var profile in profiles)
            if (BrowserPolicy.ReadProfile(["--profile=" + profile.Slug]) != profile.Slug)
                throw new ArgumentException("Profile slugs must be canonical.");
    }
}
