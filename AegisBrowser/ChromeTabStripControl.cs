using System.Drawing.Drawing2D;

namespace AegisBrowser;

/// <summary>
/// Chrome-style owner-drawn TabControl with inline '+' New Tab button at the end of the tab strip,
/// per-tab '×' close buttons (active and inactive), middle-click tab closing, full Title + URL
/// hover tooltips, and right-click tab context menu dispatch.
/// </summary>
internal sealed class ChromeTabStripControl : TabControl
{
    private const int CloseBoxSize = 18;
    private const int CloseBoxRightPad = 8;
    private const int PlusButtonWidth = 28;
    private const int PlusButtonHeight = 24;
    private const int PlusButtonLeftGap = 6;

    private readonly ToolTip hoverTip = new() { InitialDelay = 250, ReshowDelay = 120, ShowAlways = true };
    private int hoveredTabIndex = -1;
    private int hoveredCloseIndex = -1;
    private bool plusHovered;
    private string lastTooltipText = "";

    internal event Action? NewTabRequested;
    internal event Action<TabPage>? CloseTabRequested;
    internal event Action<TabPage, Point>? TabContextMenuRequested;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<TabPage, (string Title, string Url)>? ResolveTabTooltip { get; set; }

    internal ChromeTabStripControl()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
        DrawMode = TabDrawMode.OwnerDrawFixed;
        SizeMode = TabSizeMode.Fixed;
        ItemSize = new Size(192, 32);
        Padding = new Point(12, 4);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            hoverTip.Dispose();
        base.Dispose(disposing);
    }

    internal Rectangle GetTabCloseButtonRect(int index)
    {
        if (index < 0 || index >= TabCount)
            return Rectangle.Empty;
        var rect = GetTabRect(index);
        var x = rect.Right - CloseBoxSize - CloseBoxRightPad;
        var y = rect.Top + (rect.Height - CloseBoxSize) / 2;
        return new Rectangle(x, y, CloseBoxSize, CloseBoxSize);
    }

    internal Rectangle GetInlineNewTabButtonRect()
    {
        if (TabCount == 0)
            return new Rectangle(6, 5, PlusButtonWidth, PlusButtonHeight);

        var lastRect = GetTabRect(TabCount - 1);
        var maxLeft = Math.Max(6, ClientSize.Width - PlusButtonWidth - 6);
        var x = Math.Min(maxLeft, lastRect.Right + PlusButtonLeftGap);
        var y = lastRect.Top + (lastRect.Height - PlusButtonHeight) / 2;
        return new Rectangle(x, y, PlusButtonWidth, PlusButtonHeight);
    }

    internal int GetTabIndexAtPoint(Point location)
    {
        for (var i = 0; i < TabCount; i++)
        {
            if (GetTabRect(i).Contains(location))
                return i;
        }
        return -1;
    }

    internal void HandleHeaderMouseClickForTests(Point location, MouseButtons button) =>
        ProcessHeaderPointerDown(location, button);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        var stripBg = SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(215, 223, 234);
        var activeBg = SystemInformation.HighContrast ? SystemColors.Highlight : Color.White;
        var inactiveBg = SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(230, 236, 244);
        var hoverBg = SystemInformation.HighContrast ? SystemColors.ControlLight : Color.FromArgb(241, 245, 250);
        var borderCol = SystemInformation.HighContrast ? SystemColors.WindowFrame : Color.FromArgb(184, 195, 210);
        var accentCol = SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(25, 85, 178);

        g.Clear(stripBg);

        var contentRect = DisplayRectangle;
        if (contentRect.Width > 0 && contentRect.Height > 0)
        {
            var frameRect = new Rectangle(0, Math.Max(0, contentRect.Top - 1), ClientSize.Width, ClientSize.Height - Math.Max(0, contentRect.Top - 1));
            using var contentBrush = new SolidBrush(activeBg);
            g.FillRectangle(contentBrush, frameRect);
            using var sepPen = new Pen(borderCol, 1f);
            g.DrawLine(sepPen, 0, Math.Max(0, contentRect.Top - 1), ClientSize.Width, Math.Max(0, contentRect.Top - 1));
        }

        for (var i = 0; i < TabCount; i++)
        {
            if (i == SelectedIndex)
                continue;
            DrawSingleTab(g, i, isSelected: false, activeBg, inactiveBg, hoverBg, borderCol, accentCol);
        }

        if (SelectedIndex >= 0 && SelectedIndex < TabCount)
            DrawSingleTab(g, SelectedIndex, isSelected: true, activeBg, inactiveBg, hoverBg, borderCol, accentCol);

        DrawInlinePlusButton(g, borderCol);
    }

    private void DrawSingleTab(
        Graphics g,
        int index,
        bool isSelected,
        Color activeBg,
        Color inactiveBg,
        Color hoverBg,
        Color borderCol,
        Color accentCol)
    {
        var raw = GetTabRect(index);
        var tabRect = new Rectangle(raw.X + 1, raw.Y + (isSelected ? 2 : 4), Math.Max(24, raw.Width - 2), Math.Max(18, raw.Height - (isSelected ? 1 : 4)));
        var fill = isSelected ? activeBg : (index == hoveredTabIndex ? hoverBg : inactiveBg);

        using (var path = CreateTopRoundedTabPath(tabRect, radius: 7))
        using (var brush = new SolidBrush(fill))
        using (var pen = new Pen(borderCol, 1f))
        {
            g.FillPath(brush, path);
            g.DrawPath(pen, path);
        }

        if (isSelected)
        {
            using var coverPen = new Pen(activeBg, 2f);
            g.DrawLine(coverPen, tabRect.Left + 1, tabRect.Bottom, tabRect.Right - 1, tabRect.Bottom);

            using var accentPen = new Pen(accentCol, 2.5f);
            g.DrawLine(accentPen, tabRect.Left + 7, tabRect.Top + 1, tabRect.Right - 7, tabRect.Top + 1);
        }

        var closeRect = GetTabCloseButtonRect(index);
        var closeHovered = index == hoveredCloseIndex;
        if (closeHovered && !SystemInformation.HighContrast)
        {
            using var hoverCloseBrush = new SolidBrush(Color.FromArgb(228, 62, 62));
            g.FillEllipse(hoverCloseBrush, closeRect);
        }

        var textColor = SystemInformation.HighContrast
            ? (isSelected ? SystemColors.HighlightText : SystemColors.ControlText)
            : (isSelected ? Color.FromArgb(18, 26, 38) : Color.FromArgb(58, 70, 88));

        var textLeft = tabRect.Left + 10;
        var textWidth = Math.Max(10, closeRect.Left - textLeft - 4);
        var textRect = new Rectangle(textLeft, tabRect.Top + 1, textWidth, tabRect.Height - 2);
        using var font = isSelected ? new Font(Font, FontStyle.Bold) : new Font(Font, FontStyle.Regular);
        TextRenderer.DrawText(
            g,
            TabPages[index].Text,
            font,
            textRect,
            textColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);

        var glyphColor = closeHovered && !SystemInformation.HighContrast
            ? Color.White
            : Color.FromArgb(96, 108, 126);
        using var closePen = new Pen(glyphColor, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        var cx = closeRect.Left + closeRect.Width / 2f;
        var cy = closeRect.Top + closeRect.Height / 2f;
        const float r = 3.6f;
        g.DrawLine(closePen, cx - r, cy - r, cx + r, cy + r);
        g.DrawLine(closePen, cx + r, cy - r, cx - r, cy + r);
    }

    private void DrawInlinePlusButton(Graphics g, Color borderCol)
    {
        var plusRect = GetInlineNewTabButtonRect();
        if (plusHovered && !SystemInformation.HighContrast)
        {
            using var hoverBrush = new SolidBrush(Color.FromArgb(196, 207, 222));
            using var path = CreateRoundedRectPath(plusRect, 6);
            g.FillPath(hoverBrush, path);
        }
        else if (!SystemInformation.HighContrast)
        {
            using var subtlePen = new Pen(borderCol, 1f);
            using var path = CreateRoundedRectPath(plusRect, 6);
            g.DrawPath(subtlePen, path);
        }

        var plusColor = SystemInformation.HighContrast ? SystemColors.ControlText : Color.FromArgb(36, 48, 66);
        using var pen = new Pen(plusColor, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        var cx = plusRect.Left + plusRect.Width / 2f;
        var cy = plusRect.Top + plusRect.Height / 2f;
        const float arm = 5f;
        g.DrawLine(pen, cx - arm, cy, cx + arm, cy);
        g.DrawLine(pen, cx, cy - arm, cx, cy + arm);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var nextTab = GetTabIndexAtPoint(e.Location);
        var nextClose = nextTab >= 0 && GetTabCloseButtonRect(nextTab).Contains(e.Location) ? nextTab : -1;
        var nextPlus = nextTab < 0 && GetInlineNewTabButtonRect().Contains(e.Location);

        if (nextTab != hoveredTabIndex || nextClose != hoveredCloseIndex || nextPlus != plusHovered)
        {
            hoveredTabIndex = nextTab;
            hoveredCloseIndex = nextClose;
            plusHovered = nextPlus;
            Invalidate();
        }

        string tip = "";
        if (nextPlus)
        {
            tip = "New tab (Ctrl+T)";
        }
        else if (nextClose >= 0)
        {
            tip = "Close tab (Ctrl+W)";
        }
        else if (nextTab >= 0 && nextTab < TabCount)
        {
            var page = TabPages[nextTab];
            if (ResolveTabTooltip is not null)
            {
                var (title, url) = ResolveTabTooltip(page);
                tip = string.IsNullOrWhiteSpace(url) ? title : $"{title}\n{url}";
            }
            else
            {
                tip = page.ToolTipText;
            }
        }

        if (!string.Equals(tip, lastTooltipText, StringComparison.Ordinal))
        {
            lastTooltipText = tip;
            hoverTip.SetToolTip(this, tip);
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (hoveredTabIndex != -1 || hoveredCloseIndex != -1 || plusHovered)
        {
            hoveredTabIndex = -1;
            hoveredCloseIndex = -1;
            plusHovered = false;
            Invalidate();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (ProcessHeaderPointerDown(e.Location, e.Button))
            return;
        base.OnMouseDown(e);
    }

    private bool ProcessHeaderPointerDown(Point location, MouseButtons button)
    {
        if (button == MouseButtons.Left && GetInlineNewTabButtonRect().Contains(location))
        {
            NewTabRequested?.Invoke();
            return true;
        }

        var idx = GetTabIndexAtPoint(location);
        if (idx < 0 || idx >= TabCount)
            return false;

        var page = TabPages[idx];
        if (button == MouseButtons.Left)
        {
            if (GetTabCloseButtonRect(idx).Contains(location))
            {
                CloseTabRequested?.Invoke(page);
                return true;
            }

            if (SelectedIndex != idx)
                SelectedIndex = idx;
            return true;
        }

        if (button == MouseButtons.Middle)
        {
            CloseTabRequested?.Invoke(page);
            return true;
        }

        if (button == MouseButtons.Right)
        {
            TabContextMenuRequested?.Invoke(page, location);
            return true;
        }

        return false;
    }

    private static GraphicsPath CreateTopRoundedTabPath(Rectangle r, int radius)
    {
        var path = new GraphicsPath();
        var d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        path.AddLine(r.Left, r.Bottom, r.Left, r.Top + d / 2);
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddLine(r.Right, r.Top + d / 2, r.Right, r.Bottom);
        path.CloseFigure();
        return path;
    }

    private static GraphicsPath CreateRoundedRectPath(Rectangle r, int radius)
    {
        var path = new GraphicsPath();
        var d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
