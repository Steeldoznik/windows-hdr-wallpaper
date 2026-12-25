using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace HdrJxrWallpaper;

// Pure offline NOAA sunrise/sunset solar calculator + OLED Night Mode blend evaluator
internal static class NightModeCalculator
{
    public readonly record struct SolarTimes(bool Valid, bool AlwaysDay, bool AlwaysNight, int SunriseMinutes, int SunsetMinutes);

    public static SolarTimes ComputeSolarTimes(DateTime localDate, double latitudeDeg, double longitudeDeg)
    {
        latitudeDeg = Math.Clamp(latitudeDeg, -89.9, 89.9);
        longitudeDeg = Math.Clamp(longitudeDeg, -180.0, 180.0);

        int dayOfYear = localDate.DayOfYear;
        int daysInYear = DateTime.IsLeapYear(localDate.Year) ? 366 : 365;
        double tzOffsetHours = TimeZoneInfo.Local.GetUtcOffset(localDate.Date.AddHours(12)).TotalHours;

        // NOAA solar geometry equations (zenith = 90.833 deg for official sunrise/sunset with refraction)
        double gamma = 2.0 * Math.PI / daysInYear * (dayOfYear - 1);

        double eqTime = 229.18 * (0.000075
            + 0.001868 * Math.Cos(gamma)
            - 0.032077 * Math.Sin(gamma)
            - 0.014615 * Math.Cos(2.0 * gamma)
            - 0.040849 * Math.Sin(2.0 * gamma));

        double decl = 0.006918
            - 0.399912 * Math.Cos(gamma)
            + 0.070257 * Math.Sin(gamma)
            - 0.006758 * Math.Cos(2.0 * gamma)
            + 0.000907 * Math.Sin(2.0 * gamma)
            - 0.002697 * Math.Cos(3.0 * gamma)
            + 0.001480 * Math.Sin(3.0 * gamma);

        double latRad = latitudeDeg * Math.PI / 180.0;
        double zenithRad = 90.833 * Math.PI / 180.0;
        double cosHa = (Math.Cos(zenithRad) / (Math.Cos(latRad) * Math.Cos(decl))) - Math.Tan(latRad) * Math.Tan(decl);

        if (cosHa > 1.0)
            return new SolarTimes(true, AlwaysDay: false, AlwaysNight: true, 0, 0);
        if (cosHa < -1.0)
            return new SolarTimes(true, AlwaysDay: true, AlwaysNight: false, 0, 0);

        double haDeg = Math.Acos(cosHa) * 180.0 / Math.PI;
        double solarNoonMin = 720.0 - 4.0 * longitudeDeg - eqTime + tzOffsetHours * 60.0;
        double sunriseMin = solarNoonMin - 4.0 * haDeg;
        double sunsetMin = solarNoonMin + 4.0 * haDeg;

        int sr = ((int)Math.Round(sunriseMin) % 1440 + 1440) % 1440;
        int ss = ((int)Math.Round(sunsetMin) % 1440 + 1440) % 1440;
        return new SolarTimes(true, AlwaysDay: false, AlwaysNight: false, sr, ss);
    }

    public static string FormatMinutes(int totalMinutes)
    {
        int m = ((totalMinutes % 1440) + 1440) % 1440;
        return $"{m / 60:D2}:{m % 60:D2}";
    }

    public static bool TryParseTimeMinutes(string text, out int totalMinutes)
    {
        totalMinutes = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Trim().Split(':');
        if (parts.Length != 2) return false;
        if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int h)) return false;
        if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int m)) return false;
        if (h < 0 || h > 23 || m < 0 || m > 59) return false;
        totalMinutes = h * 60 + m;
        return true;
    }

    // Returns 0.0 for full Day, 1.0 for full Night, smoothly blended over NightTransitionMinutes around start/end
    public static float ComputeNightBlend(AppConfig cfg, DateTime now)
    {
        if (!cfg.NightModeEnabled)
            return 0f;

        int startMin;
        int endMin;

        if (string.Equals(cfg.NightModeType, "Solar", StringComparison.OrdinalIgnoreCase))
        {
            var solar = ComputeSolarTimes(now, cfg.SolarLatitude, cfg.SolarLongitude);
            if (solar.AlwaysDay) return 0f;
            if (solar.AlwaysNight) return 1f;
            startMin = solar.SunsetMinutes;
            endMin = solar.SunriseMinutes;
        }
        else
        {
            startMin = ((cfg.NightStartMinutes % 1440) + 1440) % 1440;
            endMin = ((cfg.NightEndMinutes % 1440) + 1440) % 1440;
        }

        if (startMin == endMin)
            return 0f;

        double nowMin = now.Hour * 60.0 + now.Minute + now.Second / 60.0;
        double trans = Math.Clamp(cfg.NightTransitionMinutes, 0, 120);

        double nightDuration = (endMin - startMin + 1440) % 1440;
        double sinceStart = (nowMin - startMin + 1440.0) % 1440.0;

        if (sinceStart >= nightDuration)
            return 0f;

        if (trans <= 0.5)
            return 1f;

        double halfNight = nightDuration * 0.5;
        double effTrans = Math.Min(trans, halfNight);

        if (sinceStart < effTrans)
            return (float)(sinceStart / effTrans);

        double untilEnd = nightDuration - sinceStart;
        if (untilEnd < effTrans)
            return (float)(untilEnd / effTrans);

        return 1f;
    }
}

