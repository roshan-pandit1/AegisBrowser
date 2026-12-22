using System.Drawing;
using System.Windows.Forms;
using AegisBrowser.Core;

namespace AegisBrowser;

/// <summary>Displays pass/warn/fail results for Aegis Browser's Pre-Flight Leak &amp; Latency Check.</summary>
internal sealed class PreflightLeakCheckForm : Form
{
    private readonly Func<Task<ProxyLeakLatencyReport?>>? rerunAsync;
    private readonly Label verdictBanner = new()
    {
        Name = "PreflightVerdictBanner",
        AccessibleName = "Pre-flight verdict",
        Dock = DockStyle.Top,
        AutoSize = true,
        Font = new Font(SystemFonts.MessageBoxFont ?? SystemFonts.DefaultFont, FontStyle.Bold),
        Padding = new Padding(14, 10, 14, 10)
    };
    private readonly Label metricsLabel = new()
    {
        Name = "PreflightMetricsSummary",
        AccessibleName = "Pre-flight proxy and region metrics",
        Dock = DockStyle.Top,
        AutoSize = true,
        Padding = new Padding(14, 10, 14, 8),
        BackColor = SystemColors.Window
    };
    private readonly TextBox findingsBox = new()
    {
        Name = "PreflightFindingsText",
        AccessibleName = "Pre-flight findings",
        Dock = DockStyle.Fill,
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Vertical,
        BackColor = SystemColors.Window,
        ForeColor = SystemColors.WindowText,
        BorderStyle = BorderStyle.FixedSingle
    };
    private readonly Button rerunButton = new()
    {
        Name = "RerunPreflightCheck",
        Text = "Re-run Check",
        AccessibleName = "Re-run leak and latency check",
        AutoSize = true,
        Padding = new Padding(8, 2, 8, 2),
        Margin = new Padding(0, 0, 8, 0)
    };
    private readonly Button closeButton = new()
    {
        Name = "ClosePreflightCheck",
        Text = "Close",
        AccessibleName = "Close pre-flight report",
        AutoSize = true,
        DialogResult = DialogResult.OK,
        Padding = new Padding(10, 2, 10, 2),
        Margin = Padding.Empty
    };

    private bool rerunning;
    public ProxyLeakLatencyReport CurrentReport { get; private set; }

    public PreflightLeakCheckForm(
        ProxyLeakLatencyReport report,
        Func<Task<ProxyLeakLatencyReport?>>? rerunAsync = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        CurrentReport = report;
        this.rerunAsync = rerunAsync;

        Name = "PreflightLeakCheckForm";
        Text = "Pre-Flight Leak & Latency Check";
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(640, 390);
        MinimumSize = new Size(520, 320);

        SuspendLayout();

        var bodyPanel = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(14, 6, 14, 10)
        };
        bodyPanel.Controls.Add(findingsBox);

        var footerPanel = new Panel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(14, 8, 14, 12)
        };
        var footerFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Margin = Padding.Empty
        };
        rerunButton.Visible = rerunAsync is not null;
        footerFlow.Controls.Add(closeButton);
        footerFlow.Controls.Add(rerunButton);
        footerPanel.Controls.Add(footerFlow);

        Controls.Add(bodyPanel);
        Controls.Add(metricsLabel);
        Controls.Add(verdictBanner);
        Controls.Add(footerPanel);

        AcceptButton = closeButton;
        CancelButton = closeButton;

        rerunButton.Click += async (_, _) => await RerunCoreAsync();
        ApplyReport(report);

        ResumeLayout(true);
    }

    public void ApplyReport(ProxyLeakLatencyReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        CurrentReport = report;
        verdictBanner.Text = report.SummaryHeadline;
        if (SystemInformation.HighContrast)
        {
            verdictBanner.BackColor = SystemColors.Window;
            verdictBanner.ForeColor = SystemColors.WindowText;
        }
        else
        {
            (verdictBanner.BackColor, verdictBanner.ForeColor) = report.OverallSeverity switch
            {
                PreflightCheckSeverity.Pass => (Color.FromArgb(227, 246, 234), Color.FromArgb(18, 94, 48)),
                PreflightCheckSeverity.Warn => (Color.FromArgb(254, 244, 219), Color.FromArgb(128, 76, 8)),
                _ => (Color.FromArgb(253, 231, 233), Color.FromArgb(156, 28, 36))
            };
        }

        var ipLine = !string.IsNullOrWhiteSpace(report.ExitIp)
            ? $"{report.ExitIp} ({report.ProxyCountryCode ?? "??"} • {report.ProxyTimezoneId ?? "timezone n/a"})"
            : "Unavailable";
        var rttLine = report.RoundTripLatencyMs.HasValue ? $"{report.RoundTripLatencyMs.Value} ms" : "Unavailable";
        var browserLine = $"{report.BrowserTimezoneId ?? "OS default"} • {report.BrowserLocale ?? "OS default"}";
        var headerLine = report.LeakedHeaders.Count == 0
            ? "Clean (zero Via / X-Forwarded-For / Proxy-Connection)"
            : $"LEAKED ({string.Join(", ", report.LeakedHeaders)})";

        metricsLabel.Text =
            $"Profile: {report.ProfileSlug}    |    Exit IP: {ipLine}\r\n" +
            $"RTT Latency: {rttLine}    |    Browser Region: {browserLine}\r\n" +
            $"Outbound Proxy Headers: {headerLine}";

        findingsBox.Text = string.Join("\r\n", report.Findings.Select(f => "\u2022 " + f.Message));
        findingsBox.SelectionStart = 0;
        findingsBox.SelectionLength = 0;
    }

    private async Task RerunCoreAsync()
    {
        if (rerunning || rerunAsync is null) return;
        rerunning = true;
        rerunButton.Enabled = false;
        verdictBanner.Text = "Running Leak & Latency Check\u2026";
        try
        {
            var updated = await rerunAsync();
            if (!IsDisposed && updated is not null)
                ApplyReport(updated);
        }
        finally
        {
            rerunning = false;
            if (!IsDisposed)
                rerunButton.Enabled = true;
        }
    }
}
