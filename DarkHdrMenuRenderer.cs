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

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    internal static float GetTargetDpiScale(ToolStrip? strip)
    {
        try
        {
            IntPtr hmon = IntPtr.Zero;
            // Child submenus must always use their parent strip's monitor DPI so layout never mismatches
            if (strip is ToolStripDropDown dd && dd.OwnerItem?.Owner is ToolStrip parent && parent.IsHandleCreated)
                hmon = MonitorFromWindow(parent.Handle, 2 /* MONITOR_DEFAULTTONEAREST */);
            if (hmon == IntPtr.Zero && strip != null && strip.IsHandleCreated && strip.Visible)
                hmon = MonitorFromWindow(strip.Handle, 2 /* MONITOR_DEFAULTTONEAREST */);
            if (hmon == IntPtr.Zero)
                hmon = MonitorFromPoint(Cursor.Position, 2 /* MONITOR_DEFAULTTONEAREST */);
            if (hmon != IntPtr.Zero && GetDpiForMonitor(hmon, 0, out uint dpiX, out _) == 0 && dpiX >= 96)
                return Math.Max(1.0f, dpiX / 96.0f);
        }
        catch { }
        return Math.Max(1.0f, (strip?.DeviceDpi ?? 96) / 96.0f);
    }

    internal static void ClampDropDownToScreen(ToolStripDropDown dropDown)
    {
        if (dropDown.IsDisposed || !dropDown.Visible) return;

        Screen targetScreen;
        ToolStrip? parentStrip = dropDown.OwnerItem?.Owner;
        if (parentStrip != null && parentStrip.IsHandleCreated)
            targetScreen = Screen.FromHandle(parentStrip.Handle);
        else if (dropDown is ContextMenuStrip cms && cms.SourceControl != null && cms.SourceControl.IsHandleCreated)
            targetScreen = Screen.FromControl(cms.SourceControl);
        else
            targetScreen = Screen.FromPoint(Cursor.Position);

        Rectangle bounds = targetScreen.Bounds;
        Rectangle work = targetScreen.WorkingArea;
        int x = dropDown.Left;
        int y = dropDown.Top;
        int w = dropDown.Width;
        int h = dropDown.Height;

        if (parentStrip != null && parentStrip.IsHandleCreated)
        {
            // Keep child submenus strictly on the parent's monitor; flip to the left if overflowing right edge
            if (x + w > bounds.Right)
                x = parentStrip.Left - w + 2;
            if (x < bounds.Left)
                x = bounds.Left;
            if (x + w > bounds.Right)
                x = Math.Max(bounds.Left, bounds.Right - w);
        }
        else
        {
            x = Math.Clamp(x, bounds.Left, Math.Max(bounds.Left, bounds.Right - w));
        }

        Rectangle vBounds = h <= work.Height ? work : bounds;
        y = Math.Clamp(y, vBounds.Top, Math.Max(vBounds.Top, vBounds.Bottom - h));

        if (x != dropDown.Left || y != dropDown.Top)
            dropDown.Location = new Point(x, y);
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
        menu.ShowCheckMargin = false;
        menu.Tag = theme;
        ApplyDpiMetrics(menu);
        menu.HandleCreated += (_, _) => { ApplyDpiMetrics(menu); EnableDarkRoundedWindow(menu.Handle); };
        menu.Opening += (_, _) => { ApplyDpiMetrics(menu); EnableDarkRoundedWindow(menu.Handle); };
        menu.Opened += (_, _) => ClampDropDownToScreen(menu);
        menu.SizeChanged += (_, _) => ClampDropDownToScreen(menu);
    }

    public static void StyleDropDown(ToolStripDropDown dropDown, GlowTheme theme)
    {
        dropDown.BackColor = BgColor;
        dropDown.ForeColor = TextColor;
        dropDown.Tag = theme;
        if (dropDown is ToolStripDropDownMenu ddm)
        {
            ddm.ShowImageMargin = true;
            ddm.ShowCheckMargin = false;
        }
        ApplyDpiMetrics(dropDown);
        dropDown.HandleCreated += (_, _) => { ApplyDpiMetrics(dropDown); EnableDarkRoundedWindow(dropDown.Handle); };
        dropDown.Opening += (_, _) => { ApplyDpiMetrics(dropDown); EnableDarkRoundedWindow(dropDown.Handle); };
        dropDown.Opened += (_, _) => ClampDropDownToScreen(dropDown);
        dropDown.SizeChanged += (_, _) => ClampDropDownToScreen(dropDown);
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
        int h = Math.Max(3, (int)MathF.Round(3f * GetTargetDpiScale(e.ToolStrip)));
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
        float scale = GetTargetDpiScale(e.ToolStrip);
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
        // Center strictly inside WinForms' allocated ImageRectangle and size proportionally to it
        // so the checkmark never collides with item text or shrinks to the left edge at 100%..300% DPI.
        var r = e.ImageRectangle;
        float boxSize = Math.Max(10f, Math.Min(r.Width, r.Height));
        float cx = r.X + r.Width * 0.5f;
        float cy = r.Y + r.Height * 0.5f;
        float u = boxSize * 0.055f;

        using var pen = new Pen(accent, Math.Clamp(boxSize * 0.105f, 1.5f, 3.2f))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        g.DrawLines(pen, new[]
        {
            new PointF(cx - 3.6f * u, cy + 0.2f * u),
            new PointF(cx - 0.8f * u, cy + 2.9f * u),
            new PointF(cx + 4.0f * u, cy - 2.8f * u)
        });
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = e.Item?.Enabled == true ? MutedTextColor : System.Drawing.Color.FromArgb(80, 90, 110);
        base.OnRenderArrow(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        float scale = GetTargetDpiScale(e.ToolStrip);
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

    // Non-HWND top spacer so ToolStripControlHost (brightness slider) never overlaps the DPI-scaled top RGB/HDR bar
    internal sealed class MenuTopSpacerItem : ToolStripItem
    {
        private readonly float _baseHeight;

        public MenuTopSpacerItem(int height = 6)
        {
            _baseHeight = height;
            AutoSize = false;
            Enabled = false;
            Size = new Size(1, height);
            Margin = Padding.Empty;
            Padding = Padding.Empty;
        }

        public void UpdateScale(float scale)
        {
            int h = Math.Max(4, (int)MathF.Round(_baseHeight * Math.Max(1.0f, scale)));
            if (Size.Height != h)
                Size = new Size(1, h);
        }

        public override Size GetPreferredSize(Size constrainingSize) => Size;
        protected override void OnPaint(PaintEventArgs e) { }
    }

    internal sealed class HdrBrightnessSliderControl : Control
{
    private readonly Action<float> _onLiveChange;
    private readonly Action<float> _onCommit;
    private float _value = 1.0f; // 0.10 .. 1.50
    private float _dpiScaleOverride;
    private bool _dragging;

    private const float MinVal = 0.10f;
    private const float MaxVal = 1.50f;

    private float DpiScale => _dpiScaleOverride > 0f ? _dpiScaleOverride : Math.Max(1.0f, DeviceDpi / 96.0f);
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

    public void UpdateScaledSize(float? targetScale = null)
    {
        if (targetScale.HasValue)
            _dpiScaleOverride = Math.Max(1.0f, targetScale.Value);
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
        _dpiScaleOverride = Math.Max(1.0f, DeviceDpi / 96.0f);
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

// Inline single-row segmented selector for OLED Idle Blackout (Off / 5m / 10m / 15m / 30m).
// Eliminates 3rd-level nested flyout menus so the Brightness submenu never spills onto another monitor.
internal sealed class IdleBlackoutSelectorControl : Control
{
    private static readonly int[] Options = { 0, 5, 10, 15, 30 };

    private readonly Action<int> _onSelect;
    private int _selectedMinutes;
    private int _hoverIndex = -1;
    private float _dpiScaleOverride;

    private float DpiScale => _dpiScaleOverride > 0f ? _dpiScaleOverride : Math.Max(1.0f, DeviceDpi / 96.0f);
    private int Scaled(float px) => Math.Max(1, (int)MathF.Round(px * DpiScale));

    public int SelectedMinutes
    {
        get => _selectedMinutes;
        set
        {
            if (_selectedMinutes != value)
            {
                _selectedMinutes = value;
                Invalidate();
            }
        }
    }

    public IdleBlackoutSelectorControl(int initialMinutes, Action<int> onSelect)
    {
        _selectedMinutes = initialMinutes;
        _onSelect = onSelect;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        BackColor = System.Drawing.Color.FromArgb(20, 23, 32);
        Cursor = Cursors.Hand;
        UpdateScaledSize();
    }

    public void UpdateScaledSize(float? targetScale = null)
    {
        if (targetScale.HasValue)
            _dpiScaleOverride = Math.Max(1.0f, targetScale.Value);
        var sz = new Size(Scaled(240), Scaled(50));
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
        _dpiScaleOverride = Math.Max(1.0f, DeviceDpi / 96.0f);
        UpdateScaledSize();
        Invalidate();
    }

    private Rectangle GetPillRect(int index)
    {
        int padX = Scaled(12);
        int gap = Scaled(4);
        int topY = Scaled(22);
        int h = Scaled(23);
        int availW = Math.Max(50, Width - padX * 2 - gap * (Options.Length - 1));
        int w = availW / Options.Length;
        int x = padX + index * (w + gap);
        int extra = (index == Options.Length - 1) ? (Width - padX - (x + w)) : 0;
        return new Rectangle(x, topY, Math.Max(10, w + extra), h);
    }

    private int HitTestPill(Point pt)
    {
        for (int i = 0; i < Options.Length; i++)
        {
            if (GetPillRect(i).Contains(pt))
                return i;
        }
        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int idx = HitTestPill(e.Location);
        if (idx != _hoverIndex)
        {
            _hoverIndex = idx;
            Invalidate();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (_hoverIndex != -1)
        {
            _hoverIndex = -1;
            Invalidate();
        }
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            int idx = HitTestPill(e.Location);
            if (idx >= 0)
            {
                _selectedMinutes = Options[idx];
                Invalidate();
                _onSelect(_selectedMinutes);
            }
        }
        base.OnMouseDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);

        int padX = Scaled(12);
        using var headerFont = new Font("Segoe UI", Math.Max(9f, 11.2f * DpiScale), FontStyle.Regular, GraphicsUnit.Pixel);
        using var pillFont = new Font("Segoe UI", Math.Max(9f, 11.0f * DpiScale), FontStyle.Regular, GraphicsUnit.Pixel);
        using var pillFontBold = new Font("Segoe UI", Math.Max(9f, 11.0f * DpiScale), FontStyle.Bold, GraphicsUnit.Pixel);

        TextRenderer.DrawText(g, Strings.IdleBlackoutHeader, headerFont,
            new Rectangle(padX, Scaled(2), Math.Max(10, Width - padX * 2), Scaled(18)),
            System.Drawing.Color.FromArgb(164, 174, 196),
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

        int rad = Math.Max(3, Scaled(4));
        for (int i = 0; i < Options.Length; i++)
        {
            var r = GetPillRect(i);
            bool active = _selectedMinutes == Options[i];
            bool hovered = _hoverIndex == i;

            using var path = BuildRoundRect(r, rad);
            var bg = active
                ? System.Drawing.Color.FromArgb(62, 48, 24)
                : (hovered ? System.Drawing.Color.FromArgb(44, 48, 62) : System.Drawing.Color.FromArgb(30, 35, 48));
            var border = active
                ? System.Drawing.Color.FromArgb(228, 172, 48)
                : (hovered ? System.Drawing.Color.FromArgb(88, 98, 126) : System.Drawing.Color.FromArgb(48, 56, 78));
            var fg = active
                ? System.Drawing.Color.FromArgb(255, 214, 96)
                : System.Drawing.Color.FromArgb(218, 224, 238);

            using (var fill = new SolidBrush(bg)) g.FillPath(fill, path);
            using (var pen = new Pen(border, 1f)) g.DrawPath(pen, path);

            TextRenderer.DrawText(g, Strings.IdleBlackoutShort(Options[i]), active ? pillFontBold : pillFont, r, fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    private static GraphicsPath BuildRoundRect(Rectangle r, int radius)
    {
        int d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var path = new GraphicsPath();
        if (d <= 0) { path.AddRectangle(r); return path; }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
