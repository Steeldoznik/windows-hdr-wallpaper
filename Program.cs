using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Win32;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace HdrJxrWallpaper;

internal sealed class AppConfig
{
    public string ImagePath { get; set; } = "";
    public bool AllHdr { get; set; } = true;
    public string MonitorFilter { get; set; } = "";
    public float Exposure { get; set; } = 1.0f;
    // "Off", "Gamma22", "Gamma24" (inverse compensation for Gloam / MHC2 sRGB-to-Gamma2.2/2.4 LUT)
    public string GammaCompensation { get; set; } = "Off";
    // "Auto", "ru", "en"
    public string Language { get; set; } = "Auto";
    // Automatically set a BT.2390 SDR copy on target HDR monitors for taskbar Mica/Acrylic blur
    public bool SyncTaskbarBackdrop { get; set; } = true;
    // Folder slideshow settings (0 = Off)
    public string SlideshowFolder { get; set; } = "";
    public int SlideshowIntervalMinutes { get; set; } = 0;
    public bool SlideshowShuffle { get; set; } = false;
}

internal sealed class MonitorTarget
{
    public string DeviceName = "";
    public string FriendlyName = "";
    public Rectangle Bounds;
    public bool HdrEnabled;
    public uint BitsPerChannel;
    public float SdrWhiteScRgb = 2.5f;   // 1.0 = 80 nits (from DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL)
    public float MaxLuminanceNits = 1000.0f;
}

internal static class Program
{
    private const string AppName = "HdrJxrWallpaper";
    private const string RunRegKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static readonly string AppDataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppName);
    private static readonly string ConfigPath = Path.Combine(AppDataDir, "config.json");
    private static readonly string LogPath = Path.Combine(AppDataDir, "app.log");

    [STAThread]
    private static int Main(string[] args)
    {
        using var mutex = new Mutex(true, @"Local\HdrJxrWallpaper_SingleInstance", out bool createdNew);
        if (!createdNew)
            return 0;

        Directory.CreateDirectory(AppDataDir);
        InitLog();

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        var config = LoadConfig();
        if (ApplyCliOverrides(config, args))
            SaveConfig(config);

        try
        {
            using var context = new TrayWallpaperContext(config);
            Application.Run(context);
            return 0;
        }
        catch (Exception ex)
        {
            Log($"FATAL: {ex}");
            return 1;
        }
    }

    private static AppConfig LoadConfig()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath));
                if (cfg != null) return cfg;
            }
        }
        catch (Exception ex)
        {
            Log($"Config load warning: {ex.Message}");
        }
        return new AppConfig();
    }

    internal static void SaveConfig(AppConfig config)
    {
        try
        {
            var json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(ConfigPath, json);
        }
        catch (Exception ex)
        {
            Log($"Config save warning: {ex.Message}");
        }
    }

    private static bool ApplyCliOverrides(AppConfig config, string[] args)
    {
        bool changed = false;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--monitor" when i + 1 < args.Length:
                    config.MonitorFilter = args[++i];
                    config.AllHdr = false;
                    changed = true;
                    break;
                case "--all-hdr":
                    config.AllHdr = true;
                    changed = true;
                    break;
                case "--exposure" when i + 1 < args.Length:
                    if (float.TryParse(args[++i], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float exp))
                    {
                        config.Exposure = Math.Clamp(exp, 0.05f, 10.0f);
                        changed = true;
                    }
                    break;
                case "--gamma-comp" when i + 1 < args.Length:
                    string g = args[++i].ToLowerInvariant();
                    config.GammaCompensation = g switch
                    {
                        "2.2" or "22" or "gamma22" => "Gamma22",
                        "2.4" or "24" or "gamma24" => "Gamma24",
                        _ => "Off"
                    };
                    changed = true;
                    break;
                default:
                    if (!args[i].StartsWith("--") && File.Exists(args[i]))
                    {
                        config.ImagePath = Path.GetFullPath(args[i]);
                        changed = true;
                    }
                    break;
            }
        }
        return changed;
    }

    internal static bool IsAutostartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegKey, false);
            return key?.GetValue(AppName) is string val && !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    internal static void SetAutostart(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegKey, true);
            if (key == null) return;
            if (enabled)
            {
                string exePath = Environment.ProcessPath ?? Application.ExecutablePath;
                key.SetValue(AppName, $"\"{exePath}\"");
                Log($"Autostart enabled: {exePath}");
            }
            else
            {
                key.DeleteValue(AppName, false);
                Log("Autostart disabled");
            }
        }
        catch (Exception ex)
        {
            Log($"Autostart update error: {ex.Message}");
        }
    }

    private static void InitLog()
    {
        try
        {
            File.WriteAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] HdrJxrWallpaper started{Environment.NewLine}");
        }
        catch { }
    }

    internal static void Log(string msg)
    {
        try
        {
            File.AppendAllText(LogPath, $"[{DateTime.Now:HH:mm:ss.fff}] {msg}{Environment.NewLine}");
        }
        catch { }
    }

    internal static string GetLogPath() => LogPath;
    internal static string GetAppDataDir() => AppDataDir;
}

internal sealed class TrayWallpaperContext : ApplicationContext
{
    private const uint WM_APP_REBUILD = 0x8000 + 1;

