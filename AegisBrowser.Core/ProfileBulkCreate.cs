using System.Globalization;

namespace AegisBrowser.Core;

public enum ProfileBulkCreateItemOutcome
{
    Created,
    Skipped,
    Failed,
    Canceled
}

/// <summary>Inputs for batch profile creation. Never exposes proxy credentials via ToString.</summary>
public sealed class ProfileBulkCreateRequest
{
    public ProfileBulkCreateRequest(
        string slugPrefix,
        int startNumber = 1,
        int count = 10,
        string? displayNamePrefix = null,
        bool webCompatibility = false,
        QaRegionalSettings? regionalQa = null,
        string? rawProxyList = null,
        bool generateUniqueDeviceProfiles = true)
    {
        SlugPrefix = slugPrefix ?? "";
        StartNumber = startNumber;
        Count = count;
        DisplayNamePrefix = displayNamePrefix ?? "";
        WebCompatibility = webCompatibility;
        RegionalQa = regionalQa ?? new QaRegionalSettings();
        RawProxyList = rawProxyList;
        GenerateUniqueDeviceProfiles = generateUniqueDeviceProfiles;
    }

    public string SlugPrefix { get; }
    public int StartNumber { get; }
    public int Count { get; }
    public string DisplayNamePrefix { get; }
    public bool WebCompatibility { get; }
    public QaRegionalSettings RegionalQa { get; }
    public string? RawProxyList { get; }
    public bool GenerateUniqueDeviceProfiles { get; }

    public override string ToString() =>
        $"BulkCreateRequest(prefix={SlugPrefix.Trim()}, start={StartNumber}, count={Count}, compat={WebCompatibility}, deviceProfiles={GenerateUniqueDeviceProfiles})";
}

/// <summary>Single generated row in a bulk profile creation preview. Redacts proxy credentials.</summary>
public sealed class ProfileBulkCreatePreviewRow
{
    public ProfileBulkCreatePreviewRow(
        int index,
        int sequenceNumber,
        string slug,
        string displayName,
        bool alreadyExists,
        ProxyBulkLineEntry? assignedProxyLine,
        string statusDisplay,
        string proxyDisplay)
    {
        Index = index;
        SequenceNumber = sequenceNumber;
        Slug = slug;
        DisplayName = displayName;
        AlreadyExists = alreadyExists;
        AssignedProxyLine = assignedProxyLine;
        StatusDisplay = statusDisplay;
        ProxyDisplay = proxyDisplay;
    }

    public int Index { get; }
    public int SequenceNumber { get; }
    public string Slug { get; }
    public string DisplayName { get; }
    public bool AlreadyExists { get; }
    public ProxyBulkLineEntry? AssignedProxyLine { get; }
    public string StatusDisplay { get; }
    public string ProxyDisplay { get; }

    public override string ToString() => $"{Slug} ({DisplayName}) -> {StatusDisplay} | {ProxyDisplay}";
}

/// <summary>Preview plan for bulk profile creation with existing-slug detection and optional 1-to-1 proxy mapping.</summary>
public sealed class ProfileBulkCreatePlan
{
    public ProfileBulkCreatePlan(
        IReadOnlyList<ProfileBulkCreatePreviewRow> rows,
        IReadOnlyList<ProxyBulkLineEntry> proxyLines,
        string? validationError,
        string summaryMessage,
        string proxySummaryMessage)
    {
        Rows = rows;
        ProxyLines = proxyLines;
        ValidationError = validationError;
        SummaryMessage = summaryMessage;
        ProxySummaryMessage = proxySummaryMessage;
        WillCreateCount = rows.Count(r => !r.AlreadyExists);
        ExistingSkipCount = rows.Count(r => r.AlreadyExists);
        InvalidProxyLineCount = proxyLines.Count(l => !l.IsValid);
    }

