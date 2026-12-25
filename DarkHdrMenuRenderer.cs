using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace HdrJxrWallpaper;

internal sealed class DarkHdrColorTable : ProfessionalColorTable
{
    public override System.Drawing.Color ToolStripDropDownBackground => System.Drawing.Color.FromArgb(20, 23, 32);
    public override System.Drawing.Color ImageMarginGradientBegin => System.Drawing.Color.FromArgb(20, 23, 32);
    public override System.Drawing.Color ImageMarginGradientMiddle => System.Drawing.Color.FromArgb(20, 23, 32);
    public override System.Drawing.Color ImageMarginGradientEnd => System.Drawing.Color.FromArgb(20, 23, 32);
    public override System.Drawing.Color MenuBorder => System.Drawing.Color.Transparent;
    public override System.Drawing.Color MenuItemBorder => System.Drawing.Color.Transparent;
    public override System.Drawing.Color MenuItemSelected => System.Drawing.Color.FromArgb(37, 44, 62);
    public override System.Drawing.Color SeparatorDark => System.Drawing.Color.FromArgb(42, 48, 66);
    public override System.Drawing.Color SeparatorLight => System.Drawing.Color.Transparent;
}

internal sealed class DarkHdrMenuRenderer : ToolStripProfessionalRenderer
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private const string GloamTag = "GLOAM_STYLE";

    private static readonly System.Drawing.Color BgColor = System.Drawing.Color.FromArgb(20, 23, 32);
    private static readonly System.Drawing.Color HoverBg = System.Drawing.Color.FromArgb(37, 44, 62);
    private static readonly System.Drawing.Color HoverBorder = System.Drawing.Color.FromArgb(62, 74, 102);
    private static readonly System.Drawing.Color GloamHoverBg = System.Drawing.Color.FromArgb(52, 26, 34);
    private static readonly System.Drawing.Color GloamHoverBorder = System.Drawing.Color.FromArgb(148, 46, 62);
    private static readonly System.Drawing.Color TextColor = System.Drawing.Color.FromArgb(238, 242, 248);
    private static readonly System.Drawing.Color MutedTextColor = System.Drawing.Color.FromArgb(148, 160, 184);
    private static readonly System.Drawing.Color AccentCyan = System.Drawing.Color.FromArgb(56, 198, 244);
    private static readonly System.Drawing.Color AccentGloam = System.Drawing.Color.FromArgb(255, 86, 72);

    public DarkHdrMenuRenderer() : base(new DarkHdrColorTable())
    {
        RoundedEdges = false;
    }

    public static void ApplyToMenu(ContextMenuStrip menu)
    {
        menu.Renderer = new DarkHdrMenuRenderer();
        menu.BackColor = BgColor;
        menu.ForeColor = TextColor;
        menu.Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);
        menu.Padding = new Padding(4, 12, 4, 6);
        menu.ShowImageMargin = true;
        menu.HandleCreated += (_, _) => EnableDarkRoundedWindow(menu.Handle);
        menu.Opening += (_, _) => EnableDarkRoundedWindow(menu.Handle);
    }

    public static void StyleDropDown(ToolStripDropDown dropDown, bool gloamRedTheme = false)
    {
        dropDown.BackColor = BgColor;
        dropDown.ForeColor = TextColor;
        dropDown.Padding = new Padding(4, 12, 4, 6);
        if (gloamRedTheme)
            dropDown.Tag = GloamTag;
        dropDown.HandleCreated += (_, _) => EnableDarkRoundedWindow(dropDown.Handle);
        dropDown.Opening += (_, _) => EnableDarkRoundedWindow(dropDown.Handle);
    }

    private static bool IsGloamMenu(ToolStrip? strip) => strip?.Tag as string == GloamTag;

    private static void EnableDarkRoundedWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            int dark = 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
            int round = 2;
            DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
            int borderColor = 0x0044322A;
            DwmSetWindowAttribute(hwnd, 34, ref borderColor, sizeof(int));
        }
        catch { }
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var bg = new SolidBrush(BgColor);
        e.Graphics.FillRectangle(bg, e.AffectedBounds);
    }

    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
    {
        using var bg = new SolidBrush(BgColor);
        e.Graphics.FillRectangle(bg, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        var g = e.Graphics;
        int w = Math.Max(4, e.AffectedBounds.Width);
        var barRect = new Rectangle(0, 0, w, 3);

        using var grad = new LinearGradientBrush(
            new Rectangle(0, 0, w, 3),
            System.Drawing.Color.Red,
            System.Drawing.Color.Blue,
            0f);

        if (IsGloamMenu(e.ToolStrip))
        {
            grad.InterpolationColors = new ColorBlend
            {
                Colors = new[]
                {
                    System.Drawing.Color.FromArgb(138, 18, 42),
                    System.Drawing.Color.FromArgb(224, 38, 62),
                    System.Drawing.Color.FromArgb(255, 88, 56),
                    System.Drawing.Color.FromArgb(255, 134, 64),
                    System.Drawing.Color.FromArgb(224, 38, 62),
                    System.Drawing.Color.FromArgb(138, 18, 42)
                },
                Positions = new[] { 0.0f, 0.22f, 0.45f, 0.58f, 0.80f, 1.0f }
            };
        }
        else
        {
            grad.InterpolationColors = new ColorBlend
            {
                Colors = new[]
                {
                    System.Drawing.Color.FromArgb(235, 58, 82),
                    System.Drawing.Color.FromArgb(245, 138, 42),
                    System.Drawing.Color.FromArgb(245, 202, 54),
                    System.Drawing.Color.FromArgb(46, 212, 122),
                    System.Drawing.Color.FromArgb(38, 188, 238),
                    System.Drawing.Color.FromArgb(52, 114, 255)
                },
                Positions = new[] { 0.0f, 0.2f, 0.4f, 0.6f, 0.8f, 1.0f }
            };
        }

        g.FillRectangle(grad, barRect);

        // On Windows 10 (build < 22000), DWMWA_BORDER_COLOR is unavailable so draw a crisp 1px border manually
        if (Environment.OSVersion.Version.Build < 22000)
        {
            using var pen = new Pen(IsGloamMenu(e.ToolStrip)
                ? System.Drawing.Color.FromArgb(120, 42, 56)
                : System.Drawing.Color.FromArgb(46, 53, 72));
            g.DrawRectangle(pen, 0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
        }
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled) return;

        bool gloam = IsGloamMenu(e.ToolStrip);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new Rectangle(3, 1, e.Item.Width - 6, e.Item.Height - 2);
        using var path = RoundedRect(r, 5);
        using var fill = new SolidBrush(gloam ? GloamHoverBg : HoverBg);
        using var border = new Pen(gloam ? GloamHoverBorder : HoverBorder);
        g.FillPath(fill, path);
        g.DrawPath(border, path);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? TextColor : MutedTextColor;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        bool gloam = IsGloamMenu(e.ToolStrip);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = e.ImageRectangle;
        int cx = r.X + r.Width / 2;
        int cy = r.Y + r.Height / 2;

        using var pen = new Pen(gloam ? AccentGloam : AccentCyan, 2.0f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        g.DrawLines(pen, new[]
        {
            new Point(cx - 4, cy),
            new Point(cx - 1, cy + 3),
            new Point(cx + 5, cy - 3)
        });
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = e.Item?.Enabled == true ? MutedTextColor : System.Drawing.Color.FromArgb(80, 90, 110);
        base.OnRenderArrow(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        int y = e.Item.Height / 2;
        using var pen = new Pen(System.Drawing.Color.FromArgb(42, 48, 66));
        e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
    }

    private static GraphicsPath RoundedRect(Rectangle r, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        if (d <= 0 || r.Width <= d || r.Height <= d)
        {
            path.AddRectangle(r);
            return path;
        }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
