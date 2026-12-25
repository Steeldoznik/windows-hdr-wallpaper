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
// Uses explicit DeviceDpi-scaled Pixel fonts and OnDpiChanged rebuild so layout is 100% crisp at 100%..300% DPI.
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
    private readonly Action<MonitorTarget, List<MonitorTarget>, string> _onDropWallpaper;
    private readonly Action<MonitorTarget> _onResetCustomWallpaper;
    private readonly Action<MonitorTarget, string?> _onSetGammaOverride;
    private readonly Action<MonitorTarget, string?> _onSetScaleOverride;
    private readonly Action<MonitorTarget, float?> _onSetExposureOverride;
    private readonly Action<MonitorTarget, float?> _onSetPeakCapOverride;
    private readonly Action<List<MonitorTarget>> _onIdentifyMonitors;
    private readonly Func<bool> _isHdrTestActive;
    private readonly Action _onToggleHdrTest;
    private readonly Func<string, string, Bitmap?> _getThumbnail;
    private readonly Func<string, bool> _isSupportedFile;

    private readonly Panel _headerPanel;
    private readonly Label _titleLabel;
    private readonly CloseButtonControl _closeBtn;
    private readonly Panel _allHdrBar;
    private readonly DarkToggleSwitch _allHdrToggle;
    private readonly Label _allHdrLabel;
    private readonly DarkRoundedButton _identifyBtn;
    private readonly DarkRoundedButton _hdrTestBtn;
    private readonly Label _dropHintLabel;
    private readonly FlowLayoutPanel _cardsPanel;
    private readonly List<Font> _cardFonts = new();
    private ContextMenuStrip? _activePopup;
    private Font? _titleOwnedFont;
    private Font? _allHdrOwnedFont;
    private Font? _dropHintOwnedFont;
    private Font? _identifyOwnedFont;
    private Font? _hdrTestOwnedFont;
    private int _chromeBuiltForDpi;
    private bool _rebuilding;
    private bool _rebuildQueued;
    private int _builtForDpi;

    private float DpiScale => Math.Max(1.0f, DeviceDpi / 96.0f);
    private int S(float px) => (int)MathF.Round(px * DpiScale);
    private Font TrackCardFont(float px96, FontStyle style = FontStyle.Regular, string family = "Segoe UI")
    {
        var f = new Font(family, Math.Max(9f, px96 * DpiScale), style, GraphicsUnit.Pixel);
        _cardFonts.Add(f);
        return f;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW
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
        Action<MonitorTarget, List<MonitorTarget>, string> onDropWallpaper,
        Action<MonitorTarget> onResetCustomWallpaper,
        Action<MonitorTarget, string?> onSetGammaOverride,
        Action<MonitorTarget, string?> onSetScaleOverride,
        Action<MonitorTarget, float?> onSetExposureOverride,
        Action<MonitorTarget, float?> onSetPeakCapOverride,
        Action<List<MonitorTarget>> onIdentifyMonitors,
        Func<bool> isHdrTestActive,
        Action onToggleHdrTest,
        Func<string, string, Bitmap?> getThumbnail,
        Func<string, bool> isSupportedFile)
    {
        _appIcon = appIcon;
        _glowHost = glowHost;
        _queryMonitors = queryMonitors;
        _getConfig = getConfig;
        _getActivePaths = getActivePaths;
        _onSetAllHdr = onSetAllHdr;
        _onToggleMonitor = onToggleMonitor;
        _onPickWallpaper = onPickWallpaper;
        _onDropWallpaper = onDropWallpaper;
        _onResetCustomWallpaper = onResetCustomWallpaper;
        _onSetGammaOverride = onSetGammaOverride;
        _onSetScaleOverride = onSetScaleOverride;
        _onSetExposureOverride = onSetExposureOverride;
        _onSetPeakCapOverride = onSetPeakCapOverride;
        _onIdentifyMonitors = onIdentifyMonitors;
        _isHdrTestActive = isHdrTestActive;
        _onToggleHdrTest = onToggleHdrTest;
        _getThumbnail = getThumbnail;
        _isSupportedFile = isSupportedFile;

        Text = Strings.MonitorsWindowTitle;
        Icon = appIcon;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None; // We handle exact PerMonitorV2 scaling cleanly via DeviceDpi
        ShowInTaskbar = true;
        KeyPreview = true;
        BackColor = BgColor;
        ForeColor = TextColor;
        DoubleBuffered = true;

        // Place near cursor BEFORE creating handle so Windows initializes DeviceDpi for the target monitor immediately
        var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        Location = new Point(wa.Left + wa.Width / 4, wa.Top + wa.Height / 4);

        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
                Close();
        };
        HandleCreated += (_, _) => EnableDarkRoundedWindow(Handle);

        _headerPanel = new Panel
        {
            Dock = DockStyle.Top,
            BackColor = BgColor
        };
        _headerPanel.MouseDown += OnHeaderDragMouseDown;
        _headerPanel.Paint += (_, pe) =>
        {
            DarkHdrMenuRenderer.PaintTopGlowBar(pe.Graphics, _headerPanel.Width, Math.Max(3, S(3)), GlowTheme.Monitors);

            int icoSz = S(18);
            pe.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            pe.Graphics.DrawIcon(_appIcon, new Rectangle(S(14), S(15), icoSz, icoSz));
            using var pen = new Pen(DividerColor, 1f);
            pe.Graphics.DrawLine(pen, S(14), _headerPanel.Height - 1, _headerPanel.Width - S(14), _headerPanel.Height - 1);
        };

        _titleLabel = new Label
        {
            Text = Strings.MonitorsWindowTitle,
            AutoSize = true,
            ForeColor = TextColor,
            BackColor = System.Drawing.Color.Transparent
        };
        _titleLabel.MouseDown += OnHeaderDragMouseDown;
        _headerPanel.Controls.Add(_titleLabel);

        _closeBtn = new CloseButtonControl();
        _closeBtn.Click += (_, _) => Close();
        _headerPanel.Controls.Add(_closeBtn);
        _headerPanel.Resize += (_, _) =>
        {
            _closeBtn.Location = new Point(_headerPanel.Width - _closeBtn.Width - S(8), S(9));
        };

        _allHdrBar = new Panel
        {
            Dock = DockStyle.Top,
            BackColor = BgColor
        };

        _allHdrToggle = new DarkToggleSwitch();
        _allHdrToggle.CheckedChanged += (_, _) =>
        {
            if (_rebuilding) return;
            _onSetAllHdr(_allHdrToggle.Checked);
            ScheduleRebuildCards();
        };
        _allHdrBar.Controls.Add(_allHdrToggle);

        _allHdrLabel = new Label
        {
            Text = Strings.AllHdrMonitors,
            AutoSize = true,
            ForeColor = TextColor,
            Cursor = Cursors.Hand
        };
        _allHdrLabel.Click += (_, _) => _allHdrToggle.Checked = !_allHdrToggle.Checked;
        _allHdrBar.Controls.Add(_allHdrLabel);

        _identifyOwnedFont = new Font("Segoe UI", 11.5f, FontStyle.Regular, GraphicsUnit.Pixel);
        _identifyBtn = new DarkRoundedButton(Strings.IdentifyShort, isPrimary: false, DpiScale, _identifyOwnedFont);
        _identifyBtn.Click += (_, _) => _onIdentifyMonitors(_queryMonitors());
        _allHdrBar.Controls.Add(_identifyBtn);

        _hdrTestOwnedFont = new Font("Segoe UI", 11.5f, FontStyle.Regular, GraphicsUnit.Pixel);
        _hdrTestBtn = new DarkRoundedButton(Strings.HdrTestButton, isPrimary: false, DpiScale, _hdrTestOwnedFont);
        _hdrTestBtn.Click += (_, _) =>
        {
            _onToggleHdrTest();
            ScheduleRebuildCards();
        };
        _allHdrBar.Controls.Add(_hdrTestBtn);

        _dropHintLabel = new Label
        {
            Text = Strings.DropHintShort,
            AutoSize = true,
            ForeColor = MutedColor,
            BackColor = System.Drawing.Color.Transparent
        };
        _allHdrBar.Controls.Add(_dropHintLabel);

        _cardsPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            BackColor = BgColor
        };

        Controls.Add(_cardsPanel);
        Controls.Add(_allHdrBar);
        Controls.Add(_headerPanel);

        _glowHost.AttachToForm(this, GlowTheme.Monitors);
        RebuildCards();
        PositionOnCursorMonitor();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_builtForDpi != DeviceDpi)
        {
            RebuildCards();
            PositionOnCursorMonitor();
        }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (!IsDisposed && _builtForDpi != DeviceDpi)
        {
            ScheduleRebuildCards();
        }
    }

    public void ScheduleRebuildCards()
    {
        if (IsDisposed || _rebuildQueued) return;
        if (!IsHandleCreated)
        {
            RebuildCards();
            return;
        }
        _rebuildQueued = true;
        try
        {
            BeginInvoke(new Action(() =>
            {
                _rebuildQueued = false;
                if (!IsDisposed && !Disposing)
                    RebuildCards();
            }));
        }
        catch
        {
            _rebuildQueued = false;
        }
    }

    private void ApplyChromeDpiLayout()
    {
        bool dpiChanged = _chromeBuiltForDpi != DeviceDpi;
        _chromeBuiltForDpi = DeviceDpi;

        _headerPanel.SuspendLayout();
        _allHdrBar.SuspendLayout();
        try
        {
            _headerPanel.Height = S(44);
            if (dpiChanged || _titleOwnedFont == null)
                ReplaceOwnedFont(_titleLabel, ref _titleOwnedFont, new Font("Segoe UI Semibold", Math.Max(9f, 13.5f * DpiScale), FontStyle.Regular, GraphicsUnit.Pixel));
            _titleLabel.Location = new Point(S(40), S(14));
            _closeBtn.Size = new Size(S(32), S(28));
            _closeBtn.Location = new Point(_headerPanel.Width - _closeBtn.Width - S(8), S(9));

            _allHdrBar.Height = S(64);
            _allHdrToggle.Location = new Point(S(16), S(10));
            _allHdrToggle.Size = new Size(S(38), S(20));
            if (dpiChanged || _allHdrOwnedFont == null)
                ReplaceOwnedFont(_allHdrLabel, ref _allHdrOwnedFont, new Font("Segoe UI", Math.Max(9f, 13f * DpiScale), FontStyle.Regular, GraphicsUnit.Pixel));
            _allHdrLabel.Location = new Point(S(62), S(10));

            if (dpiChanged || _identifyOwnedFont == null)
                ReplaceOwnedFont(_identifyBtn, ref _identifyOwnedFont, new Font("Segoe UI", Math.Max(9f, 11.4f * DpiScale), FontStyle.Regular, GraphicsUnit.Pixel));
            if (dpiChanged || _hdrTestOwnedFont == null)
                ReplaceOwnedFont(_hdrTestBtn, ref _hdrTestOwnedFont, new Font("Segoe UI", Math.Max(9f, 11.4f * DpiScale), FontStyle.Regular, GraphicsUnit.Pixel));
            _identifyBtn.SetScale(DpiScale);
            _hdrTestBtn.SetScale(DpiScale);

            bool testActive = _isHdrTestActive();
            _identifyBtn.Text = Strings.IdentifyShort;
            _hdrTestBtn.Text = testActive ? Strings.HdrTestActiveButton : Strings.HdrTestButton;
            _hdrTestBtn.SetPrimary(testActive);

            int idW = Math.Max(S(112), TextRenderer.MeasureText(_identifyBtn.Text, _identifyBtn.Font).Width + S(20));
            int testW = Math.Max(S(118), TextRenderer.MeasureText(_hdrTestBtn.Text, _hdrTestBtn.Font).Width + S(20));
            _hdrTestBtn.Size = new Size(testW, S(26));
            _identifyBtn.Size = new Size(idW, S(26));
            int rightEdge = Math.Max(Width, S(576)) - S(14);
            _hdrTestBtn.Location = new Point(rightEdge - testW, S(8));
            _identifyBtn.Location = new Point(_hdrTestBtn.Left - idW - S(8), S(8));

            if (dpiChanged || _dropHintOwnedFont == null)
                ReplaceOwnedFont(_dropHintLabel, ref _dropHintOwnedFont, new Font("Segoe UI", Math.Max(9f, 11.2f * DpiScale), FontStyle.Regular, GraphicsUnit.Pixel));
            _dropHintLabel.Text = Strings.DropHintShort;
            _dropHintLabel.Location = new Point(S(16), S(40));

            _cardsPanel.Padding = new Padding(S(14), S(2), S(14), S(12));
        }
        finally
        {
            _headerPanel.ResumeLayout(false);
            _allHdrBar.ResumeLayout(false);
        }
    }

    private static void ReplaceOwnedFont(Control c, ref Font? ownedSlot, Font newFont)
    {
        var old = ownedSlot;
        ownedSlot = newFont;
        c.Font = newFont;
        old?.Dispose();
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
        if (Environment.OSVersion.Version.Build < 22000)
        {
            using var pen = new Pen(CardBorder, 1f);
            e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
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
        _activePopup?.Dispose();
        _activePopup = null;
    }

    private void DisposeCardFonts()
    {
        foreach (var f in _cardFonts) f.Dispose();
        _cardFonts.Clear();
    }

    public void RebuildCards()
    {
        if (_rebuilding || IsDisposed || Disposing) return;
        _rebuilding = true;
        try
        {
            _builtForDpi = DeviceDpi;
            ApplyChromeDpiLayout();

            Text = Strings.MonitorsWindowTitle;
            _titleLabel.Text = Strings.MonitorsWindowTitle;
            _allHdrLabel.Text = Strings.AllHdrMonitors;

            var cfg = _getConfig();
            var monitors = _queryMonitors();
            var activePaths = _getActivePaths(monitors);
            _allHdrToggle.Checked = cfg.AllHdr;

            DisposeOwnedPopups();
            _cardsPanel.SuspendLayout();
            try
            {
                while (_cardsPanel.Controls.Count > 0)
                {
                    var c = _cardsPanel.Controls[0];
                    _cardsPanel.Controls.RemoveAt(0);
                    c.Dispose();
                }
                DisposeCardFonts();

                int formW = S(576);
                int cardH = S(164);
                int cardGap = S(10);
                int contentH = _headerPanel.Height + _allHdrBar.Height + S(14) + monitors.Count * (cardH + cardGap);
                var wa = IsHandleCreated ? Screen.FromControl(this).WorkingArea : Screen.FromPoint(Cursor.Position).WorkingArea;
                int maxH = Math.Min(S(720), wa.Height - S(64));
                int scrollReserve = contentH > maxH ? (SystemInformation.VerticalScrollBarWidth + S(4)) : 0;
                int cardW = formW - S(28) - scrollReserve;

                var nameCounts = monitors.GroupBy(m => m.FriendlyName, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
                var nameIdx = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

                for (int monIndex = 0; monIndex < monitors.Count; monIndex++)
                {
                    var mon = monitors[monIndex];
                    // Per-card DPI-scaled fonts so WinForms PerMonitorV2 parent-DPI handoff on one card
                    // can never dispose a Font instance shared with subsequent cards.
                    var fName = TrackCardFont(13.5f, FontStyle.Regular, "Segoe UI Semibold");
                    var fWp = TrackCardFont(12.2f);
                    var fMeta = TrackCardFont(12f);
                    var fBtnPrimary = TrackCardFont(12f, FontStyle.Bold);
                    var fBtnNormal = TrackCardFont(12f, FontStyle.Regular);
                    var fPill = TrackCardFont(11.6f);
                    var fBadgeHdr = TrackCardFont(11.2f, FontStyle.Bold);
                    var fBadgeSdr = TrackCardFont(11.2f, FontStyle.Regular);

                    string title = $"#{monIndex + 1}  {mon.FriendlyName}";
                    if (nameCounts.TryGetValue(mon.FriendlyName, out int cnt) && cnt > 1)
                    {
                        nameIdx.TryGetValue(mon.FriendlyName, out int idx);
                        idx++;
                        nameIdx[mon.FriendlyName] = idx;
                        title = $"#{monIndex + 1}  {mon.FriendlyName} ({idx})";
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
                    // Parent card BEFORE populating children so card immediately inherits _cardsPanel.DeviceDpi
                    card.SuspendLayout();
                    _cardsPanel.Controls.Add(card);

                var capturedMon = mon;
                var capturedAll = monitors;

                // Row 1: Toggle + Name + Spec Badge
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
                    ScheduleRebuildCards();
                };
                card.Controls.Add(toggle);

                var nameLbl = new Label
                {
                    Text = title,
                    AutoSize = true,
                    Font = fName,
                    ForeColor = isActive ? TextColor : MutedColor,
                    BackColor = System.Drawing.Color.Transparent,
                    Location = new Point(S(58), S(13)),
                    Cursor = Cursors.Hand
                };
                nameLbl.Click += (_, _) => toggle.Checked = !toggle.Checked;
                card.Controls.Add(nameLbl);

                string badgeText = mon.HdrEnabled
                    ? $"{mon.Bounds.Width}x{mon.Bounds.Height}  ·  {mon.BitsPerChannel}-bit HDR  ·  {mon.SdrWhiteScRgb * 80f:F0} {Strings.NitsUnit}"
                    : $"{mon.Bounds.Width}x{mon.Bounds.Height}  ·  SDR";
                var badge = new BadgePillLabel(badgeText, mon.HdrEnabled, DpiScale, mon.HdrEnabled ? fBadgeHdr : fBadgeSdr);
                badge.Location = new Point(cardW - badge.Width - S(14), S(12));
                card.Controls.Add(badge);

                // Row 2: Thumbnail + Wallpaper filename + Choose + Reset buttons
                string effectiveImgPath = isActive
                    ? (hasCustom ? mc!.ImagePath : cfg.ImagePath)
                    : "";
                string effectiveScale = !string.IsNullOrWhiteSpace(mc?.ScaleMode) ? mc!.ScaleMode! : cfg.ScaleMode;
                Bitmap? thumbBmp = (!string.IsNullOrWhiteSpace(effectiveImgPath) && File.Exists(effectiveImgPath))
                    ? _getThumbnail(effectiveImgPath, effectiveScale)
                    : null;

                var thumbBox = new ThumbnailPreviewBox(thumbBmp, isActive, S(5))
                {
                    Location = new Point(S(14), S(42)),
                    Size = new Size(S(74), S(42)),
                    Cursor = Cursors.Hand
                };
                thumbBox.Click += (_, _) =>
                {
                    _onPickWallpaper(capturedMon, capturedAll);
                    ScheduleRebuildCards();
                };
                card.Controls.Add(thumbBox);

                string wpText;
                if (!isActive)
                    wpText = Strings.MonitorUsingWindowsWallpaper;
                else if (hasCustom)
                    wpText = $"{Path.GetFileName(mc!.ImagePath)}  ({Strings.CustomWallpaperTag})";
                else if (!string.IsNullOrWhiteSpace(cfg.ImagePath))
                    wpText = $"{Strings.GlobalWallpaperPrefix}: {Path.GetFileName(cfg.ImagePath)}";
                else
                    wpText = Strings.NoFileSelected;

                var btnReset = new DarkRoundedButton(Strings.MonitorResetShort, isPrimary: false, DpiScale, fBtnNormal)
                {
                    Size = new Size(S(82), S(28)),
                    Enabled = hasCustom
                };
                btnReset.Location = new Point(cardW - btnReset.Width - S(14), S(49));
                btnReset.Click += (_, _) =>
                {
                    _onResetCustomWallpaper(capturedMon);
                    ScheduleRebuildCards();
                };
                card.Controls.Add(btnReset);

                var btnPick = new DarkRoundedButton(Strings.MonitorPickShort, isPrimary: true, DpiScale, fBtnPrimary)
                {
                    Size = new Size(S(94), S(28))
                };
                btnPick.Location = new Point(btnReset.Left - btnPick.Width - S(7), S(49));
                btnPick.Click += (_, _) =>
                {
                    _onPickWallpaper(capturedMon, capturedAll);
                    ScheduleRebuildCards();
                };
                card.Controls.Add(btnPick);

                var wpLabel = new Label
                {
                    Text = wpText,
                    AutoEllipsis = true,
                    Font = fWp,
                    ForeColor = hasCustom ? TextColor : MutedColor,
                    BackColor = System.Drawing.Color.Transparent,
                    Location = new Point(S(98), S(54)),
                    Size = new Size(Math.Max(S(110), btnPick.Left - S(106)), S(20))
                };
                card.Controls.Add(wpLabel);

                // Row 3: Per-monitor Gloam + Scale pill selectors
                int col2X = cardW / 2 + S(6);
                var lblGamma = new Label
                {
                    Text = "Gloam:",
                    AutoSize = true,
                    Font = fMeta,
                    ForeColor = MutedColor,
                    BackColor = System.Drawing.Color.Transparent,
                    Location = new Point(S(14), S(95))
                };
                card.Controls.Add(lblGamma);

                string gammaDisplay = mc?.GammaCompensation switch
                {
                    "Off" => Strings.GammaOffShort,
                    "Gamma22" => "Gamma 2.2",
                    "Gamma24" => "Gamma 2.4",
                    _ => $"{Strings.GlobalShort} ({cfg.GammaCompensation})"
                };
                int gammaLeft = S(14) + TextRenderer.MeasureText("Gloam:", lblGamma.Font).Width + S(4);
                var selGamma = new DarkSelectPill(gammaDisplay, !string.IsNullOrWhiteSpace(mc?.GammaCompensation) ? PillAccent.Gloam : PillAccent.None, DpiScale, fPill)
                {
                    Location = new Point(gammaLeft, S(90)),
                    Size = new Size(Math.Max(S(120), col2X - gammaLeft - S(12)), S(27))
                };
                selGamma.Click += (_, _) =>
                {
                    var pop = CreateSelectorPopup(GlowTheme.Gloam, new (string label, bool selected, Action onClick)[]
                    {
                        ($"{Strings.GlobalShort} ({cfg.GammaCompensation})", string.IsNullOrWhiteSpace(mc?.GammaCompensation), () => { _onSetGammaOverride(capturedMon, null); ScheduleRebuildCards(); }),
                        (Strings.GammaOffShort, string.Equals(mc?.GammaCompensation, "Off", StringComparison.OrdinalIgnoreCase), () => { _onSetGammaOverride(capturedMon, "Off"); ScheduleRebuildCards(); }),
                        ("Gamma 2.2", string.Equals(mc?.GammaCompensation, "Gamma22", StringComparison.OrdinalIgnoreCase), () => { _onSetGammaOverride(capturedMon, "Gamma22"); ScheduleRebuildCards(); }),
                        ("Gamma 2.4", string.Equals(mc?.GammaCompensation, "Gamma24", StringComparison.OrdinalIgnoreCase), () => { _onSetGammaOverride(capturedMon, "Gamma24"); ScheduleRebuildCards(); })
                    });
                    pop.Show(selGamma, new Point(0, selGamma.Height + 2));
                };
                card.Controls.Add(selGamma);

                string scaleLblTxt = $"{Strings.ScaleShort}:";
                var lblScale = new Label
                {
                    Text = scaleLblTxt,
                    AutoSize = true,
                    Font = fMeta,
                    ForeColor = MutedColor,
                    BackColor = System.Drawing.Color.Transparent,
                    Location = new Point(col2X, S(95))
                };
                card.Controls.Add(lblScale);

                string scaleDisplay = mc?.ScaleMode switch
                {
                    "Fill" => "Fill",
                    "Fit" => "Fit",
                    "Stretch" => "Stretch",
                    _ => $"{Strings.GlobalShort} ({cfg.ScaleMode})"
                };
                int scaleLeft = lblScale.Left + TextRenderer.MeasureText(scaleLblTxt, lblScale.Font).Width + S(4);
                var selScale = new DarkSelectPill(scaleDisplay, !string.IsNullOrWhiteSpace(mc?.ScaleMode) ? PillAccent.Cyan : PillAccent.None, DpiScale, fPill)
                {
                    Location = new Point(scaleLeft, S(90)),
                    Size = new Size(Math.Max(S(110), cardW - scaleLeft - S(14)), S(27))
                };
                selScale.Click += (_, _) =>
                {
                    var pop = CreateSelectorPopup(GlowTheme.Scale, new (string label, bool selected, Action onClick)[]
                    {
                        ($"{Strings.GlobalShort} ({cfg.ScaleMode})", string.IsNullOrWhiteSpace(mc?.ScaleMode), () => { _onSetScaleOverride(capturedMon, null); ScheduleRebuildCards(); }),
                        ("Fill", string.Equals(mc?.ScaleMode, "Fill", StringComparison.OrdinalIgnoreCase), () => { _onSetScaleOverride(capturedMon, "Fill"); ScheduleRebuildCards(); }),
                        ("Fit", string.Equals(mc?.ScaleMode, "Fit", StringComparison.OrdinalIgnoreCase), () => { _onSetScaleOverride(capturedMon, "Fit"); ScheduleRebuildCards(); }),
                        ("Stretch", string.Equals(mc?.ScaleMode, "Stretch", StringComparison.OrdinalIgnoreCase), () => { _onSetScaleOverride(capturedMon, "Stretch"); ScheduleRebuildCards(); })
                    });
                    pop.Show(selScale, new Point(0, selScale.Height + 2));
                };
                card.Controls.Add(selScale);

                // Row 4: Per-monitor Exposure + Peak Nits Cap ("Global / Custom") pill selectors
                string expLblTxt = $"{Strings.ExposureShort}:";
                var lblExp = new Label
                {
                    Text = expLblTxt,
                    AutoSize = true,
                    Font = fMeta,
                    ForeColor = MutedColor,
                    BackColor = System.Drawing.Color.Transparent,
                    Location = new Point(S(14), S(130))
                };
                card.Controls.Add(lblExp);

                int globalExpPct = (int)MathF.Round(cfg.Exposure * 100f);
                bool hasCustomExp = mc?.Exposure.HasValue == true;
                string expDisplay = hasCustomExp
                    ? $"{Strings.CustomShort}: {(int)MathF.Round(mc!.Exposure!.Value * 100f)}%"
                    : $"{Strings.GlobalShort} ({globalExpPct}%)";
                int expLeft = S(14) + TextRenderer.MeasureText(expLblTxt, lblExp.Font).Width + S(4);
                var selExp = new DarkSelectPill(expDisplay, hasCustomExp ? PillAccent.Cyan : PillAccent.None, DpiScale, fPill)
                {
                    Location = new Point(expLeft, S(125)),
                    Size = new Size(Math.Max(S(110), col2X - expLeft - S(12)), S(27))
                };
                selExp.Click += (_, _) =>
                {
                    var expPresets = new[] { 0.25f, 0.40f, 0.55f, 0.70f, 0.85f, 1.00f, 1.20f, 1.40f };
                    var opts = new List<(string, bool, Action)>
                    {
                        ($"{Strings.GlobalShort} ({globalExpPct}%)", !hasCustomExp, () => { _onSetExposureOverride(capturedMon, null); ScheduleRebuildCards(); })
                    };
                    foreach (float v in expPresets)
                    {
                        float capturedV = v;
                        bool isSel = hasCustomExp && MathF.Abs(mc!.Exposure!.Value - v) < 0.02f;
                        opts.Add(($"{Strings.CustomShort}: {(int)MathF.Round(v * 100f)}%", isSel, () => { _onSetExposureOverride(capturedMon, capturedV); ScheduleRebuildCards(); }));
                    }
                    var pop = CreateSelectorPopup(GlowTheme.Brightness, opts.ToArray());
                    pop.Show(selExp, new Point(0, selExp.Height + 2));
                };
                card.Controls.Add(selExp);

                string capLblTxt = $"{Strings.PeakCapShort}:";
                var lblCap = new Label
                {
                    Text = capLblTxt,
                    AutoSize = true,
                    Font = fMeta,
                    ForeColor = MutedColor,
                    BackColor = System.Drawing.Color.Transparent,
                    Location = new Point(col2X, S(130))
                };
                card.Controls.Add(lblCap);

                string globalCapStr = cfg.PeakNitsCap > 1f ? $"{cfg.PeakNitsCap:F0} {Strings.NitsUnit}" : Strings.UnlimitedShort;
                bool hasCustomCap = mc?.PeakNitsCap.HasValue == true;
                string capDisplay = hasCustomCap
                    ? $"{Strings.CustomShort}: {(mc!.PeakNitsCap!.Value > 1f ? $"{mc.PeakNitsCap.Value:F0} {Strings.NitsUnit}" : Strings.UnlimitedShort)}"
                    : $"{Strings.GlobalShort} ({globalCapStr})";
                int capLeft = lblCap.Left + TextRenderer.MeasureText(capLblTxt, lblCap.Font).Width + S(4);
                var selCap = new DarkSelectPill(capDisplay, hasCustomCap ? PillAccent.Cyan : PillAccent.None, DpiScale, fPill)
                {
                    Location = new Point(capLeft, S(125)),
                    Size = new Size(Math.Max(S(110), cardW - capLeft - S(14)), S(27))
                };
                selCap.Click += (_, _) =>
                {
                    var capPresets = new[] { 0f, 1000f, 600f, 400f, 250f, 150f };
                    var opts = new List<(string, bool, Action)>
                    {
                        ($"{Strings.GlobalShort} ({globalCapStr})", !hasCustomCap, () => { _onSetPeakCapOverride(capturedMon, null); ScheduleRebuildCards(); })
                    };
                    foreach (float capVal in capPresets)
                    {
                        float capturedCap = capVal;
                        bool isSel = hasCustomCap && MathF.Abs(mc!.PeakNitsCap!.Value - capVal) < 5f;
                        string lbl = capVal <= 1f ? $"{Strings.CustomShort}: {Strings.UnlimitedShort}" : $"{Strings.CustomShort}: {capVal:F0} {Strings.NitsUnit}";
                        opts.Add((lbl, isSel, () => { _onSetPeakCapOverride(capturedMon, capturedCap); ScheduleRebuildCards(); }));
                    }
                    var pop = CreateSelectorPopup(GlowTheme.Brightness, opts.ToArray());
                    pop.Show(selCap, new Point(0, selCap.Height + 2));
                };
                card.Controls.Add(selCap);

                // Drag & Drop HDR/SDR files directly onto EVERY surface of the monitor card (including badges, buttons, pills)
                AttachCardDragDrop(card, capturedMon, capturedAll);
                foreach (Control child in card.Controls)
                    AttachCardDragDrop(child, capturedMon, capturedAll, card);

                card.ResumeLayout(false);
            }

            ClientSize = new Size(formW, Math.Clamp(contentH, S(220), maxH));
            _closeBtn.Location = new Point(_headerPanel.Width - _closeBtn.Width - S(8), S(9));
            _hdrTestBtn.Location = new Point(formW - S(14) - _hdrTestBtn.Width, S(8));
            _identifyBtn.Location = new Point(_hdrTestBtn.Left - _identifyBtn.Width - S(8), S(8));
            if (IsHandleCreated)
            {
                var curWa = Screen.FromControl(this).WorkingArea;
                int cx = Math.Clamp(Left, curWa.Left, Math.Max(curWa.Left, curWa.Right - Width));
                int cy = Math.Clamp(Top, curWa.Top, Math.Max(curWa.Top, curWa.Bottom - Height));
                if (cx != Left || cy != Top)
                    Location = new Point(cx, cy);
            }
            _headerPanel.Invalidate();
            }
            finally
            {
                _cardsPanel.ResumeLayout(true);
            }
        }
        finally
        {
            _rebuilding = false;
        }
    }

    private ContextMenuStrip CreateSelectorPopup(GlowTheme theme, (string label, bool selected, Action onClick)[] options)
    {
        DisposeOwnedPopups();

        var menu = new ContextMenuStrip();
        DarkHdrMenuRenderer.ApplyToMenu(menu, theme);
        _glowHost.AttachToDropDown(menu, theme);

        foreach (var (label, selected, onClick) in options)
        {
            var item = new ToolStripMenuItem(label) { Checked = selected };
            item.Click += (_, _) => onClick();
            menu.Items.Add(item);
        }
        _activePopup = menu;
        return menu;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposeOwnedPopups();
            DisposeCardFonts();
            _titleOwnedFont?.Dispose(); _titleOwnedFont = null;
            _allHdrOwnedFont?.Dispose(); _allHdrOwnedFont = null;
            _dropHintOwnedFont?.Dispose(); _dropHintOwnedFont = null;
            _identifyOwnedFont?.Dispose(); _identifyOwnedFont = null;
            _hdrTestOwnedFont?.Dispose(); _hdrTestOwnedFont = null;
        }
        base.Dispose(disposing);
    }

    private string? ExtractDroppedImageFile(DragEventArgs e)
    {
        if (e.Data?.GetDataPresent(DataFormats.FileDrop) != true) return null;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return null;
        foreach (var f in files)
        {
            if (File.Exists(f) && _isSupportedFile(f))
                return f;
        }
        return null;
    }

    private void AttachCardDragDrop(Control target, MonitorTarget mon, List<MonitorTarget> all, RoundedCardPanel? visualCard = null)
    {
        var card = visualCard ?? (target as RoundedCardPanel);
        target.AllowDrop = true;
        target.DragEnter += (_, e) =>
        {
            if (ExtractDroppedImageFile(e) != null)
            {
                e.Effect = DragDropEffects.Copy;
                card?.SetDragHover(true);
            }
            else
            {
                e.Effect = DragDropEffects.None;
            }
        };
        target.DragLeave += (_, _) => card?.SetDragHover(false);
        target.DragDrop += (_, e) =>
        {
            card?.SetDragHover(false);
            string? path = ExtractDroppedImageFile(e);
            if (path != null)
            {
                _onDropWallpaper(mon, all, path);
                ScheduleRebuildCards();
            }
        };
    }

    private static void EnableDarkRoundedWindow(IntPtr hwnd)
    {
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

    // --- Custom cohesive dark UI sub-controls (all Pixel-sized by explicit scale for exact PerMonitorV2 fidelity) ---

    private sealed class RoundedCardPanel : Panel
    {
        private readonly bool _active;
        private readonly int _radius;
        private bool _dragHover;

        public RoundedCardPanel(bool active, int radius)
        {
            _active = active;
            _radius = radius;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        public void SetDragHover(bool hover)
        {
            if (_dragHover != hover)
            {
                _dragHover = hover;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BgColor);

            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using var path = BuildRoundRect(r, _radius);
            using var fill = new SolidBrush(_dragHover ? System.Drawing.Color.FromArgb(30, 44, 62) : (_active ? CardBg : CardBgInactive));
            using var border = new Pen(_dragHover ? AccentCyan : (_active ? ActiveCardBorder : CardBorder), _dragHover ? 2f : 1f);
            g.FillPath(fill, path);
            g.DrawPath(border, path);
        }
    }

    private sealed class ThumbnailPreviewBox : Control
    {
        private readonly Bitmap? _bitmap; // Owned by TrayWallpaperContext cache
        private readonly bool _active;
        private readonly int _radius;

        public ThumbnailPreviewBox(Bitmap? bitmap, bool active, int radius)
        {
            _bitmap = bitmap;
            _active = active;
            _radius = radius;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = System.Drawing.Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;

            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using var path = BuildRoundRect(r, _radius);
            if (_bitmap != null && _active)
            {
                var state = g.Save();
                try
                {
                    g.SetClip(path);
                    g.DrawImage(_bitmap, new Rectangle(0, 0, Width, Height));
                }
                finally
                {
                    g.Restore(state);
                }
            }
            else
            {
                using var fill = new SolidBrush(System.Drawing.Color.FromArgb(16, 19, 28));
                g.FillPath(fill, path);
                using var glyphPen = new Pen(System.Drawing.Color.FromArgb(56, 66, 90), 1.3f);
                int cx = Width / 2, cy = Height / 2;
                g.DrawRectangle(glyphPen, cx - 8, cy - 5, 16, 10);
            }

            using var border = new Pen(_active ? System.Drawing.Color.FromArgb(62, 76, 108) : CardBorder, 1f);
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

            int knobPad = Math.Max(2, trackRect.Height / 6);
            int knobDia = Math.Max(6, trackRect.Height - knobPad * 2);
            int knobX = _checked ? (trackRect.Right - knobPad - knobDia) : (trackRect.Left + knobPad);
            int knobY = trackRect.Top + knobPad;
            using var knobBrush = new SolidBrush(_checked ? System.Drawing.Color.FromArgb(14, 18, 28) : System.Drawing.Color.FromArgb(204, 214, 232));
            g.FillEllipse(knobBrush, knobX, knobY, knobDia, knobDia);
        }
    }

    private sealed class DarkRoundedButton : Control
    {
        private bool _isPrimary;
        private float _scale;
        private bool _hovered;
        private bool _pressed;

        public DarkRoundedButton(string text, bool isPrimary, float scale, Font font)
        {
            Text = text;
            _isPrimary = isPrimary;
            _scale = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = System.Drawing.Color.Transparent;
            Font = font;
            Cursor = Cursors.Hand;
        }

        public void SetPrimary(bool primary)
        {
            if (_isPrimary != primary) { _isPrimary = primary; Invalidate(); }
        }

        public void SetScale(float scale)
        {
            if (MathF.Abs(_scale - scale) > 0.001f) { _scale = scale; Invalidate(); }
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            Invalidate();
            base.OnEnabledChanged(e);
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; if (!IsDisposed) Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; _pressed = false; if (!IsDisposed) Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _pressed = true; if (!IsDisposed) Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; if (!IsDisposed) Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (IsDisposed || Width <= 2 || Height <= 2) return;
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

    private enum PillAccent { None, Gloam, Cyan }

    private sealed class DarkSelectPill : Control
    {
        private readonly PillAccent _accent;
        private readonly float _scale;
        private bool _hovered;

        public DarkSelectPill(string text, PillAccent accent, float scale, Font font)
        {
            Text = text;
            _accent = accent;
            _scale = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = System.Drawing.Color.Transparent;
            Font = font;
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
            var borderCol = _accent switch
            {
                PillAccent.Gloam => System.Drawing.Color.FromArgb(148, 58, 70),
                PillAccent.Cyan => System.Drawing.Color.FromArgb(46, 134, 174),
                _ => _hovered ? System.Drawing.Color.FromArgb(72, 86, 122) : CardBorder
            };

            using (var fill = new SolidBrush(fillCol)) g.FillPath(fill, path);
            using (var pen = new Pen(borderCol, 1f)) g.DrawPath(pen, path);

            int padL = (int)MathF.Round(8f * _scale);
            int chevronW = (int)MathF.Round(20f * _scale);
            var textRect = new Rectangle(padL, 0, Math.Max(10, Width - padL - chevronW), Height);
            TextRenderer.DrawText(g, Text, Font, textRect, TextColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            int cx = Width - (int)MathF.Round(11f * _scale);
            int cy = Height / 2 - (int)MathF.Round(1f * _scale);
            int sz = Math.Max(3, (int)MathF.Round(3.5f * _scale));
            var chevColor = _accent switch
            {
                PillAccent.Gloam => AccentGloam,
                PillAccent.Cyan => AccentCyan,
                _ => MutedColor
            };
            using var chevPen = new Pen(chevColor, Math.Max(1.4f, 1.5f * _scale))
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

        public BadgePillLabel(string text, bool isHdr, float scale, Font font)
        {
            Text = text;
            _isHdr = isHdr;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = System.Drawing.Color.Transparent;
            Font = font;
            var sz = TextRenderer.MeasureText(text, Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            Size = new Size(sz.Width + (int)MathF.Round(16f * scale), (int)MathF.Round(22f * scale));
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
                using var path = BuildRoundRect(new Rectangle(1, 1, Width - 3, Height - 3), Math.Max(4, Height / 5));
                using var fill = new SolidBrush(System.Drawing.Color.FromArgb(182, 44, 58));
                g.FillPath(fill, path);
            }

            int cx = Width / 2;
            int cy = Height / 2;
            int s = Math.Max(4, Height / 6);
            using var pen = new Pen(_hovered ? System.Drawing.Color.White : MutedColor, Math.Max(1.5f, Height / 17f))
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
