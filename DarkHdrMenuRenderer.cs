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
    // Shared immutable font instance prevents GDI HFONT leaks across transient ContextMenuStrip popups
    private static readonly Font SharedMenuFont = new("Segoe UI", 9.5f, FontStyle.Regular);

    public DarkHdrMenuRenderer() : base(new DarkHdrColorTable())
    {
        RoundedEdges = false;
    }

    public static void ApplyToMenu(ContextMenuStrip menu)
    {
        menu.Renderer = new DarkHdrMenuRenderer();
        menu.BackColor = BgColor;
        menu.ForeColor = TextColor;
        menu.Font = SharedMenuFont;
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
        int h = Math.Max(3, (int)MathF.Round(3f * (e.ToolStrip.DeviceDpi / 96f)));
        var barRect = new Rectangle(0, 0, w, h);

        using var grad = new LinearGradientBrush(
            new Rectangle(0, 0, w, h),
            System.Drawing.Color.Red,
            System.Drawing.Color.Blue,
            0f);

        if (IsGloamMenu(e.ToolStrip))
        {
            grad.InterpolationColors = new ColorBlend
            {
                Colors = new[]
                {
                    System.Drawing.Color.FromArgb(196, 18, 46),
                    System.Drawing.Color.FromArgb(255, 42, 68),
                    System.Drawing.Color.FromArgb(255, 118, 44),
                    System.Drawing.Color.FromArgb(255, 174, 56),
                    System.Drawing.Color.FromArgb(255, 42, 68),
                    System.Drawing.Color.FromArgb(196, 18, 46)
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
                    System.Drawing.Color.FromArgb(255, 36, 76),
                    System.Drawing.Color.FromArgb(255, 138, 6),
                    System.Drawing.Color.FromArgb(255, 230, 12),
                    System.Drawing.Color.FromArgb(12, 245, 122),
                    System.Drawing.Color.FromArgb(6, 210, 255),
                    System.Drawing.Color.FromArgb(82, 112, 255)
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
        int s = Math.Max(1, r.Width / 16);

        using var pen = new Pen(gloam ? AccentGloam : AccentCyan, 2.0f * s)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        g.DrawLines(pen, new[]
        {
            new Point(cx - 4 * s, cy),
            new Point(cx - 1 * s, cy + 3 * s),
            new Point(cx + 5 * s, cy - 3 * s)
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

    // Non-HWND top spacer so ToolStripControlHost (brightness slider) never overlaps the 3px top RGB/HDR bar
    internal sealed class MenuTopSpacerItem : ToolStripItem
    {
        public MenuTopSpacerItem(int height = 6)
        {
            AutoSize = false;
            Enabled = false;
            Size = new Size(1, height);
            Margin = Padding.Empty;
            Padding = Padding.Empty;
        }

        public override Size GetPreferredSize(Size constrainingSize) => Size;
        protected override void OnPaint(PaintEventArgs e) { }
    }

    internal sealed class HdrBrightnessSliderControl : Control
{
    private readonly Action<float> _onLiveChange;
    private readonly Action<float> _onCommit;
    private float _value = 1.0f; // 0.10 .. 1.50
    private bool _dragging;

    private const float MinVal = 0.10f;
    private const float MaxVal = 1.50f;

    private float DpiScale => Math.Max(1.0f, DeviceDpi / 96.0f);
    private int Scaled(float px) => (int)MathF.Round(px * DpiScale);

    public float ExposureValue
    {
        get => _value;
        set
        {
            float clamped = Math.Clamp(value, MinVal, MaxVal);
            if (Math.Abs(clamped - _value) > 0.001f)
            {
                _value = clamped;
                Invalidate();
            }
        }
    }

    public HdrBrightnessSliderControl(float initialExposure, Action<float> onLiveChange, Action<float> onCommit)
    {
        _value = Math.Clamp(initialExposure, MinVal, MaxVal);
        _onLiveChange = onLiveChange;
        _onCommit = onCommit;

        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        BackColor = System.Drawing.Color.FromArgb(20, 23, 32);
        Cursor = Cursors.Hand;
        UpdateScaledSize();
    }

    public void UpdateScaledSize()
    {
        var sz = new Size(Scaled(224), Scaled(52));
        if (Size != sz)
        {
            Size = sz;
            MinimumSize = sz;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UpdateScaledSize();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        UpdateScaledSize();
        Invalidate();
    }

    private void UpdateFromX(int mouseX)
    {
        int padX = Scaled(14);
        int trackW = Math.Max(1, Width - padX * 2);
        float t = Math.Clamp((mouseX - padX) / (float)trackW, 0f, 1f);
        float raw = MinVal + t * (MaxVal - MinVal);
        // Snap gently to 5% increments (smooth feel, easy to hit 100%)
        float snapped = MathF.Round(raw * 20f) / 20f;
        snapped = Math.Clamp(snapped, MinVal, MaxVal);
        if (Math.Abs(snapped - _value) > 0.001f)
        {
            _value = snapped;
            Invalidate();
            _onLiveChange(_value);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            _dragging = true;
            Capture = true;
            UpdateFromX(e.X);
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging)
            UpdateFromX(e.X);
        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_dragging && e.Button == MouseButtons.Left)
        {
            _dragging = false;
            Capture = false;
            UpdateFromX(e.X);
            _onCommit(_value);
        }
        base.OnMouseUp(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);

        int padX = Scaled(14);
        int pct = (int)MathF.Round(_value * 100f);
        string title = Strings.BrightnessLabel;
        string pctText = $"{pct}%";

        using var labelFont = new Font("Segoe UI", Math.Max(9f, 12f * DpiScale), FontStyle.Regular, GraphicsUnit.Pixel);
        using var pctFont = new Font("Segoe UI", Math.Max(9f, 12f * DpiScale), FontStyle.Bold, GraphicsUnit.Pixel);
        using var labelBrush = new SolidBrush(System.Drawing.Color.FromArgb(165, 176, 198));
        using var pctBrush = new SolidBrush(System.Drawing.Color.FromArgb(56, 198, 244));

        int topY = Scaled(5);
        g.DrawString(title, labelFont, labelBrush, padX - Scaled(1), topY);
        var pctSize = g.MeasureString(pctText, pctFont);
        g.DrawString(pctText, pctFont, pctBrush, Width - padX - pctSize.Width + Scaled(2), topY);

        int trackH = Math.Max(4, Scaled(5));
        int trackY = Height - Scaled(16);
        int trackW = Math.Max(4, Width - padX * 2);
        float t = (_value - MinVal) / (MaxVal - MinVal);
        int fillW = Math.Max(0, (int)MathF.Round(trackW * t));

        // Base track
        using (var trackBrush = new SolidBrush(System.Drawing.Color.FromArgb(44, 52, 72)))
            g.FillRectangle(trackBrush, padX, trackY, trackW, trackH);

        // 100% reference tick mark
        float t100 = (1.0f - MinVal) / (MaxVal - MinVal);
        int tickX = padX + (int)MathF.Round(trackW * t100);
        using (var tickPen = new Pen(System.Drawing.Color.FromArgb(95, 108, 136), Math.Max(1f, DpiScale)))
            g.DrawLine(tickPen, tickX, trackY - Scaled(3), tickX, trackY + trackH + Scaled(3));

        // Filled luminous HDR gradient track
        if (fillW > 2)
        {
            var fillRect = new Rectangle(padX, trackY, fillW, trackH);
            using var grad = new LinearGradientBrush(
                new Rectangle(padX, trackY, trackW, trackH),
                System.Drawing.Color.FromArgb(38, 175, 245),
                System.Drawing.Color.FromArgb(245, 190, 58),
                0f);
            g.FillRectangle(grad, fillRect);
        }

        // Crisp thumb knob
        int thumbX = padX + fillW;
        int thumbR = Scaled(_dragging ? 7 : 6);
        var thumbRect = new Rectangle(thumbX - thumbR, trackY + trackH / 2 - thumbR, thumbR * 2, thumbR * 2);
        using var thumbBrush = new SolidBrush(System.Drawing.Color.FromArgb(240, 245, 255));
        using var thumbPen = new Pen(System.Drawing.Color.FromArgb(56, 198, 244), Math.Max(1.5f, 2.0f * DpiScale));
        g.FillEllipse(thumbBrush, thumbRect);
        g.DrawEllipse(thumbPen, thumbRect);
    }
}