// Borderless Win11-rounded OLED Night Mode window matching the exact MonitorsForm design system.
internal sealed class NightModeForm : Form
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    private const int WM_NCLBUTTONDOWN = 0xA1;
    private const int HTCAPTION = 0x2;

    private static readonly Color BgColor = Color.FromArgb(20, 23, 32);
    private static readonly Color CardBg = Color.FromArgb(27, 32, 46);
    private static readonly Color CardBgInactive = Color.FromArgb(23, 27, 38);
    private static readonly Color CardBorder = Color.FromArgb(44, 52, 74);
    private static readonly Color ActiveCardBorder = Color.FromArgb(52, 174, 224);
    private static readonly Color InputBg = Color.FromArgb(18, 22, 32);
    private static readonly Color BtnBg = Color.FromArgb(37, 44, 64);
    private static readonly Color BtnHover = Color.FromArgb(50, 60, 86);
    private static readonly Color BtnBorder = Color.FromArgb(60, 72, 102);
    private static readonly Color PrimaryBtnBg = Color.FromArgb(26, 98, 134);
    private static readonly Color PrimaryBtnHover = Color.FromArgb(34, 122, 166);
    private static readonly Color PrimaryBtnBorder = Color.FromArgb(56, 176, 224);
    private static readonly Color TextColor = Color.FromArgb(238, 242, 248);
    private static readonly Color MutedColor = Color.FromArgb(146, 158, 184);
    private static readonly Color AccentCyan = Color.FromArgb(56, 198, 244);
    private static readonly Color DividerColor = Color.FromArgb(38, 45, 64);

    private static readonly int[] TransitionOptions = { 0, 15, 20, 30, 60 };
    private static readonly float[] PeakCapOptions = { 0f, 600f, 400f, 250f, 150f };

    private readonly Icon _appIcon;
    private readonly HdrMenuGlowHost _glowHost;
    private readonly AppConfig _config;
    private readonly Action _onApplied;
    private readonly List<Font> _ownedFonts = new();
    private ContextMenuStrip? _activePopup;

    private readonly NightToggleSwitch _enableToggle;
    private readonly SelectableCardPanel _cardSchedule;
    private readonly SelectableCardPanel _cardSolar;
    private readonly RadioDotControl _dotSchedule;
    private readonly RadioDotControl _dotSolar;
    private readonly Label _lblScheduleTitle;
    private readonly Label _lblSolarTitle;
    private readonly RoundedTextBoxHost _txtStart;
    private readonly RoundedTextBoxHost _txtEnd;
    private readonly RoundedTextBoxHost _txtLat;
    private readonly RoundedTextBoxHost _txtLon;
    private readonly Label _lblSolarPreview;
    private readonly NightSliderControl _expSlider;
    private readonly Label _lblExpVal;
    private readonly NightSelectPill _selTransition;
    private readonly NightSelectPill _selPeakCap;

    private bool _useSolar;
    private int _selectedTransition;
    private float _selectedPeakCap;
    private int _selectedExposurePct;

    private float DpiScale => Math.Max(1.0f, DeviceDpi / 96.0f);
    private int S(float px) => (int)MathF.Round(px * DpiScale);
    private Font TrackFont(float px96, FontStyle style = FontStyle.Regular, string family = "Segoe UI")
    {
        var f = new Font(family, Math.Max(9f, px96 * DpiScale), style, GraphicsUnit.Pixel);
        _ownedFonts.Add(f);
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

    public NightModeForm(Icon appIcon, HdrMenuGlowHost glowHost, AppConfig config, Action onApplied)
    {
        _appIcon = appIcon;
        _glowHost = glowHost;
        _config = config;
        _onApplied = onApplied;

        _useSolar = string.Equals(_config.NightModeType, "Solar", StringComparison.OrdinalIgnoreCase);
        _selectedTransition = Array.IndexOf(TransitionOptions, _config.NightTransitionMinutes) >= 0
            ? _config.NightTransitionMinutes : 20;
        _selectedPeakCap = _config.NightPeakNitsCap;
        _selectedExposurePct = Math.Clamp((int)MathF.Round(_config.NightExposure * 100f), 10, 100);

        Text = Strings.NightModeTitle;
        Icon = appIcon;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        KeyPreview = true;
        BackColor = BgColor;
        ForeColor = TextColor;
        DoubleBuffered = true;

        var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        Location = new Point(wa.Left + wa.Width / 3, wa.Top + wa.Height / 4);

        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        HandleCreated += (_, _) => EnableDarkRoundedWindow(Handle);

        var fTitle = TrackFont(13.5f, FontStyle.Regular, "Segoe UI Semibold");
        var fCardTitle = TrackFont(13f, FontStyle.Regular, "Segoe UI Semibold");
        var fBody = TrackFont(12.5f);
        var fMuted = TrackFont(11.8f);
        var fInput = TrackFont(12.5f);
        var fBtnPrimary = TrackFont(12.2f, FontStyle.Bold);
        var fBtnNormal = TrackFont(12.2f);
        var fPill = TrackFont(12f);

        int formW = S(472);
        int pad = S(14);
        int cardW = formW - pad * 2;

        // Header matching MonitorsForm (6-stop HDR rainbow top strip + app icon + custom Close button)
        var header = new Panel { Dock = DockStyle.Top, Height = S(44), BackColor = BgColor };
        header.MouseDown += OnHeaderDrag;
        header.Paint += (_, pe) =>
        {
            DarkHdrMenuRenderer.PaintTopGlowBar(pe.Graphics, header.Width, Math.Max(3, S(3)), GlowTheme.Night);

            int icoSz = S(18);
            pe.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            pe.Graphics.DrawIcon(_appIcon, new Rectangle(S(14), S(15), icoSz, icoSz));
            using var pen = new Pen(DividerColor, 1f);
            pe.Graphics.DrawLine(pen, S(14), header.Height - 1, header.Width - S(14), header.Height - 1);
        };

        var lblTitle = new Label
        {
            Text = Strings.NightModeTitle,
            Font = fTitle,
            ForeColor = TextColor,
            BackColor = Color.Transparent,
            AutoSize = true,
            Location = new Point(S(40), S(14))
        };
        lblTitle.MouseDown += OnHeaderDrag;
        header.Controls.Add(lblTitle);

        var closeBtn = new NightCloseButton
        {
            Size = new Size(S(32), S(28)),
            Location = new Point(formW - S(40), S(9))
        };
        closeBtn.Click += (_, _) => Close();
        header.Controls.Add(closeBtn);
        Controls.Add(header);

        // Enable bar with MonitorsForm-style DarkToggleSwitch
        int y = S(55);
        _enableToggle = new NightToggleSwitch
        {
            Checked = _config.NightModeEnabled,
            Location = new Point(S(16), y),
            Size = new Size(S(38), S(20))
        };
        var lblEnable = new Label
        {
            Text = Strings.NightModeEnable,
            Font = fBody,
            ForeColor = TextColor,
            BackColor = Color.Transparent,
            AutoSize = true,
            Location = new Point(S(62), y + S(1)),
            Cursor = Cursors.Hand
        };
        lblEnable.Click += (_, _) => _enableToggle.Checked = !_enableToggle.Checked;
        Controls.Add(_enableToggle);
        Controls.Add(lblEnable);
        y += S(34);

        // Card 1: Fixed Schedule
        _cardSchedule = new SelectableCardPanel(!_useSolar, S(8))
        {
            Location = new Point(pad, y),
            Size = new Size(cardW, S(78)),
            Cursor = Cursors.Hand
        };
        _cardSchedule.Click += (_, _) => SelectMode(solar: false);

        _dotSchedule = new RadioDotControl(!_useSolar)
        {
            Location = new Point(S(14), S(13)),
            Size = new Size(S(16), S(16))
        };
        _dotSchedule.Click += (_, _) => SelectMode(solar: false);

        _lblScheduleTitle = new Label
        {
            Text = Strings.NightModeBySchedule,
            Font = fCardTitle,
            ForeColor = !_useSolar ? TextColor : MutedColor,
            BackColor = Color.Transparent,
            AutoSize = true,
            Location = new Point(S(38), S(11)),
            Cursor = Cursors.Hand
        };
        _lblScheduleTitle.Click += (_, _) => SelectMode(solar: false);

        var lblFrom = new Label
        {
            Text = Strings.NightStartLabel,
            Font = fMuted,
            ForeColor = MutedColor,
            BackColor = Color.Transparent,
            AutoSize = true,
            Location = new Point(S(38), S(43))
        };
        _txtStart = new RoundedTextBoxHost(NightModeCalculator.FormatMinutes(_config.NightStartMinutes), fInput, S(5))
        {
            Location = new Point(S(102), S(38)),
            Size = new Size(S(88), S(28))
        };
        _txtStart.InnerTextBox.Enter += (_, _) => SelectMode(solar: false);

        var lblTo = new Label
        {
            Text = Strings.NightEndLabel,
            Font = fMuted,
            ForeColor = MutedColor,
            BackColor = Color.Transparent,
            AutoSize = true,
            Location = new Point(S(212), S(43))
        };
        _txtEnd = new RoundedTextBoxHost(NightModeCalculator.FormatMinutes(_config.NightEndMinutes), fInput, S(5))
        {
            Location = new Point(S(272), S(38)),
            Size = new Size(S(88), S(28))
        };
        _txtEnd.InnerTextBox.Enter += (_, _) => SelectMode(solar: false);

        _cardSchedule.Controls.AddRange(new Control[] { _dotSchedule, _lblScheduleTitle, lblFrom, _txtStart, lblTo, _txtEnd });
        Controls.Add(_cardSchedule);
        y += _cardSchedule.Height + S(10);

        // Card 2: Solar Sunrise / Sunset (NOAA offline)
        _cardSolar = new SelectableCardPanel(_useSolar, S(8))
        {
            Location = new Point(pad, y),
            Size = new Size(cardW, S(104)),
            Cursor = Cursors.Hand
        };
        _cardSolar.Click += (_, _) => SelectMode(solar: true);

        _dotSolar = new RadioDotControl(_useSolar)
        {
            Location = new Point(S(14), S(13)),
            Size = new Size(S(16), S(16))
        };
        _dotSolar.Click += (_, _) => SelectMode(solar: true);

        _lblSolarTitle = new Label
        {
            Text = Strings.NightModeBySolar,
            Font = fCardTitle,
            ForeColor = _useSolar ? TextColor : MutedColor,
            BackColor = Color.Transparent,
            AutoSize = true,
            Location = new Point(S(38), S(11)),
            Cursor = Cursors.Hand
        };
        _lblSolarTitle.Click += (_, _) => SelectMode(solar: true);

        var lblLat = new Label
        {
            Text = Strings.LatitudeLabel,
            Font = fMuted,
            ForeColor = MutedColor,
            BackColor = Color.Transparent,
            AutoSize = true,
            Location = new Point(S(38), S(43))
        };
        _txtLat = new RoundedTextBoxHost(_config.SolarLatitude.ToString("0.####", CultureInfo.InvariantCulture), fInput, S(5))
        {
            Location = new Point(S(102), S(38)),
            Size = new Size(S(100), S(28))
        };
        _txtLat.InnerTextBox.Enter += (_, _) => SelectMode(solar: true);
        _txtLat.InnerTextBox.TextChanged += (_, _) => UpdateSolarPreview();

        var lblLon = new Label
        {
            Text = Strings.LongitudeLabel,
            Font = fMuted,
            ForeColor = MutedColor,
            BackColor = Color.Transparent,
            AutoSize = true,
            Location = new Point(S(218), S(43))
        };
        _txtLon = new RoundedTextBoxHost(_config.SolarLongitude.ToString("0.####", CultureInfo.InvariantCulture), fInput, S(5))
        {
            Location = new Point(S(284), S(38)),
            Size = new Size(S(100), S(28))
        };
        _txtLon.InnerTextBox.Enter += (_, _) => SelectMode(solar: true);
        _txtLon.InnerTextBox.TextChanged += (_, _) => UpdateSolarPreview();

        _lblSolarPreview = new Label
        {
            Font = fMuted,
            ForeColor = AccentCyan,
            BackColor = Color.Transparent,
            AutoSize = true,
            Location = new Point(S(38), S(74))
        };

        _cardSolar.Controls.AddRange(new Control[] { _dotSolar, _lblSolarTitle, lblLat, _txtLat, lblLon, _txtLon, _lblSolarPreview });
        Controls.Add(_cardSolar);
        y += _cardSolar.Height + S(10);

        // Card 3: Night Brightness Slider + Smooth Transition + Night Peak Cap Pills
        var cardParams = new SelectableCardPanel(active: false, S(8), neutralCard: true)
        {
            Location = new Point(pad, y),
            Size = new Size(cardW, S(132))
        };

        var lblExp = new Label
        {
            Text = Strings.NightExposureLabel,
            Font = fBody,
            ForeColor = TextColor,
            BackColor = Color.Transparent,
            AutoSize = true,
            Location = new Point(S(14), S(14))
        };
        _lblExpVal = new Label
        {
            Text = $"{_selectedExposurePct}%",
            Font = fCardTitle,
            ForeColor = AccentCyan,
            BackColor = Color.Transparent,
            AutoSize = true
        };
        int valW = TextRenderer.MeasureText("100%", fCardTitle).Width;
        _lblExpVal.Location = new Point(cardW - valW - S(14), S(13));

        _expSlider = new NightSliderControl(_selectedExposurePct, DpiScale)
        {
            Location = new Point(S(14), S(37)),
            Size = new Size(cardW - S(28), S(22))
        };
        _expSlider.ValueChanged += (_, pct) =>
        {
            _selectedExposurePct = pct;
            _lblExpVal.Text = $"{pct}%";
            int w2 = TextRenderer.MeasureText(_lblExpVal.Text, fCardTitle).Width;
            _lblExpVal.Location = new Point(cardW - w2 - S(14), S(13));
        };

        var lblTrans = new Label
        {
            Text = Strings.NightTransitionLabel,
            Font = fMuted,
            ForeColor = MutedColor,
            BackColor = Color.Transparent,
            AutoSize = true,
            Location = new Point(S(14), S(67))
        };
        _selTransition = new NightSelectPill(FormatTransition(_selectedTransition), DpiScale, fPill)
        {
            Location = new Point(S(14), S(89)),
            Size = new Size(S(198), S(28))
        };
        _selTransition.Click += (_, _) =>
        {
            var opts = new List<(string, bool, Action)>();
            foreach (int m in TransitionOptions)
            {
                int captured = m;
                opts.Add((FormatTransition(m), _selectedTransition == m, () =>
                {
                    _selectedTransition = captured;
                    _selTransition.Text = FormatTransition(captured);
                    _selTransition.Invalidate();
                }));
            }
            ShowPillPopup(_selTransition, opts);
        };

        int rightColX = S(226);
        var lblCap = new Label
        {
            Text = Strings.NightPeakCapLabel,
            Font = fMuted,
            ForeColor = MutedColor,
            BackColor = Color.Transparent,
            AutoSize = true,
            Location = new Point(rightColX, S(67))
        };
        _selPeakCap = new NightSelectPill(FormatPeakCap(_selectedPeakCap), DpiScale, fPill)
        {
            Location = new Point(rightColX, S(89)),
            Size = new Size(cardW - rightColX - S(14), S(28))
        };
        _selPeakCap.Click += (_, _) =>
        {
            var opts = new List<(string, bool, Action)>();
            foreach (float cap in PeakCapOptions)
            {
                float captured = cap;
                opts.Add((FormatPeakCap(cap), MathF.Abs(_selectedPeakCap - cap) < 5f, () =>
                {
                    _selectedPeakCap = captured;
                    _selPeakCap.Text = FormatPeakCap(captured);
                    _selPeakCap.Invalidate();
                }));
            }
            ShowPillPopup(_selPeakCap, opts);
        };

        cardParams.Controls.AddRange(new Control[] { lblExp, _lblExpVal, _expSlider, lblTrans, _selTransition, lblCap, _selPeakCap });
        Controls.Add(cardParams);
        y += cardParams.Height + S(14);

        // Footer buttons (matching MonitorsForm DarkRoundedButton)
        var btnCancel = new NightRoundedButton(Strings.CancelButton, isPrimary: false, DpiScale, fBtnNormal)
        {
            Size = new Size(S(102), S(32)),
            Location = new Point(formW - pad - S(102), y)
        };
        btnCancel.Click += (_, _) => Close();

        var btnApply = new NightRoundedButton(Strings.ApplyButton, isPrimary: true, DpiScale, fBtnPrimary)
        {
            Size = new Size(S(118), S(32)),
            Location = new Point(btnCancel.Left - S(8) - S(118), y)
        };
        btnApply.Click += (_, _) => SaveAndClose();

        Controls.Add(btnApply);
        Controls.Add(btnCancel);
        y += S(46);

        ClientSize = new Size(formW, y);
        Location = new Point(
            Math.Clamp(wa.Left + (wa.Width - Width) / 2, wa.Left, Math.Max(wa.Left, wa.Right - Width)),
            Math.Clamp(wa.Top + (wa.Height - Height) / 2, wa.Top, Math.Max(wa.Top, wa.Bottom - Height)));

        UpdateSolarPreview();
        _glowHost.AttachToForm(this, GlowTheme.Night);
    }

    private void OnHeaderDrag(object? sender, MouseEventArgs e)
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

    private void SelectMode(bool solar)
    {
        if (_useSolar == solar) return;
        _useSolar = solar;
        _cardSchedule.SetActive(!solar);
        _cardSolar.SetActive(solar);
        _dotSchedule.SetChecked(!solar);
        _dotSolar.SetChecked(solar);
        _lblScheduleTitle.ForeColor = !solar ? TextColor : MutedColor;
        _lblSolarTitle.ForeColor = solar ? TextColor : MutedColor;
    }

    private static string FormatTransition(int minutes)
    {
        if (minutes <= 0) return Strings.IsRu ? "Мгновенно (0 мин)" : "Instant (0 min)";
        return Strings.IsRu ? $"{minutes} мин" : $"{minutes} min";
    }

    private static string FormatPeakCap(float nits)
    {
        if (nits <= 0f) return Strings.NightPeakKeepDay;
        return $"{nits:F0} {Strings.NitsUnit}";
    }

    private void ShowPillPopup(Control anchor, List<(string label, bool selected, Action onClick)> options)
    {
        _activePopup?.Dispose();
        var menu = new ContextMenuStrip();
        DarkHdrMenuRenderer.ApplyToMenu(menu, GlowTheme.Night);
        _glowHost.AttachToDropDown(menu, GlowTheme.Night);
        foreach (var (label, selected, onClick) in options)
        {
            var item = new ToolStripMenuItem(label) { Checked = selected };
            item.Click += (_, _) => onClick();
            menu.Items.Add(item);
        }
        _activePopup = menu;
        menu.Show(anchor, new Point(0, anchor.Height + 2));
    }

    private void UpdateSolarPreview()
    {
        if (double.TryParse(_txtLat.TextValue.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double lat)
            && double.TryParse(_txtLon.TextValue.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double lon)
            && lat >= -90 && lat <= 90 && lon >= -180 && lon <= 180)
        {
            var st = NightModeCalculator.ComputeSolarTimes(DateTime.Now, lat, lon);
            if (st.AlwaysDay)
                _lblSolarPreview.Text = Strings.SolarPolarDay;
            else if (st.AlwaysNight)
                _lblSolarPreview.Text = Strings.SolarPolarNight;
            else
                _lblSolarPreview.Text = $"{Strings.SolarTodayPrefix}: {Strings.SunriseWord} {NightModeCalculator.FormatMinutes(st.SunriseMinutes)}  ·  {Strings.SunsetWord} {NightModeCalculator.FormatMinutes(st.SunsetMinutes)}";
            _lblSolarPreview.ForeColor = AccentCyan;
        }
        else
        {
            _lblSolarPreview.Text = Strings.InvalidCoordsHint;
            _lblSolarPreview.ForeColor = Color.FromArgb(245, 118, 96);
        }
    }

    private void SaveAndClose()
    {
        if (!_useSolar)
        {
            if (!NightModeCalculator.TryParseTimeMinutes(_txtStart.TextValue, out int startM)
                || !NightModeCalculator.TryParseTimeMinutes(_txtEnd.TextValue, out int endM))
            {
                MessageBox.Show(Strings.InvalidTimeFormat, Strings.NightModeTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            _config.NightStartMinutes = startM;
            _config.NightEndMinutes = endM;
        }
        else
        {
            if (!double.TryParse(_txtLat.TextValue.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double lat)
                || !double.TryParse(_txtLon.TextValue.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double lon)
                || lat < -90 || lat > 90 || lon < -180 || lon > 180)
            {
                MessageBox.Show(Strings.InvalidCoordsHint, Strings.NightModeTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            _config.SolarLatitude = lat;
            _config.SolarLongitude = lon;
        }

        _config.NightModeEnabled = _enableToggle.Checked;
        _config.NightModeType = _useSolar ? "Solar" : "Schedule";
        _config.NightTransitionMinutes = _selectedTransition;
        _config.NightExposure = _selectedExposurePct / 100f;
        _config.NightPeakNitsCap = _selectedPeakCap;

        Program.SaveConfig(_config);
        _onApplied();
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _activePopup?.Dispose();
            _activePopup = null;
            foreach (var f in _ownedFonts) f.Dispose();
            _ownedFonts.Clear();
        }
        base.Dispose(disposing);
    }

    private static void EnableDarkRoundedWindow(IntPtr hwnd)
    {
        try
        {
            int dark = 1; DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
            int round = 2; DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
            int borderColor = 0x0044322A; DwmSetWindowAttribute(hwnd, 34, ref borderColor, sizeof(int));
        }
        catch { }
    }

    // --- Cohesive custom dark controls matching MonitorsForm ---

    private sealed class SelectableCardPanel : Panel
    {
        private bool _active;
        private readonly int _radius;
        private readonly bool _neutral;

        public SelectableCardPanel(bool active, int radius, bool neutralCard = false)
        {
            _active = active;
            _radius = radius;
            _neutral = neutralCard;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        public void SetActive(bool active)
        {
            if (_active != active)
            {
                _active = active;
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
            using var fill = new SolidBrush(_neutral || _active ? CardBg : CardBgInactive);
            using var border = new Pen(!_neutral && _active ? ActiveCardBorder : CardBorder, 1f);
            g.FillPath(fill, path);
            g.DrawPath(border, path);
        }
    }

    private sealed class RadioDotControl : Control
    {
        private bool _checked;

        public RadioDotControl(bool isChecked)
        {
            _checked = isChecked;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
        }

        public void SetChecked(bool c)
        {
            if (_checked != c) { _checked = c; Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(1, 1, Width - 3, Height - 3);
            using var bg = new SolidBrush(_checked ? Color.FromArgb(20, 62, 84) : InputBg);
            using var pen = new Pen(_checked ? AccentCyan : Color.FromArgb(72, 84, 114), 1.5f);
            g.FillEllipse(bg, r);
            g.DrawEllipse(pen, r);
            if (_checked)
            {
                int pad = Math.Max(3, Width / 4);
                using var dot = new SolidBrush(AccentCyan);
                g.FillEllipse(dot, pad, pad, Width - pad * 2, Height - pad * 2);
            }
        }
    }

    private sealed class RoundedTextBoxHost : Panel
    {
        public TextBox InnerTextBox { get; }
        public string TextValue => InnerTextBox.Text;
        private readonly int _radius;
        private bool _focused;

        public RoundedTextBoxHost(string initialText, Font font, int radius)
        {
            _radius = radius;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Padding = new Padding(8, 5, 8, 4);

            InnerTextBox = new TextBox
            {
                Text = initialText,
                Font = font,
                BorderStyle = BorderStyle.None,
                BackColor = InputBg,
                ForeColor = TextColor,
                Dock = DockStyle.Fill
            };
            InnerTextBox.GotFocus += (_, _) => { _focused = true; Invalidate(); };
            InnerTextBox.LostFocus += (_, _) => { _focused = false; Invalidate(); };
            Controls.Add(InnerTextBox);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using var path = BuildRoundRect(r, _radius);
            using var fill = new SolidBrush(InputBg);
            using var border = new Pen(_focused ? AccentCyan : Color.FromArgb(56, 68, 96), 1f);
            g.FillPath(fill, path);
            g.DrawPath(border, path);
        }
    }

    private sealed class NightSliderControl : Control
    {
        private int _value;
        private readonly float _scale;
        private bool _dragging;
        public event EventHandler<int>? ValueChanged;

        public NightSliderControl(int initialPct, float scale)
        {
            _value = Math.Clamp(initialPct, 10, 100);
            _scale = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
        }

        private void UpdateFromMouse(int x)
        {
            int pad = (int)MathF.Round(8f * _scale);
            float t = Math.Clamp((float)(x - pad) / Math.Max(1, Width - pad * 2), 0f, 1f);
            int next = (int)MathF.Round(10f + t * 90f);
            if (next != _value)
            {
                _value = next;
                Invalidate();
                ValueChanged?.Invoke(this, _value);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { _dragging = true; UpdateFromMouse(e.X); }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragging) UpdateFromMouse(e.X);
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            _dragging = false;
            base.OnMouseUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            int pad = (int)MathF.Round(8f * _scale);
            int trackH = Math.Max(4, (int)MathF.Round(5f * _scale));
            int cy = Height / 2;
            int trackW = Math.Max(10, Width - pad * 2);
            var trackRect = new Rectangle(pad, cy - trackH / 2, trackW, trackH);

            using (var trackPath = BuildRoundRect(trackRect, trackH / 2))
            using (var bg = new SolidBrush(Color.FromArgb(44, 52, 74)))
                g.FillPath(bg, trackPath);

            float t = (_value - 10f) / 90f;
            int fillW = Math.Max(trackH, (int)MathF.Round(trackW * t));
            var fillRect = new Rectangle(pad, cy - trackH / 2, fillW, trackH);
            using (var fillPath = BuildRoundRect(fillRect, trackH / 2))
            using (var grad = new LinearGradientBrush(new Rectangle(pad, 0, Math.Max(2, trackW), Height),
                Color.FromArgb(48, 178, 240), Color.FromArgb(56, 232, 162), 0f))
                g.FillPath(grad, fillPath);

            int knobR = Math.Max(6, (int)MathF.Round(7f * _scale));
            int kx = pad + (int)MathF.Round(trackW * t);
            var knobRect = new Rectangle(kx - knobR, cy - knobR, knobR * 2, knobR * 2);
            using (var kb = new SolidBrush(Color.FromArgb(236, 246, 255)))
            using (var kp = new Pen(AccentCyan, 1.5f))
            {
                g.FillEllipse(kb, knobRect);
                g.DrawEllipse(kp, knobRect);
            }
        }
    }

    private sealed class NightToggleSwitch : Control
    {
        private bool _checked;
        private bool _hovered;

        public bool Checked
        {
            get => _checked;
            set { if (_checked != value) { _checked = value; Invalidate(); } }
        }

        public NightToggleSwitch()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnClick(EventArgs e) { Checked = !Checked; base.OnClick(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var tr = new Rectangle(1, 1, Width - 3, Height - 3);
            using var path = BuildRoundRect(tr, tr.Height / 2);
            var col = _checked
                ? (_hovered ? Color.FromArgb(72, 210, 252) : AccentCyan)
                : (_hovered ? Color.FromArgb(56, 66, 92) : Color.FromArgb(44, 52, 74));
            using (var fill = new SolidBrush(col)) g.FillPath(fill, path);
            if (!_checked)
            {
                using var pen = new Pen(Color.FromArgb(72, 84, 114), 1f);
                g.DrawPath(pen, path);
            }
            int kp = Math.Max(2, tr.Height / 6);
            int kd = Math.Max(6, tr.Height - kp * 2);
            int kx = _checked ? (tr.Right - kp - kd) : (tr.Left + kp);
            using var kb = new SolidBrush(_checked ? Color.FromArgb(14, 18, 28) : Color.FromArgb(204, 214, 232));
            g.FillEllipse(kb, kx, tr.Top + kp, kd, kd);
        }
    }

    private sealed class NightSelectPill : Control
    {
        private readonly float _scale;
        private bool _hovered;

        public NightSelectPill(string text, float scale, Font font)
        {
            Text = text;
            _scale = scale;
            Font = font;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using var path = BuildRoundRect(r, Math.Max(4, (int)MathF.Round(5f * _scale)));
            using (var fill = new SolidBrush(_hovered ? BtnHover : Color.FromArgb(33, 39, 56))) g.FillPath(fill, path);
            using (var pen = new Pen(_hovered ? Color.FromArgb(72, 86, 122) : CardBorder, 1f)) g.DrawPath(pen, path);

            int padL = (int)MathF.Round(8f * _scale);
            int chevW = (int)MathF.Round(20f * _scale);
            var textRect = new Rectangle(padL, 0, Math.Max(10, Width - padL - chevW), Height);
            TextRenderer.DrawText(g, Text, Font, textRect, TextColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            int cx = Width - (int)MathF.Round(11f * _scale);
            int cy = Height / 2 - (int)MathF.Round(1f * _scale);
            int sz = Math.Max(3, (int)MathF.Round(3.5f * _scale));
            using var cp = new Pen(MutedColor, Math.Max(1.4f, 1.5f * _scale))
            { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(cp, new[] { new Point(cx - sz, cy), new Point(cx, cy + sz), new Point(cx + sz, cy) });
        }
    }

    private sealed class NightRoundedButton : Control
    {
        private readonly bool _isPrimary;
        private readonly float _scale;
        private bool _hovered;
        private bool _pressed;

        public NightRoundedButton(string text, bool isPrimary, float scale, Font font)
        {
            Text = text;
            _isPrimary = isPrimary;
            _scale = scale;
            Font = font;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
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
            using var path = BuildRoundRect(r, Math.Max(4, (int)MathF.Round(5f * _scale)));

            Color fillCol = _isPrimary
                ? (_pressed ? Color.FromArgb(20, 82, 114) : (_hovered ? PrimaryBtnHover : PrimaryBtnBg))
                : (_pressed ? Color.FromArgb(30, 36, 54) : (_hovered ? BtnHover : BtnBg));
            Color borderCol = _isPrimary ? PrimaryBtnBorder : BtnBorder;
            Color txtCol = _isPrimary ? Color.FromArgb(244, 248, 255) : TextColor;

            using (var fill = new SolidBrush(fillCol)) g.FillPath(fill, path);
            using (var pen = new Pen(borderCol, 1f)) g.DrawPath(pen, path);
            TextRenderer.DrawText(g, Text, Font, r, txtCol,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    private sealed class NightCloseButton : Control
    {
        private bool _hovered;

        public NightCloseButton()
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
                using var fill = new SolidBrush(Color.FromArgb(182, 44, 58));
                g.FillPath(fill, path);
            }
            int cx = Width / 2, cy = Height / 2, s = Math.Max(4, Height / 6);
            using var pen = new Pen(_hovered ? Color.White : MutedColor, Math.Max(1.5f, Height / 17f))
            { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(pen, cx - s, cy - s, cx + s, cy + s);
            g.DrawLine(pen, cx + s, cy - s, cx - s, cy + s);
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