    public IReadOnlyList<ProfileBulkCreatePreviewRow> Rows { get; }
    public IReadOnlyList<ProxyBulkLineEntry> ProxyLines { get; }
    public string? ValidationError { get; }
    public string SummaryMessage { get; }
    public string ProxySummaryMessage { get; }
    public int WillCreateCount { get; }
    public int ExistingSkipCount { get; }
    public int ProxyLineCount => ProxyLines.Count;
    public int InvalidProxyLineCount { get; }
    public bool HasProxyInput => ProxyLines.Count > 0;
    public bool HasProxyCountMismatch => HasProxyInput && ProxyLines.Count != WillCreateCount;

    public override string ToString() => SummaryMessage;
}

public sealed record ProfileBulkCreateItemResult(
    string Slug,
    string DisplayName,
    ProfileBulkCreateItemOutcome Outcome,
    ProfileDefinition? CreatedProfile,
    string Message);

public sealed class ProfileBulkCreateSummary
{
    public ProfileBulkCreateSummary(
        IReadOnlyList<ProfileBulkCreateItemResult> results,
        IReadOnlyList<ProfileDefinition> createdProfiles)
    {
        Results = results;
        CreatedProfiles = createdProfiles;
        CreatedCount = results.Count(r => r.Outcome == ProfileBulkCreateItemOutcome.Created);
        SkippedCount = results.Count(r => r.Outcome == ProfileBulkCreateItemOutcome.Skipped);
        FailedCount = results.Count(r => r.Outcome == ProfileBulkCreateItemOutcome.Failed);
        CanceledCount = results.Count(r => r.Outcome == ProfileBulkCreateItemOutcome.Canceled);

        var parts = new List<string> { $"{CreatedCount} created" };
        if (SkippedCount > 0) parts.Add($"{SkippedCount} skipped (already existed)");
        if (FailedCount > 0) parts.Add($"{FailedCount} failed");
        if (CanceledCount > 0) parts.Add($"{CanceledCount} canceled");
        SummaryText = $"Bulk create complete: {string.Join(", ", parts)}.";
    }

    public IReadOnlyList<ProfileBulkCreateItemResult> Results { get; }
    public IReadOnlyList<ProfileDefinition> CreatedProfiles { get; }
    public int CreatedCount { get; }
    public int SkippedCount { get; }
    public int FailedCount { get; }
    public int CanceledCount { get; }
    public string SummaryText { get; }

    public override string ToString() => SummaryText;
}

/// <summary>Creates multiple configured profiles atomically per profile, skipping existing slugs and optionally assigning 1-to-1 DPAPI proxies.</summary>
public sealed class ProfileBulkCreateService
{
    public const int MinCount = 1;
    public const int MaxCount = 100;
    public const int MaxStartNumber = 999_999;

    private readonly string root;
    private readonly ProfileRepository repository;
    private readonly IProxyConfigurationEditor proxyEditor;

    public ProfileBulkCreateService(
        string root,
        ProfileRepository repository,
        IProxyConfigurationEditor proxyEditor)
    {
        if (string.IsNullOrWhiteSpace(root))
            throw new ArgumentException("A profile root is required.", nameof(root));
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(proxyEditor);
        this.root = Path.GetFullPath(root);
        this.repository = repository;
        this.proxyEditor = proxyEditor;
    }