    private const string ShaderSource = @"
cbuffer Params : register(b0) {
    float2 uvScale;
    float2 uvOffset;
    float exposure;
    float transferMode;   // 0=LinearScRgb, 1=sRGB, 2=PQ, 3=HLG, 4=UltraHDR
    float primariesMode;  // 0=BT.709, 1=BT.2020, 2=DisplayP3
    float sdrWhiteScRgb;  // e.g. 6.0 for 480 nits (1.0 = 80 nits)
    float gammaComp;      // 0=Off, 2.2=Gloam Gamma22 inverse, 2.4=Gloam Gamma24 inverse
    float gmMin;
    float gmMax;
    float gmGamma;
    float gmOffsetSdr;
    float gmOffsetHdr;
    float gmWeight;
    float ultraHdrBaseScRgb;
};

struct VSOut {
    float4 pos : SV_Position;
    float2 uv  : TEXCOORD0;
};

VSOut VSMain(uint vid : SV_VertexID) {
    VSOut o;
    float2 p = float2((vid << 1) & 2, vid & 2);
    o.pos = float4(p * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    o.uv = p * uvScale + uvOffset;
    return o;
}

Texture2D<float4> srcTex  : register(t0);
Texture2D<float4> gainTex : register(t1);
SamplerState linSamp      : register(s0);

float3 SrgbToLinear(float3 s) {
    float3 lo = s / 12.92;
    float3 hi = pow(max((s + 0.055) / 1.055, 0.0), 2.4);
    return lerp(hi, lo, step(s, 0.04045));
}

float SrgbToLinearScalar(float s) {
    return (s <= 0.04045) ? (s / 12.92) : pow(max((s + 0.055) / 1.055, 0.0), 2.4);
}

// ST.2084 PQ EOTF -> linear scRGB (1.0 = 80 nits, 125.0 = 10000 nits)
float3 PqToScRgb(float3 pq) {
    const float m1 = 0.1593017578125;
    const float m2 = 78.84375;
    const float c1 = 0.8359375;
    const float c2 = 18.8515625;
    const float c3 = 18.6875;
    float3 p = pow(max(pq, 0.0), 1.0 / m2);
    float3 num = max(p - c1, 0.0);
    float3 den = max(c2 - c3 * p, 1e-6);
    float3 linear01 = pow(num / den, 1.0 / m1);
    return linear01 * 125.0; // 10000 / 80
}

// ITU-R BT.2100 HLG inverse OETF + OOTF (1000-nit reference, gamma=1.2) -> linear scRGB
float3 HlgToScRgb(float3 hlg, float pMode) {
    const float a = 0.17883277;
    const float b = 0.28466892;
    const float c = 0.55991073;
    float3 lo = (hlg * hlg) / 3.0;
    float3 hi = (exp((hlg - c) / a) + b) / 12.0;
    float3 scene = lerp(hi, lo, step(hlg, 0.5));

    float3 lumaCoeff = (pMode > 0.5 && pMode < 1.5)
        ? float3(0.2627, 0.6780, 0.0593)   // BT.2020
        : float3(0.2126, 0.7152, 0.0722);  // BT.709 / P3
    float Ys = max(dot(scene, lumaCoeff), 1e-6);
    float ootf = pow(Ys, 0.2); // gamma - 1 = 1.2 - 1.0
    return scene * ootf * 12.5; // 1000 / 80
}

static const float3x3 BT2020_TO_BT709 = float3x3(
     1.6604910, -0.5876411, -0.0728499,
    -0.1245505,  1.1328999, -0.0083494,
    -0.0181508, -0.1005789,  1.1187297
);

static const float3x3 P3_TO_BT709 = float3x3(
     1.2249401, -0.2249401,  0.0000000,
    -0.0420569,  1.0420569,  0.0000000,
    -0.0196376, -0.0786361,  1.0982737
);

static const float3x3 BT709_TO_BT2020 = float3x3(
     0.6274039,  0.3292830,  0.0433131,
     0.0690973,  0.9195404,  0.0113623,
     0.0163914,  0.0880133,  0.8955953
);

float InverseGloamChannel(float v, float sdrW, float g) {
    if (v <= 0.0 || v >= sdrW) return v;
    float y = v / sdrW;
    float x = SrgbToLinearScalar(pow(y, 1.0 / g));
    return x * sdrW;
}

float4 PSMain(VSOut i) : SV_Target {
    float3 raw = srcTex.Sample(linSamp, i.uv).rgb;
    float3 c;

    if (transferMode < 0.5) {
        // 0: Linear scRGB (JXR / HDR / Float TIFF)
        c = raw;
    } else if (transferMode < 1.5) {
        // 1: sRGB SDR -> scale by monitor SDR white level so it matches Windows desktop
        c = SrgbToLinear(saturate(raw)) * sdrWhiteScRgb;
    } else if (transferMode < 2.5) {
        // 2: PQ ST.2084
        c = PqToScRgb(saturate(raw));
    } else if (transferMode < 3.5) {
        // 3: HLG
        c = HlgToScRgb(saturate(raw), primariesMode);
    } else {
        // 4: Ultra HDR Gain Map (ISO 21496-1 / Google hdrgm)
        float3 sdrLin = SrgbToLinear(saturate(raw));
        float3 gVal = saturate(gainTex.Sample(linSamp, i.uv).rgb);
        float3 logBoost = lerp(gmMin, gmMax, pow(max(gVal, 0.0), 1.0 / max(gmGamma, 0.01)));
        float3 hdrLin = (sdrLin + gmOffsetSdr) * exp2(logBoost * gmWeight) - gmOffsetHdr;
        c = max(hdrLin, 0.0) * ultraHdrBaseScRgb;
    }

    // Convert source primaries -> linear scRGB (BT.709 primaries)
    if (primariesMode > 0.5 && primariesMode < 1.5) {
        c = mul(BT2020_TO_BT709, c);
    } else if (primariesMode >= 1.5) {
        c = mul(P3_TO_BT709, c);
    }

    c *= exposure;

    // Exact inverse compensation for Gloam / MHC2 sRGB->Gamma2.2/2.4 hardware LUT in BT.2020 space
    if (gammaComp > 1.0 && sdrWhiteScRgb > 0.01) {
        float3 c2020 = mul(BT709_TO_BT2020, c);
        c2020.r = InverseGloamChannel(c2020.r, sdrWhiteScRgb, gammaComp);
        c2020.g = InverseGloamChannel(c2020.g, sdrWhiteScRgb, gammaComp);
        c2020.b = InverseGloamChannel(c2020.b, sdrWhiteScRgb, gammaComp);
        c = mul(BT2020_TO_BT709, c2020);
    }

    return float4(c, 1.0);
}
";

    [StructLayout(LayoutKind.Sequential)]
    private struct ShaderParams
    {
        public float UvScaleX, UvScaleY;
        public float UvOffsetX, UvOffsetY;
        public float Exposure;
        public float TransferMode;
        public float PrimariesMode;
        public float SdrWhiteScRgb;
        public float GammaComp;
        public float GmMin;
        public float GmMax;
        public float GmGamma;
        public float GmOffsetSdr;
        public float GmOffsetHdr;
        public float GmWeight;
        public float UltraHdrBaseScRgb;
    }

    private sealed class HdrSurface : IDisposable
    {
        public IntPtr Hwnd;
        public MonitorTarget Monitor;
        public IDXGISwapChain3 SwapChain = null!;
        public ID3D11RenderTargetView Rtv = null!;
        public IDCompositionTarget DcompTarget = null!;
        public IDCompositionVisual DcompVisual = null!;

        public HdrSurface(MonitorTarget mon) => Monitor = mon;

        public void Dispose()
        {
            DcompVisual?.Dispose();
            DcompTarget?.Dispose();
            Rtv?.Dispose();
            SwapChain?.Dispose();
            if (Hwnd != IntPtr.Zero)
            {
                Native.DestroyWindow(Hwnd);
                Hwnd = IntPtr.Zero;
            }
        }
    }

    private sealed class EventWatcherWindow : NativeWindow
    {
        private readonly uint _wmTaskbarCreated;
        private readonly Action _onRebuild;

        public EventWatcherWindow(Action onRebuild)
        {
            _onRebuild = onRebuild;
            _wmTaskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");
            CreateHandle(new CreateParams { Caption = "HdrJxrWallpaperEventWatcher" });
        }

        public void PostRebuild()
        {
            if (Handle != IntPtr.Zero)
                Native.PostMessage(Handle, WM_APP_REBUILD, IntPtr.Zero, IntPtr.Zero);
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_DISPLAYCHANGE = 0x007E;
            if (m.Msg == WM_DISPLAYCHANGE
                || m.Msg == (int)WM_APP_REBUILD
                || (m.Msg == (int)_wmTaskbarCreated && _wmTaskbarCreated != 0))
            {
                _onRebuild();
            }
            base.WndProc(ref m);
        }
    }

    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jxr", ".wdp", ".hdp", ".png", ".avif", ".heic", ".heif", ".hif", ".jxl", ".hdr", ".jpg", ".jpeg", ".tif", ".tiff"
    };

    private readonly AppConfig _config;
    private readonly NotifyIcon _trayIcon;
    private readonly Icon _iconHandle;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _chooseFileItem;
    private readonly ToolStripMenuItem _chooseFolderItem;
    private readonly ToolStripMenuItem _slideshowMenu;
    private readonly ToolStripMenuItem _brightnessMenu;
    private readonly HdrBrightnessSliderControl _brightnessSlider;
    private readonly ToolStripMenuItem _resetBrightnessItem;
    private readonly ToolStripMenuItem _monitorMenu;
    private readonly ToolStripMenuItem _gammaMenu;
    private readonly ToolStripMenuItem _languageMenu;
    private readonly ToolStripMenuItem _syncBackdropItem;
    private readonly ToolStripMenuItem _reattachItem;
    private readonly ToolStripMenuItem _autostartItem;
    private readonly ToolStripMenuItem _openLogItem;
    private readonly ToolStripMenuItem _exitItem;
    private readonly EventWatcherWindow _eventWatcher;
    private readonly System.Windows.Forms.Timer _rebuildTimer;
    private readonly System.Windows.Forms.Timer _watchdogTimer;
    private readonly System.Windows.Forms.Timer _slideshowTimer;
    private readonly Random _rng = new();
    private bool _backdropToggle;

