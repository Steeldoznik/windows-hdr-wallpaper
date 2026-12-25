using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace HdrJxrWallpaper;

// Borderless, Win11-rounded dark HDR Per-Monitor setup window matching the exact tray menu design system.
// Uses custom toggle switches, rounded cards, rounded dark buttons, and DarkHdrMenuRenderer dropdown selectors
// (zero white WinForms combo boxes, zero OS accent titlebar clash, true 10-bit HDR top glow bar).
internal sealed class MonitorsForm : Form
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    private const int WM_NCLBUTTONDOWN = 0xA1;
    private const int HTCAPTION = 0x2;

    private static readonly System.Drawing.Color BgColor = System.Drawing.Color.FromArgb(20, 23, 32);
    private static readonly System.Drawing.Color CardBg = System.Drawing.Color.FromArgb(27, 32, 46);
    private static readonly System.Drawing.Color CardBgInactive = System.Drawing.Color.FromArgb(23, 27, 38);
    private static readonly System.Drawing.Color CardBorder = System.Drawing.Color.FromArgb(44, 52, 74);
    private static readonly System.Drawing.Color ActiveCardBorder = System.Drawing.Color.FromArgb(52, 174, 224);
    private static readonly System.Drawing.Color BtnBg = System.Drawing.Color.FromArgb(37, 44, 64);
    private static readonly System.Drawing.Color BtnHover = System.Drawing.Color.FromArgb(50, 60, 86);
    private static readonly System.Drawing.Color BtnBorder = System.Drawing.Color.FromArgb(60, 72, 102);
    private static readonly System.Drawing.Color PrimaryBtnBg = System.Drawing.Color.FromArgb(26, 98, 134);
    private static readonly System.Drawing.Color PrimaryBtnHover = System.Drawing.Color.FromArgb(34, 122, 166);
    private static readonly System.Drawing.Color PrimaryBtnBorder = System.Drawing.Color.FromArgb(56, 176, 224);
    private static readonly System.Drawing.Color TextColor = System.Drawing.Color.FromArgb(238, 242, 248);
    private static readonly System.Drawing.Color MutedColor = System.Drawing.Color.FromArgb(146, 158, 184);
    private static readonly System.Drawing.Color DisabledColor = System.Drawing.Color.FromArgb(88, 98, 120);
    private static readonly System.Drawing.Color AccentCyan = System.Drawing.Color.FromArgb(56, 198, 244);
    private static readonly System.Drawing.Color AccentGloam = System.Drawing.Color.FromArgb(245, 96, 82);
    private static readonly System.Drawing.Color DividerColor = System.Drawing.Color.FromArgb(38, 45, 64);

    private readonly Icon _appIcon;
    private readonly HdrMenuGlowHost _glowHost;
    private readonly Func<List<MonitorTarget>> _queryMonitors;
    private readonly Func<AppConfig> _getConfig;
    private readonly Func<List<MonitorTarget>, HashSet<string>> _getActivePaths;
    private readonly Action<bool> _onSetAllHdr;
    private readonly Action<MonitorTarget, List<MonitorTarget>> _onToggleMonitor;
    private readonly Action<MonitorTarget, List<MonitorTarget>> _onPickWallpaper;
    private readonly Action<MonitorTarget> _onResetCustomWallpaper;
    private readonly Action<MonitorTarget, string?> _onSetGammaOverride;
    private readonly Action<MonitorTarget, string?> _onSetScaleOverride;

    private readonly Panel _headerPanel;
    private readonly Label _titleLabel;
    private readonly CloseButtonControl _closeBtn;
    private readonly Panel _allHdrBar;
    private readonly DarkToggleSwitch _allHdrToggle;
    private readonly Label _allHdrLabel;
    private readonly FlowLayoutPanel _cardsPanel;
    private readonly List<ContextMenuStrip> _ownedPopups = new();
    private bool _rebuilding;

    private float DpiScale => Math.Max(1.0f, DeviceDpi / 96.0f);
    private int S(float px) => (int)MathF.Round(px * DpiScale);

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW for crisp depth on Win10/11
            return cp;
        }
    }

    public MonitorsForm(
        Icon appIcon,
        HdrMenuGlowHost glowHost,
        Func<List<MonitorTarget>> queryMonitors,
        Func<AppConfig> getConfig,
        Func<List<MonitorTarget>, HashSet<string>> getActivePaths,
        Action<bool> onSetAllHdr,
        Action<MonitorTarget, List<MonitorTarget>> onToggleMonitor,
        Action<MonitorTarget, List<MonitorTarget>> onPickWallpaper,
        Action<MonitorTarget> onResetCustomWallpaper,
        Action<MonitorTarget, string?> onSetGammaOverride,
        Action<MonitorTarget, string?> onSetScaleOverride)
    {
        _appIcon = appIcon;
        _glowHost = glowHost;
        _queryMonitors = queryMonitors;
        _getConfig = getConfig;
        _getActivePaths = getActivePaths;
        _onSetAllHdr = onSetAllHdr;
        _onToggleMonitor = onToggleMonitor;
        _onPickWallpaper = onPickWallpaper;
        _onResetCustomWallpaper = onResetCustomWallpaper;
        _onSetGammaOverride = onSetGammaOverride;
        _onSetScaleOverride = onSetScaleOverride;

        Text = Strings.MonitorsWindowTitle;
        Icon = appIcon;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = false;
        KeyPreview = true;
        BackColor = BgColor;
        ForeColor = TextColor;
        Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);
        DoubleBuffered = true;

        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
                Close();
        };
        HandleCreated += (_, _) => EnableDarkRoundedWindow(Handle);

        // Custom sleek dark header bar (draggable, sits right below the 3px HDR glow strip)
        _headerPanel = new Panel
        {
            Dock = DockStyle.Top,
            Height = S(44),
            BackColor = BgColor
        };
        _headerPanel.MouseDown += OnHeaderDragMouseDown;
        _headerPanel.Paint += (_, pe) =>
        {
            // Full-width top rainbow bar (SDR fallback; overlaid by true 10-bit HDR glow on HDR screens)
            int w = Math.Max(4, _headerPanel.Width);
            int barH = Math.Max(3, S(3));
            using (var grad = new LinearGradientBrush(new Rectangle(0, 0, w, barH), System.Drawing.Color.Red, System.Drawing.Color.Blue, 0f))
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
                pe.Graphics.FillRectangle(grad, 0, 0, w, barH);
            }

            // App icon
            int icoSz = S(18);
            pe.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            pe.Graphics.DrawIcon(_appIcon, new Rectangle(S(14), S(15), icoSz, icoSz));
            // Subtle bottom divider
            using var pen = new Pen(DividerColor, 1f);
            pe.Graphics.DrawLine(pen, S(14), _headerPanel.Height - 1, _headerPanel.Width - S(14), _headerPanel.Height - 1);
        };

        _titleLabel = new Label
        {
            Text = Strings.MonitorsWindowTitle,
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 10f, FontStyle.Regular),
            ForeColor = TextColor,
            BackColor = System.Drawing.Color.Transparent,
            Location = new Point(S(40), S(14))
        };
        _titleLabel.MouseDown += OnHeaderDragMouseDown;
        _headerPanel.Controls.Add(_titleLabel);

        _closeBtn = new CloseButtonControl { Size = new Size(S(32), S(28)) };
        _closeBtn.Click += (_, _) => Close();
        _headerPanel.Controls.Add(_closeBtn);
        _headerPanel.Resize += (_, _) =>
        {
            _closeBtn.Location = new Point(_headerPanel.Width - _closeBtn.Width - S(8), S(9));
        };

        // Top toggle row ("All HDR monitors")
        _allHdrBar = new Panel
        {
            Dock = DockStyle.Top,
            Height = S(42),
            BackColor = BgColor
        };

        _allHdrToggle = new DarkToggleSwitch
        {
            Location = new Point(S(16), S(11)),
            Size = new Size(S(38), S(20))
        };
        _allHdrToggle.CheckedChanged += (_, _) =>
        {
            if (_rebuilding) return;
            _onSetAllHdr(_allHdrToggle.Checked);
            RebuildCards();
        };
        _allHdrBar.Controls.Add(_allHdrToggle);

        _allHdrLabel = new Label
        {
            Text = Strings.AllHdrMonitors,
            AutoSize = true,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular),
            ForeColor = TextColor,
            Location = new Point(S(62), S(11)),
            Cursor = Cursors.Hand
        };
        _allHdrLabel.Click += (_, _) => _allHdrToggle.Checked = !_allHdrToggle.Checked;
        _allHdrBar.Controls.Add(_allHdrLabel);

        // Cards container
        _cardsPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            Padding = new Padding(S(14), S(2), S(14), S(12)),
            BackColor = BgColor
        };

        Controls.Add(_cardsPanel);
        Controls.Add(_allHdrBar);
        Controls.Add(_headerPanel);

        _glowHost.AttachToForm(this, isGloamTheme: false);
        RebuildCards();
        PositionOnCursorMonitor();
    }

    private void OnHeaderDragMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            ReleaseCapture();
            SendMessage(Handle, WM_NCLBUTTONDOWN, new IntPtr(HTCAPTION), IntPtr.Zero);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        int w = Math.Max(4, ClientSize.Width);
        int h = Math.Max(3, S(3));

        // Full-width top rainbow bar (SDR fallback; overlaid by true 10-bit HDR glow on HDR screens)
        using var grad = new LinearGradientBrush(new Rectangle(0, 0, w, h), System.Drawing.Color.Red, System.Drawing.Color.Blue, 0f);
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
        g.FillRectangle(grad, 0, 0, w, h);

        if (Environment.OSVersion.Version.Build < 22000)
        {
            using var pen = new Pen(CardBorder, 1f);
            g.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }
    }

    public void PositionOnCursorMonitor()
    {
        var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        int x = wa.Left + Math.Max(0, (wa.Width - Width) / 2);
        int y = wa.Top + Math.Max(0, (wa.Height - Height) / 2);
        Location = new Point(
            Math.Clamp(x, wa.Left, Math.Max(wa.Left, wa.Right - Width)),
            Math.Clamp(y, wa.Top, Math.Max(wa.Top, wa.Bottom - Height)));
    }

    private void DisposeOwnedPopups()
    {
        foreach (var p in _ownedPopups) p.Dispose();
        _ownedPopups.Clear();
    }

    public void RebuildCards()
    {
        _rebuilding = true;
        try
        {
            Text = Strings.MonitorsWindowTitle;
            _titleLabel.Text = Strings.MonitorsWindowTitle;
            _allHdrLabel.Text = Strings.AllHdrMonitors;

            var cfg = _getConfig();
            var monitors = _queryMonitors();
            var activePaths = _getActivePaths(monitors);
            _allHdrToggle.Checked = cfg.AllHdr;

            DisposeOwnedPopups();
            _cardsPanel.SuspendLayout();
            while (_cardsPanel.Controls.Count > 0)
            {
                var c = _cardsPanel.Controls[0];
                _cardsPanel.Controls.RemoveAt(0);
                c.Dispose();
            }

            int formW = S(508);
            int cardW = formW - S(28);
            int cardH = S(114);
            int cardGap = S(10);

            var nameCounts = monitors.GroupBy(m => m.FriendlyName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
            var nameIdx = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var mon in monitors)
            {
                string title = mon.FriendlyName;
                if (nameCounts.TryGetValue(mon.FriendlyName, out int cnt) && cnt > 1)
                {
                    nameIdx.TryGetValue(mon.FriendlyName, out int idx);
                    idx++;
                    nameIdx[mon.FriendlyName] = idx;
                    title = $"{mon.FriendlyName} #{idx}";
                }

                bool isActive = activePaths.Contains(mon.TargetPath);
                cfg.PerMonitor.TryGetValue(mon.TargetPath, out var mc);
                bool hasCustom = mc != null && !string.IsNullOrWhiteSpace(mc.ImagePath) && File.Exists(mc.ImagePath);

                var card = new RoundedCardPanel(isActive, S(8))
                {
                    Width = cardW,
                    Height = cardH,
                    BackColor = BgColor,
                    Margin = new Padding(0, 0, 0, cardGap)
                };

                var capturedMon = mon;
                var capturedAll = monitors;

                // Row 1: Modern Toggle Switch + Monitor Name + HDR/SDR spec pill
                var toggle = new DarkToggleSwitch
                {
                    Checked = isActive,
                    Location = new Point(S(14), S(13)),
                    Size = new Size(S(36), S(19))
                };
                toggle.CheckedChanged += (_, _) =>
                {
                    if (_rebuilding) return;
                    _onToggleMonitor(capturedMon, capturedAll);
                    RebuildCards();
                };
                card.Controls.Add(toggle);

                var nameLbl = new Label
                {
                    Text = title,
                    AutoSize = true,
                    Font = new Font("Segoe UI Semibold", 10f, FontStyle.Regular),
                    ForeColor = isActive ? TextColor : MutedColor,
                    BackColor = System.Drawing.Color.Transparent,
                    Location = new Point(S(58), S(12)),
                    Cursor = Cursors.Hand
                };
                nameLbl.Click += (_, _) => toggle.Checked = !toggle.Checked;
                card.Controls.Add(nameLbl);

                string badgeText = mon.HdrEnabled
                    ? $"{mon.Bounds.Width}x{mon.Bounds.Height}  ·  {mon.BitsPerChannel}-bit HDR  ·  {mon.SdrWhiteScRgb * 80f:F0} {Strings.NitsUnit}"
                    : $"{mon.Bounds.Width}x{mon.Bounds.Height}  ·  SDR";
                var badge = new BadgePillLabel(badgeText, mon.HdrEnabled, DpiScale);
                badge.Location = new Point(cardW - badge.Width - S(14), S(12));
                card.Controls.Add(badge);

                // Row 2: Current wallpaper text + Pick (primary cyan) + Reset buttons
                string wpText;
                if (!isActive)
                    wpText = Strings.MonitorUsingWindowsWallpaper;
                else if (hasCustom)
                    wpText = $"{Path.GetFileName(mc!.ImagePath)}  ({Strings.CustomWallpaperTag})";
                else if (!string.IsNullOrWhiteSpace(cfg.ImagePath))
                    wpText = $"{Strings.GlobalWallpaperPrefix}: {Path.GetFileName(cfg.ImagePath)}";
                else
                    wpText = Strings.NoFileSelected;

                var btnReset = new DarkRoundedButton(Strings.MonitorResetShort, isPrimary: false, DpiScale)
                {
                    Size = new Size(S(80), S(27)),
                    Enabled = hasCustom
                };
                btnReset.Location = new Point(cardW - btnReset.Width - S(14), S(43));
                btnReset.Click += (_, _) =>
                {
                    _onResetCustomWallpaper(capturedMon);
                    RebuildCards();
                };
                card.Controls.Add(btnReset);

                var btnPick = new DarkRoundedButton(Strings.MonitorPickShort, isPrimary: true, DpiScale)
                {
                    Size = new Size(S(92), S(27))
                };
                btnPick.Location = new Point(btnReset.Left - btnPick.Width - S(7), S(43));
                btnPick.Click += (_, _) =>
                {
                    _onPickWallpaper(capturedMon, capturedAll);
                    RebuildCards();
                };
                card.Controls.Add(btnPick);

                var wpLabel = new Label
                {
                    Text = wpText,
                    AutoEllipsis = true,
                    Font = new Font("Segoe UI", 9f, FontStyle.Regular),
                    ForeColor = hasCustom ? TextColor : MutedColor,
                    BackColor = System.Drawing.Color.Transparent,
                    Location = new Point(S(14), S(47)),
                    Size = new Size(Math.Max(S(120), btnPick.Left - S(22)), S(20))
                };
                card.Controls.Add(wpLabel);

                // Row 3: Custom dark pill dropdown selectors (using DarkHdrMenuRenderer + HDR glow bar!)
                var lblGamma = new Label
                {
                    Text = "Gloam:",
                    AutoSize = true,
                    Font = new Font("Segoe UI", 8.8f, FontStyle.Regular),
                    ForeColor = MutedColor,
                    BackColor = System.Drawing.Color.Transparent,
                    Location = new Point(S(14), S(81))
                };
                card.Controls.Add(lblGamma);

                string gammaDisplay = mc?.GammaCompensation switch
                {
                    "Off" => Strings.GammaOffShort,
                    "Gamma22" => "Gamma 2.2",
                    "Gamma24" => "Gamma 2.4",
                    _ => $"{Strings.GlobalShort} ({cfg.GammaCompensation})"
                };
                var selGamma = new DarkSelectPill(gammaDisplay, isGloamAccent: !string.IsNullOrWhiteSpace(mc?.GammaCompensation), DpiScale)
                {
                    Location = new Point(lblGamma.Right + S(6), S(76)),
                    Size = new Size(S(146), S(26))
                };
                selGamma.Click += (_, _) =>
                {
                    var pop = CreateSelectorPopup(isGloamTheme: true, new (string label, bool selected, Action onClick)[]
                    {
                        ($"{Strings.GlobalShort} ({cfg.GammaCompensation})", string.IsNullOrWhiteSpace(mc?.GammaCompensation), () => { _onSetGammaOverride(capturedMon, null); RebuildCards(); }),
                        (Strings.GammaOffShort, string.Equals(mc?.GammaCompensation, "Off", StringComparison.OrdinalIgnoreCase), () => { _onSetGammaOverride(capturedMon, "Off"); RebuildCards(); }),
                        ("Gamma 2.2", string.Equals(mc?.GammaCompensation, "Gamma22", StringComparison.OrdinalIgnoreCase), () => { _onSetGammaOverride(capturedMon, "Gamma22"); RebuildCards(); }),
                        ("Gamma 2.4", string.Equals(mc?.GammaCompensation, "Gamma24", StringComparison.OrdinalIgnoreCase), () => { _onSetGammaOverride(capturedMon, "Gamma24"); RebuildCards(); })
                    });
                    pop.Show(selGamma, new Point(0, selGamma.Height + 2));
                };
                card.Controls.Add(selGamma);

                var lblScale = new Label
                {
                    Text = $"{Strings.ScaleShort}:",
                    AutoSize = true,
                    Font = new Font("Segoe UI", 8.8f, FontStyle.Regular),
                    ForeColor = MutedColor,
                    BackColor = System.Drawing.Color.Transparent,
                    Location = new Point(selGamma.Right + S(18), S(81))
                };
                card.Controls.Add(lblScale);

                string scaleDisplay = mc?.ScaleMode switch
                {
                    "Fill" => "Fill",
                    "Fit" => "Fit (OLED)",
                    "Stretch" => "Stretch",
                    _ => $"{Strings.GlobalShort} ({cfg.ScaleMode})"
                };
                var selScale = new DarkSelectPill(scaleDisplay, isGloamAccent: false, DpiScale)
                {
                    Location = new Point(lblScale.Right + S(6), S(76)),
                    Size = new Size(Math.Max(S(120), cardW - lblScale.Right - S(20)), S(26))
                };
                selScale.Click += (_, _) =>
                {
                    var pop = CreateSelectorPopup(isGloamTheme: false, new (string label, bool selected, Action onClick)[]
                    {
                        ($"{Strings.GlobalShort} ({cfg.ScaleMode})", string.IsNullOrWhiteSpace(mc?.ScaleMode), () => { _onSetScaleOverride(capturedMon, null); RebuildCards(); }),
                        ("Fill", string.Equals(mc?.ScaleMode, "Fill", StringComparison.OrdinalIgnoreCase), () => { _onSetScaleOverride(capturedMon, "Fill"); RebuildCards(); }),
                        ("Fit (OLED)", string.Equals(mc?.ScaleMode, "Fit", StringComparison.OrdinalIgnoreCase), () => { _onSetScaleOverride(capturedMon, "Fit"); RebuildCards(); }),
                        ("Stretch", string.Equals(mc?.ScaleMode, "Stretch", StringComparison.OrdinalIgnoreCase), () => { _onSetScaleOverride(capturedMon, "Stretch"); RebuildCards(); })
                    });
                    pop.Show(selScale, new Point(0, selScale.Height + 2));
                };
                card.Controls.Add(selScale);

                _cardsPanel.Controls.Add(card);
            }

            // Fit form tightly to exact content height (zero empty dead space at bottom!)
            int contentH = _headerPanel.Height + _allHdrBar.Height + S(14) + monitors.Count * (cardH + cardGap);
            int maxH = Math.Min(S(600), Screen.FromPoint(Cursor.Position).WorkingArea.Height - S(64));
            ClientSize = new Size(formW, Math.Clamp(contentH, S(180), maxH));
            _closeBtn.Location = new Point(_headerPanel.Width - _closeBtn.Width - S(8), S(9));

            _cardsPanel.ResumeLayout();
        }
        finally
        {
            _rebuilding = false;
        }
    }

    private ContextMenuStrip CreateSelectorPopup(bool isGloamTheme, (string label, bool selected, Action onClick)[] options)
    {
        var menu = new ContextMenuStrip();
        DarkHdrMenuRenderer.ApplyToMenu(menu);
        if (isGloamTheme)
            DarkHdrMenuRenderer.StyleDropDown(menu, gloamRedTheme: true);
        _glowHost.AttachToDropDown(menu, isGloamTheme: isGloamTheme);

        foreach (var (label, selected, onClick) in options)
        {
            var item = new ToolStripMenuItem(label) { Checked = selected };
            item.Click += (_, _) => onClick();
            menu.Items.Add(item);
        }
        _ownedPopups.Add(menu);
        return menu;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            DisposeOwnedPopups();
        base.Dispose(disposing);
    }

    private static void EnableDarkRoundedWindow(IntPtr hwnd)
    {
        try
        {
            int dark = 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
            int round = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
            int borderColor = 0x0044322A; // matches tray menu border
            DwmSetWindowAttribute(hwnd, 34, ref borderColor, sizeof(int));
        }
        catch { }
    }

    // --- Custom cohesive dark UI sub-controls ---

    private sealed class RoundedCardPanel : Panel
    {
        private readonly bool _active;
        private readonly int _radius;

        public RoundedCardPanel(bool active, int radius)
        {
            _active = active;
            _radius = radius;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BgColor);

            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using var path = BuildRoundRect(r, _radius);
            using var fill = new SolidBrush(_active ? CardBg : CardBgInactive);
            using var border = new Pen(_active ? ActiveCardBorder : CardBorder, 1f);
            g.FillPath(fill, path);
            g.DrawPath(border, path);
        }
    }

    private sealed class DarkToggleSwitch : Control
    {
        private bool _checked;
        private bool _hovered;
        public event EventHandler? CheckedChanged;

        public bool Checked
        {
            get => _checked;
            set
            {
                if (_checked != value)
                {
                    _checked = value;
                    Invalidate();
                    CheckedChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }

        public DarkToggleSwitch()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = System.Drawing.Color.Transparent;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnClick(EventArgs e) { Checked = !Checked; base.OnClick(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var trackRect = new Rectangle(1, 1, Width - 3, Height - 3);
            int radius = trackRect.Height / 2;
            using var trackPath = BuildRoundRect(trackRect, radius);

            var trackColor = _checked
                ? (_hovered ? System.Drawing.Color.FromArgb(72, 210, 252) : AccentCyan)
                : (_hovered ? System.Drawing.Color.FromArgb(56, 66, 92) : System.Drawing.Color.FromArgb(44, 52, 74));

            using (var fill = new SolidBrush(trackColor))
                g.FillPath(fill, trackPath);

            if (!_checked)
            {
                using var pen = new Pen(System.Drawing.Color.FromArgb(72, 84, 114), 1f);
                g.DrawPath(pen, trackPath);
            }

            int knobPad = 3;
            int knobDia = Math.Max(6, trackRect.Height - knobPad * 2);
            int knobX = _checked ? (trackRect.Right - knobPad - knobDia) : (trackRect.Left + knobPad);
            int knobY = trackRect.Top + knobPad;
            using var knobBrush = new SolidBrush(_checked ? System.Drawing.Color.FromArgb(14, 18, 28) : System.Drawing.Color.FromArgb(204, 214, 232));
            g.FillEllipse(knobBrush, knobX, knobY, knobDia, knobDia);
        }
    }

    private sealed class DarkRoundedButton : Control
    {
        private readonly bool _isPrimary;
        private readonly float _scale;
        private bool _hovered;
        private bool _pressed;

        public DarkRoundedButton(string text, bool isPrimary, float scale)
        {
            Text = text;
            _isPrimary = isPrimary;
            _scale = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = System.Drawing.Color.Transparent;
            Font = new Font("Segoe UI", 8.8f, isPrimary ? FontStyle.Bold : FontStyle.Regular);
            Cursor = Cursors.Hand;
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            Invalidate();
            base.OnEnabledChanged(e);
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            int rad = Math.Max(4, (int)MathF.Round(5f * _scale));
            using var path = BuildRoundRect(r, rad);

            System.Drawing.Color fillCol, borderCol, txtCol;
            if (!Enabled)
            {
                fillCol = System.Drawing.Color.FromArgb(30, 35, 50);
                borderCol = System.Drawing.Color.FromArgb(44, 52, 72);
                txtCol = DisabledColor;
            }
            else if (_isPrimary)
            {
                fillCol = _pressed ? System.Drawing.Color.FromArgb(20, 82, 114) : (_hovered ? PrimaryBtnHover : PrimaryBtnBg);
                borderCol = PrimaryBtnBorder;
                txtCol = System.Drawing.Color.FromArgb(244, 248, 255);
            }
            else
            {
                fillCol = _pressed ? System.Drawing.Color.FromArgb(30, 36, 54) : (_hovered ? BtnHover : BtnBg);
                borderCol = BtnBorder;
                txtCol = TextColor;
            }

            using (var fill = new SolidBrush(fillCol)) g.FillPath(fill, path);
            using (var pen = new Pen(borderCol, 1f)) g.DrawPath(pen, path);

            TextRenderer.DrawText(g, Text, Font, r, txtCol,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    private sealed class DarkSelectPill : Control
    {
        private readonly bool _isGloamAccent;
        private readonly float _scale;
        private bool _hovered;

        public DarkSelectPill(string text, bool isGloamAccent, float scale)
        {
            Text = text;
            _isGloamAccent = isGloamAccent;
            _scale = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = System.Drawing.Color.Transparent;
            Font = new Font("Segoe UI", 8.6f, FontStyle.Regular);
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            int rad = Math.Max(4, (int)MathF.Round(5f * _scale));
            using var path = BuildRoundRect(r, rad);

            var fillCol = _hovered ? BtnHover : System.Drawing.Color.FromArgb(33, 39, 56);
            var borderCol = _isGloamAccent
                ? System.Drawing.Color.FromArgb(148, 58, 70)
                : (_hovered ? System.Drawing.Color.FromArgb(72, 86, 122) : CardBorder);

            using (var fill = new SolidBrush(fillCol)) g.FillPath(fill, path);
            using (var pen = new Pen(borderCol, 1f)) g.DrawPath(pen, path);

            int padL = (int)MathF.Round(8f * _scale);
            int chevronW = (int)MathF.Round(18f * _scale);
            var textRect = new Rectangle(padL, 0, Math.Max(10, Width - padL - chevronW), Height);
            TextRenderer.DrawText(g, Text, Font, textRect, TextColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            // Crisp custom anti-aliased chevron arrow
            int cx = Width - (int)MathF.Round(11f * _scale);
            int cy = Height / 2 - (int)MathF.Round(1f * _scale);
            int sz = Math.Max(3, (int)MathF.Round(3.5f * _scale));
            using var chevPen = new Pen(_isGloamAccent ? AccentGloam : MutedColor, Math.Max(1.4f, 1.5f * _scale))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
            g.DrawLines(chevPen, new[]
            {
                new Point(cx - sz, cy),
                new Point(cx, cy + sz),
                new Point(cx + sz, cy)
            });
        }
    }

    private sealed class BadgePillLabel : Control
    {
        private readonly bool _isHdr;
        private readonly float _scale;

        public BadgePillLabel(string text, bool isHdr, float scale)
        {
            Text = text;
            _isHdr = isHdr;
            _scale = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = System.Drawing.Color.Transparent;
            Font = new Font("Segoe UI", 8.2f, isHdr ? FontStyle.Bold : FontStyle.Regular);
            var sz = TextRenderer.MeasureText(text, Font);
            Size = new Size(sz.Width + (int)MathF.Round(12f * scale), (int)MathF.Round(21f * scale));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using var path = BuildRoundRect(r, Height / 2);

            var bg = _isHdr ? System.Drawing.Color.FromArgb(24, 58, 76) : System.Drawing.Color.FromArgb(35, 41, 56);
            var border = _isHdr ? System.Drawing.Color.FromArgb(44, 128, 168) : System.Drawing.Color.FromArgb(54, 62, 82);
            var fg = _isHdr ? AccentCyan : MutedColor;

            using (var b = new SolidBrush(bg)) g.FillPath(b, path);
            using (var p = new Pen(border, 1f)) g.DrawPath(p, path);
            TextRenderer.DrawText(g, Text, Font, r, fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    private sealed class CloseButtonControl : Control
    {
        private bool _hovered;

        public CloseButtonControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = BgColor;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BgColor);

            if (_hovered)
            {
                using var path = BuildRoundRect(new Rectangle(1, 1, Width - 3, Height - 3), 5);
                using var fill = new SolidBrush(System.Drawing.Color.FromArgb(182, 44, 58));
                g.FillPath(fill, path);
            }

            int cx = Width / 2;
            int cy = Height / 2;
            int s = Math.Max(4, Height / 6);
            using var pen = new Pen(_hovered ? System.Drawing.Color.White : MutedColor, 1.6f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };
            g.DrawLine(pen, cx - s, cy - s, cx + s, cy + s);
            g.DrawLine(pen, cx + s, cy - s, cx - s, cy + s);
        }
    }

    private static GraphicsPath BuildRoundRect(Rectangle r, int radius)
    {
        int d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var path = new GraphicsPath();
        if (d <= 0)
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
