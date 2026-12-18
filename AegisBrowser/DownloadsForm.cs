using System.Diagnostics;
using AegisBrowser.Core;

namespace AegisBrowser;

internal sealed class DownloadsForm : Form
{
    private readonly DownloadHistoryStore? store;
    private readonly string profileDirectory;
    private readonly TextBox search = new()
    {
        Name = "DownloadsSearch",
        Dock = DockStyle.Top,
        AccessibleName = "Search downloads",
        PlaceholderText = "Filter by file name or source host"
    };
    private readonly ListView list = new()
    {
        Name = "DownloadsList",
        Dock = DockStyle.Fill,
        View = View.Details,
        FullRowSelect = true,
        MultiSelect = false,
        HideSelection = false,
        AccessibleName = "Recent downloads"
    };
    private readonly Label empty = new()
    {
        Name = "DownloadsEmptyLabel",
        Dock = DockStyle.Fill,
        Text = "No downloads recorded for this profile.",
        TextAlign = ContentAlignment.MiddleCenter,
        AccessibleName = "No downloads"
    };
    private readonly Label message = new()
    {
        Name = "DownloadsMessage",
        AutoSize = true,
        Dock = DockStyle.Fill,
        ForeColor = SystemColors.ControlDarkDark,
        AccessibleName = "Downloads status"
    };

    internal DownloadsForm(DownloadHistoryStore? store, string? profileDirectory, string profileName)
    {
        this.store = store;
        this.profileDirectory = profileDirectory ?? "";
        Text = $"Downloads — {profileName}";
        AccessibleName = "Downloads";
        DesktopStyle.Apply(this);
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(860, 520);
        MinimumSize = new Size(540, 340);

        list.Columns.Add("File", 210);
        list.Columns.Add("Source host", 150);
        list.Columns.Add("Status / Size", 150);
        list.Columns.Add("Finished", 145);
        list.Columns.Add("Destination", 205);

        var main = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(10),
            AccessibleName = "Downloads layout"
        };
        main.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        main.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        main.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        main.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        main.Controls.Add(search, 0, 0);

        var results = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 8, 0, 8) };
        results.Controls.Add(list);
        results.Controls.Add(empty);
        main.Controls.Add(results, 0, 1);

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = true,
            Margin = Padding.Empty
        };

        Button MakeAction(string text, string name, Action click, bool primary = false)
        {
            var button = new Button { Text = text, Name = name, AccessibleName = text, AutoSize = true };
            DesktopStyle.Button(button, primary);
            button.Click += (_, _) => click();
            return button;
        }

        actions.Controls.Add(MakeAction("Show in Explorer", "ShowInExplorerButton", ShowSelectedInExplorer, primary: true));
        actions.Controls.Add(MakeAction("Open folder", "OpenDownloadFolderButton", OpenSelectedOrProfileFolder));
        actions.Controls.Add(MakeAction("Refresh", "RefreshDownloadsButton", RefreshEntries));
        actions.Controls.Add(MakeAction("Clear list", "ClearDownloadsButton", ClearHistory));
        main.Controls.Add(actions, 0, 2);
        main.Controls.Add(message, 0, 3);
        Controls.Add(main);

        search.TextChanged += (_, _) => RefreshEntries();
        list.Resize += (_, _) => ResizeColumns();
        Shown += (_, _) => RefreshEntries();
        RefreshEntries();
    }

    internal void RefreshEntries()
    {
        if (IsDisposed) return;
        IReadOnlyList<DownloadHistoryEntry> entries = [];
        if (store is not null)
        {
            try
            {
                entries = store.Load();
                message.Text = "";
            }
            catch (IOException ex)
            {
                message.Text = ex.Message;
            }
        }
        else
        {
            message.Text = "Download history store is unavailable for this session.";
        }

        var filter = search.Text.Trim();
        var filtered = entries
            .OrderByDescending(e => e.FinishedAt)
            .Where(e => filter.Length == 0 ||
                        e.FileName.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                        e.Hostname.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        list.BeginUpdate();
        try
        {
            list.Items.Clear();
            foreach (var entry in filtered)
            {
                var row = new ListViewItem(entry.FileName) { Tag = entry };
                row.SubItems.Add(entry.Hostname);
                row.SubItems.Add($"{entry.Status} ({FormatBytes(entry.ReceivedBytes)})");
                row.SubItems.Add(entry.FinishedAt.ToLocalTime().ToString("g"));
                row.SubItems.Add(entry.Destination);
                list.Items.Add(row);
            }
        }
        finally
        {
            list.EndUpdate();
        }

        empty.Visible = filtered.Length == 0;
        list.Visible = filtered.Length != 0;
        ResizeColumns();
    }

    private DownloadHistoryEntry? SelectedEntry =>
        list.SelectedItems.Count > 0 ? list.SelectedItems[0].Tag as DownloadHistoryEntry : null;

    private void ShowSelectedInExplorer()
    {
        if (SelectedEntry is not { } entry)
        {
            message.Text = "Select a download entry first.";
            return;
        }

        try
        {
            var target = Path.GetFullPath(entry.Destination);
            if (!File.Exists(target))
            {
                message.Text = "The downloaded file is no longer at its recorded destination.";
                return;
            }
            var attrs = File.GetAttributes(target);
            if ((attrs & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            {
                message.Text = "Refused to reveal a linked or non-regular file path.";
                return;
            }
            var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            start.ArgumentList.Add("/select," + target);
            Process.Start(start);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            message.Text = "Could not open Explorer: " + ex.Message;
        }
    }

    private void OpenSelectedOrProfileFolder()
    {
        try
        {
            string? candidateFolder = SelectedEntry is { } entry
                ? Path.GetDirectoryName(Path.GetFullPath(entry.Destination))
                : (!string.IsNullOrWhiteSpace(profileDirectory) ? Path.GetFullPath(profileDirectory) : null);

            if (string.IsNullOrWhiteSpace(candidateFolder) || !Directory.Exists(candidateFolder))
            {
                message.Text = "Target folder does not exist.";
                return;
            }

            for (var dir = new DirectoryInfo(candidateFolder); dir is not null; dir = dir.Parent)
            {
                var attrs = File.GetAttributes(dir.FullName);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                {
                    message.Text = "Refused to open a linked or junction directory.";
                    return;
                }
            }

            var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            start.ArgumentList.Add(candidateFolder);
            Process.Start(start);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            message.Text = "Could not open folder: " + ex.Message;
        }
    }

    private void ClearHistory()
    {
        if (store is null) return;
        try
        {
            store.Clear();
            RefreshEntries();
            message.Text = "Cleared profile download history list.";
        }
        catch (IOException ex)
        {
            message.Text = ex.Message;
        }
    }

    private void ResizeColumns()
    {
        if (list.Columns.Count != 5) return;
        var width = Math.Max(0, list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth);
        list.Columns[0].Width = width * 23 / 100;
        list.Columns[1].Width = width * 17 / 100;
        list.Columns[2].Width = width * 17 / 100;
        list.Columns[3].Width = width * 16 / 100;
        list.Columns[4].Width = width * 27 / 100;
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / (1024.0 * 1024.0):F1} MB";
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape:
                Close();
                return true;
            case Keys.Control | Keys.F:
                search.Focus();
                search.SelectAll();
                return true;
            default:
                return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
