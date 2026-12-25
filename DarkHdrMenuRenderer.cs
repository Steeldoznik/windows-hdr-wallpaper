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

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(Point pt, uint dwFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    private static float GetTargetDpiScale(ToolStrip strip)
    {
        try
        {
            IntPtr hmon = MonitorFromPoint(Cursor.Position, 2 /* MONITOR_DEFAULTTONEAREST */);
            if (hmon != IntPtr.Zero && GetDpiForMonitor(hmon, 0, out uint dpiX, out _) == 0 && dpiX >= 96)
                return Math.Max(1.0f, dpiX / 96.0f);
        }
        catch { }
        return Math.Max(1.0f, strip.DeviceDpi / 96.0f);
    }

    private static void ApplyDpiMetrics(ToolStrip strip)
    {
        float scale = GetTargetDpiScale(strip);
        int px(float v) => Math.Max(1, (int)MathF.Round(v * scale));
        int ico = px(16f);
        if (strip.ImageScalingSize.Width != ico || strip.ImageScalingSize.Height != ico)
            strip.ImageScalingSize = new Size(ico, ico);
        var pad = new Padding(px(6f), px(12f), px(6f), px(6f));
        if (strip.Padding != pad)
            strip.Padding = pad;
    }

    private static readonly System.Drawing.Color BgColor = System.Drawing.Color.FromArgb(20, 23, 32);
    private static readonly System.Drawing.Color HoverBg = System.Drawing.Color.FromArgb(37, 44, 62);
    private static readonly System.Drawing.Color HoverBorder = System.Drawing.Color.FromArgb(62, 74, 102);
    private static readonly System.Drawing.Color TextColor = System.Drawing.Color.FromArgb(238, 242, 248);
    private static readonly System.Drawing.Color MutedTextColor = System.Drawing.Color.FromArgb(148, 160, 184);
    // Shared immutable font instance prevents GDI HFONT leaks across transient ContextMenuStrip popups
    private static readonly Font SharedMenuFont = new("Segoe UI", 9.5f, FontStyle.Regular);

    public DarkHdrMenuRenderer() : base(new DarkHdrColorTable())
    {
        RoundedEdges = false;
    }

    public static void ApplyToMenu(ContextMenuStrip menu, GlowTheme theme = GlowTheme.Rainbow)
    {
        menu.Renderer = new DarkHdrMenuRenderer();
        menu.BackColor = BgColor;
        menu.ForeColor = TextColor;
        menu.Font = SharedMenuFont;
        menu.ShowImageMargin = true;
        menu.Tag = theme;
        ApplyDpiMetrics(menu);
        menu.HandleCreated += (_, _) => { ApplyDpiMetrics(menu); EnableDarkRoundedWindow(menu.Handle); };
        menu.Opening += (_, _) => { ApplyDpiMetrics(menu); EnableDarkRoundedWindow(menu.Handle); };
    }

    public static void StyleDropDown(ToolStripDropDown dropDown, GlowTheme theme)
    {
        dropDown.BackColor = BgColor;
        dropDown.ForeColor = TextColor;
        dropDown.Tag = theme;
        ApplyDpiMetrics(dropDown);
        dropDown.HandleCreated += (_, _) => { ApplyDpiMetrics(dropDown); EnableDarkRoundedWindow(dropDown.Handle); };
        dropDown.Opening += (_, _) => { ApplyDpiMetrics(dropDown); EnableDarkRoundedWindow(dropDown.Handle); };
    }

    private static GlowTheme GetTheme(ToolStrip? strip) => strip?.Tag is GlowTheme t ? t : GlowTheme.Rainbow;

    public static void PaintTopGlowBar(Graphics g, int width, int height, GlowTheme theme)
    {
        int w = Math.Max(4, width);
        int h = Math.Max(3, height);
        using var grad = new LinearGradientBrush(new Rectangle(0, 0, w, h), System.Drawing.Color.Red, System.Drawing.Color.Blue, 0f);
        grad.InterpolationColors = BuildColorBlend(theme);
        g.FillRectangle(grad, 0, 0, w, h);
    }

    private static ColorBlend BuildColorBlend(GlowTheme theme) => theme switch
    {
        GlowTheme.Gloam => new ColorBlend
        {
            Colors = new[]
            {
                System.Drawing.Color.FromArgb(196, 18, 46),
                System.Drawing.Color.FromArgb(255, 56, 72),
                System.Drawing.Color.FromArgb(255, 174, 56),
                System.Drawing.Color.FromArgb(255, 56, 72),
                System.Drawing.Color.FromArgb(196, 18, 46)
            },
            Positions = new[] { 0.0f, 0.25f, 0.50f, 0.75f, 1.0f }
        },
        GlowTheme.Brightness => new ColorBlend
        {
            Colors = new[]
            {
                System.Drawing.Color.FromArgb(201, 106, 8),
                System.Drawing.Color.FromArgb(255, 184, 28),
                System.Drawing.Color.FromArgb(255, 240, 152),
                System.Drawing.Color.FromArgb(255, 184, 28),
                System.Drawing.Color.FromArgb(201, 106, 8)
            },
            Positions = new[] { 0.0f, 0.25f, 0.50f, 0.75f, 1.0f }
        },
        GlowTheme.Monitors => new ColorBlend
        {
            Colors = new[]
            {
                System.Drawing.Color.FromArgb(22, 82, 216),
                System.Drawing.Color.FromArgb(6, 200, 255),
                System.Drawing.Color.FromArgb(132, 242, 255),
                System.Drawing.Color.FromArgb(6, 200, 255),
                System.Drawing.Color.FromArgb(22, 82, 216)
            },
            Positions = new[] { 0.0f, 0.25f, 0.50f, 0.75f, 1.0f }
        },
        GlowTheme.Scale => new ColorBlend
        {
            Colors = new[]
            {
                System.Drawing.Color.FromArgb(8, 127, 107),
                System.Drawing.Color.FromArgb(16, 217, 139),
                System.Drawing.Color.FromArgb(108, 250, 210),
                System.Drawing.Color.FromArgb(16, 217, 139),
                System.Drawing.Color.FromArgb(8, 127, 107)
            },
            Positions = new[] { 0.0f, 0.25f, 0.50f, 0.75f, 1.0f }
        },
        GlowTheme.Slideshow => new ColorBlend
        {
            Colors = new[]
            {
                System.Drawing.Color.FromArgb(92, 44, 224),
                System.Drawing.Color.FromArgb(164, 82, 255),
                System.Drawing.Color.FromArgb(242, 114, 198),
                System.Drawing.Color.FromArgb(164, 82, 255),
                System.Drawing.Color.FromArgb(92, 44, 224)
            },
            Positions = new[] { 0.0f, 0.25f, 0.50f, 0.75f, 1.0f }
        },
        GlowTheme.Language => new ColorBlend
        {
            Colors = new[]
            {
                System.Drawing.Color.FromArgb(59, 116, 196),
                System.Drawing.Color.FromArgb(108, 194, 255),
                System.Drawing.Color.FromArgb(204, 235, 255),
                System.Drawing.Color.FromArgb(108, 194, 255),
                System.Drawing.Color.FromArgb(59, 116, 196)
            },
            Positions = new[] { 0.0f, 0.25f, 0.50f, 0.75f, 1.0f }
        },
        GlowTheme.Night => new ColorBlend
        {
            Colors = new[]
            {
                System.Drawing.Color.FromArgb(36, 56, 158),
                System.Drawing.Color.FromArgb(115, 72, 224),
                System.Drawing.Color.FromArgb(242, 122, 98)
            },
            Positions = new[] { 0.0f, 0.52f, 1.0f }
        },
        GlowTheme.Diagnostics => new ColorBlend
        {
            Colors = new[]
            {
                System.Drawing.Color.FromArgb(82, 100, 134),
                System.Drawing.Color.FromArgb(158, 184, 220),
                System.Drawing.Color.FromArgb(230, 240, 255),
                System.Drawing.Color.FromArgb(158, 184, 220),
                System.Drawing.Color.FromArgb(82, 100, 134)
            },
            Positions = new[] { 0.0f, 0.25f, 0.50f, 0.75f, 1.0f }
        },
        _ => new ColorBlend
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
        }
    };

    private static (System.Drawing.Color hoverBg, System.Drawing.Color hoverBorder, System.Drawing.Color accent) GetThemeAccents(GlowTheme theme) => theme switch
    {
        GlowTheme.Gloam => (System.Drawing.Color.FromArgb(52, 26, 34), System.Drawing.Color.FromArgb(148, 46, 62), System.Drawing.Color.FromArgb(255, 92, 76)),
        GlowTheme.Brightness => (System.Drawing.Color.FromArgb(48, 40, 26), System.Drawing.Color.FromArgb(138, 104, 42), System.Drawing.Color.FromArgb(255, 196, 62)),
        GlowTheme.Monitors => (System.Drawing.Color.FromArgb(28, 44, 62), System.Drawing.Color.FromArgb(54, 116, 152), System.Drawing.Color.FromArgb(56, 198, 244)),
        GlowTheme.Scale => (System.Drawing.Color.FromArgb(24, 46, 44), System.Drawing.Color.FromArgb(42, 122, 96), System.Drawing.Color.FromArgb(46, 224, 158)),
        GlowTheme.Slideshow => (System.Drawing.Color.FromArgb(42, 32, 62), System.Drawing.Color.FromArgb(108, 70, 158), System.Drawing.Color.FromArgb(196, 120, 255)),
        GlowTheme.Language => (System.Drawing.Color.FromArgb(32, 42, 60), System.Drawing.Color.FromArgb(70, 108, 152), System.Drawing.Color.FromArgb(124, 202, 255)),
        GlowTheme.Night => (System.Drawing.Color.FromArgb(36, 32, 60), System.Drawing.Color.FromArgb(98, 76, 154), System.Drawing.Color.FromArgb(164, 134, 255)),
        GlowTheme.Diagnostics => (System.Drawing.Color.FromArgb(34, 40, 54), System.Drawing.Color.FromArgb(92, 108, 136), System.Drawing.Color.FromArgb(182, 206, 238)),
        _ => (HoverBg, HoverBorder, System.Drawing.Color.FromArgb(56, 198, 244))
    };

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
        var theme = GetTheme(e.ToolStrip);
        int w = Math.Max(4, e.AffectedBounds.Width);
        int h = Math.Max(3, (int)MathF.Round(3f * (e.ToolStrip.DeviceDpi / 96f)));
        PaintTopGlowBar(g, w, h, theme);

        // On Windows 10 (build < 22000), DWMWA_BORDER_COLOR is unavailable so draw a crisp 1px border manually
        if (Environment.OSVersion.Version.Build < 22000)
        {
            var (_, borderCol, _) = GetThemeAccents(theme);
            using var pen = new Pen(theme == GlowTheme.Rainbow ? System.Drawing.Color.FromArgb(46, 53, 72) : borderCol);
            g.DrawRectangle(pen, 0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
        }
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled) return;

        var (hoverBg, hoverBorder, _) = GetThemeAccents(GetTheme(e.ToolStrip));
        float scale = Math.Max(1.0f, (e.ToolStrip?.DeviceDpi ?? 96) / 96.0f);
        int insetX = Math.Max(3, (int)MathF.Round(3f * scale));
        int rad = Math.Max(4, (int)MathF.Round(5f * scale));
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new Rectangle(insetX, 1, Math.Max(4, e.Item.Width - insetX * 2), Math.Max(4, e.Item.Height - 2));
        using var path = RoundedRect(r, rad);
        using var fill = new SolidBrush(hoverBg);
        using var border = new Pen(hoverBorder);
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
        var (_, _, accent) = GetThemeAccents(GetTheme(e.ToolStrip));
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float scale = Math.Max(1.0f, (e.ToolStrip?.DeviceDpi ?? 96) / 96.0f);
        var r = e.ImageRectangle;
        float cx = Math.Max(r.X + r.Width * 0.5f, 13.5f * scale);
        float cy = r.Y + r.Height * 0.5f;

        using var pen = new Pen(accent, Math.Max(1.6f, 1.9f * scale))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        g.DrawLines(pen, new[]
        {
            new PointF(cx - 4.0f * scale, cy),
            new PointF(cx - 1.0f * scale, cy + 3.0f * scale),
            new PointF(cx + 4.8f * scale, cy - 3.2f * scale)
        });
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = e.Item?.Enabled == true ? MutedTextColor : System.Drawing.Color.FromArgb(80, 90, 110);
        base.OnRenderArrow(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        float scale = Math.Max(1.0f, (e.ToolStrip?.DeviceDpi ?? 96) / 96.0f);
        int inset = Math.Max(10, (int)MathF.Round(10f * scale));
        int y = e.Item.Height / 2;
        using var pen = new Pen(System.Drawing.Color.FromArgb(42, 48, 66));
        e.Graphics.DrawLine(pen, inset, y, e.Item.Width - inset, y);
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
        using var labelBrush = new SolidBrush(System.Drawing.Color.FromArgb(218, 206, 182));
        using var pctBrush = new SolidBrush(System.Drawing.Color.FromArgb(255, 198, 64));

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
        using (var trackBrush = new SolidBrush(System.Drawing.Color.FromArgb(54, 48, 38)))
            g.FillRectangle(trackBrush, padX, trackY, trackW, trackH);

        // 100% reference tick mark
        float t100 = (1.0f - MinVal) / (MaxVal - MinVal);
        int tickX = padX + (int)MathF.Round(trackW * t100);
        using (var tickPen = new Pen(System.Drawing.Color.FromArgb(140, 122, 86), Math.Max(1f, DpiScale)))
            g.DrawLine(tickPen, tickX, trackY - Scaled(3), tickX, trackY + trackH + Scaled(3));

        // Filled luminous warm amber -> solar gold track
        if (fillW > 2)
        {
            var fillRect = new Rectangle(padX, trackY, fillW, trackH);
            using var grad = new LinearGradientBrush(
                new Rectangle(padX, trackY, trackW, trackH),
                System.Drawing.Color.FromArgb(204, 110, 12),
                System.Drawing.Color.FromArgb(255, 226, 98),
                0f);
            g.FillRectangle(grad, fillRect);
        }

        // Crisp warm gold thumb knob
        int thumbX = padX + fillW;
        int thumbR = Scaled(_dragging ? 7 : 6);
        var thumbRect = new Rectangle(thumbX - thumbR, trackY + trackH / 2 - thumbR, thumbR * 2, thumbR * 2);
        using var thumbBrush = new SolidBrush(System.Drawing.Color.FromArgb(255, 249, 232));
        using var thumbPen = new Pen(System.Drawing.Color.FromArgb(255, 192, 46), Math.Max(1.5f, 2.0f * DpiScale));
        g.FillEllipse(thumbBrush, thumbRect);
        g.DrawEllipse(thumbPen, thumbRect);
    }
}