    public ProfileBulkCreatePlan BuildPlan(ProfileBulkCreateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var proxyLines = ParseOptionalProxyLines(request.RawProxyList);
        var trimmedPrefix = request.SlugPrefix.Trim();

        if (trimmedPrefix.Length == 0)
        {
            return new ProfileBulkCreatePlan(
                [],
                proxyLines,
                "Enter a slug prefix (e.g. rs-).",
                "Enter a slug prefix to preview generated profiles.",
                BuildProxySummary([], 0));
        }

        if (trimmedPrefix.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
        {
            return new ProfileBulkCreatePlan(
                [],
                proxyLines,
                "Slug prefix can only contain ASCII letters, digits, hyphens (-), or underscores (_).",
                "Invalid slug prefix: use ASCII letters, digits, hyphens, or underscores.",
                BuildProxySummary(proxyLines, 0));
        }

        if (request.StartNumber is < 0 or > MaxStartNumber)
        {
            return new ProfileBulkCreatePlan(
                [],
                proxyLines,
                $"Start number must be between 0 and {MaxStartNumber}.",
                $"Start number must be between 0 and {MaxStartNumber}.",
                BuildProxySummary(proxyLines, 0));
        }

        if (request.Count is < MinCount or > MaxCount)
        {
            return new ProfileBulkCreatePlan(
                [],
                proxyLines,
                $"Count must be between {MinCount} and {MaxCount}.",
                $"Count must be between {MinCount} and {MaxCount}.",
                BuildProxySummary(proxyLines, 0));
        }

        string? validationError = null;
        try
        {
            request.RegionalQa.Validate();
        }
        catch (ArgumentException ex)
        {
            validationError = ex.Message;
        }

        var existingSlugs = DiscoverExistingSlugs();
        var normalizedPrefix = trimmedPrefix.ToLowerInvariant();
        var rawCandidates = new List<(int Index, int Number, string Slug, string DisplayName, bool Exists)>(request.Count);

        for (var i = 0; i < request.Count; i++)
        {
            var seq = checked(request.StartNumber + i);
            var numText = seq.ToString(CultureInfo.InvariantCulture);
            var candidateSlug = normalizedPrefix + numText;

            try
            {
                candidateSlug = BrowserPolicy.ReadProfile(["--profile=" + candidateSlug]);
            }
            catch (ArgumentException ex)
            {
                validationError ??= ex.Message;
            }

            var displayName = string.IsNullOrWhiteSpace(request.DisplayNamePrefix)
                ? candidateSlug
                : (request.DisplayNamePrefix.TrimStart() + numText).Trim();

            if (string.IsNullOrWhiteSpace(displayName) || displayName.Length > 120 || displayName.Any(char.IsControl))
                validationError ??= "Generated display names must be 1\u2013120 characters without control characters.";

            var exists = existingSlugs.Contains(candidateSlug);
            rawCandidates.Add((i + 1, seq, candidateSlug, displayName, exists));
        }

        var creatableCount = rawCandidates.Count(c => !c.Exists);
        var rows = new List<ProfileBulkCreatePreviewRow>(rawCandidates.Count);
        var nextProxyIdx = 0;

        foreach (var item in rawCandidates)
        {
            if (item.Exists)
            {
                rows.Add(new ProfileBulkCreatePreviewRow(
                    item.Index,
                    item.Number,
                    item.Slug,
                    item.DisplayName,
                    alreadyExists: true,
                    assignedProxyLine: null,
                    statusDisplay: "Exists \u2014 will skip",
                    proxyDisplay: "\u2014 (skipped)"));
                continue;
            }

            ProxyBulkLineEntry? assignedLine = null;
            if (proxyLines.Count > 0 && nextProxyIdx < proxyLines.Count)
            {
                assignedLine = proxyLines[nextProxyIdx];
                nextProxyIdx++;
            }

            string statusText = "New \u2014 will create";
            string proxyText;
            if (proxyLines.Count == 0)
            {
                proxyText = "Direct (no proxy)";
            }
            else if (assignedLine is null)
            {
                proxyText = "Direct (no proxy line)";
            }
            else if (!assignedLine.IsValid || assignedLine.Parsed is null)
            {
                statusText = $"Invalid proxy (Line {assignedLine.LineNumber}: {assignedLine.Error})";
                proxyText = "Invalid line";
            }
            else
            {
                var p = assignedLine.Parsed;
                var authLabel = p.Credentials is not null ? "auth: present" : "auth: none";
                proxyText = $"{ProtocolDisplayName(p.Protocol)} {ProxyBulkLineEntry.FormatHostPort(p.Host, p.Port)} ({authLabel})";
            }

            rows.Add(new ProfileBulkCreatePreviewRow(
                item.Index,
                item.Number,
                item.Slug,
                item.DisplayName,
                alreadyExists: false,
                assignedProxyLine: assignedLine,
                statusDisplay: statusText,
                proxyDisplay: proxyText));
        }

        var firstSlug = rows[0].Slug;
        var lastSlug = rows[^1].Slug;
        var rangeText = rows.Count == 1 ? firstSlug : $"{firstSlug} .. {lastSlug}";
        var existingCount = rows.Count - creatableCount;
        var summary = validationError is not null
            ? $"Validation issue: {validationError}"
            : existingCount > 0
                ? $"Preview ({rangeText}): {creatableCount} new profile(s) to create, {existingCount} existing profile(s) will be skipped."
                : $"Preview ({rangeText}): {creatableCount} new profile(s) ready to create.";

        var proxySummary = BuildProxySummary(proxyLines, creatableCount);
        return new ProfileBulkCreatePlan(rows, proxyLines, validationError, summary, proxySummary);
    }

    public ProfileBulkCreateSummary Execute(
        ProfileBulkCreateRequest request,
        bool allowProxyCountMismatch = false,
        CancellationToken cancellation = default,
        IProgress<ProfileOperationProgress>? progress = null)
    {
        var plan = BuildPlan(request);
        if (plan.ValidationError is { } err)
            throw new ArgumentException(err);

        if (plan.InvalidProxyLineCount > 0)
        {
            var bad = plan.ProxyLines.First(l => !l.IsValid);
            throw new ArgumentException($"Proxy line {bad.LineNumber} is invalid: {bad.Error}");
        }

        if (plan.HasProxyCountMismatch && !allowProxyCountMismatch)
        {
            throw new ArgumentException(
                $"Proxy line count ({plan.ProxyLineCount}) does not match the number of profiles being created ({plan.WillCreateCount}).");
        }

        var privacy = request.WebCompatibility
            ? new PrivacyConfiguration { Mode = PrivacyMode.WebCompatibility }.Effective()
            : null;
        var regional = HasAnyRegionalQa(request.RegionalQa) ? request.RegionalQa : null;
        var snapshot = new ProfileSettingsSnapshot(privacy, null, regional);

        var results = new List<ProfileBulkCreateItemResult>(plan.Rows.Count);
        var createdProfiles = new List<ProfileDefinition>(plan.WillCreateCount);

        for (var i = 0; i < plan.Rows.Count; i++)
        {
            var row = plan.Rows[i];
            if (cancellation.IsCancellationRequested)
            {
                results.Add(new(row.Slug, row.DisplayName, ProfileBulkCreateItemOutcome.Canceled, null, "Canceled before creation."));
                progress?.Report(new(results.Count, plan.Rows.Count));
                continue;
            }

            if (row.AlreadyExists || ProfileExistsNow(row.Slug))
            {
                results.Add(new(row.Slug, row.DisplayName, ProfileBulkCreateItemOutcome.Skipped, null, "Already exists \u2014 skipped without changes."));
                progress?.Report(new(results.Count, plan.Rows.Count));
                continue;
            }

            ProfileDefinition? created = null;
            try
            {
                var draft = new ProfileDraft(row.Slug, row.DisplayName, "", [], []);
                created = repository.CreateConfigured(
                    draft,
                    snapshot,
                    null,
                    enableDeviceFingerprint: request.GenerateUniqueDeviceProfiles);
                createdProfiles.Add(created);

                if (row.AssignedProxyLine?.Parsed is { } parsedProxy)
                {
                    var hasAuth = parsedProxy.Credentials is not null;
                    var proxyDraft = new ProxyDraft(
                        parsedProxy.Protocol,
                        parsedProxy.Host,
                        parsedProxy.Port,
                        hasAuth,
                        null,
                        "",
                        true);
                    _ = proxyEditor.Save(created, proxyDraft, expectedRevision: 0, replacement: parsedProxy.Credentials);
                    var endpointText = $"{ProtocolDisplayName(parsedProxy.Protocol)} {ProxyBulkLineEntry.FormatHostPort(parsedProxy.Host, parsedProxy.Port)}";
                    results.Add(new(
                        row.Slug,
                        row.DisplayName,
                        ProfileBulkCreateItemOutcome.Created,
                        created,
                        $"Created with {endpointText}{(hasAuth ? " (DPAPI credentials stored)" : "")}."));
                }
                else
                {
                    results.Add(new(
                        row.Slug,
                        row.DisplayName,
                        ProfileBulkCreateItemOutcome.Created,
                        created,
                        "Created."));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
                var msg = created is not null
                    ? "Profile created, but proxy assignment failed: " + ex.Message
                    : ex.Message;
                results.Add(new(row.Slug, row.DisplayName, ProfileBulkCreateItemOutcome.Failed, created, msg));
            }

            progress?.Report(new(results.Count, plan.Rows.Count));
        }

        return new ProfileBulkCreateSummary(results, createdProfiles);
    }

    private HashSet<string> DiscoverExistingSlugs()
    {
        var slugs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "default" };
        if (Directory.Exists(root))
        {
            foreach (var catalogSlug in new ProfileCatalog(root).List())
                slugs.Add(catalogSlug);
            foreach (var defined in repository.List())
                slugs.Add(defined.Slug);
        }
        return slugs;
    }

    private bool ProfileExistsNow(string slug) =>
        string.Equals(slug, "default", StringComparison.OrdinalIgnoreCase) ||
        Directory.Exists(BrowserPolicy.ProfilePath(root, slug)) ||
        repository.GetBySlug(slug) is not null;

    public static bool HasAnyRegionalQa(QaRegionalSettings settings) =>
        settings is not null &&
        (settings.QaTimezoneId is not null ||
         settings.QaLocale is not null ||
         settings.QaAcceptLanguage is not null ||
         settings.QaLatitude is not null ||
         settings.QaLongitude is not null);

    private static IReadOnlyList<ProxyBulkLineEntry> ParseOptionalProxyLines(string? rawProxyList)
    {
        if (string.IsNullOrWhiteSpace(rawProxyList))
            return [];

        var rawLines = rawProxyList
            .Split(["\r\n", "\n", "\r"], StringSplitOptions.None)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToArray();

        var parsed = new List<ProxyBulkLineEntry>(rawLines.Length);
        for (var i = 0; i < rawLines.Length; i++)
        {
            var ok = ProxyQuickPaste.TryParse(rawLines[i], out var item, out var error);
            parsed.Add(new ProxyBulkLineEntry(i + 1, ok && item is not null, item, error));
        }
        return parsed;
    }

    private static string BuildProxySummary(IReadOnlyList<ProxyBulkLineEntry> proxyLines, int creatableCount)
    {
        if (proxyLines.Count == 0)
            return "Optional 1-to-1 proxies: none pasted (new profiles use browser defaults).";

        var invalid = proxyLines.Count(l => !l.IsValid);
        if (invalid > 0)
            return $"Error: {invalid} proxy line(s) failed validation \u2014 fix invalid lines before creating profiles.";

        if (creatableCount == 0)
            return $"Warning: {proxyLines.Count} proxy line(s) pasted, but 0 new profiles will be created (all slugs already exist).";

        if (proxyLines.Count < creatableCount)
        {
            var unproxied = creatableCount - proxyLines.Count;
            return $"Warning: {proxyLines.Count} proxy line(s) for {creatableCount} new profile(s) being created \u2014 first {proxyLines.Count} will receive proxies and {unproxied} will use Direct.";
        }

        if (proxyLines.Count > creatableCount)
        {
            var extra = proxyLines.Count - creatableCount;
            return $"Warning: {proxyLines.Count} proxy lines for {creatableCount} new profile(s) being created \u2014 {extra} extra line(s) will be ignored.";
        }

        return $"Matched {proxyLines.Count} proxy line(s) 1-to-1 across {creatableCount} new profile(s) (Standard application proxy \u2014 no OS kill switch).";
    }

    private static string ProtocolDisplayName(ProxyProtocol protocol) => protocol switch
    {
        ProxyProtocol.Http => "HTTP",
        ProxyProtocol.Https => "HTTPS",
        ProxyProtocol.Socks5 => "SOCKS5h",
        _ => "Direct"
    };
}
