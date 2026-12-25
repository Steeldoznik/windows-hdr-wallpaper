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
    public readonly record struct CityPreset(string RegionEn, string RegionRu, string NameEn, string NameRu, double Latitude, double Longitude, string? TzIdHint = null);

    public static readonly CityPreset[] BuiltInCities =
    {
        // Russia & CIS
        new("Russia & CIS", "Россия и СНГ", "Moscow", "Москва", 55.7558, 37.6173, "Russian Standard Time"),
        new("Russia & CIS", "Россия и СНГ", "Saint Petersburg", "Санкт-Петербург", 59.9343, 30.3351),
        new("Russia & CIS", "Россия и СНГ", "Kaliningrad", "Калининград", 54.7104, 20.4522, "Kaliningrad Standard Time"),
        new("Russia & CIS", "Россия и СНГ", "Kazan", "Казань", 55.7961, 49.1064),
        new("Russia & CIS", "Россия и СНГ", "Samara", "Самара", 53.1959, 50.1002, "Russia Time Zone 3"),
        new("Russia & CIS", "Россия и СНГ", "Yekaterinburg", "Екатеринбург", 56.8389, 60.6057, "Ekaterinburg Standard Time"),
        new("Russia & CIS", "Россия и СНГ", "Novosibirsk", "Новосибирск", 55.0084, 82.9357, "N. Central Asia Standard Time"),
        new("Russia & CIS", "Россия и СНГ", "Krasnoyarsk", "Красноярск", 56.0153, 92.8932, "North Asia Standard Time"),
        new("Russia & CIS", "Россия и СНГ", "Irkutsk", "Иркутск", 52.2869, 104.3050, "North Asia East Standard Time"),
        new("Russia & CIS", "Россия и СНГ", "Vladivostok", "Владивосток", 43.1155, 131.8855, "Vladivostok Standard Time"),
        new("Russia & CIS", "Россия и СНГ", "Minsk", "Минск", 53.9006, 27.5590, "Belarus Standard Time"),
        new("Russia & CIS", "Россия и СНГ", "Kyiv", "Киев", 50.4501, 30.5234, "FLE Standard Time"),
        new("Russia & CIS", "Россия и СНГ", "Almaty", "Алматы", 43.2220, 76.8512, "Central Asia Standard Time"),
        new("Russia & CIS", "Россия и СНГ", "Astana", "Астана", 51.1605, 71.4704),
        new("Russia & CIS", "Россия и СНГ", "Tbilisi", "Тбилиси", 41.7151, 44.8271, "Georgian Standard Time"),
        new("Russia & CIS", "Россия и СНГ", "Yerevan", "Ереван", 40.1792, 44.4991, "Caucasus Standard Time"),
        new("Russia & CIS", "Россия и СНГ", "Tashkent", "Ташкент", 41.2995, 69.2401, "West Asia Standard Time"),

        // Europe
        new("Europe", "Европа", "London", "Лондон", 51.5074, -0.1278, "GMT Standard Time"),
        new("Europe", "Европа", "Paris", "Париж", 48.8566, 2.3522, "Romance Standard Time"),
        new("Europe", "Европа", "Berlin", "Берлин", 52.5200, 13.4050, "W. Europe Standard Time"),
        new("Europe", "Европа", "Amsterdam", "Амстердам", 52.3676, 4.9041),
        new("Europe", "Европа", "Madrid", "Мадрид", 40.4168, -3.7038),
        new("Europe", "Европа", "Rome", "Рим", 41.9028, 12.4964),
        new("Europe", "Европа", "Warsaw", "Варшава", 52.2297, 21.0122, "Central European Standard Time"),
        new("Europe", "Европа", "Prague", "Прага", 50.0755, 14.4378, "Central Europe Standard Time"),
        new("Europe", "Европа", "Vienna", "Вена", 48.2082, 16.3738),
        new("Europe", "Европа", "Zurich", "Цюрих", 47.3769, 8.5417),
        new("Europe", "Европа", "Stockholm", "Стокгольм", 59.3293, 18.0686),
        new("Europe", "Европа", "Helsinki", "Хельсинки", 60.1699, 24.9384),
        new("Europe", "Европа", "Athens", "Афины", 37.9838, 23.7275, "GTB Standard Time"),
        new("Europe", "Европа", "Istanbul", "Стамбул", 41.0082, 28.9784, "Turkey Standard Time"),

        // Americas
        new("Americas", "Америка", "New York", "Нью-Йорк", 40.7128, -74.0060, "Eastern Standard Time"),
        new("Americas", "Америка", "Chicago", "Чикаго", 41.8781, -87.6298, "Central Standard Time"),
        new("Americas", "Америка", "Denver", "Денвер", 39.7392, -104.9903, "Mountain Standard Time"),
        new("Americas", "Америка", "Los Angeles", "Лос-Анджелес", 34.0522, -118.2437, "Pacific Standard Time"),
        new("Americas", "Америка", "Toronto", "Торонто", 43.6532, -79.3832),
        new("Americas", "Америка", "Vancouver", "Ванкувер", 49.2827, -123.1207),
        new("Americas", "Америка", "Mexico City", "Мехико", 19.4326, -99.1332, "Central Standard Time (Mexico)"),
        new("Americas", "Америка", "Sao Paulo", "Сан-Паулу", -23.5505, -46.6333, "E. South America Standard Time"),
        new("Americas", "Америка", "Buenos Aires", "Буэнос-Айрес", -34.6037, -58.3816, "Argentina Standard Time"),

        // Asia & Oceania
        new("Asia & Oceania", "Азия и Океания", "Dubai", "Дубай", 25.2048, 55.2708, "Arabian Standard Time"),
        new("Asia & Oceania", "Азия и Океания", "Mumbai", "Мумбаи", 19.0760, 72.8777, "India Standard Time"),
        new("Asia & Oceania", "Азия и Океания", "Singapore", "Сингапур", 1.3521, 103.8198, "Singapore Standard Time"),
        new("Asia & Oceania", "Азия и Океания", "Beijing", "Пекин", 39.9042, 116.4074, "China Standard Time"),
        new("Asia & Oceania", "Азия и Океания", "Seoul", "Сеул", 37.5665, 126.9780, "Korea Standard Time"),
        new("Asia & Oceania", "Азия и Океания", "Tokyo", "Токио", 35.6762, 139.6503, "Tokyo Standard Time"),
        new("Asia & Oceania", "Азия и Океания", "Sydney", "Сидней", -33.8688, 151.2093, "AUS Eastern Standard Time"),
        new("Asia & Oceania", "Азия и Океания", "Auckland", "Окленд", -36.8485, 174.7633, "New Zealand Standard Time")
    };

    // Completely offline coordinate estimation from OS timezone (matches known Windows TimeZoneInfo.Id first,
    // otherwise computes meridian longitude = BaseUtcOffset * 15 deg at mid-latitude 45 deg).
    public static (double lat, double lon, string? matchedCityName) EstimateCoordinatesFromTimeZone(TimeZoneInfo tz, DateTime localDate)
    {
        foreach (var c in BuiltInCities)
        {
            if (!string.IsNullOrEmpty(c.TzIdHint)
                && c.TzIdHint.Equals(tz.Id, StringComparison.OrdinalIgnoreCase))
            {
                return (c.Latitude, c.Longitude, Strings.IsRu ? c.NameRu : c.NameEn);
            }
        }

        double offsetHours = tz.BaseUtcOffset.TotalHours;
        double estLon = Math.Clamp(offsetHours * 15.0, -180.0, 180.0);
        return (45.0, Math.Round(estLon, 2), null);
    }

    public static SolarTimes ComputeSolarTimes(DateTime localDate, double latitudeDeg, double longitudeDeg)
    {
        return ComputeSolarTimes(localDate, latitudeDeg, longitudeDeg,
            TimeZoneInfo.Local.GetUtcOffset(localDate.Date.AddHours(12)).TotalHours);
    }

    internal static SolarTimes ComputeSolarTimes(DateTime localDate, double latitudeDeg, double longitudeDeg, double tzOffsetHours)
    {
        latitudeDeg = Math.Clamp(latitudeDeg, -89.9, 89.9);
        longitudeDeg = Math.Clamp(longitudeDeg, -180.0, 180.0);

        int dayOfYear = localDate.DayOfYear;
        int daysInYear = DateTime.IsLeapYear(localDate.Year) ? 366 : 365;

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
    private readonly Action<float?, float?> _onPreviewChanged;
    private readonly List<Font> _ownedFonts = new();
    private ContextMenuStrip? _activePopup;

    private NightToggleSwitch _enableToggle = null!;
    private SelectableCardPanel _cardSchedule = null!;
    private SelectableCardPanel _cardSolar = null!;
    private SelectableCardPanel _cardParams = null!;
    private RadioDotControl _dotSchedule = null!;
    private RadioDotControl _dotSolar = null!;
    private Label _lblScheduleTitle = null!;
    private Label _lblSolarTitle = null!;
    private RoundedTextBoxHost _txtStart = null!;
    private RoundedTextBoxHost _txtEnd = null!;
    private NightSelectPill _selCity = null!;
    private NightRoundedButton _btnAutoTz = null!;
    private RoundedTextBoxHost _txtLat = null!;
    private RoundedTextBoxHost _txtLon = null!;
    private Label _lblSolarPreview = null!;
    private Label _lblSolarTzWarning = null!;
    private NightSliderControl _expSlider = null!;
    private Label _lblExpVal = null!;
    private NightSelectPill _selTransition = null!;
    private NightSelectPill _selPeakCap = null!;
    private NightRoundedButton _btnPreview = null!;
    private NightRoundedButton _btnApply = null!;
    private NightRoundedButton _btnCancel = null!;

    private bool _enableChecked;
    private bool _useSolar;
    private string _startText;
    private string _endText;
    private string _latText;
    private string _lonText;
    private string _selectedCityLabel;
    private int _selectedTransition;
    private float _selectedPeakCap;
    private int _selectedExposurePct;
    private bool _previewActive;
    private int _builtForDpi;
    private bool _rebuildQueued;
    private int _formW;
    private int _cardSolarBaseY;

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

    public NightModeForm(Icon appIcon, HdrMenuGlowHost glowHost, AppConfig config, Action onApplied, Action<float?, float?> onPreviewChanged)
    {
        _appIcon = appIcon;
        _glowHost = glowHost;
        _config = config;
        _onApplied = onApplied;
        _onPreviewChanged = onPreviewChanged;

        _enableChecked = _config.NightModeEnabled;
        _useSolar = string.Equals(_config.NightModeType, "Solar", StringComparison.OrdinalIgnoreCase);
        _startText = NightModeCalculator.FormatMinutes(_config.NightStartMinutes);
        _endText = NightModeCalculator.FormatMinutes(_config.NightEndMinutes);
        _latText = _config.SolarLatitude.ToString("0.####", CultureInfo.InvariantCulture);
        _lonText = _config.SolarLongitude.ToString("0.####", CultureInfo.InvariantCulture);
        _selectedCityLabel = MatchCityLabel(_config.SolarLatitude, _config.SolarLongitude) ?? Strings.ChooseCityPlaceholder;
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

        RebuildUi();
        PositionOnCursorMonitor();
        _glowHost.AttachToForm(this, GlowTheme.Night);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_builtForDpi != DeviceDpi)
        {
            RebuildUi();
            PositionOnCursorMonitor();
        }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (!IsDisposed && _builtForDpi != DeviceDpi)
            ScheduleRebuildUi();
    }

    private void ScheduleRebuildUi()
    {
        if (IsDisposed || _rebuildQueued) return;
        if (!IsHandleCreated)
        {
            RebuildUi();
            return;
        }
        _rebuildQueued = true;
        try
        {
            BeginInvoke(new Action(() =>
            {
                _rebuildQueued = false;
                if (!IsDisposed && !Disposing)
                    RebuildUi();
            }));
        }
        catch
        {
            _rebuildQueued = false;
        }
    }

    private void PositionOnCursorMonitor()
    {
        var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        Location = new Point(
            Math.Clamp(wa.Left + (wa.Width - Width) / 2, wa.Left, Math.Max(wa.Left, wa.Right - Width)),
            Math.Clamp(wa.Top + (wa.Height - Height) / 2, wa.Top, Math.Max(wa.Top, wa.Bottom - Height)));
    }

    private void RebuildUi()
    {
        if (IsDisposed || Disposing) return;

        // Preserve any unsaved user edits across mixed-DPI rebuilds
        if (_enableToggle != null && !_enableToggle.IsDisposed) _enableChecked = _enableToggle.Checked;
        if (_txtStart != null && !_txtStart.IsDisposed) _startText = _txtStart.TextValue;
        if (_txtEnd != null && !_txtEnd.IsDisposed) _endText = _txtEnd.TextValue;
        if (_txtLat != null && !_txtLat.IsDisposed) _latText = _txtLat.TextValue;
        if (_txtLon != null && !_txtLon.IsDisposed) _lonText = _txtLon.TextValue;

        _builtForDpi = DeviceDpi;
        _activePopup?.Dispose();
        _activePopup = null;

        SuspendLayout();
        try
        {
            while (Controls.Count > 0)
            {
                var c = Controls[0];
                Controls.RemoveAt(0);
                c.Dispose();
            }
            foreach (var f in _ownedFonts) f.Dispose();
            _ownedFonts.Clear();

            var fTitle = TrackFont(13.5f, FontStyle.Regular, "Segoe UI Semibold");
            var fCardTitle = TrackFont(13f, FontStyle.Regular, "Segoe UI Semibold");
            var fBody = TrackFont(12.5f);
            var fMuted = TrackFont(11.8f);
            var fWarn = TrackFont(11.2f);
            var fInput = TrackFont(12.5f);
            var fBtnPrimary = TrackFont(12.2f, FontStyle.Bold);
            var fBtnNormal = TrackFont(12.2f);
            var fPill = TrackFont(12f);

            _formW = S(472);
            int pad = S(14);
            int cardW = _formW - pad * 2;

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
                Location = new Point(_formW - S(40), S(9))
            };
            closeBtn.Click += (_, _) => Close();
            header.Controls.Add(closeBtn);
            Controls.Add(header);

            // Enable bar with MonitorsForm-style DarkToggleSwitch
            int y = S(55);
            _enableToggle = new NightToggleSwitch
            {
                Checked = _enableChecked,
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
            _txtStart = new RoundedTextBoxHost(_startText, fInput, S(5), DpiScale)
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
            _txtEnd = new RoundedTextBoxHost(_endText, fInput, S(5), DpiScale)
            {
                Location = new Point(S(272), S(38)),
                Size = new Size(S(88), S(28))
            };
            _txtEnd.InnerTextBox.Enter += (_, _) => SelectMode(solar: false);

            _cardSchedule.Controls.AddRange(new Control[] { _dotSchedule, _lblScheduleTitle, lblFrom, _txtStart, lblTo, _txtEnd });
            Controls.Add(_cardSchedule);
            y += _cardSchedule.Height + S(10);

            // Card 2: Solar Sunrise / Sunset (NOAA offline) + Built-in Cities + Auto Timezone
            _cardSolarBaseY = y;
            _cardSolar = new SelectableCardPanel(_useSolar, S(8))
            {
                Location = new Point(pad, y),
                Size = new Size(cardW, S(142)),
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

            var lblCity = new Label
            {
                Text = Strings.CityPresetLabel,
                Font = fMuted,
                ForeColor = MutedColor,
                BackColor = Color.Transparent,
                AutoSize = true,
                Location = new Point(S(38), S(43))
            };
            _selCity = new NightSelectPill(_selectedCityLabel, DpiScale, fPill)
            {
                Location = new Point(S(102), S(38)),
                Size = new Size(S(178), S(28))
            };
            _selCity.Click += (_, _) =>
            {
                SelectMode(solar: true);
                ShowCitiesPopup(_selCity);
            };

            _btnAutoTz = new NightRoundedButton(Strings.AutoTimezoneButton, isPrimary: false, DpiScale, fPill)
            {
                Location = new Point(S(288), S(38)),
                Size = new Size(cardW - S(302), S(28))
            };
            _btnAutoTz.Click += (_, _) =>
            {
                SelectMode(solar: true);
                var (estLat, estLon, cityName) = NightModeCalculator.EstimateCoordinatesFromTimeZone(TimeZoneInfo.Local, DateTime.Now);
                _latText = estLat.ToString("0.####", CultureInfo.InvariantCulture);
                _lonText = estLon.ToString("0.####", CultureInfo.InvariantCulture);
                _selectedCityLabel = cityName ?? Strings.AutoTimezoneButton;
                _selCity.Text = _selectedCityLabel;
                _selCity.Invalidate();
                if (_txtLat != null) _txtLat.InnerTextBox.Text = _latText;
                if (_txtLon != null) _txtLon.InnerTextBox.Text = _lonText;
                UpdateSolarPreview();
            };

            var lblLat = new Label
            {
                Text = Strings.LatitudeLabel,
                Font = fMuted,
                ForeColor = MutedColor,
                BackColor = Color.Transparent,
                AutoSize = true,
                Location = new Point(S(38), S(80))
            };
            _txtLat = new RoundedTextBoxHost(_latText, fInput, S(5), DpiScale)
            {
                Location = new Point(S(102), S(75)),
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
                Location = new Point(S(218), S(80))
            };
            _txtLon = new RoundedTextBoxHost(_lonText, fInput, S(5), DpiScale)
            {
                Location = new Point(S(284), S(75)),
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
                Location = new Point(S(38), S(111))
            };

            _lblSolarTzWarning = new Label
            {
                Font = fWarn,
                ForeColor = Color.FromArgb(245, 184, 65),
                BackColor = Color.Transparent,
                AutoSize = true,
                Visible = false,
                Location = new Point(S(38), S(133))
            };

            _cardSolar.Controls.AddRange(new Control[]
            {
                _dotSolar, _lblSolarTitle, lblCity, _selCity, _btnAutoTz,
                lblLat, _txtLat, lblLon, _txtLon, _lblSolarPreview, _lblSolarTzWarning
            });
            Controls.Add(_cardSolar);
            y += _cardSolar.Height + S(10);

            // Card 3: Night Brightness Slider + Smooth Transition + Night Peak Cap Pills
            _cardParams = new SelectableCardPanel(active: false, S(8), neutralCard: true)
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
                PushLivePreviewIfActive();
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
                        PushLivePreviewIfActive();
                    }));
                }
                ShowPillPopup(_selPeakCap, opts);
            };

            _cardParams.Controls.AddRange(new Control[] { lblExp, _lblExpVal, _expSlider, lblTrans, _selTransition, lblCap, _selPeakCap });
            Controls.Add(_cardParams);
            y += _cardParams.Height + S(14);

            // Footer buttons: Live Night Preview toggle on left, Apply + Cancel on right
            _btnPreview = new NightRoundedButton(_previewActive ? Strings.StopPreviewNightButton : Strings.PreviewNightButton, isPrimary: _previewActive, DpiScale, fBtnNormal)
            {
                Size = new Size(S(168), S(32)),
                Location = new Point(pad, y)
            };
            _btnPreview.Click += (_, _) => ToggleLivePreview();

            _btnCancel = new NightRoundedButton(Strings.CancelButton, isPrimary: false, DpiScale, fBtnNormal)
            {
                Size = new Size(S(102), S(32)),
                Location = new Point(_formW - pad - S(102), y)
            };
            _btnCancel.Click += (_, _) => Close();

            _btnApply = new NightRoundedButton(Strings.ApplyButton, isPrimary: true, DpiScale, fBtnPrimary)
            {
                Size = new Size(S(118), S(32)),
                Location = new Point(_btnCancel.Left - S(8) - S(118), y)
            };
            _btnApply.Click += (_, _) => SaveAndClose();

            Controls.Add(_btnPreview);
            Controls.Add(_btnApply);
            Controls.Add(_btnCancel);

            UpdateSolarPreview();
        }
        finally
        {
            ResumeLayout(true);
        }
    }

    private void ReflowVerticalLayout(bool showSolarTzWarning)
    {
        int solarH = showSolarTzWarning ? S(160) : S(140);
        _cardSolar.Height = solarH;
        _lblSolarTzWarning.Visible = showSolarTzWarning;

        int y = _cardSolarBaseY + solarH + S(10);
        _cardParams.Top = y;
        y += _cardParams.Height + S(14);
        _btnPreview.Top = y;
        _btnApply.Top = y;
        _btnCancel.Top = y;
        y += S(46);

        if (ClientSize.Width != _formW || ClientSize.Height != y)
            ClientSize = new Size(_formW, y);

        if (IsHandleCreated)
        {
            var curWa = Screen.FromControl(this).WorkingArea;
            int cx = Math.Clamp(Left, curWa.Left, Math.Max(curWa.Left, curWa.Right - Width));
            int cy = Math.Clamp(Top, curWa.Top, Math.Max(curWa.Top, curWa.Bottom - Height));
            if (cx != Left || cy != Top)
                Location = new Point(cx, cy);
        }
    }

    private static string? MatchCityLabel(double lat, double lon)
    {
        foreach (var c in NightModeCalculator.BuiltInCities)
        {
            if (Math.Abs(c.Latitude - lat) < 0.05 && Math.Abs(c.Longitude - lon) < 0.05)
                return Strings.IsRu ? c.NameRu : c.NameEn;
        }
        return null;
    }

    private void ShowCitiesPopup(Control anchor)
    {
        _activePopup?.Dispose();
        var menu = new ContextMenuStrip();
        DarkHdrMenuRenderer.ApplyToMenu(menu, GlowTheme.Night);
        _glowHost.AttachToDropDown(menu, GlowTheme.Night);

        var regionMenus = new Dictionary<string, ToolStripMenuItem>(StringComparer.Ordinal);
        foreach (var city in NightModeCalculator.BuiltInCities)
        {
            string regKey = city.RegionEn;
            if (!regionMenus.TryGetValue(regKey, out var regItem))
            {
                regItem = new ToolStripMenuItem(Strings.IsRu ? city.RegionRu : city.RegionEn);
                DarkHdrMenuRenderer.StyleDropDown(regItem.DropDown, GlowTheme.Night);
                _glowHost.AttachToDropDown(regItem.DropDown, GlowTheme.Night);
                regionMenus[regKey] = regItem;
                menu.Items.Add(regItem);
            }

            string cityLabel = Strings.IsRu ? city.NameRu : city.NameEn;
            var capturedCity = city;
            var item = new ToolStripMenuItem(cityLabel)
            {
                Checked = string.Equals(_selectedCityLabel, cityLabel, StringComparison.OrdinalIgnoreCase)
            };
            item.Click += (_, _) =>
            {
                _selectedCityLabel = cityLabel;
                _selCity.Text = cityLabel;
                _selCity.Invalidate();
                _latText = capturedCity.Latitude.ToString("0.####", CultureInfo.InvariantCulture);
                _lonText = capturedCity.Longitude.ToString("0.####", CultureInfo.InvariantCulture);
                _txtLat.InnerTextBox.Text = _latText;
                _txtLon.InnerTextBox.Text = _lonText;
                UpdateSolarPreview();
            };
            regItem.DropDownItems.Add(item);
        }

        _activePopup = menu;
        menu.Show(anchor, new Point(0, anchor.Height + 2));
    }

    private void ToggleLivePreview()
    {
        _previewActive = !_previewActive;
        _btnPreview.Text = _previewActive ? Strings.StopPreviewNightButton : Strings.PreviewNightButton;
        _btnPreview.SetPrimary(_previewActive);
        if (_previewActive)
            _onPreviewChanged(_selectedExposurePct / 100f, _selectedPeakCap);
        else
            _onPreviewChanged(null, null);
    }

    private void PushLivePreviewIfActive()
    {
        if (_previewActive)
            _onPreviewChanged(_selectedExposurePct / 100f, _selectedPeakCap);
    }

    private void ClearLivePreview()
    {
        if (_previewActive)
        {
            _previewActive = false;
            _onPreviewChanged(null, null);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        ClearLivePreview();
        base.OnFormClosing(e);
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

            // Offline sanity check: flag > 45 deg mismatch between entered longitude and local OS timezone meridian
            double tzOffsetHours = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now.Date.AddHours(12)).TotalHours;
            double expectedLon = tzOffsetHours * 15.0;
            double lonDiff = Math.Abs(lon - expectedLon);
            if (lonDiff > 180.0) lonDiff = 360.0 - lonDiff;
            bool mismatch = lonDiff > 45.0;
            if (mismatch)
                _lblSolarTzWarning.Text = Strings.SolarTimezoneWarning(tzOffsetHours);
            ReflowVerticalLayout(mismatch);
        }
        else
        {
            _lblSolarPreview.Text = Strings.InvalidCoordsHint;
            _lblSolarPreview.ForeColor = Color.FromArgb(245, 118, 96);
            ReflowVerticalLayout(false);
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

        _previewActive = false;
        _onPreviewChanged(null, null);
        Program.SaveConfig(_config);
        _onApplied();
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ClearLivePreview();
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

        public RoundedTextBoxHost(string initialText, Font font, int radius, float scale)
        {
            _radius = radius;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            int px(float v) => Math.Max(1, (int)MathF.Round(v * scale));
            Padding = new Padding(px(8f), px(5f), px(8f), px(4f));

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
        private bool _isPrimary;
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

        public void SetPrimary(bool primary)
        {
            if (_isPrimary != primary) { _isPrimary = primary; Invalidate(); }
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