    private readonly Native.WndProcDelegate _wndProcDelegate;
    private readonly string _wndClassName = "HdrJxrWallpaperSurfaceClass";

    private ID3D11Device? _d3dDevice;
    private ID3D11DeviceContext? _d3dContext;
    private IDXGIFactory4? _dxgiFactory;
    private IDCompositionDevice? _dcompDevice;
    private ID3D11VertexShader? _vs;
    private ID3D11PixelShader? _ps;
    private ID3D11SamplerState? _sampler;
    private ID3D11Buffer? _cb;
    private LoadedHdrImage? _loadedImage;

    private readonly List<HdrSurface> _surfaces = new();

    public TrayWallpaperContext(AppConfig config)
    {
        _config = config;
        Strings.CurrentOverride = string.IsNullOrWhiteSpace(_config.Language) ? "Auto" : _config.Language;

        _wndProcDelegate = SurfaceWndProc;
        var wc = new Native.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<Native.WNDCLASSEX>(),
            lpfnWndProc = _wndProcDelegate,
            hInstance = Native.GetModuleHandle(null),
            lpszClassName = _wndClassName
        };
        Native.RegisterClassEx(ref wc);

        _rebuildTimer = new System.Windows.Forms.Timer { Interval = 800 };
        _rebuildTimer.Tick += (_, _) =>
        {
            _rebuildTimer.Stop();
            Program.Log("Debounced rebuild triggered (display/power/shell event)");
            RebuildSurfaces();
        };

        _eventWatcher = new EventWatcherWindow(ScheduleRebuildOnUiThread);
        SystemEvents.DisplaySettingsChanged += OnSystemEvent;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        // Lightweight 15s WorkerW health watchdog (0% CPU: 3 handle checks only, heals if Explorer/sleep detached WorkerW)
        _watchdogTimer = new System.Windows.Forms.Timer { Interval = 15000 };
        _watchdogTimer.Tick += (_, _) => CheckWorkerWHealth();
        _watchdogTimer.Start();

        _slideshowTimer = new System.Windows.Forms.Timer();
        _slideshowTimer.Tick += (_, _) => AdvanceSlideshow();

        _iconHandle = LoadAppIcon();
        _statusItem = new ToolStripMenuItem(Strings.StatusInit) { Enabled = false };
        _monitorMenu = new ToolStripMenuItem(Strings.MonitorMenu);
        _gammaMenu = new ToolStripMenuItem(Strings.GammaMenu);
        _languageMenu = new ToolStripMenuItem(Strings.LanguageMenu);
        _slideshowMenu = new ToolStripMenuItem(Strings.SlideshowMenu);
        _brightnessMenu = new ToolStripMenuItem(Strings.BrightnessMenu);

        DarkHdrMenuRenderer.StyleDropDown(_monitorMenu.DropDown);
        DarkHdrMenuRenderer.StyleDropDown(_gammaMenu.DropDown, gloamRedTheme: true);
        DarkHdrMenuRenderer.StyleDropDown(_languageMenu.DropDown);
        DarkHdrMenuRenderer.StyleDropDown(_slideshowMenu.DropDown);
        DarkHdrMenuRenderer.StyleDropDown(_brightnessMenu.DropDown);

        _brightnessSlider = new HdrBrightnessSliderControl(
            _config.Exposure,
            onLiveChange: exp =>
            {
                _config.Exposure = exp;
                RerenderAllSurfacesInPlace();
            },
            onCommit: exp =>
            {
                _config.Exposure = exp;
                Program.SaveConfig(_config);
                SyncSdrBackdropIfEnabled();
            });
        var sliderHost = new ToolStripControlHost(_brightnessSlider)
        {
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            AutoSize = false,
            Size = _brightnessSlider.Size
        };
        _resetBrightnessItem = new ToolStripMenuItem(Strings.ResetBrightness);
        _resetBrightnessItem.Click += (_, _) =>
        {
            _config.Exposure = 1.0f;
            _brightnessSlider.ExposureValue = 1.0f;
            Program.SaveConfig(_config);
            RerenderAllSurfacesInPlace();
            SyncSdrBackdropIfEnabled();
        };
        _brightnessMenu.DropDownItems.Add(sliderHost);
        _brightnessMenu.DropDownItems.Add(new ToolStripSeparator());
        _brightnessMenu.DropDownItems.Add(_resetBrightnessItem);

        _syncBackdropItem = new ToolStripMenuItem(Strings.SyncBackdrop)
        {
            Checked = _config.SyncTaskbarBackdrop
        };
        _syncBackdropItem.Click += (_, _) =>
        {
            _config.SyncTaskbarBackdrop = !_config.SyncTaskbarBackdrop;
            _syncBackdropItem.Checked = _config.SyncTaskbarBackdrop;
            Program.SaveConfig(_config);
            if (_config.SyncTaskbarBackdrop)
                SyncSdrBackdropIfEnabled();
        };

        _autostartItem = new ToolStripMenuItem(Strings.Autostart)
        {
            Checked = Program.IsAutostartEnabled()
        };
        _autostartItem.Click += (_, _) =>
        {
            bool next = !_autostartItem.Checked;
            Program.SetAutostart(next);
            _autostartItem.Checked = Program.IsAutostartEnabled();
        };

        _chooseFileItem = new ToolStripMenuItem(Strings.ChooseFile);
        _chooseFileItem.Click += (_, _) => ChooseNewImage();

        _chooseFolderItem = new ToolStripMenuItem(Strings.ChooseFolder);
        _chooseFolderItem.Click += (_, _) => ChooseSlideshowFolder();

        _reattachItem = new ToolStripMenuItem(Strings.Reattach);
        _reattachItem.Click += (_, _) => RebuildSurfaces(syncBackdrop: true);

        _openLogItem = new ToolStripMenuItem(Strings.OpenLog);
        _openLogItem.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo("notepad.exe", Program.GetLogPath()) { UseShellExecute = true }); }
            catch { }
        };

        _exitItem = new ToolStripMenuItem(Strings.Exit);
        _exitItem.Click += (_, _) => ExitThread();

        var menu = new ContextMenuStrip();
        DarkHdrMenuRenderer.ApplyToMenu(menu);
        menu.Opening += (_, _) => RefreshMenuState();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_chooseFileItem);
        menu.Items.Add(_chooseFolderItem);
        menu.Items.Add(_slideshowMenu);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_brightnessMenu);
        menu.Items.Add(_monitorMenu);
        menu.Items.Add(_gammaMenu);
        menu.Items.Add(_languageMenu);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_syncBackdropItem);
        menu.Items.Add(_reattachItem);
        menu.Items.Add(_autostartItem);
        menu.Items.Add(_openLogItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_exitItem);

        _trayIcon = new NotifyIcon
        {
            Icon = _iconHandle,
            Text = "HDR Wallpaper",
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => ChooseNewImage();

        InitializeGraphics();
        UpdateSlideshowTimer();

        if (!string.IsNullOrWhiteSpace(_config.ImagePath) && File.Exists(_config.ImagePath))
        {
            TryLoadImage(_config.ImagePath, interactive: false);
            RebuildSurfaces(syncBackdrop: true);
        }
        else if (!string.IsNullOrWhiteSpace(_config.SlideshowFolder) && Directory.Exists(_config.SlideshowFolder))
        {
            AdvanceSlideshow();
        }
        else
        {
            UpdateStatusText(Strings.NoFileSelected);
            var firstRunTimer = new System.Windows.Forms.Timer { Interval = 150 };
            firstRunTimer.Tick += (_, _) =>
            {
                firstRunTimer.Stop();
                firstRunTimer.Dispose();
                ChooseNewImage();
                if (_loadedImage == null)
                    _trayIcon.ShowBalloonTip(4000, "HDR Wallpaper", Strings.FirstRunBalloon, ToolTipIcon.Info);
            };
            firstRunTimer.Start();
        }

        TrimMemory();
    }

    private void OnSystemEvent(object? sender, EventArgs e) => _eventWatcher.PostRebuild();

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
            _eventWatcher.PostRebuild();
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionUnlock || e.Reason == SessionSwitchReason.ConsoleConnect)
            _eventWatcher.PostRebuild();
    }

    private void CheckWorkerWHealth()
    {
        if (_loadedImage == null || _surfaces.Count == 0) return;
        IntPtr workerW = FindExistingWorkerW();
        if (workerW == IntPtr.Zero)
        {
            Program.Log("Watchdog: WorkerW missing, rebuilding...");
            RebuildSurfaces(syncBackdrop: false);
            return;
        }
        foreach (var s in _surfaces)
        {
            if (s.Hwnd == IntPtr.Zero
                || !Native.IsWindow(s.Hwnd)
                || !Native.IsWindowVisible(s.Hwnd)
                || Native.GetParent(s.Hwnd) != workerW)
            {
                Program.Log($"Watchdog: surface on {s.Monitor.FriendlyName} drifted/detached, healing...");
                RebuildSurfaces(syncBackdrop: false);
                return;
            }
        }
    }

    private void ScheduleRebuildOnUiThread()
    {
        _rebuildTimer.Stop();
        _rebuildTimer.Start();
    }

    private void DisposeGraphics()
    {
        foreach (var s in _surfaces) s.Dispose();
        _surfaces.Clear();

        _loadedImage?.Dispose(); _loadedImage = null;
        _cb?.Dispose(); _cb = null;
        _sampler?.Dispose(); _sampler = null;
        _ps?.Dispose(); _ps = null;
        _vs?.Dispose(); _vs = null;
        _dcompDevice?.Dispose(); _dcompDevice = null;
        _dxgiFactory?.Dispose(); _dxgiFactory = null;
        _d3dContext?.Dispose(); _d3dContext = null;
        _d3dDevice?.Dispose(); _d3dDevice = null;
    }

    private void InitializeGraphics()
    {
        DisposeGraphics();

        D3D11.D3D11CreateDevice(
            null,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport,
            new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 },
            out _d3dDevice,
            out _d3dContext).CheckError();

        using var dxgiDevice = _d3dDevice.QueryInterface<IDXGIDevice>();
        using var adapter = dxgiDevice.GetAdapter();
        _dxgiFactory = adapter.GetParent<IDXGIFactory4>();
        Program.Log($"D3D11 Adapter: {adapter.Description.Description}");

        DComp.DCompositionCreateDevice(dxgiDevice, out _dcompDevice).CheckError();

        Compiler.Compile(ShaderSource, "VSMain", "shader.hlsl", "vs_5_0", out var vsBlob, out var errBlob).CheckError();
        errBlob?.Dispose();
        Compiler.Compile(ShaderSource, "PSMain", "shader.hlsl", "ps_5_0", out var psBlob, out errBlob).CheckError();
        errBlob?.Dispose();

        _vs = _d3dDevice.CreateVertexShader(vsBlob.AsSpan());
        _ps = _d3dDevice.CreatePixelShader(psBlob.AsSpan());
        vsBlob.Dispose();
        psBlob.Dispose();

        _sampler = _d3dDevice.CreateSamplerState(new SamplerDescription(
            Filter.MinMagMipLinear,
            TextureAddressMode.Clamp,
            TextureAddressMode.Clamp,
            TextureAddressMode.Clamp));

        _cb = _d3dDevice.CreateBuffer(new BufferDescription(
            (uint)Marshal.SizeOf<ShaderParams>(),
            BindFlags.ConstantBuffer,
            ResourceUsage.Dynamic,
            CpuAccessFlags.Write));
    }

    private bool TryLoadImage(string path, bool interactive)
    {
        try
        {
            var img = HdrImageLoader.Load(_d3dDevice!, path);
            _loadedImage?.Dispose();
            _loadedImage = img;
            Program.Log($"Loaded: {img.Description}");
            return true;
        }
        catch (Exception ex)
        {
            Program.Log($"Failed to load image '{path}': {ex.Message}");
            if (interactive)
            {
                MessageBox.Show($"{Strings.LoadErrorPrefix}\n{ex.Message}",
                    "HDR Wallpaper", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return false;
        }
    }

    private float GetGammaCompValue()
    {
        return _config.GammaCompensation switch
        {
            "Gamma22" => 2.2f,
            "Gamma24" => 2.4f,
            _ => 0.0f
        };
    }

    private void RerenderAllSurfacesInPlace()
    {
        if (_loadedImage == null || _dcompDevice == null || _surfaces.Count == 0)
            return;

        // Refresh live SDR white levels in case user moved the Windows SDR brightness slider
        var freshMonitors = QueryMonitors();
        foreach (var s in _surfaces)
        {
            var m = freshMonitors.FirstOrDefault(x => x.DeviceName.Equals(s.Monitor.DeviceName, StringComparison.OrdinalIgnoreCase));
            if (m != null)
            {
                s.Monitor.SdrWhiteScRgb = m.SdrWhiteScRgb;
                s.Monitor.MaxLuminanceNits = m.MaxLuminanceNits;
            }
            RenderSurface(s);
        }
        _dcompDevice.Commit();
        Program.Log($"Re-rendered in place (GammaComp={_config.GammaCompensation})");
        UpdateActiveStatus();
    }

    private void SyncSdrBackdropIfEnabled()
    {
        if (!_config.SyncTaskbarBackdrop || _loadedImage == null || _d3dDevice == null || _d3dContext == null || _sampler == null || _surfaces.Count == 0)
            return;

        try
        {
            _backdropToggle = !_backdropToggle;
            string pngPath = Path.Combine(Program.GetAppDataDir(), _backdropToggle ? "backdrop_sdr_a.png" : "backdrop_sdr_b.png");
            var mons = _surfaces.Select(s => s.Monitor).ToList();
            SdrBackdropSync.SyncForMonitors(_d3dDevice, _d3dContext, _sampler, _loadedImage, _config.Exposure, mons, pngPath);
        }
        catch (Exception ex)
        {
            Program.Log($"SDR backdrop sync warning: {ex.Message}");
        }
    }

    private void RebuildSurfaces(bool allowDeviceResetRetry = true, bool syncBackdrop = false)
    {
        foreach (var s in _surfaces) s.Dispose();
        _surfaces.Clear();

        if (_d3dDevice == null || _d3dDevice.DeviceRemovedReason.Failure)
        {
            Program.Log("D3D11 device lost detected, recreating device...");
            InitializeGraphics();
            if (!string.IsNullOrWhiteSpace(_config.ImagePath))
                TryLoadImage(_config.ImagePath, interactive: false);
        }

        if (_loadedImage == null || _d3dDevice == null || _d3dContext == null || _dxgiFactory == null || _dcompDevice == null)
        {
            UpdateStatusText(Strings.NoFileSelected);
            return;
        }

        var monitors = QueryMonitors();
        var targets = _config.AllHdr
            ? monitors.Where(m => m.HdrEnabled).ToList()
            : monitors.Where(m => !string.IsNullOrWhiteSpace(_config.MonitorFilter)
                               && (m.FriendlyName.Contains(_config.MonitorFilter, StringComparison.OrdinalIgnoreCase)
                                || m.DeviceName.Contains(_config.MonitorFilter, StringComparison.OrdinalIgnoreCase))).ToList();

        if (targets.Count == 0)
        {
            Program.Log($"No matching monitor for filter '{_config.MonitorFilter}' (AllHdr={_config.AllHdr})");
            UpdateStatusText(Strings.WaitingHdrMonitor);
            return;
        }

        IntPtr workerW = FindOrSpawnWorkerW();
        if (workerW == IntPtr.Zero)
        {
            Program.Log("WorkerW not found");
            UpdateStatusText(Strings.WorkerWError);
            return;
        }

        bool deviceLost = false;
        foreach (var mon in targets)
        {
            try
            {
                var surf = CreateSurface(workerW, mon);
                RenderSurface(surf);
                _surfaces.Add(surf);
            }
            catch (Exception ex)
            {
                Program.Log($"Failed to create/render surface on {mon.FriendlyName}: {ex.Message}");
                if (_d3dDevice.DeviceRemovedReason.Failure)
                {
                    deviceLost = true;
                    break;
                }
            }
        }

        if (deviceLost && allowDeviceResetRetry)
        {
            Program.Log("Retrying after GPU device reset...");
            InitializeGraphics();
            if (!string.IsNullOrWhiteSpace(_config.ImagePath))
                TryLoadImage(_config.ImagePath, interactive: false);
            RebuildSurfaces(allowDeviceResetRetry: false, syncBackdrop: syncBackdrop);
            return;
        }

        var commitRes = _dcompDevice.Commit();
        if (commitRes.Failure)
            Program.Log($"DComp Commit failed: 0x{commitRes.Code:X}");

        if (syncBackdrop)
            SyncSdrBackdropIfEnabled();

        UpdateActiveStatus();
        TrimMemory();
    }

    private void UpdateActiveStatus()
    {
        string activeNames = _surfaces.Count > 0
            ? string.Join(" + ", _surfaces.Select(s => s.Monitor.FriendlyName))
            : Strings.NoActiveScreens;
        string gTag = _config.GammaCompensation != "Off" ? $" [{_config.GammaCompensation}]" : "";
        UpdateStatusText($"{activeNames}{gTag} - {Path.GetFileName(_config.ImagePath)}");
    }

    private HdrSurface CreateSurface(IntPtr workerW, MonitorTarget mon)
    {
        var surf = new HdrSurface(mon);

        uint exStyle = Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW | Native.WS_EX_TRANSPARENT | Native.WS_EX_NOREDIRECTIONBITMAP;
        surf.Hwnd = Native.CreateWindowEx(
            exStyle,
            _wndClassName,
            $"HdrJxrWallpaper - {mon.FriendlyName}",
            Native.WS_POPUP | Native.WS_VISIBLE,
            mon.Bounds.X, mon.Bounds.Y, mon.Bounds.Width, mon.Bounds.Height,
            IntPtr.Zero, IntPtr.Zero, Native.GetModuleHandle(null), IntPtr.Zero);

        if (surf.Hwnd == IntPtr.Zero)
            throw new InvalidOperationException($"CreateWindowEx failed: {Marshal.GetLastWin32Error()}");

        var scDesc = new SwapChainDescription1
        {
            Width = (uint)mon.Bounds.Width,
            Height = (uint)mon.Bounds.Height,
            Format = Format.R16G16B16A16_Float,
            Stereo = false,
            SampleDescription = new SampleDescription(1, 0),
            BufferUsage = Usage.RenderTargetOutput,
            BufferCount = 2,
            Scaling = Scaling.Stretch,
            SwapEffect = SwapEffect.FlipSequential,
            AlphaMode = AlphaMode.Premultiplied,
            Flags = SwapChainFlags.None
        };

        using var sc1 = _dxgiFactory!.CreateSwapChainForComposition(_d3dDevice!, scDesc);
        surf.SwapChain = sc1.QueryInterface<IDXGISwapChain3>();

        var support = surf.SwapChain.CheckColorSpaceSupport(ColorSpaceType.RgbFullG10NoneP709);
        surf.SwapChain.SetColorSpace1(ColorSpaceType.RgbFullG10NoneP709);

        _dcompDevice!.CreateTargetForHwnd(surf.Hwnd, true, out var target).CheckError();
        _dcompDevice.CreateVisual(out var visual).CheckError();
        visual.SetContent(surf.SwapChain).CheckError();
        target.SetRoot(visual).CheckError();
        surf.DcompTarget = target;
        surf.DcompVisual = visual;

        IntPtr style = Native.GetWindowLongPtr(surf.Hwnd, Native.GWL_STYLE);
        long newStyle = (style.ToInt64() & ~Native.WS_POPUP) | Native.WS_CHILD | Native.WS_VISIBLE;
        Native.SetWindowLongPtr(surf.Hwnd, Native.GWL_STYLE, new IntPtr(newStyle));
        Native.SetParent(surf.Hwnd, workerW);

        var pt = new Native.POINT { X = mon.Bounds.X, Y = mon.Bounds.Y };
        Native.ScreenToClient(workerW, ref pt);
        Native.SetWindowPos(surf.Hwnd, IntPtr.Zero, pt.X, pt.Y, mon.Bounds.Width, mon.Bounds.Height,
            Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW | Native.SWP_FRAMECHANGED);

        using var backBuffer = surf.SwapChain.GetBuffer<ID3D11Texture2D>(0);
        surf.Rtv = _d3dDevice!.CreateRenderTargetView(backBuffer);

        Program.Log($"Surface ready: {mon.FriendlyName} {mon.Bounds.Width}x{mon.Bounds.Height} SDRWhite={mon.SdrWhiteScRgb * 80f:F0}nits Peak={mon.MaxLuminanceNits:F0}nits GammaComp={_config.GammaCompensation} | ColorSpace=G10_P709 ({support})");
        return surf;
    }

    private void RenderSurface(HdrSurface surf)
    {
        var img = _loadedImage!;
        float dstW = surf.Monitor.Bounds.Width;
        float dstH = surf.Monitor.Bounds.Height;
        float imgAspect = (float)img.Width / img.Height;
        float dstAspect = dstW / dstH;

        float scaleX = 1.0f, scaleY = 1.0f;
        if (imgAspect > dstAspect)
            scaleX = dstAspect / imgAspect;
        else
            scaleY = imgAspect / dstAspect;

        float gmMin = 0f, gmMax = 1f, gmGamma = 1f, gmOffSdr = 1f / 64f, gmOffHdr = 1f / 64f, gmWeight = 1f;
        // ITU-R BT.2408 HDR diffuse white reference = 203 nits (2.5375 scRGB), capped so high Windows SDR sliders (e.g. 480 nits) don't overexpose Ultra HDR photos
        float ultraHdrBaseScRgb = Math.Min(surf.Monitor.SdrWhiteScRgb, 203.0f / 80.0f);
        if (img.Transfer == TransferFunction.UltraHdrGainMap && img.GainMapParams != null)
        {
            var g = img.GainMapParams;
            gmMin = g.GainMapMin;
            gmMax = g.GainMapMax;
            gmGamma = g.Gamma;
            gmOffSdr = g.OffsetSdr;
            gmOffHdr = g.OffsetHdr;
            float baseNits = Math.Max(80.0f, ultraHdrBaseScRgb * 80.0f);
            float peakNits = Math.Max(baseNits * 1.25f, surf.Monitor.MaxLuminanceNits);
            float displayHeadroomStops = MathF.Log2(peakNits / baseNits);
            float denom = Math.Max(1e-4f, g.HdrCapacityMax - g.HdrCapacityMin);
            gmWeight = Math.Clamp((displayHeadroomStops - g.HdrCapacityMin) / denom, 0.0f, 1.0f);
        }

        var p = new ShaderParams
        {
            UvScaleX = scaleX,
            UvScaleY = scaleY,
            UvOffsetX = (1.0f - scaleX) * 0.5f,
            UvOffsetY = (1.0f - scaleY) * 0.5f,
            Exposure = _config.Exposure,
            TransferMode = (float)(int)img.Transfer,
            PrimariesMode = (float)(int)img.Primaries,
            SdrWhiteScRgb = surf.Monitor.SdrWhiteScRgb,
            GammaComp = GetGammaCompValue(),
            GmMin = gmMin,
            GmMax = gmMax,
            GmGamma = gmGamma,
            GmOffsetSdr = gmOffSdr,
            GmOffsetHdr = gmOffHdr,
            GmWeight = gmWeight,
            UltraHdrBaseScRgb = ultraHdrBaseScRgb
        };

        var ctx = _d3dContext!;
        var mapped = ctx.Map(_cb!, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        Marshal.StructureToPtr(p, mapped.DataPointer, false);
        ctx.Unmap(_cb!, 0);

        ctx.OMSetRenderTargets(surf.Rtv);
        ctx.RSSetViewport(new Viewport(0, 0, dstW, dstH, 0.0f, 1.0f));
        ctx.ClearRenderTargetView(surf.Rtv, new Color4(0, 0, 0, 1));
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.IASetInputLayout(null);
        ctx.VSSetShader(_vs!);
        ctx.VSSetConstantBuffer(0, _cb!);
        ctx.PSSetShader(_ps!);
        ctx.PSSetConstantBuffer(0, _cb!);
        ctx.PSSetShaderResource(0, img.MainSrv);
        ctx.PSSetShaderResource(1, img.GainMapSrv ?? img.MainSrv);
        ctx.PSSetSampler(0, _sampler!);
        ctx.Draw(3, 0);

        surf.SwapChain.Present(0, PresentFlags.None).CheckError();
    }

    private void ChooseNewImage()
    {
        using var dlg = new OpenFileDialog
        {
            Title = Strings.DialogTitle,
            Filter = Strings.DialogFilter,
            InitialDirectory = !string.IsNullOrWhiteSpace(_config.ImagePath) && File.Exists(_config.ImagePath)
                ? Path.GetDirectoryName(_config.ImagePath)
                : Environment.GetFolderPath(Environment.SpecialFolder.Desktop)
        };
        if (dlg.ShowDialog() == DialogResult.OK && File.Exists(dlg.FileName))
        {
            if (TryLoadImage(dlg.FileName, interactive: true))
            {
                _config.ImagePath = dlg.FileName;
                Program.SaveConfig(_config);
                RebuildSurfaces(syncBackdrop: true);
            }
        }
    }

    private List<string> GetSlideshowImages()
    {
        if (string.IsNullOrWhiteSpace(_config.SlideshowFolder) || !Directory.Exists(_config.SlideshowFolder))
            return new List<string>();

        try
        {
            return Directory.EnumerateFiles(_config.SlideshowFolder)
                .Where(f => SupportedExtensions.Contains(Path.GetExtension(f)))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch
        {
            return new List<string>();
        }
    }

    private void ChooseSlideshowFolder()
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = Strings.FolderDialogTitle,
            UseDescriptionForTitle = true,
            InitialDirectory = !string.IsNullOrWhiteSpace(_config.SlideshowFolder) && Directory.Exists(_config.SlideshowFolder)
                ? _config.SlideshowFolder
                : Environment.GetFolderPath(Environment.SpecialFolder.Desktop)
        };
        if (dlg.ShowDialog() == DialogResult.OK && Directory.Exists(dlg.SelectedPath))
        {
            _config.SlideshowFolder = dlg.SelectedPath;
            var imgs = GetSlideshowImages();
            if (imgs.Count == 0)
            {
                MessageBox.Show(Strings.NoImagesInFolder, "HDR Wallpaper", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (_config.SlideshowIntervalMinutes <= 0)
                _config.SlideshowIntervalMinutes = 15;
            Program.SaveConfig(_config);
            UpdateSlideshowTimer();
            AdvanceSlideshow();
        }
    }

    private void UpdateSlideshowTimer()
    {
        _slideshowTimer.Stop();
        if (_config.SlideshowIntervalMinutes > 0 && !string.IsNullOrWhiteSpace(_config.SlideshowFolder))
        {
            _slideshowTimer.Interval = Math.Max(1, _config.SlideshowIntervalMinutes) * 60 * 1000;
            _slideshowTimer.Start();
        }
    }

    private void AdvanceSlideshow()
    {
        var imgs = GetSlideshowImages();
        if (imgs.Count == 0) return;

        int curIdx = imgs.FindIndex(f => f.Equals(_config.ImagePath, StringComparison.OrdinalIgnoreCase));
        for (int attempt = 0; attempt < imgs.Count; attempt++)
        {
            int nextIdx;
            if (_config.SlideshowShuffle && imgs.Count > 1)
            {
                do { nextIdx = _rng.Next(imgs.Count); } while (nextIdx == curIdx);
            }
            else
            {
                nextIdx = (curIdx + 1 + attempt) % imgs.Count;
            }

            string candidate = imgs[nextIdx];
            if (TryLoadImage(candidate, interactive: false))
            {
                _config.ImagePath = candidate;
                Program.SaveConfig(_config);
                RebuildSurfaces(syncBackdrop: true);
                return;
            }
            curIdx = nextIdx;
        }
    }

    private void ApplyLocalizedMenuLabels()
    {
        _chooseFileItem.Text = Strings.ChooseFile;
        _chooseFolderItem.Text = Strings.ChooseFolder;
        _slideshowMenu.Text = Strings.SlideshowMenu;
        _brightnessMenu.Text = $"{Strings.BrightnessMenu} ({(int)MathF.Round(_config.Exposure * 100f)}%)";
        _resetBrightnessItem.Text = Strings.ResetBrightness;
        _monitorMenu.Text = Strings.MonitorMenu;
        _gammaMenu.Text = Strings.GammaMenu;
        _languageMenu.Text = Strings.LanguageMenu;
        _syncBackdropItem.Text = Strings.SyncBackdrop;
        _reattachItem.Text = Strings.Reattach;
        _autostartItem.Text = Strings.Autostart;
        _openLogItem.Text = Strings.OpenLog;
        _exitItem.Text = Strings.Exit;
        UpdateActiveStatus();
    }

    private void RefreshMenuState()
    {
        ApplyLocalizedMenuLabels();
        _brightnessSlider.ExposureValue = _config.Exposure;
        _brightnessSlider.Invalidate();
        _syncBackdropItem.Checked = _config.SyncTaskbarBackdrop;
        _autostartItem.Checked = Program.IsAutostartEnabled();

        // Slideshow submenu
        _slideshowMenu.DropDownItems.Clear();
        var imgs = GetSlideshowImages();
        var nextItem = new ToolStripMenuItem(imgs.Count > 0 ? $"{Strings.NextWallpaper} ({imgs.Count})" : Strings.NextWallpaper)
        {
            Enabled = imgs.Count > 1
        };
        nextItem.Click += (_, _) => AdvanceSlideshow();
        _slideshowMenu.DropDownItems.Add(nextItem);
        _slideshowMenu.DropDownItems.Add(new ToolStripSeparator());
        AddSlideshowInterval(Strings.SlideshowOff, 0);
        AddSlideshowInterval(Strings.Every5Min, 5);
        AddSlideshowInterval(Strings.Every15Min, 15);
        AddSlideshowInterval(Strings.Every30Min, 30);
        AddSlideshowInterval(Strings.Every60Min, 60);
        _slideshowMenu.DropDownItems.Add(new ToolStripSeparator());
        var shuffleItem = new ToolStripMenuItem(Strings.Shuffle) { Checked = _config.SlideshowShuffle };
        shuffleItem.Click += (_, _) =>
        {
            _config.SlideshowShuffle = !_config.SlideshowShuffle;
            Program.SaveConfig(_config);
        };
        _slideshowMenu.DropDownItems.Add(shuffleItem);

        // Monitor submenu
        _monitorMenu.DropDownItems.Clear();
        var monitors = QueryMonitors();
        foreach (var mon in monitors)
        {
            string hdrTag = mon.HdrEnabled ? $"{mon.BitsPerChannel}-bit HDR, SDR={mon.SdrWhiteScRgb * 80f:F0} {Strings.NitsUnit}" : "SDR";
            var item = new ToolStripMenuItem($"{mon.FriendlyName} ({mon.Bounds.Width}x{mon.Bounds.Height}, {hdrTag})")
            {
                Checked = !_config.AllHdr && mon.FriendlyName.Equals(_config.MonitorFilter, StringComparison.OrdinalIgnoreCase)
            };
            string targetName = mon.FriendlyName;
            item.Click += (_, _) =>
            {
                _config.AllHdr = false;
                _config.MonitorFilter = targetName;
                Program.SaveConfig(_config);
                RebuildSurfaces(syncBackdrop: true);
            };
            _monitorMenu.DropDownItems.Add(item);
        }

        _monitorMenu.DropDownItems.Add(new ToolStripSeparator());
        var allItem = new ToolStripMenuItem(Strings.AllHdrMonitors)
        {
            Checked = _config.AllHdr
        };
        allItem.Click += (_, _) =>
        {
            _config.AllHdr = true;
            Program.SaveConfig(_config);
            RebuildSurfaces(syncBackdrop: true);
        };
        _monitorMenu.DropDownItems.Add(allItem);

        _gammaMenu.DropDownItems.Clear();
        AddGammaOption(Strings.GammaOff, "Off");
        AddGammaOption(Strings.Gamma22, "Gamma22");
        AddGammaOption(Strings.Gamma24, "Gamma24");

        _languageMenu.DropDownItems.Clear();
        AddLanguageOption(Strings.LanguageAuto, "Auto");
        AddLanguageOption("Русский", "ru");
        AddLanguageOption("English", "en");
    }

    private void AddSlideshowInterval(string label, int minutes)
    {
        var item = new ToolStripMenuItem(label) { Checked = _config.SlideshowIntervalMinutes == minutes };
        item.Click += (_, _) =>
        {
            _config.SlideshowIntervalMinutes = minutes;
            if (minutes > 0 && string.IsNullOrWhiteSpace(_config.SlideshowFolder))
            {
                if (!string.IsNullOrWhiteSpace(_config.ImagePath) && File.Exists(_config.ImagePath))
                    _config.SlideshowFolder = Path.GetDirectoryName(_config.ImagePath) ?? "";
            }
            Program.SaveConfig(_config);
            UpdateSlideshowTimer();
        };
        _slideshowMenu.DropDownItems.Add(item);
    }

    private void AddLanguageOption(string label, string langValue)
    {
        string current = string.IsNullOrWhiteSpace(_config.Language) ? "Auto" : _config.Language;
        var item = new ToolStripMenuItem(label)
        {
            Checked = current.Equals(langValue, StringComparison.OrdinalIgnoreCase)
        };
        item.Click += (_, _) =>
        {
            _config.Language = langValue;
            Strings.CurrentOverride = langValue;
            Program.SaveConfig(_config);
            ApplyLocalizedMenuLabels();
        };
        _languageMenu.DropDownItems.Add(item);
    }

    private void AddGammaOption(string label, string modeValue)
    {
        var item = new ToolStripMenuItem(label)
        {
            Checked = _config.GammaCompensation.Equals(modeValue, StringComparison.OrdinalIgnoreCase)
        };
        item.Click += (_, _) =>
        {
            _config.GammaCompensation = modeValue;
            Program.SaveConfig(_config);
            RerenderAllSurfacesInPlace();
        };
        _gammaMenu.DropDownItems.Add(item);
    }

    private void UpdateStatusText(string text)
    {
        _statusItem.Text = $"HDR: {text}";
        string tip = $"HDR Wallpaper: {text}";
        _trayIcon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
    }

    private static void TrimMemory()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
        Native.EmptyWorkingSet(Native.GetCurrentProcess());
    }

    private static Icon LoadAppIcon()
    {
        try
        {
            var asm = typeof(TrayWallpaperContext).Assembly;
            using var stream = asm.GetManifestResourceStream("HdrJxrWallpaper.app.ico");
            if (stream != null)
                return new Icon(stream, new System.Drawing.Size(32, 32));
        }
        catch { }

        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
            {
                using var extracted = Icon.ExtractAssociatedIcon(exe);
                if (extracted != null) return (Icon)extracted.Clone();
            }
        }
        catch { }

        return CreateFallbackHdrIcon();
    }

    private static Icon CreateFallbackHdrIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(System.Drawing.Color.Transparent);

        using var bgBrush = new LinearGradientBrush(
            new Rectangle(0, 0, 32, 32),
            System.Drawing.Color.FromArgb(255, 24, 32, 48),
            System.Drawing.Color.FromArgb(255, 10, 14, 24),
            45f);
        using var borderPen = new Pen(System.Drawing.Color.FromArgb(255, 245, 175, 45), 2f);
        g.FillRectangle(bgBrush, 1, 1, 30, 30);
        g.DrawRectangle(borderPen, 1, 1, 29, 29);

        using var font = new Font("Segoe UI", 9.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var textBrush = new SolidBrush(System.Drawing.Color.FromArgb(255, 255, 210, 90));
        var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString("HDR", font, textBrush, new RectangleF(0, 1, 32, 31), sf);

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var tmp = Icon.FromHandle(hIcon);
            return (Icon)tmp.Clone();
        }
        finally
        {
            Native.DestroyIcon(hIcon);
        }
    }

    private static IntPtr SurfaceWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == 0x0014) return new IntPtr(1);
        return Native.DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private static IntPtr FindExistingWorkerW()
    {
        IntPtr progman = Native.FindWindow("Progman", null);
        if (progman == IntPtr.Zero) return IntPtr.Zero;

        IntPtr workerW = IntPtr.Zero;
        Native.EnumWindows((top, _) =>
        {
            IntPtr defView = Native.FindWindowEx(top, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (defView != IntPtr.Zero)
                workerW = Native.FindWindowEx(IntPtr.Zero, top, "WorkerW", null);
            return true;
        }, IntPtr.Zero);

        if (workerW == IntPtr.Zero)
            workerW = Native.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);

        return workerW;
    }

    private static IntPtr FindOrSpawnWorkerW()
    {
        IntPtr progman = Native.FindWindow("Progman", null);
        if (progman == IntPtr.Zero) return IntPtr.Zero;

        Native.SendMessageTimeout(progman, 0x052C, new UIntPtr(0xD), new IntPtr(1), 0, 1000, out _);
        return FindExistingWorkerW();
    }

    private List<MonitorTarget> QueryMonitors()
    {
        var map = new Dictionary<string, (string friendly, bool hdr, uint bits, float sdrWhite)>(StringComparer.OrdinalIgnoreCase);
        Native.GetDisplayConfigBufferSizes(2, out uint pc, out uint mc);
        var paths = new Native.DISPLAYCONFIG_PATH_INFO[pc];
        var modes = new Native.DISPLAYCONFIG_MODE_INFO[mc];
        if (Native.QueryDisplayConfig(2, ref pc, paths, ref mc, modes, IntPtr.Zero) == 0)
        {
            for (int i = 0; i < pc; i++)
            {
                var src = new Native.DISPLAYCONFIG_SOURCE_DEVICE_NAME();
                src.header.type = 1;
                src.header.size = (uint)Marshal.SizeOf<Native.DISPLAYCONFIG_SOURCE_DEVICE_NAME>();
                src.header.adapterId = paths[i].sourceInfo.adapterId;
                src.header.id = paths[i].sourceInfo.id;
                Native.DisplayConfigGetDeviceInfo(ref src);

                var tgt = new Native.DISPLAYCONFIG_TARGET_DEVICE_NAME();
                tgt.header.type = 2;
                tgt.header.size = (uint)Marshal.SizeOf<Native.DISPLAYCONFIG_TARGET_DEVICE_NAME>();
                tgt.header.adapterId = paths[i].targetInfo.adapterId;
                tgt.header.id = paths[i].targetInfo.id;
                Native.DisplayConfigGetDeviceInfo(ref tgt);

                var col = new Native.DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO();
                col.header.type = 9;
                col.header.size = (uint)Marshal.SizeOf<Native.DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO>();
                col.header.adapterId = paths[i].targetInfo.adapterId;
                col.header.id = paths[i].targetInfo.id;
                Native.DisplayConfigGetDeviceInfo(ref col);

                var sdr = new Native.DISPLAYCONFIG_SDR_WHITE_LEVEL();
                sdr.header.type = 11;
                sdr.header.size = (uint)Marshal.SizeOf<Native.DISPLAYCONFIG_SDR_WHITE_LEVEL>();
                sdr.header.adapterId = paths[i].targetInfo.adapterId;
                sdr.header.id = paths[i].targetInfo.id;
                float sdrWhiteScRgb = 2.5f;
                if (Native.DisplayConfigGetDeviceInfo(ref sdr) == 0 && sdr.sdrWhiteLevel >= 1000)
                    sdrWhiteScRgb = sdr.sdrWhiteLevel / 1000.0f;

                map[src.viewGdiDeviceName] = (tgt.friendlyName, (col.value & 2) != 0, col.bitsPerColorChannel, sdrWhiteScRgb);
            }
        }

        // Also query MaxLuminance per display via DXGI Output6
        var peakMap = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        if (_dxgiFactory != null)
        {
            try
            {
                for (uint ai = 0; _dxgiFactory.EnumAdapters1(ai, out var adapter).Success; ai++)
                {
                    using (adapter)
                    {
                        for (uint oi = 0; adapter.EnumOutputs(oi, out var output).Success; oi++)
                        {
                            using (output)
                            using (var out6 = output.QueryInterfaceOrNull<IDXGIOutput6>())
                            {
                                if (out6 != null)
                                {
                                    var d = out6.Description1;
                                    if (d.MaxLuminance > 80f)
                                        peakMap[d.DeviceName] = d.MaxLuminance;
                                }
                            }
                        }
                    }
                }
            }
            catch { }
        }

        var list = new List<MonitorTarget>();
        foreach (var s in Screen.AllScreens)
        {
            map.TryGetValue(s.DeviceName, out var info);
            peakMap.TryGetValue(s.DeviceName, out float peak);
            list.Add(new MonitorTarget
            {
                DeviceName = s.DeviceName,
                FriendlyName = string.IsNullOrWhiteSpace(info.friendly) ? s.DeviceName : info.friendly,
                Bounds = s.Bounds,
                HdrEnabled = info.hdr,
                BitsPerChannel = info.bits,
                SdrWhiteScRgb = info.sdrWhite > 0 ? info.sdrWhite : 2.5f,
                MaxLuminanceNits = peak > 80f ? peak : 1000.0f
            });
        }
        return list;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.DisplaySettingsChanged -= OnSystemEvent;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            _watchdogTimer.Dispose();
            _slideshowTimer.Dispose();
            _rebuildTimer.Dispose();
            _eventWatcher.DestroyHandle();
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _iconHandle.Dispose();
            DisposeGraphics();
            Program.Log("Exited cleanly");
        }
        base.Dispose(disposing);
    }

    private static class Native
    {
        public const int GWL_STYLE = -16;
        public const uint WS_POPUP = 0x80000000;
        public const uint WS_CHILD = 0x40000000;
        public const uint WS_VISIBLE = 0x10000000;
        public const uint WS_EX_TRANSPARENT = 0x00000020;
        public const uint WS_EX_TOOLWINDOW = 0x00000080;
        public const uint WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
        public const uint WS_EX_NOACTIVATE = 0x08000000;

        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_FRAMECHANGED = 0x0020;
        public const uint SWP_SHOWWINDOW = 0x0040;

        public delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct WNDCLASSEX
        {
            public uint cbSize, style;
            public WndProcDelegate lpfnWndProc;
            public int cbClsExtra, cbWndExtra;
            public IntPtr hInstance, hIcon, hCursor, hbrBackground;
            public string? lpszMenuName;
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)] public struct LUID { public uint LowPart; public int HighPart; }
        [StructLayout(LayoutKind.Sequential)] public struct RATIONAL { public uint Num; public uint Den; }
        [StructLayout(LayoutKind.Sequential)] public struct PATH_SOURCE { public LUID adapterId; public uint id; public uint modeInfoIdx; public uint statusFlags; }
        [StructLayout(LayoutKind.Sequential)] public struct PATH_TARGET { public LUID adapterId; public uint id; public uint modeInfoIdx; public uint outputTech; public uint rot; public uint scaling; public RATIONAL rr; public uint scan; public bool avail; public uint statusFlags; }
        [StructLayout(LayoutKind.Sequential)] public struct DISPLAYCONFIG_PATH_INFO { public PATH_SOURCE sourceInfo; public PATH_TARGET targetInfo; public uint flags; }
        [StructLayout(LayoutKind.Sequential)] public struct DISPLAYCONFIG_MODE_INFO { public uint infoType; public uint id; public LUID adapterId; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 48)] public byte[] pad; }
        [StructLayout(LayoutKind.Sequential)] public struct HEADER { public uint type; public uint size; public LUID adapterId; public uint id; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct DISPLAYCONFIG_SOURCE_DEVICE_NAME { public HEADER header; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string viewGdiDeviceName; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct DISPLAYCONFIG_TARGET_DEVICE_NAME { public HEADER header; public uint flags; public uint tech; public ushort mfg; public ushort prod; public uint conn; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string friendlyName; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string path; }
        [StructLayout(LayoutKind.Sequential)] public struct DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO { public HEADER header; public uint value; public uint colorEncoding; public uint bitsPerColorChannel; }
        [StructLayout(LayoutKind.Sequential)] public struct DISPLAYCONFIG_SDR_WHITE_LEVEL { public HEADER header; public uint sdrWhiteLevel; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string? lpModuleName);
        [DllImport("kernel32.dll")] public static extern IntPtr GetCurrentProcess();
        [DllImport("psapi.dll")] public static extern bool EmptyWorkingSet(IntPtr hProcess);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern IntPtr CreateWindowEx(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
        [DllImport("user32.dll")] public static extern bool DestroyWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr hIcon);
        [DllImport("user32.dll")] public static extern IntPtr DefWindowProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string lpClassName, string? lpWindowName);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string cls, string? win);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, UIntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);
        [DllImport("user32.dll")] public static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);
        [DllImport("user32.dll")] public static extern IntPtr GetParent(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string lpString);

        [DllImport("user32.dll")] public static extern int GetDisplayConfigBufferSizes(uint flags, out uint p, out uint m);
        [DllImport("user32.dll")] public static extern int QueryDisplayConfig(uint flags, ref uint p, [Out] DISPLAYCONFIG_PATH_INFO[] paths, ref uint m, [Out] DISPLAYCONFIG_MODE_INFO[] modes, IntPtr topo);
        [DllImport("user32.dll")] public static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME req);
        [DllImport("user32.dll")] public static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME req);
        [DllImport("user32.dll")] public static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO req);
        [DllImport("user32.dll")] public static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SDR_WHITE_LEVEL req);
    }
}
