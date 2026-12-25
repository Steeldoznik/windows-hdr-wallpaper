using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net.Http;
using System.Numerics;
using System.Reflection;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace HdrJxrWallpaper;

internal sealed class MonitorWallpaperConfig
{
    public string FriendlyName { get; set; } = "";
    public string ImagePath { get; set; } = "";
    public string? ScaleMode { get; set; }
    public string? GammaCompensation { get; set; }
    public float? Exposure { get; set; }
    public float? PeakNitsCap { get; set; }
    public string? SlideshowFolder { get; set; }
}

internal sealed class AppConfig
{
    public string ImagePath { get; set; } = "";
    public bool AllHdr { get; set; } = true;
    public string MonitorFilter { get; set; } = "";
    // Stable EDID/hardware target path so two identical monitor models never collide
    public string MonitorTargetPath { get; set; } = "";
    // Multi-monitor active selection when AllHdr == false (allows 1, 2, or N specific displays)
    public List<string> EnabledMonitorPaths { get; set; } = new();
    // Per-monitor wallpaper, Gloam gamma, and scale overrides keyed by MonitorTarget.TargetPath
    public Dictionary<string, MonitorWallpaperConfig> PerMonitor { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public float Exposure { get; set; } = 1.0f;
    // Soft highlight roll-off cap in nits for OLED care (0 = Unlimited native HDR)
    public float PeakNitsCap { get; set; } = 0.0f;
    // "Fill", "Fit", "Stretch"
    public string ScaleMode { get; set; } = "Fill";
    // "Off", "Gamma22", "Gamma24" (inverse compensation for Gloam / MHC2 sRGB-to-Gamma2.2/2.4 LUT)
    public string GammaCompensation { get; set; } = "Off";
    // "Auto", "ru", "en"
    public string Language { get; set; } = "Auto";
    // Automatically set a BT.2390 SDR copy on target HDR monitors for taskbar Mica/Acrylic blur
    public bool SyncTaskbarBackdrop { get; set; } = true;
    // Configurable: restore original Windows wallpaper when exiting the app
    public bool RestoreWallpaperOnExit { get; set; } = true;
    // Folder slideshow settings (0 = Off)
    public string SlideshowFolder { get; set; } = "";
    public int SlideshowIntervalMinutes { get; set; } = 0;
    public bool SlideshowShuffle { get; set; } = false;
    public bool PauseInFullscreen { get; set; } = true;
    // OLED Pixel Shift anti-burn-in micro-orbit (±6 px every 5 minutes)
    public bool PixelShiftEnabled { get; set; } = false;
    // OLED Idle Blackout screensaver timeout in minutes (0 = Off, 5 / 10 / 15 / 30)
    public int IdleBlackoutMinutes { get; set; } = 0;
    // "FullScreen" (pure 0.0 OLED curtain covering windows, icons & taskbar) or "Wallpaper" (wallpaper layer only)
    public string BlackoutScope { get; set; } = "FullScreen";
    // Optionally sync pure black SDR taskbar backdrop (Mica/Acrylic) during Wallpaper-only Blackout
    public bool SyncBlackoutBackdrop { get; set; } = true;
    // Optional global hotkeys (Ctrl+Shift+Alt+B blackout, Ctrl+Shift+Alt+N next wallpaper)
    public bool GlobalHotkeysEnabled { get; set; } = false;
    // OLED Night Mode (fixed hours or offline NOAA sunrise/sunset by coordinates)
    public bool NightModeEnabled { get; set; } = false;
    public string NightModeType { get; set; } = "Schedule"; // "Schedule" or "Solar"
    public int NightStartMinutes { get; set; } = 22 * 60;
    public int NightEndMinutes { get; set; } = 7 * 60;
    public double SolarLatitude { get; set; } = 55.7558;
    public double SolarLongitude { get; set; } = 37.6173;
    public int NightTransitionMinutes { get; set; } = 20;
    public float NightExposure { get; set; } = 0.55f;
    public float NightPeakNitsCap { get; set; } = 250.0f;
}

internal sealed class MonitorTarget
{
    public string DeviceName = "";
    public string FriendlyName = "";
    public string TargetPath = "";
    public Rectangle Bounds;
    public bool HdrEnabled;
    public uint BitsPerChannel;
    public float SdrWhiteScRgb = 2.5f;   // 1.0 = 80 nits (from DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL)
    public float MaxLuminanceNits = 1000.0f;
}

internal readonly record struct DesktopHostInfo(IntPtr HostHwnd, IntPtr InsertAfterHwnd, IntPtr ChildWorkerWHwnd, bool IsRaised24H2);

internal static class EngineMath
{
    // 16-step ±6 px orbital micro-shift pattern for OLED anti-burn-in
    public static readonly (float dx, float dy)[] PixelShiftOrbit =
    {
        (0, 0), (3, 0), (6, 0), (6, 3),
        (6, 6), (3, 6), (0, 6), (-3, 6),
        (-6, 6), (-6, 3), (-6, 0), (-6, -3),
        (-6, -6), (-3, -6), (0, -6), (3, -6)
    };
    public const float MaxPixelShiftPx = 6.0f;

    public static void ApplyPixelShift(
        float scaleX, float scaleY, float offsetX, float offsetY,
        float dstW, float dstH, string scaleMode, int step,
        out float outScaleX, out float outScaleY, out float outOffsetX, out float outOffsetY)
    {
        // Uniform scale preserves exact aspect ratio; Fill/Stretch overscan slightly (zero black edge leak),
        // while Fit underscans slightly into pure OLED black margin (zero cropping of image content).
        float safeW = Math.Max(100f, dstW);
        float safeH = Math.Max(100f, dstH);
        int orbitIdx = ((step % PixelShiftOrbit.Length) + PixelShiftOrbit.Length) % PixelShiftOrbit.Length;
        var (dx, dy) = PixelShiftOrbit[orbitIdx];
        bool isFit = string.Equals(scaleMode, "Fit", StringComparison.OrdinalIgnoreCase);

        float s;
        if (isFit)
        {
            float invSx = safeW / Math.Max(100f, safeW - 2.0f * MaxPixelShiftPx);
            float invSy = safeH / Math.Max(100f, safeH - 2.0f * MaxPixelShiftPx);
            s = MathF.Max(invSx, invSy);
        }
        else
        {
            float sx = 1.0f / (1.0f + (2.0f * MaxPixelShiftPx) / safeW);
            float sy = 1.0f / (1.0f + (2.0f * MaxPixelShiftPx) / safeH);
            s = MathF.Min(sx, sy);
        }

        outScaleX = scaleX * s;
        outScaleY = scaleY * s;
        outOffsetX = offsetX + scaleX * (1.0f - s) * 0.5f - (dx / safeW) * outScaleX;
        outOffsetY = offsetY + scaleY * (1.0f - s) * 0.5f - (dy / safeH) * outScaleY;
    }

    public static float ComputeEffectiveExposure(
        AppConfig cfg,
        MonitorWallpaperConfig? monCfg,
        float nightBlend,
        float? previewNightExposure = null)
    {
        float dayExp = monCfg?.Exposure ?? cfg.Exposure;
        if (previewNightExposure.HasValue)
        {
            if (monCfg?.Exposure == null)
                return Math.Clamp(previewNightExposure.Value, 0.05f, 1.50f);
            float factor = cfg.Exposure > 0.01f
                ? Math.Clamp(previewNightExposure.Value / cfg.Exposure, 0.05f, 1.50f)
                : previewNightExposure.Value;
            return Math.Clamp(dayExp * factor, 0.05f, 1.50f);
        }

        if (!cfg.NightModeEnabled || nightBlend <= 0.001f)
            return dayExp;

        if (monCfg?.Exposure == null)
            return cfg.Exposure + (cfg.NightExposure - cfg.Exposure) * nightBlend;

        float nightFactor = cfg.Exposure > 0.01f
            ? Math.Clamp(cfg.NightExposure / cfg.Exposure, 0.05f, 1.50f)
            : cfg.NightExposure;
        float monNightExp = Math.Clamp(dayExp * nightFactor, 0.05f, 1.50f);
        return dayExp + (monNightExp - dayExp) * nightBlend;
    }

    public static float ComputeEffectivePeakNitsCap(
        AppConfig cfg,
        MonitorWallpaperConfig? monCfg,
        float nightBlend,
        float? previewNightPeakCap = null)
    {
        float dayCap = monCfg?.PeakNitsCap ?? cfg.PeakNitsCap;
        float nightCap = previewNightPeakCap ?? (cfg.NightModeEnabled ? cfg.NightPeakNitsCap : 0f);
        float blend = previewNightPeakCap.HasValue ? 1.0f : (cfg.NightModeEnabled ? nightBlend : 0f);

        if (blend <= 0.001f || nightCap <= 0f)
            return dayCap;

        if (dayCap > 0f)
        {
            // Never let Night Mode raise a monitor's stricter individual Peak Nits Cap
            float targetNightCap = MathF.Min(dayCap, nightCap);
            if (blend >= 0.999f)
                return targetNightCap;
            return dayCap + (targetNightCap - dayCap) * blend;
        }

        if (blend >= 0.999f)
            return nightCap;

        const float rampStart = 1500f;
        return rampStart + (nightCap - rampStart) * blend;
    }
}

internal static class Program
{
    private const string AppName = "HdrJxrWallpaper";
    private const int MaxIpcPayloadBytes = 64 * 1024;
    // Session-scoped pipe name matches Local\ single-instance mutex so multi-user / RDP sessions never collide
    internal static string IpcPipeName => $"HdrJxrWallpaper_IPC_v1_S{Process.GetCurrentProcess().SessionId}";
    private const string RunRegKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const long MaxLogBytes = 2 * 1024 * 1024;

    private static readonly string AppDataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppName);
    private static readonly string ConfigPath = Path.Combine(AppDataDir, "config.json");
    private static readonly string LogPath = Path.Combine(AppDataDir, "app.log");
    private static readonly string PrevLogPath = Path.Combine(AppDataDir, "app.prev.log");
    private static readonly object LogLock = new();

    internal static readonly string[] ContextMenuExtensions =
    {
        ".jxr", ".wdp", ".hdp", ".png", ".avif", ".heic", ".heif", ".hif", ".jxl", ".hdr", ".exr", ".jpg", ".jpeg", ".webp", ".tif", ".tiff"
    };

    internal static string GetAppVersionString()
    {
        var ver = typeof(Program).Assembly.GetName().Version;
        return ver != null ? $"v{ver.Major}.{ver.Minor}.{ver.Build}" : "v1.4.0";
    }

    [STAThread]
    private static int Main(string[] args)
    {
        using var mutex = new Mutex(true, @"Local\HdrJxrWallpaper_SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            if (args.Length > 0)
                TryForwardArgsToRunningInstance(args);
            return 0;
        }

        Directory.CreateDirectory(AppDataDir);
        InitLog();

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log($"UI ThreadException: {e.Exception}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log($"UnhandledException: {e.ExceptionObject}");

        var config = LoadConfig();
        if (ApplyCliOverrides(config, args, out _, out _, out var perMonCmd))
            SaveConfig(config);

        try
        {
            using var context = new TrayWallpaperContext(config, perMonCmd);
            Application.Run(context);
            return 0;
        }
        catch (Exception ex)
        {
            Log($"FATAL: {ex}");
            return 1;
        }
    }

    private static void TryForwardArgsToRunningInstance(string[] args)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", IpcPipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(1500);
            string payload = JsonSerializer.Serialize(args);
            byte[] bytes = Encoding.UTF8.GetBytes(payload);
            if (bytes.Length <= MaxIpcPayloadBytes)
            {
                client.Write(bytes, 0, bytes.Length);
                client.Flush();
            }
        }
        catch { }
    }

    private static AppConfig LoadConfig()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath));
                if (cfg != null)
                {
                    cfg.EnabledMonitorPaths ??= new List<string>();
                    cfg.PerMonitor = cfg.PerMonitor != null
                        ? new Dictionary<string, MonitorWallpaperConfig>(cfg.PerMonitor, StringComparer.OrdinalIgnoreCase)
                        : new Dictionary<string, MonitorWallpaperConfig>(StringComparer.OrdinalIgnoreCase);
                    return cfg;
                }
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

    internal static bool ApplyCliOverrides(
        AppConfig config,
        string[] args,
        out bool requestNext,
        out bool requestBlackout,
        out (string monitorName, string imagePath)? perMonitorCommand)
    {
        bool changed = false;
        requestNext = false;
        requestBlackout = false;
        perMonitorCommand = null;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--set-monitor" when i + 2 < args.Length:
                    string monName = args[++i];
                    string imgPath = args[++i];
                    if (File.Exists(imgPath))
                        perMonitorCommand = (monName, Path.GetFullPath(imgPath));
                    break;
                case "--monitor" when i + 1 < args.Length:
                    config.MonitorFilter = args[++i];
                    config.MonitorTargetPath = "";
                    config.EnabledMonitorPaths.Clear();
                    config.AllHdr = false;
                    changed = true;
                    break;
                case "--all-hdr":
                    config.AllHdr = true;
                    config.MonitorTargetPath = "";
                    config.EnabledMonitorPaths.Clear();
                    changed = true;
                    break;
                case "--exposure" when i + 1 < args.Length:
                    if (float.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out float exp))
                    {
                        config.Exposure = Math.Clamp(exp, 0.05f, 10.0f);
                        changed = true;
                    }
                    break;
                case "--peak-cap" when i + 1 < args.Length:
                    if (float.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out float cap))
                    {
                        config.PeakNitsCap = cap <= 0 ? 0f : Math.Clamp(cap, 100f, 4000f);
                        changed = true;
                    }
                    break;
                case "--scale" when i + 1 < args.Length:
                    string sc = args[++i].ToLowerInvariant();
                    config.ScaleMode = sc switch
                    {
                        "fit" => "Fit",
                        "stretch" => "Stretch",
                        _ => "Fill"
                    };
                    changed = true;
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
                case "--next":
                    requestNext = true;
                    break;
                case "--blackout":
                    requestBlackout = true;
                    break;
                default:
                    if (!args[i].StartsWith("--", StringComparison.Ordinal) && File.Exists(args[i]))
                    {
                        config.ImagePath = Path.GetFullPath(args[i]);
                        changed = true;
                    }
                    break;
            }
        }
        return changed;
    }

    internal static string GetCurrentExePath() => Environment.ProcessPath ?? Application.ExecutablePath;

    internal static bool IsAutostartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegKey, false);
            if (key?.GetValue(AppName) is not string val || string.IsNullOrWhiteSpace(val))
                return false;
            string registered = val.Trim().Trim('"');
            return registered.Equals(GetCurrentExePath(), StringComparison.OrdinalIgnoreCase) && File.Exists(registered);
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
                string exePath = GetCurrentExePath();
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

    internal static bool IsContextMenuEnabled()
    {
        try
        {
            using var cmdKey = Registry.CurrentUser.OpenSubKey(
                @"Software\Classes\SystemFileAssociations\.jxr\shell\HdrJxrWallpaper\command", false);
            if (cmdKey?.GetValue(null) is not string val || string.IsNullOrWhiteSpace(val))
                return false;
            return val.Contains(GetCurrentExePath(), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    internal static void SetContextMenuEnabled(bool enabled)
    {
        string exePath = GetCurrentExePath();
        string label = Strings.ExplorerVerbLabel;
        foreach (string ext in ContextMenuExtensions)
        {
            string basePath = $@"Software\Classes\SystemFileAssociations\{ext}\shell\HdrJxrWallpaper";
            try
            {
                if (enabled)
                {
                    using var verbKey = Registry.CurrentUser.CreateSubKey(basePath);
                    verbKey?.SetValue(null, label);
                    verbKey?.SetValue("Icon", $"\"{exePath}\",0");
                    using var cmdKey = Registry.CurrentUser.CreateSubKey(basePath + @"\command");
                    cmdKey?.SetValue(null, $"\"{exePath}\" \"%1\"");
                }
                else
                {
                    Registry.CurrentUser.DeleteSubKeyTree(basePath, throwOnMissingSubKey: false);
                }
            }
            catch (Exception ex)
            {
                Log($"Context menu update warning ({ext}): {ex.Message}");
            }
        }
        Log(enabled ? $"Explorer context menu registered: {exePath}" : "Explorer context menu removed");
    }

    private static void InitLog()
    {
        lock (LogLock)
        {
            try
            {
                if (File.Exists(LogPath))
                    File.Copy(LogPath, PrevLogPath, overwrite: true);
                File.WriteAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] WindowsHdrWallpaper {GetAppVersionString()} started{Environment.NewLine}");
            }
            catch { }
        }
    }

    internal static void Log(string msg)
    {
        lock (LogLock)
        {
            try
            {
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > MaxLogBytes)
                {
                    File.Copy(LogPath, PrevLogPath, overwrite: true);
                    File.WriteAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] Log rotated{Environment.NewLine}");
                }
                File.AppendAllText(LogPath, $"[{DateTime.Now:HH:mm:ss.fff}] {msg}{Environment.NewLine}");
            }
            catch { }
        }
    }

    internal static string GetLogPath() => LogPath;
    internal static string GetAppDataDir() => AppDataDir;
}

internal sealed class TrayWallpaperContext : ApplicationContext
{
    private const uint WM_APP_REBUILD = 0x8000 + 1;
    private const uint WM_APP_INVOKE = 0x8000 + 2;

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
        public float GmWeight;
        public float GmBaseIsHdr;
        public float UltraHdrBaseScRgb;
        public float PeakNitsCap;
        public float OutputMode;
        public float DisplayMaxNits;
        public float SrcMaxNits;
        public Vector4 GmMin;
        public Vector4 GmMax;
        public Vector4 GmGamma;
        public Vector4 GmOffsetSdr;
        public Vector4 GmOffsetHdr;
        public Vector4 ExtraParams;
    }

    private enum SurfaceOutputMode
    {
        ScRgbFp16 = 0,
        Pq10Bt2020 = 1,
        SdrSrgb8 = 2
    }

    private sealed class HdrSurface : IDisposable
    {
        public IntPtr Hwnd;
        public MonitorTarget Monitor;
        public string ImagePath = "";
        public string ImageShortTag = "";
        public LoadedHdrImage? Image; // Owned by _imageCache (evicted automatically after idle to free VRAM)
        public SurfaceOutputMode OutputMode = SurfaceOutputMode.Pq10Bt2020;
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
        private readonly Action<int> _onHotkey;
        private readonly ConcurrentQueue<Action> _uiQueue = new();

        public EventWatcherWindow(Action onRebuild, Action<int> onHotkey)
        {
            _onRebuild = onRebuild;
            _onHotkey = onHotkey;
            _wmTaskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");
            CreateHandle(new CreateParams { Caption = "HdrJxrWallpaperEventWatcher" });
            // Allow TaskbarCreated & WM_DISPLAYCHANGE even if the user runs elevated (UIPI)
            try
            {
                if (Handle != IntPtr.Zero)
                {
                    if (_wmTaskbarCreated != 0)
                        Native.ChangeWindowMessageFilterEx(Handle, _wmTaskbarCreated, 1, IntPtr.Zero);
                    Native.ChangeWindowMessageFilterEx(Handle, 0x007E, 1, IntPtr.Zero);
                }
            }
            catch { }
        }

        public void PostRebuild()
        {
            if (Handle != IntPtr.Zero)
                Native.PostMessage(Handle, WM_APP_REBUILD, IntPtr.Zero, IntPtr.Zero);
        }

        public void PostAction(Action action)
        {
            _uiQueue.Enqueue(action);
            if (Handle != IntPtr.Zero)
                Native.PostMessage(Handle, WM_APP_INVOKE, IntPtr.Zero, IntPtr.Zero);
        }

        public (bool okB, bool okN) UpdateHotkeys(bool enabled)
        {
            if (Handle == IntPtr.Zero) return (false, false);
            Native.UnregisterHotKey(Handle, 1);
            Native.UnregisterHotKey(Handle, 2);
            if (!enabled) return (true, true);

            uint mods = Native.MOD_CONTROL | Native.MOD_SHIFT | Native.MOD_ALT | Native.MOD_NOREPEAT;
            bool okB = Native.RegisterHotKey(Handle, 1, mods, (uint)Keys.B);
            bool okN = Native.RegisterHotKey(Handle, 2, mods, (uint)Keys.N);
            Program.Log($"Global hotkeys registered: Ctrl+Shift+Alt+B={okB}, Ctrl+Shift+Alt+N={okN}");
            return (okB, okN);
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_DISPLAYCHANGE = 0x007E;
            const int WM_HOTKEY = 0x0312;
            if (m.Msg == WM_HOTKEY)
            {
                _onHotkey(m.WParam.ToInt32());
                return;
            }
            if (m.Msg == (int)WM_APP_INVOKE)
            {
                while (_uiQueue.TryDequeue(out var act))
                {
                    try { act(); }
                    catch (Exception ex) { Program.Log($"UI invoke error: {ex.Message}"); }
                }
                return;
            }
            if (m.Msg == WM_DISPLAYCHANGE
                || m.Msg == (int)WM_APP_REBUILD
                || (m.Msg == (int)_wmTaskbarCreated && _wmTaskbarCreated != 0))
            {
                _onRebuild();
            }
            base.WndProc(ref m);
        }
    }

    private static readonly HashSet<string> SupportedExtensions = new(Program.ContextMenuExtensions, StringComparer.OrdinalIgnoreCase);

    private readonly AppConfig _config;
    private readonly NotifyIcon _trayIcon;
    private readonly ContextMenuStrip _contextMenu;
    private readonly Icon _iconHandle;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _chooseFileItem;
    private readonly ToolStripMenuItem _slideshowMenu;
    private readonly ToolStripMenuItem _blackoutRootItem;
    private readonly ToolStripMenuItem _brightnessMenu;
    private readonly HdrBrightnessSliderControl _brightnessSlider;
    private readonly ToolStripControlHost _sliderHost;
    private readonly IdleBlackoutSelectorControl _idleBlackoutSelector;
    private readonly ToolStripControlHost _idleBlackoutHost;
    private readonly MenuTopSpacerItem _brightnessTopSpacer;
    private readonly ToolStripMenuItem _scaleModeMenu;
    private readonly ToolStripMenuItem _monitorMenu;
    private readonly ToolStripMenuItem _gammaHeaderItem;
    private readonly ToolStripMenuItem _gammaOffItem;
    private readonly ToolStripMenuItem _gamma22Item;
    private readonly ToolStripMenuItem _gamma24Item;
    private readonly ToolStripMenuItem _settingsMenu;
    private readonly ToolStripMenuItem _diagnosticsMenu;
    private readonly ToolStripMenuItem _langHeaderItem;
    private readonly ToolStripMenuItem _langAutoItem;
    private readonly ToolStripMenuItem _langRuItem;
    private readonly ToolStripMenuItem _langEnItem;
    private readonly ToolStripMenuItem _syncBackdropItem;
    private readonly ToolStripMenuItem _restoreOnExitItem;
    private readonly ToolStripMenuItem _contextMenuItem;
    private readonly ToolStripMenuItem _hotkeysItem;
    private readonly ToolStripMenuItem _reattachItem;
    private readonly ToolStripMenuItem _autostartItem;
    private readonly ToolStripMenuItem _copyDiagItem;
    private readonly ToolStripMenuItem _checkUpdatesItem;
    private readonly ToolStripMenuItem _openLogItem;
    private readonly ToolStripMenuItem _exitItem;
    private readonly EventWatcherWindow _eventWatcher;
    private readonly System.Windows.Forms.Timer _rebuildTimer;
    private readonly System.Windows.Forms.Timer _watchdogTimer;
    private readonly System.Windows.Forms.Timer _slideshowTimer;
    private readonly System.Windows.Forms.Timer _cacheEvictTimer;
    private readonly System.Windows.Forms.Timer _nightModeTimer;
    private readonly System.Windows.Forms.Timer _pixelShiftTimer;
    private readonly System.Windows.Forms.Timer _idleBlackoutTimer;
    private readonly CancellationTokenSource _ipcCts = new();
    private readonly Random _rng = new();
    private readonly Queue<string> _shuffleBag = new();
    private string _shuffleBagFolder = "";
    private bool _manualBlackout;
    private bool _idleBlackout;
    private bool IsBlackoutActive => _manualBlackout || _idleBlackout;
    private bool _hdrTestPatternActive;
    private (float exposure, float peakCap)? _nightPreviewOverride;
    private float _currentNightBlend;
    private int _pixelShiftStep;
    private bool _checkingUpdates;

    // Small SDR thumbnail cache for MonitorsForm cards (~50 KB each, capped at 16 entries)
    private readonly Dictionary<string, Bitmap> _thumbnailCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Bitmap> _retiredThumbnails = new();
    private NightModeForm? _nightModeForm;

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
    private DesktopHostInfo _currentHost;

    // Deduplicated GPU texture cache keyed by normalized full image path
    private readonly Dictionary<string, LoadedHdrImage> _imageCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<HdrSurface> _surfaces = new();
    private readonly HdrMenuGlowHost _menuGlowHost;
    private MonitorsForm? _monitorsForm;

    public TrayWallpaperContext(AppConfig config, (string monitorName, string imagePath)? initialPerMonitorCmd = null)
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

        _rebuildTimer = new System.Windows.Forms.Timer { Interval = 1500 };
        _rebuildTimer.Tick += (_, _) =>
        {
            _rebuildTimer.Stop();
            Program.Log("Debounced rebuild triggered (display/power/shell event)");
            try
            {
                RebuildSurfaces();
            }
            catch (Exception ex)
            {
                Program.Log($"Debounced rebuild error: {ex.Message}");
            }
        };

        _eventWatcher = new EventWatcherWindow(ScheduleRebuildOnUiThread, OnGlobalHotkey);
        SystemEvents.DisplaySettingsChanged += OnSystemEvent;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        _watchdogTimer = new System.Windows.Forms.Timer { Interval = 15000 };
        _watchdogTimer.Tick += (_, _) =>
        {
            try { CheckWorkerWAndSdrHealth(); }
            catch (Exception ex) { Program.Log($"Watchdog tick error: {ex.Message}"); }
        };
        _watchdogTimer.Start();

        _slideshowTimer = new System.Windows.Forms.Timer();
        _slideshowTimer.Tick += (_, _) =>
        {
            try { OnSlideshowTimerTick(); }
            catch (Exception ex) { Program.Log($"Slideshow tick error: {ex.Message}"); }
        };

        // Evicts decoded source textures + mipmaps from GPU VRAM after 45s of idle (SwapChains keep displaying at 0% GPU)
        _cacheEvictTimer = new System.Windows.Forms.Timer { Interval = 45000 };
        _cacheEvictTimer.Tick += (_, _) => EvictIdleTextureCache();

        _currentNightBlend = NightModeCalculator.ComputeNightBlend(_config, DateTime.Now);
        _nightModeTimer = new System.Windows.Forms.Timer { Interval = 60000 };
        _nightModeTimer.Tick += (_, _) =>
        {
            try { OnNightModeTimerTick(); }
            catch (Exception ex) { Program.Log($"NightMode tick error: {ex.Message}"); }
        };
        _nightModeTimer.Start();

        _pixelShiftTimer = new System.Windows.Forms.Timer { Interval = 5 * 60 * 1000 };
        _pixelShiftTimer.Tick += (_, _) =>
        {
            try { OnPixelShiftTimerTick(); }
            catch (Exception ex) { Program.Log($"PixelShift tick error: {ex.Message}"); }
        };
        if (_config.PixelShiftEnabled)
            _pixelShiftTimer.Start();

        _idleBlackoutTimer = new System.Windows.Forms.Timer { Interval = 5000 };
        _idleBlackoutTimer.Tick += (_, _) =>
        {
            try { OnIdleBlackoutTick(); }
            catch (Exception ex) { Program.Log($"IdleBlackout tick error: {ex.Message}"); }
        };
        if (_config.IdleBlackoutMinutes > 0)
            _idleBlackoutTimer.Start();

        _iconHandle = LoadAppIcon();
        _statusItem = new ToolStripMenuItem(Strings.StatusInit) { Enabled = false };
        _monitorMenu = new ToolStripMenuItem(Strings.MonitorMenu);
        _scaleModeMenu = new ToolStripMenuItem(Strings.ScaleModeMenu);
        _settingsMenu = new ToolStripMenuItem(Strings.SettingsMenu);
        _diagnosticsMenu = new ToolStripMenuItem(Strings.DiagnosticsMenu);
        _slideshowMenu = new ToolStripMenuItem(Strings.SlideshowMenu);
        _brightnessMenu = new ToolStripMenuItem(Strings.BrightnessMenu);

        _menuGlowHost = new HdrMenuGlowHost(
            () => _d3dDevice,
            () => _d3dContext,
            () => _dxgiFactory,
            () => _dcompDevice,
            QueryMonitorHdrForHwnd,
            TrimGraphicsDriverMemory);

        DarkHdrMenuRenderer.StyleDropDown(_monitorMenu.DropDown, GlowTheme.Monitors);
        DarkHdrMenuRenderer.StyleDropDown(_scaleModeMenu.DropDown, GlowTheme.Scale);
        DarkHdrMenuRenderer.StyleDropDown(_settingsMenu.DropDown, GlowTheme.Language);
        DarkHdrMenuRenderer.StyleDropDown(_diagnosticsMenu.DropDown, GlowTheme.Diagnostics);
        DarkHdrMenuRenderer.StyleDropDown(_slideshowMenu.DropDown, GlowTheme.Slideshow);
        DarkHdrMenuRenderer.StyleDropDown(_brightnessMenu.DropDown, GlowTheme.Brightness);

        _menuGlowHost.AttachToDropDown(_monitorMenu.DropDown, GlowTheme.Monitors);
        _menuGlowHost.AttachToDropDown(_scaleModeMenu.DropDown, GlowTheme.Scale);
        _menuGlowHost.AttachToDropDown(_settingsMenu.DropDown, GlowTheme.Language);
        _menuGlowHost.AttachToDropDown(_diagnosticsMenu.DropDown, GlowTheme.Diagnostics);
        _menuGlowHost.AttachToDropDown(_slideshowMenu.DropDown, GlowTheme.Slideshow);
        _menuGlowHost.AttachToDropDown(_brightnessMenu.DropDown, GlowTheme.Brightness);

        _brightnessSlider = new HdrBrightnessSliderControl(
            GetEffectiveExposure(),
            onLiveChange: exp =>
            {
                if (IsBlackoutActive) ClearBlackoutFlags();
                ApplySliderExposure(exp);
                RerenderAllSurfacesInPlace(refreshMonitors: false, log: false);
            },
            onCommit: exp =>
            {
                if (IsBlackoutActive) ClearBlackoutFlags();
                ApplySliderExposure(exp);
                Program.SaveConfig(_config);
                Program.Log($"Exposure set to {(int)MathF.Round(GetEffectiveExposure() * 100f)}% (NightBlend={_currentNightBlend:F2})");
                SyncSdrBackdropIfEnabled();
            });
        _brightnessTopSpacer = new MenuTopSpacerItem(6);
        _sliderHost = new ToolStripControlHost(_brightnessSlider)
        {
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            AutoSize = false,
            Size = _brightnessSlider.Size
        };
        _idleBlackoutSelector = new IdleBlackoutSelectorControl(_config.IdleBlackoutMinutes, mins =>
        {
            _config.IdleBlackoutMinutes = mins;
            Program.SaveConfig(_config);
            UpdateIdleBlackoutTimer();
        });
        _idleBlackoutHost = new ToolStripControlHost(_idleBlackoutSelector)
        {
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            AutoSize = false,
            Size = _idleBlackoutSelector.Size
        };
        _brightnessMenu.DropDown.Opening += (_, _) =>
        {
            float scale = DarkHdrMenuRenderer.GetTargetDpiScale(_brightnessMenu.DropDown);
            _brightnessTopSpacer.UpdateScale(scale);
            _brightnessSlider.UpdateScaledSize(scale);
            _sliderHost.Size = _brightnessSlider.Size;
            _idleBlackoutSelector.UpdateScaledSize(scale);
            _idleBlackoutHost.Size = _idleBlackoutSelector.Size;
        };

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
            else
                SdrBackdropSync.RestoreOriginalBackdrops();
        };

        _restoreOnExitItem = new ToolStripMenuItem(Strings.RestoreOnExit)
        {
            Checked = _config.RestoreWallpaperOnExit
        };
        _restoreOnExitItem.Click += (_, _) =>
        {
            _config.RestoreWallpaperOnExit = !_config.RestoreWallpaperOnExit;
            _restoreOnExitItem.Checked = _config.RestoreWallpaperOnExit;
            Program.SaveConfig(_config);
        };

        _contextMenuItem = new ToolStripMenuItem(Strings.ExplorerContextMenu)
        {
            Checked = Program.IsContextMenuEnabled()
        };
        _contextMenuItem.Click += (_, _) =>
        {
            bool next = !_contextMenuItem.Checked;
            Program.SetContextMenuEnabled(next);
            _contextMenuItem.Checked = Program.IsContextMenuEnabled();
        };

        _hotkeysItem = new ToolStripMenuItem(Strings.GlobalHotkeys)
        {
            Checked = _config.GlobalHotkeysEnabled
        };
        _hotkeysItem.Click += (_, _) =>
        {
            _config.GlobalHotkeysEnabled = !_config.GlobalHotkeysEnabled;
            _hotkeysItem.Checked = _config.GlobalHotkeysEnabled;
            ApplyHotkeysWithWarning(_config.GlobalHotkeysEnabled, notifyOnFailure: true);
            Program.SaveConfig(_config);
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

        _blackoutRootItem = new ToolStripMenuItem(Strings.OledBlackout);
        _blackoutRootItem.Click += (_, _) => ToggleOledBlackout();

        _reattachItem = new ToolStripMenuItem(Strings.Reattach);
        _reattachItem.Click += (_, _) => RebuildSurfaces(syncBackdrop: true);

        _copyDiagItem = new ToolStripMenuItem(Strings.CopyDiagnostics);
        _copyDiagItem.Click += (_, _) => CopyDiagnosticsToClipboard();

        _checkUpdatesItem = new ToolStripMenuItem(Strings.CheckUpdates);
        _checkUpdatesItem.Click += (_, _) => _ = CheckForUpdatesAsync();

        _openLogItem = new ToolStripMenuItem(Strings.OpenLog);
        _openLogItem.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo("notepad.exe", Program.GetLogPath()) { UseShellExecute = true }); }
            catch { }
        };

        _gammaHeaderItem = new ToolStripMenuItem(Strings.GammaHeader) { Enabled = false };
        _gammaOffItem = new ToolStripMenuItem(Strings.GammaOff);
        _gammaOffItem.Click += (_, _) => SetGlobalGammaCompensation("Off");
        _gamma22Item = new ToolStripMenuItem(Strings.Gamma22);
        _gamma22Item.Click += (_, _) => SetGlobalGammaCompensation("Gamma22");
        _gamma24Item = new ToolStripMenuItem(Strings.Gamma24);
        _gamma24Item.Click += (_, _) => SetGlobalGammaCompensation("Gamma24");

        _langHeaderItem = new ToolStripMenuItem(Strings.LanguageHeader) { Enabled = false };
        _langAutoItem = new ToolStripMenuItem(Strings.LanguageAuto);
        _langAutoItem.Click += (_, _) => SetLanguageOverride("Auto");
        _langRuItem = new ToolStripMenuItem("Русский");
        _langRuItem.Click += (_, _) => SetLanguageOverride("ru");
        _langEnItem = new ToolStripMenuItem("English");
        _langEnItem.Click += (_, _) => SetLanguageOverride("en");

        _settingsMenu.DropDownItems.Add(_autostartItem);
        _settingsMenu.DropDownItems.Add(_syncBackdropItem);
        _settingsMenu.DropDownItems.Add(_restoreOnExitItem);
        _settingsMenu.DropDownItems.Add(_contextMenuItem);
        _settingsMenu.DropDownItems.Add(_hotkeysItem);
        _settingsMenu.DropDownItems.Add(new ToolStripSeparator());
        _settingsMenu.DropDownItems.Add(_gammaHeaderItem);
        _settingsMenu.DropDownItems.Add(_gammaOffItem);
        _settingsMenu.DropDownItems.Add(_gamma22Item);
        _settingsMenu.DropDownItems.Add(_gamma24Item);
        _settingsMenu.DropDownItems.Add(new ToolStripSeparator());
        _settingsMenu.DropDownItems.Add(_langHeaderItem);
        _settingsMenu.DropDownItems.Add(_langAutoItem);
        _settingsMenu.DropDownItems.Add(_langRuItem);
        _settingsMenu.DropDownItems.Add(_langEnItem);

        _diagnosticsMenu.DropDownItems.Add(_reattachItem);
        _diagnosticsMenu.DropDownItems.Add(_copyDiagItem);
        _diagnosticsMenu.DropDownItems.Add(_openLogItem);
        _diagnosticsMenu.DropDownItems.Add(new ToolStripSeparator());
        _diagnosticsMenu.DropDownItems.Add(_checkUpdatesItem);

        _exitItem = new ToolStripMenuItem(Strings.Exit);
        _exitItem.Click += (_, _) => ExitThread();

        _contextMenu = new ContextMenuStrip();
        DarkHdrMenuRenderer.ApplyToMenu(_contextMenu);
        _menuGlowHost.AttachToDropDown(_contextMenu);
        _contextMenu.Opening += (_, _) => RefreshMenuState();
        _contextMenu.Items.Add(_statusItem);
        _contextMenu.Items.Add(new ToolStripSeparator());
        _contextMenu.Items.Add(_chooseFileItem);
        _contextMenu.Items.Add(_slideshowMenu);
        _contextMenu.Items.Add(_blackoutRootItem);
        _contextMenu.Items.Add(new ToolStripSeparator());
        _contextMenu.Items.Add(_brightnessMenu);
        _contextMenu.Items.Add(_monitorMenu);
        _contextMenu.Items.Add(_scaleModeMenu);
        _contextMenu.Items.Add(new ToolStripSeparator());
        _contextMenu.Items.Add(_settingsMenu);
        _contextMenu.Items.Add(_diagnosticsMenu);
        _contextMenu.Items.Add(new ToolStripSeparator());
        _contextMenu.Items.Add(_exitItem);

        _trayIcon = new NotifyIcon
        {
            Icon = _iconHandle,
            Text = "HDR Wallpaper",
            ContextMenuStrip = _contextMenu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => ChooseNewImage();

        if (_config.GlobalHotkeysEnabled)
            ApplyHotkeysWithWarning(true, notifyOnFailure: true);

        StartIpcServer();
        try
        {
            InitializeGraphics();
        }
        catch (Exception ex)
        {
            Program.Log($"Initial graphics initialization failed ({ex.Message}); watchdog will retry automatically.");
            DisposeGraphics();
        }
        UpdateSlideshowTimer();

        if (initialPerMonitorCmd.HasValue)
            ApplyPerMonitorCliCommand(initialPerMonitorCmd.Value.monitorName, initialPerMonitorCmd.Value.imagePath);

        if (HasAnyValidConfiguredImage())
        {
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
                ShowMonitorsWindow();
                _trayIcon.ShowBalloonTip(4000, "HDR Wallpaper", Strings.FirstRunBalloon, ToolTipIcon.Info);
            };
            firstRunTimer.Start();
        }
    }

    private bool HasAnyValidConfiguredImage()
    {
        if (!string.IsNullOrWhiteSpace(_config.ImagePath) && File.Exists(_config.ImagePath))
            return true;
        foreach (var kv in _config.PerMonitor)
        {
            if (!string.IsNullOrWhiteSpace(kv.Value.ImagePath) && File.Exists(kv.Value.ImagePath))
                return true;
        }
        return false;
    }

    private void StartIpcServer()
    {
        var token = _ipcCts.Token;
        Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        Program.IpcPipeName,
                        PipeDirection.In,
                        maxNumberOfServerInstances: 4,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(token).ConfigureAwait(false);

                    using var readCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                    readCts.CancelAfter(2000);

                    using var ms = new MemoryStream();
                    byte[] buf = new byte[4096];
                    int total = 0;
                    bool overflow = false;
                    while (true)
                    {
                        int n = await server.ReadAsync(buf.AsMemory(0, buf.Length), readCts.Token).ConfigureAwait(false);
                        if (n <= 0) break;
                        total += n;
                        if (total > 64 * 1024)
                        {
                            overflow = true;
                            break;
                        }
                        ms.Write(buf, 0, n);
                    }

                    if (!overflow && ms.Length > 0)
                    {
                        string json = Encoding.UTF8.GetString(ms.ToArray());
                        var args = JsonSerializer.Deserialize<string[]>(json);
                        if (args != null && args.Length > 0)
                        {
                            _eventWatcher.PostAction(() => HandleIpcArgs(args));
                        }
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (OperationCanceledException)
                {
                    // Per-client read timeout; move on to next client
                }
                catch (Exception ex)
                {
                    Program.Log($"IPC listener warning: {ex.Message}");
                    try { await Task.Delay(500, token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                }
            }
        }, token);
    }

    private bool ApplyPerMonitorCliCommand(string monitorQuery, string imagePath)
    {
        var monitors = QueryMonitors();
        var mon = monitors.FirstOrDefault(m =>
            m.FriendlyName.Contains(monitorQuery, StringComparison.OrdinalIgnoreCase)
            || m.DeviceName.Contains(monitorQuery, StringComparison.OrdinalIgnoreCase)
            || m.TargetPath.Equals(monitorQuery, StringComparison.OrdinalIgnoreCase));
        if (mon == null)
        {
            Program.Log($"--set-monitor: monitor '{monitorQuery}' not found");
            return false;
        }

        EnsureMonitorEnabled(mon, monitors);
        SetMonitorOverride(mon, cfg => cfg.ImagePath = imagePath);
        Program.SaveConfig(_config);
        return true;
    }

    private void HandleIpcArgs(string[] args)
    {
        Program.Log($"IPC received: {string.Join(" ", args)}");
        bool prevAllHdr = _config.AllHdr;
        string prevFilter = _config.MonitorFilter;
        string prevTarget = _config.MonitorTargetPath;
        int prevEnabledCount = _config.EnabledMonitorPaths.Count;

        bool changed = Program.ApplyCliOverrides(_config, args, out bool requestNext, out bool requestBlackout, out var perMonCmd);
        if (changed)
            Program.SaveConfig(_config);

        if (perMonCmd.HasValue)
        {
            if (ApplyPerMonitorCliCommand(perMonCmd.Value.monitorName, perMonCmd.Value.imagePath))
                changed = true;
        }

        if (requestBlackout)
        {
            ToggleOledBlackout();
            return;
        }
        if (requestNext)
        {
            AdvanceSlideshow();
            return;
        }

        if (!changed) return;

        bool monitorChanged = prevAllHdr != _config.AllHdr
            || prevEnabledCount != _config.EnabledMonitorPaths.Count
            || !string.Equals(prevFilter, _config.MonitorFilter, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(prevTarget, _config.MonitorTargetPath, StringComparison.OrdinalIgnoreCase);

        if (monitorChanged || _surfaces.Count == 0)
            RebuildSurfaces(syncBackdrop: true);
        else
            RefreshSurfacesOrRebuild(syncBackdrop: true);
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

    private void CheckWorkerWAndSdrHealth()
    {
        // Only suppress watchdog during OS-reported fullscreen/D3D states (never block on maximized desktop windows)
        if (_config.PauseInFullscreen && IsShellFullscreenNotificationState())
            return;

        if (_surfaces.Count == 0)
        {
            // Self-heal when an HDR TV/monitor wakes up or reconnects after an earlier empty rebuild
            if (!_hdrTestPatternActive && !HasAnyValidConfiguredImage()) return;
            var liveMonitors = QueryMonitors();
            var liveTargets = ResolveTargetMonitors(liveMonitors);
            if (liveTargets.Count > 0)
            {
                Program.Log($"Watchdog: {liveTargets.Count} target display(s) became active, rebuilding surfaces...");
                RebuildSurfaces(syncBackdrop: false);
            }
            return;
        }

        var host = FindExistingDesktopHost();
        if (host.HostHwnd == IntPtr.Zero)
        {
            Program.Log("Watchdog: Desktop host missing, rebuilding...");
            RebuildSurfaces(syncBackdrop: false);
            return;
        }

        foreach (var s in _surfaces)
        {
            if (s.Hwnd == IntPtr.Zero
                || !Native.IsWindow(s.Hwnd)
                || !Native.IsWindowVisible(s.Hwnd)
                || Native.GetParent(s.Hwnd) != host.HostHwnd)
            {
                Program.Log($"Watchdog: surface on {s.Monitor.FriendlyName} drifted/detached, healing...");
                RebuildSurfaces(syncBackdrop: false);
                return;
            }

            if (host.IsRaised24H2 && host.InsertAfterHwnd != IntPtr.Zero)
            {
                bool behindIcons = IsWindowBehind(s.Hwnd, host.InsertAfterHwnd);
                bool buriedBehindWorkerW = host.ChildWorkerWHwnd != IntPtr.Zero && IsWindowBehind(s.Hwnd, host.ChildWorkerWHwnd);
                if (!behindIcons || buriedBehindWorkerW)
                {
                    Program.Log($"Watchdog: 24H2 Z-order drifted on {s.Monitor.FriendlyName}, re-anchoring behind SHELLDLL_DefView");
                    Native.SetWindowPos(s.Hwnd, host.InsertAfterHwnd, 0, 0, 0, 0,
                        Native.SWP_NOACTIVATE | Native.SWP_NOMOVE | Native.SWP_NOSIZE);
                }
            }
        }

        // Detect HDR toggle (Win+Alt+B), resolution/layout changes, or Windows SDR brightness slider movement
        var currentMonitors = QueryMonitors();
        var desiredTargets = ResolveTargetMonitors(currentMonitors);
        if (desiredTargets.Count != _surfaces.Count)
        {
            Program.Log("Watchdog: active target monitor count changed, rebuilding...");
            RebuildSurfaces(syncBackdrop: false);
            return;
        }

        bool sdrChanged = false;
        foreach (var s in _surfaces)
        {
            var match = desiredTargets.FirstOrDefault(m => m.TargetPath.Equals(s.Monitor.TargetPath, StringComparison.OrdinalIgnoreCase));
            if (match == null || match.Bounds != s.Monitor.Bounds || match.HdrEnabled != s.Monitor.HdrEnabled)
            {
                Program.Log($"Watchdog: monitor topology or HDR state changed on {s.Monitor.FriendlyName}, rebuilding...");
                RebuildSurfaces(syncBackdrop: false);
                return;
            }

            if (MathF.Abs(match.SdrWhiteScRgb - s.Monitor.SdrWhiteScRgb) > 0.01f)
            {
                s.Monitor.SdrWhiteScRgb = match.SdrWhiteScRgb;
                s.Monitor.MaxLuminanceNits = match.MaxLuminanceNits;
                sdrChanged = true;
            }
        }
        if (sdrChanged)
        {
            Program.Log("Watchdog: Windows SDR brightness slider changed, updating HDR surfaces");
            RerenderAllSurfacesInPlace(refreshMonitors: false, log: false);
        }
    }

    private static bool IsWindowBehind(IntPtr targetHwnd, IntPtr referenceHwnd)
    {
        IntPtr cur = Native.GetWindow(referenceHwnd, Native.GW_HWNDNEXT);
        while (cur != IntPtr.Zero)
        {
            if (cur == targetHwnd) return true;
            cur = Native.GetWindow(cur, Native.GW_HWNDNEXT);
        }
        return false;
    }

    private static bool IsShellFullscreenNotificationState()
    {
        try
        {
            return Native.SHQueryUserNotificationState(out int state) == 0
                && (state == 2 || state == 3 || state == 4);
        }
        catch
        {
            return false;
        }
    }

    private bool IsFullscreenAppActive()
    {
        try
        {
            if (IsShellFullscreenNotificationState())
                return true;

            // Detect borderless-windowed DX12/Vulkan games that do not trigger SHQueryUserNotificationState
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;

            IntPtr shell = Native.GetShellWindow();
            IntPtr desktop = Native.GetDesktopWindow();
            if (fg == shell || fg == desktop) return false;

            var clsBuf = new StringBuilder(64);
            if (Native.GetClassName(fg, clsBuf, clsBuf.Capacity) > 0)
            {
                string cls = clsBuf.ToString();
                if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd"
                    || cls == _wndClassName)
                    return false;
            }

            // Exclude normal/maximized desktop windows (browsers, IDEs, Explorer) that carry WS_CAPTION or WS_THICKFRAME,
            // which otherwise cover Screen.Bounds when taskbar auto-hide is enabled or on secondary monitors without taskbar.
            long style = Native.GetWindowLongPtr(fg, Native.GWL_STYLE).ToInt64();
            bool hasCaption = (style & Native.WS_CAPTION) == Native.WS_CAPTION;
            bool hasThickFrame = (style & Native.WS_THICKFRAME) != 0;
            if (hasCaption || hasThickFrame)
                return false;

            Native.RECT rc;
            bool gotRect = Native.DwmGetWindowAttribute(fg, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out rc, Marshal.SizeOf<Native.RECT>()) == 0
                        || Native.GetWindowRect(fg, out rc);
            if (gotRect)
            {
                int w = rc.Right - rc.Left;
                int h = rc.Bottom - rc.Top;
                if (w > 0 && h > 0)
                {
                    var scr = Screen.FromHandle(fg).Bounds;
                    if (rc.Left <= scr.Left + 2 && rc.Top <= scr.Top + 2
                        && rc.Right >= scr.Right - 2 && rc.Bottom >= scr.Bottom - 2)
                        return true;
                }
            }
        }
        catch { }
        return false;
    }

    private void OnSlideshowTimerTick()
    {
        if (IsBlackoutActive || _hdrTestPatternActive) return;
        if (_config.PauseInFullscreen && IsFullscreenAppActive())
        {
            Program.Log("Slideshow tick skipped (fullscreen game/app active)");
            return;
        }
        AdvanceSlideshow();
    }

    private void OnGlobalHotkey(int id)
    {
        if (id == 1)
            ToggleOledBlackout();
        else if (id == 2)
            AdvanceSlideshow();
    }

    private void ApplyHotkeysWithWarning(bool enabled, bool notifyOnFailure)
    {
        var (okB, okN) = _eventWatcher.UpdateHotkeys(enabled);
        if (!enabled || !notifyOnFailure || (okB && okN))
            return;

        var failed = new List<string>();
        if (!okB) failed.Add("Ctrl+Shift+Alt+B");
        if (!okN) failed.Add("Ctrl+Shift+Alt+N");
        _trayIcon.ShowBalloonTip(4500, "Windows HDR Wallpaper",
            Strings.HotkeyRegisterFailed(string.Join(", ", failed)), ToolTipIcon.Warning);
    }

    private void ApplySliderExposure(float targetEffectiveExp)
    {
        float exp = Math.Clamp(targetEffectiveExp, 0.10f, 1.50f);
        if (!_config.NightModeEnabled || _currentNightBlend <= 0.001f)
        {
            _config.Exposure = exp;
            return;
        }
        if (_currentNightBlend >= 0.999f)
        {
            _config.NightExposure = exp;
            return;
        }

        // Solve linear blend effective = day * (1 - b) + night * b without sudden jumps on the transition ramp
        float b = _currentNightBlend;
        float invB = 1.0f - b;
        if (b >= 0.5f)
        {
            float rawNight = (exp - _config.Exposure * invB) / b;
            float clampedNight = Math.Clamp(rawNight, 0.10f, 1.50f);
            _config.NightExposure = clampedNight;
            if (MathF.Abs(clampedNight - rawNight) > 0.001f)
                _config.Exposure = Math.Clamp((exp - clampedNight * b) / invB, 0.10f, 1.50f);
        }
        else
        {
            float rawDay = (exp - _config.NightExposure * b) / invB;
            float clampedDay = Math.Clamp(rawDay, 0.10f, 1.50f);
            _config.Exposure = clampedDay;
            if (MathF.Abs(clampedDay - rawDay) > 0.001f)
                _config.NightExposure = Math.Clamp((exp - clampedDay * invB) / b, 0.10f, 1.50f);
        }
    }

    private float GetEffectiveExposure()
    {
        if (IsBlackoutActive) return 0f;
        return EngineMath.ComputeEffectiveExposure(_config, null, _currentNightBlend, _nightPreviewOverride?.exposure);
    }

    private float GetEffectiveExposureForMonitor(MonitorTarget mon)
    {
        if (IsBlackoutActive) return 0f;
        _config.PerMonitor.TryGetValue(mon.TargetPath, out var mc);
        return EngineMath.ComputeEffectiveExposure(_config, mc, _currentNightBlend, _nightPreviewOverride?.exposure);
    }

    private float GetEffectivePeakNitsCap()
    {
        return EngineMath.ComputeEffectivePeakNitsCap(_config, null, _currentNightBlend, _nightPreviewOverride?.peakCap);
    }

    private float GetEffectivePeakNitsCapForMonitor(MonitorTarget mon)
    {
        _config.PerMonitor.TryGetValue(mon.TargetPath, out var mc);
        return EngineMath.ComputeEffectivePeakNitsCap(_config, mc, _currentNightBlend, _nightPreviewOverride?.peakCap);
    }

    private bool IsFullScreenBlackoutMode => !string.Equals(_config.BlackoutScope, "Wallpaper", StringComparison.OrdinalIgnoreCase);

    private void ClearBlackoutFlags()
    {
        _manualBlackout = false;
        _idleBlackout = false;
        _idleBlackoutTimer.Interval = 5000;
        BlackoutOverlay.DismissAll();
    }

    private void ApplyActiveBlackoutPresentation(bool isIdleMode)
    {
        RenderBlackoutToAllSurfaces();
        if (IsFullScreenBlackoutMode)
        {
            var mons = _surfaces.Select(s => s.Monitor).ToList();
            if (mons.Count == 0)
                mons = ResolveTargetMonitors(QueryMonitors());
            BlackoutOverlay.ShowForMonitors(mons, isIdleMode, ExitBlackoutFromOverlay);
        }
        else
        {
            BlackoutOverlay.DismissAll();
            if (_config.SyncBlackoutBackdrop && _surfaces.Count > 0)
                SdrBackdropSync.SyncSolidBlackBackdropAsync(_surfaces.Select(s => s.Monitor).ToList(), _eventWatcher.PostAction);
        }
    }

    private void ExitBlackoutFromOverlay()
    {
        if (!IsBlackoutActive) return;
        bool wasWallpaperBackdropSynced = !IsFullScreenBlackoutMode && _config.SyncBlackoutBackdrop;
        ClearBlackoutFlags();
        Program.Log("OLED Blackout exited on user interaction");
        RerenderAllSurfacesInPlace(refreshMonitors: false, log: false);
        if (wasWallpaperBackdropSynced)
            RestoreBackdropAfterBlackout();
        UpdateActiveStatus();
    }

    private void UpdateIdleBlackoutTimer()
    {
        if (_config.IdleBlackoutMinutes > 0)
        {
            _idleBlackoutTimer.Interval = _idleBlackout ? 250 : 5000;
            if (!_idleBlackoutTimer.Enabled)
                _idleBlackoutTimer.Start();
        }
        else
        {
            _idleBlackoutTimer.Stop();
            if (_idleBlackout)
            {
                _idleBlackout = false;
                if (!_manualBlackout)
                {
                    BlackoutOverlay.DismissAll();
                    RerenderAllSurfacesInPlace(refreshMonitors: false, log: false);
                    RestoreBackdropAfterBlackout();
                }
            }
        }
    }

    private static uint GetUserIdleTimeMs()
    {
        var lii = new Native.LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<Native.LASTINPUTINFO>() };
        if (!Native.GetLastInputInfo(ref lii))
            return 0;
        return unchecked((uint)Environment.TickCount - lii.dwTime);
    }

    private void OnIdleBlackoutTick()
    {
        if (_idleBlackout)
        {
            if (GetUserIdleTimeMs() < 1500u)
            {
                _idleBlackout = false;
                _idleBlackoutTimer.Interval = 5000;
                Program.Log("Idle OLED Blackout exited on user input");
                if (!_manualBlackout)
                {
                    BlackoutOverlay.DismissAll();
                    RerenderAllSurfacesInPlace(refreshMonitors: false, log: false);
                    if (!IsFullScreenBlackoutMode)
                        RestoreBackdropAfterBlackout();
                }
                UpdateActiveStatus();
            }
            return;
        }

        if (_config.IdleBlackoutMinutes <= 0 || _manualBlackout || _hdrTestPatternActive || _surfaces.Count == 0)
            return;

        uint thresholdMs = (uint)_config.IdleBlackoutMinutes * 60_000u;
        if (GetUserIdleTimeMs() >= thresholdMs)
        {
            if (_config.PauseInFullscreen && IsFullscreenAppActive())
                return;

            _idleBlackout = true;
            _idleBlackoutTimer.Interval = 250;
            Program.Log($"Idle OLED Blackout activated after {_config.IdleBlackoutMinutes} min of inactivity (scope={_config.BlackoutScope})");
            ApplyActiveBlackoutPresentation(isIdleMode: true);
            UpdateActiveStatus();
        }
    }

    private void RestoreBackdropAfterBlackout()
    {
        if (!_config.SyncBlackoutBackdrop) return;
        if (_config.SyncTaskbarBackdrop)
            SyncSdrBackdropIfEnabled();
        else
            SdrBackdropSync.RestoreOriginalBackdrops();
    }

    private void ToggleOledBlackout()
    {
        if (IsBlackoutActive)
        {
            bool restoreWallpaperBackdrop = !IsFullScreenBlackoutMode && _config.SyncBlackoutBackdrop;
            ClearBlackoutFlags();
            Program.Log("OLED Blackout disabled");
            RerenderAllSurfacesInPlace(refreshMonitors: false, log: false);
            if (restoreWallpaperBackdrop)
                RestoreBackdropAfterBlackout();
        }
        else
        {
            _manualBlackout = true;
            _idleBlackout = false;
            Program.Log($"OLED Blackout enabled (pure 0.0 black, scope={_config.BlackoutScope})");
            ApplyActiveBlackoutPresentation(isIdleMode: false);
        }
        UpdateActiveStatus();
    }

    private void ToggleHdrTestPattern()
    {
        _hdrTestPatternActive = !_hdrTestPatternActive;
        Program.Log(_hdrTestPatternActive ? "10-bit HDR Test Pattern enabled" : "10-bit HDR Test Pattern disabled");
        if (_hdrTestPatternActive)
        {
            ClearBlackoutFlags();
            if (_surfaces.Count == 0)
                RebuildSurfaces(syncBackdrop: false);
            else
                RerenderAllSurfacesInPlace(refreshMonitors: true, log: false);
        }
        else
        {
            if (HasAnyValidConfiguredImage())
            {
                RefreshSurfacesOrRebuild(syncBackdrop: false);
            }
            else
            {
                foreach (var s in _surfaces) s.Dispose();
                _surfaces.Clear();
                _dcompDevice?.Commit();
                UpdateStatusText(Strings.NoFileSelected);
            }
        }
        _monitorsForm?.ScheduleRebuildCards();
        UpdateActiveStatus();
    }

    private void RenderBlackoutToAllSurfaces()
    {
        if (_d3dContext == null || _dcompDevice == null || _surfaces.Count == 0) return;
        try
        {
            foreach (var s in _surfaces)
            {
                _d3dContext.OMSetRenderTargets(s.Rtv);
                _d3dContext.ClearRenderTargetView(s.Rtv, new Color4(0, 0, 0, 1));
                s.SwapChain.Present(0, PresentFlags.None).CheckError();
            }
            _dcompDevice.Commit();
        }
        catch (Exception ex)
        {
            Program.Log($"Blackout render failed ({ex.Message}), rebuilding...");
            RebuildSurfaces(syncBackdrop: false);
        }
    }

    private void OnNightModeTimerTick()
    {
        float nextBlend = NightModeCalculator.ComputeNightBlend(_config, DateTime.Now);
        if (MathF.Abs(nextBlend - _currentNightBlend) < 0.01f)
            return;

        if (_config.PauseInFullscreen && IsFullscreenAppActive())
            return;

        bool reachedEndpoint = (_currentNightBlend < 0.99f && nextBlend >= 0.99f)
                            || (_currentNightBlend > 0.01f && nextBlend <= 0.01f);
        _currentNightBlend = nextBlend;
        if (!IsBlackoutActive && !_hdrTestPatternActive && _surfaces.Count > 0)
        {
            RerenderAllSurfacesInPlace(refreshMonitors: false, log: false);
            if (reachedEndpoint)
            {
                Program.Log($"OLED Night Mode ramp completed (blend={_currentNightBlend:F2}, effExposure={(int)MathF.Round(GetEffectiveExposure() * 100f)}%)");
                SyncSdrBackdropIfEnabled();
            }
        }
    }

    private void OnPixelShiftTimerTick()
    {
        if (!_config.PixelShiftEnabled || IsBlackoutActive || _hdrTestPatternActive || _surfaces.Count == 0)
            return;
        if (_config.PauseInFullscreen && IsFullscreenAppActive())
            return;

        _pixelShiftStep = (_pixelShiftStep + 1) % EngineMath.PixelShiftOrbit.Length;
        RerenderAllSurfacesInPlace(refreshMonitors: false, log: false);
    }

    private void ScheduleRebuildOnUiThread()
    {
        _rebuildTimer.Stop();
        _rebuildTimer.Start();
    }

    private void DisposeGraphics()
    {
        _menuGlowHost.DisposeCachedShaders();
        SdrBackdropSync.DisposeCache();

        foreach (var s in _surfaces) s.Dispose();
        _surfaces.Clear();

        foreach (var img in _imageCache.Values) img.Dispose();
        _imageCache.Clear();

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

        _vs = _d3dDevice.CreateVertexShader(CompiledShaders.WallpaperVS);
        _ps = _d3dDevice.CreatePixelShader(CompiledShaders.WallpaperPS);

        _sampler = _d3dDevice.CreateSamplerState(new SamplerDescription
        {
            Filter = Filter.Anisotropic,
            AddressU = TextureAddressMode.Clamp,
            AddressV = TextureAddressMode.Clamp,
            AddressW = TextureAddressMode.Clamp,
            MaxAnisotropy = 8,
            ComparisonFunc = ComparisonFunction.Never,
            MinLOD = 0f,
            MaxLOD = float.MaxValue
        });

        _cb = _d3dDevice.CreateBuffer(new BufferDescription(
            (uint)Marshal.SizeOf<ShaderParams>(),
            BindFlags.ConstantBuffer,
            ResourceUsage.Dynamic,
            CpuAccessFlags.Write));
    }

    private LoadedHdrImage? GetOrLoadImage(string path, bool interactive)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;

        string fullPath = Path.GetFullPath(path);
        if (_imageCache.TryGetValue(fullPath, out var existing))
            return existing;

        try
        {
            var img = HdrImageLoader.Load(_d3dDevice!, _d3dContext!, fullPath);
            _imageCache[fullPath] = img;
            Program.Log($"Loaded: {img.Description}");
            CompactManagedHeap();
            return img;
        }
        catch (Exception ex)
        {
            Program.Log($"Failed to load image '{fullPath}': {ex.Message}");
            if (interactive)
            {
                MessageBox.Show($"{Strings.LoadErrorPrefix}\n{ex.Message}",
                    "HDR Wallpaper", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return null;
        }
    }

    private void PruneUnusedCachedImages()
    {
        var activeImages = new HashSet<LoadedHdrImage>(_surfaces.Where(s => s.Image != null).Select(s => s.Image!));
        var staleKeys = _imageCache.Where(kv => !activeImages.Contains(kv.Value)).Select(kv => kv.Key).ToList();
        foreach (var k in staleKeys)
        {
            _imageCache[k].Dispose();
            _imageCache.Remove(k);
        }
    }

    private void ScheduleIdleTextureEviction()
    {
        _cacheEvictTimer.Stop();
        if (_imageCache.Count > 0)
            _cacheEvictTimer.Start();
    }

    private void EvictIdleTextureCache()
    {
        _cacheEvictTimer.Stop();
        if (_imageCache.Count == 0) return;

        // Keep textures resident while the user is actively interacting with the menu/setup window
        // or while an OLED Night Mode transition ramp is actively updating every 60s
        if (_contextMenu.Visible
            || (_monitorsForm != null && !_monitorsForm.IsDisposed && _monitorsForm.Visible)
            || (_config.NightModeEnabled && _currentNightBlend > 0.001f && _currentNightBlend < 0.999f))
        {
            _cacheEvictTimer.Start();
            return;
        }

        foreach (var s in _surfaces)
            s.Image = null;

        int freed = _imageCache.Count;
        foreach (var img in _imageCache.Values)
            img.Dispose();
        _imageCache.Clear();

        TrimGraphicsDriverMemory();
        Program.Log($"Idle VRAM trim: evicted {freed} cached source texture(s); SwapChains remain active at 0% GPU");
    }

    private bool EnsureSurfaceImagesLoaded()
    {
        if (_d3dDevice == null || _d3dDevice.DeviceRemovedReason.Failure)
            return false;

        foreach (var s in _surfaces)
        {
            if (s.Image != null) continue;
            string p = string.IsNullOrWhiteSpace(s.ImagePath) ? ResolveImagePathForMonitor(s.Monitor) : s.ImagePath;
            var img = GetOrLoadImage(p, interactive: false);
            if (img == null) return false;
            s.ImagePath = p;
            s.ImageShortTag = img.ShortTag;
            s.Image = img;
        }
        return true;
    }

    private string ResolveImagePathForMonitor(MonitorTarget mon)
    {
        if (_config.PerMonitor.TryGetValue(mon.TargetPath, out var mc)
            && !string.IsNullOrWhiteSpace(mc.ImagePath)
            && File.Exists(mc.ImagePath))
        {
            return mc.ImagePath;
        }
        return _config.ImagePath;
    }

    private string ResolveScaleModeForMonitor(MonitorTarget mon)
    {
        if (_config.PerMonitor.TryGetValue(mon.TargetPath, out var mc) && !string.IsNullOrWhiteSpace(mc.ScaleMode))
            return mc.ScaleMode;
        return _config.ScaleMode;
    }

    private string ResolveGammaModeForMonitor(MonitorTarget mon)
    {
        if (_config.PerMonitor.TryGetValue(mon.TargetPath, out var mc) && !string.IsNullOrWhiteSpace(mc.GammaCompensation))
            return mc.GammaCompensation;
        return _config.GammaCompensation;
    }

    private static float GammaModeToValue(string mode) => mode switch
    {
        "Gamma22" => 2.2f,
        "Gamma24" => 2.4f,
        _ => 0.0f
    };

    private List<MonitorTarget> ResolveTargetMonitors(List<MonitorTarget> allMonitors)
    {
        if (_config.AllHdr)
            return allMonitors.Where(m => m.HdrEnabled).ToList();

        if (_config.EnabledMonitorPaths.Count > 0)
        {
            var set = new HashSet<string>(_config.EnabledMonitorPaths, StringComparer.OrdinalIgnoreCase);
            return allMonitors.Where(m => set.Contains(m.TargetPath)).ToList();
        }

        if (!string.IsNullOrWhiteSpace(_config.MonitorTargetPath))
        {
            var matched = allMonitors.Where(m => m.TargetPath.Equals(_config.MonitorTargetPath, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matched.Count > 0) return matched;
        }

        if (!string.IsNullOrWhiteSpace(_config.MonitorFilter))
        {
            return allMonitors.Where(m => m.FriendlyName.Contains(_config.MonitorFilter, StringComparison.OrdinalIgnoreCase)
                                       || m.DeviceName.Contains(_config.MonitorFilter, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        return new List<MonitorTarget>();
    }

    private void EnsureMonitorEnabled(MonitorTarget mon, List<MonitorTarget> allMonitors)
    {
        if (_config.AllHdr)
        {
            if (mon.HdrEnabled) return; // Already included in AllHdr
            // Convert AllHdr into explicit list including all HDR monitors + this chosen monitor
            var paths = allMonitors.Where(m => m.HdrEnabled).Select(m => m.TargetPath).ToList();
            if (!paths.Contains(mon.TargetPath, StringComparer.OrdinalIgnoreCase))
                paths.Add(mon.TargetPath);
            _config.AllHdr = false;
            _config.EnabledMonitorPaths = paths;
            return;
        }

        var currentTargets = ResolveTargetMonitors(allMonitors);
        var list = currentTargets.Select(m => m.TargetPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (!list.Contains(mon.TargetPath, StringComparer.OrdinalIgnoreCase))
            list.Add(mon.TargetPath);
        _config.EnabledMonitorPaths = list;
        _config.MonitorTargetPath = list.Count == 1 ? list[0] : "";
    }

    private void ToggleMonitorEnabled(MonitorTarget mon, List<MonitorTarget> allMonitors)
    {
        var currentTargets = ResolveTargetMonitors(allMonitors);
        var list = currentTargets.Select(m => m.TargetPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        bool wasActive = list.Contains(mon.TargetPath, StringComparer.OrdinalIgnoreCase);

        if (wasActive)
            list.RemoveAll(p => p.Equals(mon.TargetPath, StringComparison.OrdinalIgnoreCase));
        else
            list.Add(mon.TargetPath);

        _config.AllHdr = false;
        _config.EnabledMonitorPaths = list;
        _config.MonitorTargetPath = list.Count == 1 ? list[0] : "";
        if (list.Count == 1)
        {
            var only = allMonitors.FirstOrDefault(m => m.TargetPath.Equals(list[0], StringComparison.OrdinalIgnoreCase));
            _config.MonitorFilter = only?.FriendlyName ?? "";
        }
        else if (list.Count == 0)
        {
            _config.MonitorFilter = "";
        }
    }

    private void SetMonitorOverride(MonitorTarget mon, Action<MonitorWallpaperConfig> mutate)
    {
        if (!_config.PerMonitor.TryGetValue(mon.TargetPath, out var mc))
        {
            mc = new MonitorWallpaperConfig { FriendlyName = mon.FriendlyName };
            _config.PerMonitor[mon.TargetPath] = mc;
        }
        mc.FriendlyName = mon.FriendlyName;
        mutate(mc);

        // Clean up empty override objects
        if (string.IsNullOrWhiteSpace(mc.ImagePath)
            && string.IsNullOrWhiteSpace(mc.ScaleMode)
            && string.IsNullOrWhiteSpace(mc.GammaCompensation)
            && !mc.Exposure.HasValue
            && !mc.PeakNitsCap.HasValue
            && string.IsNullOrWhiteSpace(mc.SlideshowFolder))
        {
            _config.PerMonitor.Remove(mon.TargetPath);
        }
    }

    // Zero-flicker update when active monitor set is unchanged; rebuilds only if monitor topology/selection changed
    private void RefreshSurfacesOrRebuild(bool syncBackdrop)
    {
        if (_d3dDevice == null || _d3dDevice.DeviceRemovedReason.Failure)
        {
            RebuildSurfaces(syncBackdrop: syncBackdrop);
            return;
        }

        var allMonitors = QueryMonitors();
        var desiredTargets = ResolveTargetMonitors(allMonitors);

        bool sameMonitors = desiredTargets.Count == _surfaces.Count && desiredTargets.Count > 0;
        if (sameMonitors)
        {
            var activePaths = new HashSet<string>(_surfaces.Select(s => s.Monitor.TargetPath), StringComparer.OrdinalIgnoreCase);
            foreach (var t in desiredTargets)
            {
                if (!activePaths.Contains(t.TargetPath))
                {
                    sameMonitors = false;
                    break;
                }
            }
        }

        if (!sameMonitors)
        {
            RebuildSurfaces(syncBackdrop: syncBackdrop);
            return;
        }

        bool anyRendered = false;
        try
        {
            foreach (var s in _surfaces)
            {
                string desiredPath = ResolveImagePathForMonitor(s.Monitor);
                var img = GetOrLoadImage(desiredPath, interactive: false);
                if (img == null)
                {
                    RebuildSurfaces(syncBackdrop: syncBackdrop);
                    return;
                }
                s.ImagePath = desiredPath;
                s.ImageShortTag = img.ShortTag;
                s.Image = img;
                RenderSurface(s);
                anyRendered = true;
            }
        }
        catch (Exception ex)
        {
            Program.Log($"RefreshSurfacesOrRebuild render error ({ex.Message}), rebuilding...");
            RebuildSurfaces(syncBackdrop: syncBackdrop);
            return;
        }

        if (anyRendered)
        {
            _dcompDevice?.Commit();
            PruneUnusedCachedImages();
            if (syncBackdrop)
                SyncSdrBackdropIfEnabled();
            else
                TrimGraphicsDriverMemory();
            ScheduleIdleTextureEviction();
            UpdateActiveStatus();
        }
    }

    private void RerenderAllSurfacesInPlace(bool refreshMonitors = true, bool log = true)
    {
        if (_dcompDevice == null || _surfaces.Count == 0)
            return;

        if (_d3dDevice == null || _d3dDevice.DeviceRemovedReason.Failure)
        {
            RebuildSurfaces(syncBackdrop: false);
            return;
        }

        if (IsBlackoutActive)
        {
            RenderBlackoutToAllSurfaces();
            UpdateActiveStatus();
            return;
        }

        if (!_hdrTestPatternActive && !EnsureSurfaceImagesLoaded())
        {
            RebuildSurfaces(syncBackdrop: false);
            return;
        }

        if (refreshMonitors)
        {
            var sdrMap = QuerySdrWhiteLevelsOnly();
            foreach (var s in _surfaces)
            {
                if (sdrMap.TryGetValue(s.Monitor.DeviceName, out float newSdr))
                    s.Monitor.SdrWhiteScRgb = newSdr;
            }
        }

        try
        {
            foreach (var s in _surfaces)
            {
                if (_hdrTestPatternActive || s.Image != null)
                    RenderSurface(s);
            }

            _dcompDevice.Commit();
        }
        catch (Exception ex)
        {
            Program.Log($"RerenderAllSurfacesInPlace failed ({ex.Message}), rebuilding...");
            RebuildSurfaces(syncBackdrop: false);
            return;
        }

        ScheduleIdleTextureEviction();
        if (log)
            Program.Log($"Re-rendered {_surfaces.Count} surface(s) in place (GammaComp={_config.GammaCompensation}, Scale={_config.ScaleMode}, PeakCap={_config.PeakNitsCap:F0})");
        UpdateActiveStatus();
    }

    private void SyncSdrBackdropIfEnabled()
    {
        if (!_config.SyncTaskbarBackdrop || _d3dDevice == null || _d3dContext == null || _sampler == null || _surfaces.Count == 0)
            return;

        try
        {
            if (IsBlackoutActive || _hdrTestPatternActive)
                return;

            if (!EnsureSurfaceImagesLoaded())
                return;

            var jobs = new List<BackdropSyncItem>(_surfaces.Count);

            for (int i = 0; i < _surfaces.Count; i++)
            {
                var s = _surfaces[i];
                if (s.Image == null) continue;
                jobs.Add(new BackdropSyncItem(
                    s.Monitor,
                    s.Image,
                    GetEffectiveExposureForMonitor(s.Monitor),
                    GetEffectivePeakNitsCapForMonitor(s.Monitor),
                    ResolveScaleModeForMonitor(s.Monitor)));
            }

            if (jobs.Count > 0)
            {
                SdrBackdropSync.SyncBatchAsync(_d3dDevice, _d3dContext, _sampler, jobs, _eventWatcher.PostAction);
                TrimGraphicsDriverMemory();
                ScheduleIdleTextureEviction();
            }
        }
        catch (Exception ex)
        {
            Program.Log($"SDR backdrop sync warning: {ex.Message}");
        }
    }

    private void RebuildSurfaces(bool allowDeviceResetRetry = true, bool syncBackdrop = false)
    {
        _currentNightBlend = NightModeCalculator.ComputeNightBlend(_config, DateTime.Now);

        foreach (var s in _surfaces) s.Dispose();
        _surfaces.Clear();

        if (_d3dDevice == null || _d3dDevice.DeviceRemovedReason.Failure)
        {
            Program.Log("D3D11 device lost or uninitialized, (re)creating device...");
            try
            {
                InitializeGraphics();
            }
            catch (Exception ex)
            {
                Program.Log($"Graphics initialization failed ({ex.Message}); will retry on next watchdog cycle.");
                DisposeGraphics();
                UpdateStatusText(Strings.WaitingHdrMonitor);
                return;
            }
        }

        if (_d3dDevice == null || _d3dContext == null || _dxgiFactory == null || _dcompDevice == null)
        {
            UpdateStatusText(Strings.NoFileSelected);
            return;
        }

        if (!_hdrTestPatternActive && !HasAnyValidConfiguredImage())
        {
            PruneUnusedCachedImages();
            UpdateStatusText(Strings.NoFileSelected);
            return;
        }

        var monitors = QueryMonitors();
        var targets = ResolveTargetMonitors(monitors);

        // Immediately restore original Windows wallpapers on any monitors that were previously synced but are no longer active
        var activeRects = new HashSet<Rectangle>(targets.Select(t => t.Bounds));
        SdrBackdropSync.RestoreInactiveMonitors(activeRects);

        if (targets.Count == 0)
        {
            PruneUnusedCachedImages();
            Program.Log($"No matching monitor (AllHdr={_config.AllHdr}, Filter='{_config.MonitorFilter}', Enabled={_config.EnabledMonitorPaths.Count})");
            UpdateStatusText(Strings.WaitingHdrMonitor);
            return;
        }

        _currentHost = FindOrSpawnDesktopHost();
        if (_currentHost.HostHwnd == IntPtr.Zero)
        {
            Program.Log("Desktop host (WorkerW / Progman) not found");
            UpdateStatusText(Strings.WorkerWError);
            return;
        }

        Program.Log($"Desktop host mode: {(_currentHost.IsRaised24H2 ? "Win11 24H2+ Raised Progman" : "Classic WorkerW")} (host=0x{_currentHost.HostHwnd.ToInt64():X})");

        bool deviceLost = false;
        foreach (var mon in targets)
        {
            string imgPath = ResolveImagePathForMonitor(mon);
            var img = GetOrLoadImage(imgPath, interactive: false);
            if (img == null && !_hdrTestPatternActive) continue;

            try
            {
                var surf = CreateSurface(_currentHost, mon);
                surf.ImagePath = img != null ? imgPath : "";
                surf.ImageShortTag = img?.ShortTag ?? "";
                surf.Image = img;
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
            try
            {
                InitializeGraphics();
            }
            catch (Exception ex)
            {
                Program.Log($"Graphics reset retry failed ({ex.Message}); will retry on next watchdog cycle.");
                DisposeGraphics();
                UpdateStatusText(Strings.WaitingHdrMonitor);
                return;
            }
            RebuildSurfaces(allowDeviceResetRetry: false, syncBackdrop: syncBackdrop);
            return;
        }

        var commitRes = _dcompDevice.Commit();
        if (commitRes.Failure)
            Program.Log($"DComp Commit failed: 0x{commitRes.Code:X}");

        PruneUnusedCachedImages();

        if (syncBackdrop)
            SyncSdrBackdropIfEnabled();
        else
            TrimGraphicsDriverMemory();

        ScheduleIdleTextureEviction();
        UpdateActiveStatus();
    }

    private void TrimGraphicsDriverMemory()
    {
        try
        {
            _d3dContext?.ClearState();
            _d3dContext?.Flush();
            if (_d3dDevice != null)
            {
                using var dxgi3 = _d3dDevice.QueryInterfaceOrNull<IDXGIDevice3>();
                dxgi3?.Trim();
            }
        }
        catch { }
    }

    private void UpdateActiveStatus()
    {
        if (_surfaces.Count == 0)
        {
            UpdateStatusText(HasAnyValidConfiguredImage() ? Strings.NoActiveScreens : Strings.NoFileSelected);
            return;
        }

        if (IsBlackoutActive)
        {
            string tag = _idleBlackout && !_manualBlackout ? Strings.IdleBlackoutTag : Strings.BlackoutTag;
            UpdateStatusText($"{tag} ({_surfaces.Count})");
            return;
        }

        if (_hdrTestPatternActive)
        {
            UpdateStatusText($"{Strings.HdrTestTag} ({_surfaces.Count})");
            return;
        }

        string nightTag = (_config.NightModeEnabled && _currentNightBlend >= 0.5f) ? $" [{Strings.NightTag}]" : "";

        if (_surfaces.Count == 1)
        {
            var s = _surfaces[0];
            string gMode = ResolveGammaModeForMonitor(s.Monitor);
            string gTag = gMode != "Off" ? $" [{gMode}]" : "";
            string imgInfo = !string.IsNullOrWhiteSpace(s.ImageShortTag) ? $" ({s.ImageShortTag})" : "";
            UpdateStatusText($"{s.Monitor.FriendlyName}{gTag}{nightTag} - {Path.GetFileName(s.ImagePath)}{imgInfo}");
            return;
        }

        // Multiple active monitors: show concise summary (individual filenames if different, or shared filename)
        var distinctFiles = _surfaces.Select(s => Path.GetFileName(s.ImagePath)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (distinctFiles.Count == 1)
        {
            string names = string.Join(" + ", _surfaces.Select(s => s.Monitor.FriendlyName));
            string tag = _surfaces[0].ImageShortTag;
            string imgInfo = !string.IsNullOrWhiteSpace(tag) ? $" ({tag})" : "";
            UpdateStatusText($"{names} - {distinctFiles[0]}{imgInfo}");
        }
        else
        {
            string perSummary = string.Join(" | ", _surfaces.Select(s => $"{s.Monitor.FriendlyName}: {Path.GetFileName(s.ImagePath)}"));
            UpdateStatusText(perSummary);
        }
    }

    private HdrSurface CreateSurface(DesktopHostInfo host, MonitorTarget mon)
    {
        var surf = new HdrSurface(mon);

        // On Win11 24H2+ Raised Desktop, use WS_EX_LAYERED + opaque LWA_ALPHA without WS_EX_NOREDIRECTIONBITMAP
        // (combining WS_EX_NOREDIRECTIONBITMAP with SetLayeredWindowAttributes can fail with ERROR_INVALID_PARAMETER).
        uint exStyle = Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW | Native.WS_EX_TRANSPARENT;
        exStyle |= host.IsRaised24H2 ? Native.WS_EX_LAYERED : Native.WS_EX_NOREDIRECTIONBITMAP;

        surf.Hwnd = Native.CreateWindowEx(
            exStyle,
            _wndClassName,
            $"HdrJxrWallpaper - {mon.FriendlyName}",
            Native.WS_POPUP,
            mon.Bounds.X, mon.Bounds.Y, mon.Bounds.Width, mon.Bounds.Height,
            IntPtr.Zero, IntPtr.Zero, Native.GetModuleHandle(null), IntPtr.Zero);

        if (surf.Hwnd == IntPtr.Zero)
            throw new InvalidOperationException($"CreateWindowEx failed: {Marshal.GetLastWin32Error()}");

        try
        {
            if (host.IsRaised24H2)
                Native.SetLayeredWindowAttributes(surf.Hwnd, 0, 255, Native.LWA_ALPHA);

            string colorSpaceLabel;
            SwapChainColorSpaceSupportFlags support = SwapChainColorSpaceSupportFlags.None;

            if (mon.HdrEnabled)
            {
                // Primary optimized HDR path: 10-bit PQ BT.2020 (32 bpp, half VRAM of FP16, exact HDMI/DP HDR10 wire format)
                IDXGISwapChain3? pqSc = null;
                try
                {
                    var pqDesc = new SwapChainDescription1
                    {
                        Width = (uint)mon.Bounds.Width,
                        Height = (uint)mon.Bounds.Height,
                        Format = Format.R10G10B10A2_UNorm,
                        Stereo = false,
                        SampleDescription = new SampleDescription(1, 0),
                        BufferUsage = Usage.RenderTargetOutput,
                        BufferCount = 2,
                        Scaling = Scaling.Stretch,
                        SwapEffect = SwapEffect.FlipSequential,
                        AlphaMode = AlphaMode.Ignore,
                        Flags = SwapChainFlags.None
                    };
                    using var sc1 = _dxgiFactory!.CreateSwapChainForComposition(_d3dDevice!, pqDesc);
                    pqSc = sc1.QueryInterface<IDXGISwapChain3>();
                    support = pqSc.CheckColorSpaceSupport(ColorSpaceType.RgbFullG2084NoneP2020);
                    if ((support & SwapChainColorSpaceSupportFlags.Present) != 0)
                    {
                        pqSc.SetColorSpace1(ColorSpaceType.RgbFullG2084NoneP2020);
                        surf.SwapChain = pqSc;
                        surf.OutputMode = SurfaceOutputMode.Pq10Bt2020;
                        pqSc = null;
                    }
                    else
                    {
                        pqSc.Dispose();
                        pqSc = null;
                    }
                }
                catch (Exception ex)
                {
                    pqSc?.Dispose();
                    Program.Log($"PQ10 SwapChain unavailable on {mon.FriendlyName} ({ex.Message}), falling back to FP16 scRGB");
                }

                if (surf.SwapChain == null)
                {
                    var fp16Desc = new SwapChainDescription1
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
                        AlphaMode = AlphaMode.Ignore,
                        Flags = SwapChainFlags.None
                    };
                    using var sc1 = _dxgiFactory!.CreateSwapChainForComposition(_d3dDevice!, fp16Desc);
                    surf.SwapChain = sc1.QueryInterface<IDXGISwapChain3>();
                    support = surf.SwapChain.CheckColorSpaceSupport(ColorSpaceType.RgbFullG10NoneP709);
                    surf.SwapChain.SetColorSpace1(ColorSpaceType.RgbFullG10NoneP709);
                    surf.OutputMode = SurfaceOutputMode.ScRgbFp16;
                    colorSpaceLabel = $"FP16 G10_P709 ({support})";
                }
                else
                {
                    colorSpaceLabel = $"PQ10 G2084_P2020 ({support})";
                }
            }
            else
            {
                // SDR display manually enabled by user: 8-bit sRGB SwapChain + BT.2390 tone mapping (prevents clipping & halves VRAM)
                var sdrDesc = new SwapChainDescription1
                {
                    Width = (uint)mon.Bounds.Width,
                    Height = (uint)mon.Bounds.Height,
                    Format = Format.B8G8R8A8_UNorm,
                    Stereo = false,
                    SampleDescription = new SampleDescription(1, 0),
                    BufferUsage = Usage.RenderTargetOutput,
                    BufferCount = 2,
                    Scaling = Scaling.Stretch,
                    SwapEffect = SwapEffect.FlipSequential,
                    AlphaMode = AlphaMode.Ignore,
                    Flags = SwapChainFlags.None
                };
                using var sc1 = _dxgiFactory!.CreateSwapChainForComposition(_d3dDevice!, sdrDesc);
                surf.SwapChain = sc1.QueryInterface<IDXGISwapChain3>();
                support = surf.SwapChain.CheckColorSpaceSupport(ColorSpaceType.RgbFullG22NoneP709);
                surf.SwapChain.SetColorSpace1(ColorSpaceType.RgbFullG22NoneP709);
                surf.OutputMode = SurfaceOutputMode.SdrSrgb8;
                colorSpaceLabel = $"SDR8 G22_P709 ({support})";
            }

            IntPtr style = Native.GetWindowLongPtr(surf.Hwnd, Native.GWL_STYLE);
            long newStyle = (style.ToInt64() & ~Native.WS_POPUP) | Native.WS_CHILD;
            Native.SetWindowLongPtr(surf.Hwnd, Native.GWL_STYLE, new IntPtr(newStyle));
            Native.SetParent(surf.Hwnd, host.HostHwnd);

            var pt = new Native.POINT { X = mon.Bounds.X, Y = mon.Bounds.Y };
            Native.ScreenToClient(host.HostHwnd, ref pt);
            Native.SetWindowPos(surf.Hwnd, host.InsertAfterHwnd, pt.X, pt.Y, mon.Bounds.Width, mon.Bounds.Height,
                Native.SWP_NOACTIVATE | Native.SWP_FRAMECHANGED);

            _dcompDevice!.CreateTargetForHwnd(surf.Hwnd, true, out var target).CheckError();
            _dcompDevice.CreateVisual(out var visual).CheckError();
            visual.SetContent(surf.SwapChain).CheckError();
            target.SetRoot(visual).CheckError();
            surf.DcompTarget = target;
            surf.DcompVisual = visual;

            using var backBuffer = surf.SwapChain.GetBuffer<ID3D11Texture2D>(0);
            surf.Rtv = _d3dDevice!.CreateRenderTargetView(backBuffer);

            // Show only after parenting and DirectComposition binding complete to prevent any top-level flash
            Native.SetWindowPos(surf.Hwnd, host.InsertAfterHwnd, pt.X, pt.Y, mon.Bounds.Width, mon.Bounds.Height,
                Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);

            string gMode = ResolveGammaModeForMonitor(mon);
            Program.Log($"Surface ready: {mon.FriendlyName} {mon.Bounds.Width}x{mon.Bounds.Height} SDRWhite={mon.SdrWhiteScRgb * 80f:F0}nits Peak={mon.MaxLuminanceNits:F0}nits GammaComp={gMode} | ColorSpace={colorSpaceLabel}");
            return surf;
        }
        catch
        {
            surf.Dispose();
            throw;
        }
    }

    private void RenderSurface(HdrSurface surf)
    {
        if (IsBlackoutActive)
        {
            var c0 = _d3dContext!;
            c0.OMSetRenderTargets(surf.Rtv);
            c0.ClearRenderTargetView(surf.Rtv, new Color4(0, 0, 0, 1));
            surf.SwapChain.Present(0, PresentFlags.None).CheckError();
            return;
        }

        float dstW = surf.Monitor.Bounds.Width;
        float dstH = surf.Monitor.Bounds.Height;
        float gammaComp = GammaModeToValue(ResolveGammaModeForMonitor(surf.Monitor));

        if (_hdrTestPatternActive)
        {
            var tp = new ShaderParams
            {
                UvScaleX = 1.0f,
                UvScaleY = 1.0f,
                UvOffsetX = 0.0f,
                UvOffsetY = 0.0f,
                Exposure = 1.0f,
                TransferMode = 0.0f,
                PrimariesMode = 0.0f,
                SdrWhiteScRgb = surf.Monitor.SdrWhiteScRgb,
                GammaComp = gammaComp,
                GmWeight = 0.0f,
                GmBaseIsHdr = 0.0f,
                UltraHdrBaseScRgb = 203.0f / 80.0f,
                PeakNitsCap = GetEffectivePeakNitsCapForMonitor(surf.Monitor),
                OutputMode = (float)(int)surf.OutputMode,
                DisplayMaxNits = surf.Monitor.MaxLuminanceNits,
                SrcMaxNits = 1000.0f,
                GmMin = Vector4.Zero,
                GmMax = Vector4.One,
                GmGamma = Vector4.One,
                GmOffsetSdr = new Vector4(1f / 64f),
                GmOffsetHdr = new Vector4(1f / 64f),
                ExtraParams = new Vector4(0f, 1f, 0f, 0f)
            };

            var tCtx = _d3dContext!;
            var tMapped = tCtx.Map(_cb!, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
            Marshal.StructureToPtr(tp, tMapped.DataPointer, false);
            tCtx.Unmap(_cb!, 0);

            tCtx.OMSetRenderTargets(surf.Rtv);
            tCtx.RSSetViewport(new Viewport(0, 0, dstW, dstH, 0.0f, 1.0f));
            tCtx.ClearRenderTargetView(surf.Rtv, new Color4(0, 0, 0, 1));
            tCtx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            tCtx.IASetInputLayout(null);
            tCtx.VSSetShader(_vs!);
            tCtx.VSSetConstantBuffer(0, _cb!);
            tCtx.PSSetShader(_ps!);
            tCtx.PSSetConstantBuffer(0, _cb!);
            tCtx.PSSetShaderResource(0, (ID3D11ShaderResourceView)null!);
            tCtx.PSSetShaderResource(1, (ID3D11ShaderResourceView)null!);
            tCtx.Draw(3, 0);

            surf.SwapChain.Present(0, PresentFlags.None).CheckError();
            return;
        }

        var img = surf.Image;
        if (img == null) return;

        string scaleMode = ResolveScaleModeForMonitor(surf.Monitor);

        SdrBackdropSync.ComputeUvTransform(img.Width, img.Height, dstW, dstH, scaleMode,
            out float scaleX, out float scaleY, out float offsetX, out float offsetY);

        if (_config.PixelShiftEnabled)
        {
            EngineMath.ApplyPixelShift(scaleX, scaleY, offsetX, offsetY, dstW, dstH, scaleMode, _pixelShiftStep,
                out scaleX, out scaleY, out offsetX, out offsetY);
        }

        Vector4 gmMin = Vector4.Zero, gmMax = Vector4.One, gmGamma = Vector4.One;
        Vector4 gmOffSdr = new(1f / 64f), gmOffHdr = new(1f / 64f);
        float gmWeight = 1f, gmBaseIsHdr = 0f;

        float ultraHdrBaseScRgb = Math.Min(surf.Monitor.SdrWhiteScRgb, 203.0f / 80.0f);
        if (img.Transfer == TransferFunction.UltraHdrGainMap && img.GainMapParams != null)
        {
            var g = img.GainMapParams;
            gmMin = new Vector4(g.GainMapMin, 0f);
            gmMax = new Vector4(g.GainMapMax, 0f);
            gmGamma = new Vector4(g.Gamma, 1f);
            gmOffSdr = new Vector4(g.OffsetSdr, 0f);
            gmOffHdr = new Vector4(g.OffsetHdr, 0f);
            gmBaseIsHdr = g.BaseRenditionIsHdr ? 1f : 0f;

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
            UvOffsetX = offsetX,
            UvOffsetY = offsetY,
            Exposure = GetEffectiveExposureForMonitor(surf.Monitor),
            TransferMode = (float)(int)img.Transfer,
            PrimariesMode = (float)(int)img.Primaries,
            SdrWhiteScRgb = surf.Monitor.SdrWhiteScRgb,
            GammaComp = gammaComp,
            GmWeight = gmWeight,
            GmBaseIsHdr = gmBaseIsHdr,
            UltraHdrBaseScRgb = ultraHdrBaseScRgb,
            PeakNitsCap = GetEffectivePeakNitsCapForMonitor(surf.Monitor),
            OutputMode = (float)(int)surf.OutputMode,
            DisplayMaxNits = surf.Monitor.MaxLuminanceNits,
            SrcMaxNits = img.EstimatedPeakNits > 250f ? img.EstimatedPeakNits : 1200f,
            GmMin = gmMin,
            GmMax = gmMax,
            GmGamma = gmGamma,
            GmOffsetSdr = gmOffSdr,
            GmOffsetHdr = gmOffHdr,
            ExtraParams = new Vector4(img.IsLimitedRange ? 1f : 0f, 0f, img.IsPreLinearized ? 1f : 0f, 0f)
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
        DialogResult res = (_monitorsForm != null && !_monitorsForm.IsDisposed && _monitorsForm.Visible)
            ? dlg.ShowDialog(_monitorsForm)
            : dlg.ShowDialog();
        if (res == DialogResult.OK && File.Exists(dlg.FileName))
        {
            if (GetOrLoadImage(dlg.FileName, interactive: true) != null)
            {
                _hdrTestPatternActive = false;
                _config.ImagePath = dlg.FileName;
                Program.SaveConfig(_config);
                RefreshSurfacesOrRebuild(syncBackdrop: true);
                _monitorsForm?.ScheduleRebuildCards();
            }
        }
    }

    private void ChooseImageForMonitor(MonitorTarget mon, List<MonitorTarget> allMonitors)
    {
        string currentPath = ResolveImagePathForMonitor(mon);
        using var dlg = new OpenFileDialog
        {
            Title = $"{Strings.DialogTitle} ({mon.FriendlyName})",
            Filter = Strings.DialogFilter,
            InitialDirectory = !string.IsNullOrWhiteSpace(currentPath) && File.Exists(currentPath)
                ? Path.GetDirectoryName(currentPath)
                : Environment.GetFolderPath(Environment.SpecialFolder.Desktop)
        };
        DialogResult res = (_monitorsForm != null && !_monitorsForm.IsDisposed && _monitorsForm.Visible)
            ? dlg.ShowDialog(_monitorsForm)
            : dlg.ShowDialog();
        if (res == DialogResult.OK && File.Exists(dlg.FileName))
        {
            if (GetOrLoadImage(dlg.FileName, interactive: true) != null)
            {
                _hdrTestPatternActive = false;
                EnsureMonitorEnabled(mon, allMonitors);
                SetMonitorOverride(mon, cfg => cfg.ImagePath = dlg.FileName);
                Program.SaveConfig(_config);
                RefreshSurfacesOrRebuild(syncBackdrop: true);
                _monitorsForm?.ScheduleRebuildCards();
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
            _shuffleBag.Clear();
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

    private void RefillShuffleBag(List<string> imgs)
    {
        _shuffleBag.Clear();
        _shuffleBagFolder = _config.SlideshowFolder;
        var list = new List<string>(imgs);
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = _rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
        if (list.Count > 1 && list[0].Equals(_config.ImagePath, StringComparison.OrdinalIgnoreCase))
            (list[0], list[^1]) = (list[^1], list[0]);

        foreach (var f in list)
            _shuffleBag.Enqueue(f);
    }

    private void AdvanceSlideshow()
    {
        var imgs = GetSlideshowImages();
        if (imgs.Count == 0) return;

        if (_config.SlideshowShuffle)
        {
            if (!_shuffleBagFolder.Equals(_config.SlideshowFolder, StringComparison.OrdinalIgnoreCase))
                _shuffleBag.Clear();

            for (int attempt = 0; attempt < imgs.Count; attempt++)
            {
                if (_shuffleBag.Count == 0)
                    RefillShuffleBag(imgs);

                string candidate = _shuffleBag.Dequeue();
                if (!File.Exists(candidate)) continue;
                if (GetOrLoadImage(candidate, interactive: false) != null)
                {
                    _config.ImagePath = candidate;
                    Program.SaveConfig(_config);
                    RefreshSurfacesOrRebuild(syncBackdrop: true);
                    return;
                }
            }
        }
        else
        {
            int curIdx = imgs.FindIndex(f => f.Equals(_config.ImagePath, StringComparison.OrdinalIgnoreCase));
            for (int attempt = 0; attempt < imgs.Count; attempt++)
            {
                int nextIdx = (curIdx + 1 + attempt) % imgs.Count;
                string candidate = imgs[nextIdx];
                if (GetOrLoadImage(candidate, interactive: false) != null)
                {
                    _config.ImagePath = candidate;
                    Program.SaveConfig(_config);
                    RefreshSurfacesOrRebuild(syncBackdrop: true);
                    return;
                }
            }
        }
    }

    private static void ClearAndDispose(ToolStripItemCollection items)
    {
        var snapshot = new ToolStripItem[items.Count];
        items.CopyTo(snapshot, 0);
        items.Clear();
        foreach (var item in snapshot)
            item.Dispose();
    }

    private void ApplyLocalizedMenuLabels()
    {
        _chooseFileItem.Text = Strings.ChooseFile;
        _slideshowMenu.Text = Strings.SlideshowMenu;
        _blackoutRootItem.Text = Strings.OledBlackout;
        _blackoutRootItem.Checked = IsBlackoutActive;
        float effCap = GetEffectivePeakNitsCap();
        string capSuffix = effCap > 0 ? $", <= {effCap:F0} {Strings.NitsUnit}" : "";
        string modeSuffix = IsBlackoutActive
            ? $" [{Strings.BlackoutTag}]"
            : (_config.NightModeEnabled && _currentNightBlend >= 0.5f ? $" [{Strings.NightTag}]" : "");
        _brightnessMenu.Text = $"{Strings.BrightnessMenu} ({(int)MathF.Round(GetEffectiveExposure() * 100f)}%{capSuffix}){modeSuffix}";
        _scaleModeMenu.Text = Strings.ScaleModeMenu;
        _monitorMenu.Text = Strings.MonitorMenu;
        _gammaHeaderItem.Text = Strings.GammaHeader;
        _gammaOffItem.Text = Strings.GammaOff;
        _gamma22Item.Text = Strings.Gamma22;
        _gamma24Item.Text = Strings.Gamma24;
        _settingsMenu.Text = Strings.SettingsMenu;
        _diagnosticsMenu.Text = Strings.DiagnosticsMenu;
        _langHeaderItem.Text = Strings.LanguageHeader;
        _langAutoItem.Text = Strings.LanguageAuto;
        _syncBackdropItem.Text = Strings.SyncBackdrop;
        _restoreOnExitItem.Text = Strings.RestoreOnExit;
        _contextMenuItem.Text = Strings.ExplorerContextMenu;
        _hotkeysItem.Text = Strings.GlobalHotkeys;
        _reattachItem.Text = Strings.Reattach;
        _autostartItem.Text = Strings.Autostart;
        _copyDiagItem.Text = Strings.CopyDiagnostics;
        _checkUpdatesItem.Text = Strings.CheckUpdates;
        _openLogItem.Text = Strings.OpenLog;
        _exitItem.Text = Strings.Exit;
        UpdateActiveStatus();
    }

    private void SetLanguageOverride(string langValue)
    {
        _config.Language = langValue;
        Strings.CurrentOverride = langValue;
        Program.SaveConfig(_config);
        if (Program.IsContextMenuEnabled())
            Program.SetContextMenuEnabled(true);
        ApplyLocalizedMenuLabels();
    }

    private void RefreshMenuState()
    {
        ApplyLocalizedMenuLabels();
        float cursorScale = DarkHdrMenuRenderer.GetTargetDpiScale(_contextMenu);
        _brightnessTopSpacer.UpdateScale(cursorScale);
        _brightnessSlider.UpdateScaledSize(cursorScale);
        _sliderHost.Size = _brightnessSlider.Size;
        _brightnessSlider.ExposureValue = IsBlackoutActive ? _config.Exposure : GetEffectiveExposure();
        _brightnessSlider.Invalidate();
        _idleBlackoutSelector.UpdateScaledSize(cursorScale);
        _idleBlackoutHost.Size = _idleBlackoutSelector.Size;
        _idleBlackoutSelector.SelectedMinutes = _config.IdleBlackoutMinutes;
        _idleBlackoutSelector.Invalidate();
        _blackoutRootItem.Checked = IsBlackoutActive;

        _syncBackdropItem.Checked = _config.SyncTaskbarBackdrop;
        _restoreOnExitItem.Checked = _config.RestoreWallpaperOnExit;
        _contextMenuItem.Checked = Program.IsContextMenuEnabled();
        _hotkeysItem.Checked = _config.GlobalHotkeysEnabled;
        _autostartItem.Checked = Program.IsAutostartEnabled();
        _gammaOffItem.Checked = _config.GammaCompensation.Equals("Off", StringComparison.OrdinalIgnoreCase);
        _gamma22Item.Checked = _config.GammaCompensation.Equals("Gamma22", StringComparison.OrdinalIgnoreCase);
        _gamma24Item.Checked = _config.GammaCompensation.Equals("Gamma24", StringComparison.OrdinalIgnoreCase);
        string curLang = string.IsNullOrWhiteSpace(_config.Language) ? "Auto" : _config.Language;
        _langAutoItem.Checked = curLang.Equals("Auto", StringComparison.OrdinalIgnoreCase);
        _langRuItem.Checked = curLang.Equals("ru", StringComparison.OrdinalIgnoreCase);
        _langEnItem.Checked = curLang.Equals("en", StringComparison.OrdinalIgnoreCase);

        // Brightness & OLED Peak Cap submenu (non-HWND top spacer guarantees slider HWND never overlaps the 3px HDR top bar)
        for (int i = _brightnessMenu.DropDownItems.Count - 1; i >= 0; i--)
        {
            var it = _brightnessMenu.DropDownItems[i];
            if (!ReferenceEquals(it, _sliderHost) && !ReferenceEquals(it, _brightnessTopSpacer) && !ReferenceEquals(it, _idleBlackoutHost))
            {
                _brightnessMenu.DropDownItems.RemoveAt(i);
                it.Dispose();
            }
        }
        _brightnessMenu.DropDownItems.Remove(_idleBlackoutHost);
        if (!_brightnessMenu.DropDownItems.Contains(_brightnessTopSpacer))
            _brightnessMenu.DropDownItems.Insert(0, _brightnessTopSpacer);
        if (!_brightnessMenu.DropDownItems.Contains(_sliderHost))
            _brightnessMenu.DropDownItems.Add(_sliderHost);

        var resetItem = new ToolStripMenuItem(Strings.ResetBrightness);
        resetItem.Click += (_, _) =>
        {
            bool wasBlackout = IsBlackoutActive;
            ClearBlackoutFlags();
            _config.Exposure = 1.0f;
            if (_config.NightModeEnabled && _currentNightBlend > 0.001f)
                _config.NightExposure = 1.0f;
            _brightnessSlider.ExposureValue = 1.0f;
            Program.SaveConfig(_config);
            RerenderAllSurfacesInPlace(refreshMonitors: false, log: true);
            if (wasBlackout && !_config.SyncTaskbarBackdrop && _config.SyncBlackoutBackdrop)
                SdrBackdropSync.RestoreOriginalBackdrops();
            else
                SyncSdrBackdropIfEnabled();
        };
        _brightnessMenu.DropDownItems.Add(resetItem);
        _brightnessMenu.DropDownItems.Add(new ToolStripSeparator());
        _brightnessMenu.DropDownItems.Add(new ToolStripMenuItem(Strings.PeakCapHeader) { Enabled = false });
        AddPeakCapOption(Strings.PeakCapOff, 0f);
        AddPeakCapOption($"1000 {Strings.NitsUnit}", 1000f);
        AddPeakCapOption($"600 {Strings.NitsUnit}", 600f);
        AddPeakCapOption($"400 {Strings.NitsUnit}", 400f);
        AddPeakCapOption($"250 {Strings.NitsUnit} (OLED Safe)", 250f);
        _brightnessMenu.DropDownItems.Add(new ToolStripSeparator());

        var nightItem = new ToolStripMenuItem(Strings.NightModeMenu) { Checked = _config.NightModeEnabled };
        nightItem.Click += (_, _) => ShowNightModeWindow();
        _brightnessMenu.DropDownItems.Add(nightItem);

        var shiftItem = new ToolStripMenuItem(Strings.OledPixelShift) { Checked = _config.PixelShiftEnabled };
        shiftItem.Click += (_, _) =>
        {
            _config.PixelShiftEnabled = !_config.PixelShiftEnabled;
            _pixelShiftStep = 0;
            if (_config.PixelShiftEnabled) _pixelShiftTimer.Start();
            else _pixelShiftTimer.Stop();
            Program.SaveConfig(_config);
            RerenderAllSurfacesInPlace(refreshMonitors: false, log: true);
        };
        _brightnessMenu.DropDownItems.Add(shiftItem);

        _brightnessMenu.DropDownItems.Add(new ToolStripSeparator());
        _brightnessMenu.DropDownItems.Add(new ToolStripMenuItem(Strings.BlackoutModeHeader) { Enabled = false });

        var scopeFullItem = new ToolStripMenuItem(Strings.BlackoutModeFullScreen) { Checked = IsFullScreenBlackoutMode };
        scopeFullItem.Click += (_, _) => SetBlackoutScope("FullScreen");
        _brightnessMenu.DropDownItems.Add(scopeFullItem);

        var scopeWallpaperItem = new ToolStripMenuItem(Strings.BlackoutModeWallpaper) { Checked = !IsFullScreenBlackoutMode };
        scopeWallpaperItem.Click += (_, _) => SetBlackoutScope("Wallpaper");
        _brightnessMenu.DropDownItems.Add(scopeWallpaperItem);

        _brightnessMenu.DropDownItems.Add(_idleBlackoutHost);

        var syncBlackoutItem = new ToolStripMenuItem(Strings.BlackoutSyncBackdrop) { Checked = _config.SyncBlackoutBackdrop };
        syncBlackoutItem.Click += (_, _) =>
        {
            _config.SyncBlackoutBackdrop = !_config.SyncBlackoutBackdrop;
            Program.SaveConfig(_config);
            if (IsBlackoutActive && !IsFullScreenBlackoutMode && _surfaces.Count > 0)
            {
                if (_config.SyncBlackoutBackdrop)
                    SdrBackdropSync.SyncSolidBlackBackdropAsync(_surfaces.Select(s => s.Monitor).ToList(), _eventWatcher.PostAction);
                else if (_config.SyncTaskbarBackdrop)
                    SyncSdrBackdropIfEnabled();
                else
                    SdrBackdropSync.RestoreOriginalBackdrops();
            }
        };
        _brightnessMenu.DropDownItems.Add(syncBlackoutItem);

        // Global Scale Mode submenu
        ClearAndDispose(_scaleModeMenu.DropDownItems);
        AddScaleModeOption(Strings.ScaleFill, "Fill");
        AddScaleModeOption(Strings.ScaleFit, "Fit");
        AddScaleModeOption(Strings.ScaleStretch, "Stretch");

        // Slideshow submenu
        ClearAndDispose(_slideshowMenu.DropDownItems);
        var chooseFolderItem = new ToolStripMenuItem(Strings.ChooseFolder);
        chooseFolderItem.Click += (_, _) => ChooseSlideshowFolder();
        _slideshowMenu.DropDownItems.Add(chooseFolderItem);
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
            _shuffleBag.Clear();
            Program.SaveConfig(_config);
        };
        _slideshowMenu.DropDownItems.Add(shuffleItem);

        var pauseFsItem = new ToolStripMenuItem(Strings.PauseInFullscreen) { Checked = _config.PauseInFullscreen };
        pauseFsItem.Click += (_, _) =>
        {
            _config.PauseInFullscreen = !_config.PauseInFullscreen;
            Program.SaveConfig(_config);
        };
        _slideshowMenu.DropDownItems.Add(pauseFsItem);

        // Monitors submenu: strictly 1 level deep (never spills across onto a 3rd monitor!).
        // Full per-monitor wallpaper, Gloam & scale setup opens in the dedicated dark MonitorsForm window.
        ClearAndDispose(_monitorMenu.DropDownItems);
        var monitors = QueryMonitors();
        var activeTargets = new HashSet<string>(ResolveTargetMonitors(monitors).Select(m => m.TargetPath), StringComparer.OrdinalIgnoreCase);

        var manageItem = new ToolStripMenuItem(Strings.ManageMonitors);
        manageItem.Click += (_, _) => ShowMonitorsWindow();
        _monitorMenu.DropDownItems.Add(manageItem);

        var identifyItem = new ToolStripMenuItem(Strings.IdentifyMonitors);
        identifyItem.Click += (_, _) => MonitorIdentifyOverlay.ShowForMonitors(QueryMonitors());
        _monitorMenu.DropDownItems.Add(identifyItem);

        var hdrTestItem = new ToolStripMenuItem(Strings.HdrTestMenu) { Checked = _hdrTestPatternActive };
        hdrTestItem.Click += (_, _) => ToggleHdrTestPattern();
        _monitorMenu.DropDownItems.Add(hdrTestItem);

        _monitorMenu.DropDownItems.Add(new ToolStripSeparator());

        var allItem = new ToolStripMenuItem(Strings.AllHdrMonitors) { Checked = _config.AllHdr };
        allItem.Click += (_, _) =>
        {
            _config.AllHdr = true;
            _config.MonitorTargetPath = "";
            _config.EnabledMonitorPaths.Clear();
            Program.SaveConfig(_config);
            RebuildSurfaces(syncBackdrop: true);
            _monitorsForm?.RebuildCards();
        };
        _monitorMenu.DropDownItems.Add(allItem);
        _monitorMenu.DropDownItems.Add(new ToolStripSeparator());

        var nameCounts = monitors.GroupBy(m => m.FriendlyName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        var nameIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var mon in monitors)
        {
            string displayLabel = mon.FriendlyName;
            if (nameCounts.TryGetValue(mon.FriendlyName, out int cnt) && cnt > 1)
            {
                nameIndex.TryGetValue(mon.FriendlyName, out int idx);
                idx++;
                nameIndex[mon.FriendlyName] = idx;
                displayLabel = $"{mon.FriendlyName} #{idx}";
            }

            _config.PerMonitor.TryGetValue(mon.TargetPath, out var mc);
            bool hasCustomImg = mc != null && !string.IsNullOrWhiteSpace(mc.ImagePath) && File.Exists(mc.ImagePath);
            bool isActive = activeTargets.Contains(mon.TargetPath);

            string shortRes = mon.Bounds.Height >= 2160 ? "4K" : $"{mon.Bounds.Height}p";
            string hdrTag = mon.HdrEnabled ? $"{shortRes} HDR" : $"{shortRes} SDR";
            string customSuffix = hasCustomImg ? $" [{Path.GetFileName(mc!.ImagePath)}]" : "";

            var monItem = new ToolStripMenuItem($"{displayLabel} ({hdrTag}){customSuffix}")
            {
                Checked = isActive
            };
            var capturedMon = mon;
            var capturedAll = monitors;
            monItem.Click += (_, _) =>
            {
                ToggleMonitorEnabled(capturedMon, capturedAll);
                Program.SaveConfig(_config);
                RebuildSurfaces(syncBackdrop: true);
                _monitorsForm?.RebuildCards();
            };
            _monitorMenu.DropDownItems.Add(monItem);
        }
    }

    private (bool isHdr, float sdrWhiteScRgb, float gammaComp) QueryMonitorHdrForHwnd(IntPtr hwnd)
    {
        try
        {
            var scr = Screen.FromHandle(hwnd);
            var mons = QueryMonitors();
            var m = mons.FirstOrDefault(x => x.DeviceName.Equals(scr.DeviceName, StringComparison.OrdinalIgnoreCase));
            if (m != null)
            {
                float gComp = GammaModeToValue(ResolveGammaModeForMonitor(m));
                return (m.HdrEnabled, m.SdrWhiteScRgb, gComp);
            }
        }
        catch { }
        return (false, 2.5f, 0f);
    }

    private void ShowMonitorsWindow()
    {
        if (_monitorsForm != null && !_monitorsForm.IsDisposed)
        {
            _monitorsForm.RebuildCards();
            _monitorsForm.PositionOnCursorMonitor();
            _monitorsForm.Activate();
            return;
        }

        _monitorsForm = new MonitorsForm(
            _iconHandle,
            _menuGlowHost,
            QueryMonitors,
            () => _config,
            mons => new HashSet<string>(ResolveTargetMonitors(mons).Select(m => m.TargetPath), StringComparer.OrdinalIgnoreCase),
            onSetAllHdr: allHdr =>
            {
                _config.AllHdr = allHdr;
                if (allHdr)
                {
                    _config.MonitorTargetPath = "";
                    _config.EnabledMonitorPaths.Clear();
                }
                else
                {
                    var mons = QueryMonitors();
                    _config.EnabledMonitorPaths = mons.Where(m => m.HdrEnabled).Select(m => m.TargetPath).ToList();
                }
                Program.SaveConfig(_config);
                RebuildSurfaces(syncBackdrop: true);
            },
            onToggleMonitor: (mon, all) =>
            {
                ToggleMonitorEnabled(mon, all);
                Program.SaveConfig(_config);
                RebuildSurfaces(syncBackdrop: true);
            },
            onPickWallpaper: (mon, all) =>
            {
                ChooseImageForMonitor(mon, all);
            },
            onDropWallpaper: (mon, all, filePath) =>
            {
                if (GetOrLoadImage(filePath, interactive: true) != null)
                {
                    _hdrTestPatternActive = false;
                    EnsureMonitorEnabled(mon, all);
                    SetMonitorOverride(mon, c => c.ImagePath = filePath);
                    Program.SaveConfig(_config);
                    RefreshSurfacesOrRebuild(syncBackdrop: true);
                }
            },
            onResetCustomWallpaper: mon =>
            {
                SetMonitorOverride(mon, c => c.ImagePath = "");
                Program.SaveConfig(_config);
                RefreshSurfacesOrRebuild(syncBackdrop: true);
            },
            onSetGammaOverride: (mon, mode) =>
            {
                SetMonitorOverride(mon, c => c.GammaCompensation = mode);
                Program.SaveConfig(_config);
                RerenderAllSurfacesInPlace(refreshMonitors: true, log: true);
            },
            onSetScaleOverride: (mon, scale) =>
            {
                SetMonitorOverride(mon, c => c.ScaleMode = scale);
                Program.SaveConfig(_config);
                RerenderAllSurfacesInPlace(refreshMonitors: false, log: true);
                SyncSdrBackdropIfEnabled();
            },
            onSetExposureOverride: (mon, exp) =>
            {
                SetMonitorOverride(mon, c => c.Exposure = exp);
                Program.SaveConfig(_config);
                RerenderAllSurfacesInPlace(refreshMonitors: false, log: true);
                SyncSdrBackdropIfEnabled();
            },
            onSetPeakCapOverride: (mon, cap) =>
            {
                SetMonitorOverride(mon, c => c.PeakNitsCap = cap);
                Program.SaveConfig(_config);
                RerenderAllSurfacesInPlace(refreshMonitors: false, log: true);
                SyncSdrBackdropIfEnabled();
            },
            onIdentifyMonitors: mons => MonitorIdentifyOverlay.ShowForMonitors(mons),
            isHdrTestActive: () => _hdrTestPatternActive,
            onToggleHdrTest: ToggleHdrTestPattern,
            getThumbnail: GetOrRenderThumbnail,
            isSupportedFile: path => SupportedExtensions.Contains(Path.GetExtension(path)));

        _monitorsForm.FormClosed += (_, _) =>
        {
            _monitorsForm = null;
            DisposeThumbnailCache();
        };
        _monitorsForm.Show();
        _monitorsForm.Activate();
    }

    private void DisposeThumbnailCache()
    {
        foreach (var bmp in _retiredThumbnails) bmp.Dispose();
        _retiredThumbnails.Clear();
        foreach (var bmp in _thumbnailCache.Values) bmp.Dispose();
        _thumbnailCache.Clear();
    }

    private Bitmap? GetOrRenderThumbnail(string path, string scaleMode)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || _d3dDevice == null || _d3dContext == null || _sampler == null)
            return null;

        try
        {
            string full = Path.GetFullPath(path);
            long mtime = File.GetLastWriteTimeUtc(full).Ticks;
            string key = $"{full}|{mtime}|{scaleMode}";
            if (_thumbnailCache.TryGetValue(key, out var cached))
                return cached;

            var img = GetOrLoadImage(full, interactive: false);
            if (img == null) return null;

            if (_thumbnailCache.Count >= 16)
            {
                bool formOpen = _monitorsForm != null && !_monitorsForm.IsDisposed;
                if (formOpen)
                {
                    // Defer Dispose until MonitorsForm closes so live ThumbnailPreviewBox controls never hit Use-After-Dispose
                    _retiredThumbnails.AddRange(_thumbnailCache.Values);
                }
                else
                {
                    foreach (var old in _thumbnailCache.Values) old.Dispose();
                }
                _thumbnailCache.Clear();
            }

            var bmp = SdrBackdropSync.RenderThumbnailBitmap(_d3dDevice, _d3dContext, _sampler, img, 148, 84, scaleMode);
            _thumbnailCache[key] = bmp;
            ScheduleIdleTextureEviction();
            return bmp;
        }
        catch (Exception ex)
        {
            Program.Log($"Thumbnail render warning ({Path.GetFileName(path)}): {ex.Message}");
            return null;
        }
    }

    private void ShowNightModeWindow()
    {
        if (_nightModeForm != null && !_nightModeForm.IsDisposed)
        {
            _nightModeForm.Activate();
            return;
        }

        _nightModeForm = new NightModeForm(
            _iconHandle,
            _menuGlowHost,
            _config,
            onApplied: () =>
            {
                _nightPreviewOverride = null;
                _currentNightBlend = NightModeCalculator.ComputeNightBlend(_config, DateTime.Now);
                Program.Log($"Night Mode updated: Enabled={_config.NightModeEnabled}, Type={_config.NightModeType}, Blend={_currentNightBlend:F2}");
                RerenderAllSurfacesInPlace(refreshMonitors: false, log: false);
                SyncSdrBackdropIfEnabled();
            },
            onPreviewChanged: (prevExp, prevCap) =>
            {
                if (prevExp.HasValue)
                    _nightPreviewOverride = (prevExp.Value, prevCap ?? 0f);
                else
                    _nightPreviewOverride = null;
                RerenderAllSurfacesInPlace(refreshMonitors: false, log: false);
            });
        _nightModeForm.FormClosed += (_, _) => _nightModeForm = null;
        _nightModeForm.Show();
        _nightModeForm.Activate();
    }

    private async Task CheckForUpdatesAsync()
    {
        if (_checkingUpdates) return;
        _checkingUpdates = true;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"WindowsHdrWallpaper/{Program.GetAppVersionString().TrimStart('v')}");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

            string json = await http.GetStringAsync("https://api.github.com/repos/Steeldoznik/windows-hdr-wallpaper/releases/latest").ConfigureAwait(true);
            using var doc = JsonDocument.Parse(json);
            string tag = doc.RootElement.TryGetProperty("tag_name", out var tEl) ? (tEl.GetString() ?? "") : "";
            string url = doc.RootElement.TryGetProperty("html_url", out var uEl)
                ? (uEl.GetString() ?? "https://github.com/Steeldoznik/windows-hdr-wallpaper/releases/latest")
                : "https://github.com/Steeldoznik/windows-hdr-wallpaper/releases/latest";

            string currentStr = Program.GetAppVersionString();
            bool hasCurrent = TryParseSemVer(currentStr, out var currentVer, out var currentPre);
            bool hasLatest = TryParseSemVer(tag, out var latestVer, out var latestPre);

            if (hasLatest && hasCurrent && CompareSemVer(latestVer, latestPre, currentVer, currentPre) > 0)
            {
                var res = MessageBox.Show(Strings.UpdateAvailable(tag, currentStr), "Windows HDR Wallpaper",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                if (res == DialogResult.Yes
                    && url.StartsWith("https://github.com/Steeldoznik/windows-hdr-wallpaper/releases/", StringComparison.OrdinalIgnoreCase))
                {
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                }
            }
            else
            {
                MessageBox.Show(Strings.UpdateUpToDate(currentStr), "Windows HDR Wallpaper",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(Strings.UpdateCheckFailed(ex.Message), "Windows HDR Wallpaper",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _checkingUpdates = false;
        }
    }

    internal static bool TryParseSemVer(string raw, out Version version, out string preRelease)
    {
        version = new Version(0, 0, 0);
        preRelease = "";
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string s = raw.Trim().TrimStart('v', 'V');
        int plus = s.IndexOf('+');
        if (plus >= 0) s = s.Substring(0, plus);

        int dash = s.IndexOf('-');
        string core = dash >= 0 ? s.Substring(0, dash) : s;
        preRelease = dash >= 0 ? s.Substring(dash + 1) : "";

        if (!Version.TryParse(core, out var v) || v == null) return false;
        version = new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        return true;
    }

    internal static int CompareSemVer(Version aVer, string aPre, Version bVer, string bPre)
    {
        int cmp = aVer.Major.CompareTo(bVer.Major);
        if (cmp != 0) return cmp;
        cmp = aVer.Minor.CompareTo(bVer.Minor);
        if (cmp != 0) return cmp;
        cmp = Math.Max(0, aVer.Build).CompareTo(Math.Max(0, bVer.Build));
        if (cmp != 0) return cmp;

        bool aStable = string.IsNullOrEmpty(aPre);
        bool bStable = string.IsNullOrEmpty(bPre);
        if (aStable && bStable) return 0;
        if (aStable) return 1;  // stable > pre-release
        if (bStable) return -1;

        var aParts = aPre.Split('.');
        var bParts = bPre.Split('.');
        int len = Math.Min(aParts.Length, bParts.Length);
        for (int i = 0; i < len; i++)
        {
            bool aNum = int.TryParse(aParts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int ai);
            bool bNum = int.TryParse(bParts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int bi);
            if (aNum && bNum) cmp = ai.CompareTo(bi);
            else if (aNum) cmp = -1;
            else if (bNum) cmp = 1;
            else cmp = string.CompareOrdinal(aParts[i], bParts[i]);
            if (cmp != 0) return cmp;
        }
        return aParts.Length.CompareTo(bParts.Length);
    }

    private void CopyDiagnosticsToClipboard()
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine($"### Windows HDR Wallpaper Diagnostics ({Program.GetAppVersionString()})");
            sb.AppendLine($"- **OS:** {Environment.OSVersion} (64-bit: {Environment.Is64BitOperatingSystem})");
            sb.AppendLine($"- **Runtime:** .NET {Environment.Version}");
            sb.AppendLine($"- **Desktop Host:** {(_currentHost.IsRaised24H2 ? "Win11 24H2+ Raised Progman" : "Classic WorkerW")} (hwnd=0x{_currentHost.HostHwnd.ToInt64():X})");
            sb.AppendLine($"- **Config:** AllHdr={_config.AllHdr}, Exposure={_config.Exposure:F2}, PeakCap={_config.PeakNitsCap:F0}, Scale={_config.ScaleMode}, Gamma={_config.GammaCompensation}, NightMode={_config.NightModeEnabled}({_config.NightModeType}, blend={_currentNightBlend:F2}), PixelShift={_config.PixelShiftEnabled}, IdleBlackout={_config.IdleBlackoutMinutes}m, SyncBackdrop={_config.SyncTaskbarBackdrop}, RestoreOnExit={_config.RestoreWallpaperOnExit}");

            sb.AppendLine("- **Monitors:**");
            var mons = QueryMonitors();
            foreach (var m in mons)
            {
                var surf = _surfaces.FirstOrDefault(s => s.Monitor.TargetPath.Equals(m.TargetPath, StringComparison.OrdinalIgnoreCase));
                string outMode = surf != null ? surf.OutputMode.ToString() : "Inactive";
                sb.AppendLine($"  - `{m.FriendlyName}` ({m.Bounds.Width}x{m.Bounds.Height}) | HDR={m.HdrEnabled} | {m.BitsPerChannel}-bit | SDRWhite={m.SdrWhiteScRgb * 80f:F0} nits | Peak={m.MaxLuminanceNits:F0} nits | Output={outMode}");
            }

            string logPath = Program.GetLogPath();
            if (File.Exists(logPath))
            {
                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string userName = Environment.UserName;
                var lines = File.ReadAllLines(logPath);
                int takeStart = Math.Max(0, lines.Length - 40);
                sb.AppendLine();
                sb.AppendLine("```text");
                for (int i = takeStart; i < lines.Length; i++)
                {
                    string line = lines[i];
                    if (!string.IsNullOrEmpty(userProfile))
                        line = line.Replace(userProfile, "<USER_DIR>", StringComparison.OrdinalIgnoreCase);
                    if (!string.IsNullOrEmpty(userName) && userName.Length >= 2)
                        line = line.Replace($"\\{userName}\\", "\\<USER>\\", StringComparison.OrdinalIgnoreCase);
                    // Mask absolute file paths on all drives (C:\, D:\, etc.) and UNC paths, preserving file extension if present
                    line = Regex.Replace(line, @"(?i)(?<![A-Za-z0-9_])[A-Z]:\\[^\r\n""'<>|]+", m =>
                    {
                        string ext = Path.GetExtension(m.Value.TrimEnd(')', ',', ';', '.'));
                        return !string.IsNullOrEmpty(ext) && ext.Length <= 8 ? $"<PATH>{ext}" : "<PATH>";
                    });
                    line = Regex.Replace(line, @"\\\\[^\s""'<>|]+", "<UNC_PATH>");
                    sb.AppendLine(line);
                }
                sb.AppendLine("```");
            }

            Clipboard.SetText(sb.ToString());
            _trayIcon.ShowBalloonTip(2500, "Windows HDR Wallpaper", Strings.DiagnosticsCopied, ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            Program.Log($"Copy diagnostics failed: {ex.Message}");
        }
    }

    private void AddPeakCapOption(string label, float nits)
    {
        var item = new ToolStripMenuItem(label) { Checked = MathF.Abs(_config.PeakNitsCap - nits) < 1f };
        item.Click += (_, _) =>
        {
            _config.PeakNitsCap = nits;
            Program.SaveConfig(_config);
            RerenderAllSurfacesInPlace(refreshMonitors: false, log: true);
            SyncSdrBackdropIfEnabled();
        };
        _brightnessMenu.DropDownItems.Add(item);
    }

    private void AddScaleModeOption(string label, string mode)
    {
        var item = new ToolStripMenuItem(label)
        {
            Checked = _config.ScaleMode.Equals(mode, StringComparison.OrdinalIgnoreCase)
        };
        item.Click += (_, _) =>
        {
            _config.ScaleMode = mode;
            Program.SaveConfig(_config);
            RerenderAllSurfacesInPlace(refreshMonitors: false, log: true);
            SyncSdrBackdropIfEnabled();
        };
        _scaleModeMenu.DropDownItems.Add(item);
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

    private void SetBlackoutScope(string scope)
    {
        _config.BlackoutScope = scope;
        Program.SaveConfig(_config);
        if (IsBlackoutActive)
        {
            ApplyActiveBlackoutPresentation(isIdleMode: _idleBlackout && !_manualBlackout);
            if (IsFullScreenBlackoutMode && _config.SyncTaskbarBackdrop)
                SyncSdrBackdropIfEnabled();
        }
    }

    private void SetGlobalGammaCompensation(string modeValue)
    {
        _config.GammaCompensation = modeValue;
        Program.SaveConfig(_config);
        RerenderAllSurfacesInPlace(refreshMonitors: true, log: true);
    }

    private void UpdateStatusText(string text)
    {
        _statusItem.Text = $"HDR: {text}";
        string tip = $"HDR Wallpaper: {text}";
        _trayIcon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
    }

    private static void CompactManagedHeap()
    {
        // Non-blocking optimized collection avoids stalling the WinForms UI thread during image loads
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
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
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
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

    private static DesktopHostInfo FindExistingDesktopHost()
    {
        IntPtr progman = Native.FindWindow("Progman", null);
        if (progman == IntPtr.Zero)
            return new DesktopHostInfo(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, false);

        IntPtr defViewInProgman = Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (defViewInProgman != IntPtr.Zero)
        {
            IntPtr childWorkerW = Native.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
            if (childWorkerW != IntPtr.Zero)
                return new DesktopHostInfo(progman, defViewInProgman, childWorkerW, IsRaised24H2: true);
        }

        IntPtr workerW = IntPtr.Zero;
        Native.EnumWindows((top, _) =>
        {
            if (top == progman) return true;
            IntPtr defView = Native.FindWindowEx(top, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (defView != IntPtr.Zero)
            {
                workerW = Native.FindWindowEx(IntPtr.Zero, top, "WorkerW", null);
                return false;
            }
            return true;
        }, IntPtr.Zero);

        if (workerW == IntPtr.Zero && defViewInProgman != IntPtr.Zero)
            workerW = Native.FindWindowEx(IntPtr.Zero, progman, "WorkerW", null);

        return new DesktopHostInfo(workerW, IntPtr.Zero, IntPtr.Zero, IsRaised24H2: false);
    }

    private static DesktopHostInfo FindOrSpawnDesktopHost()
    {
        IntPtr progman = Native.FindWindow("Progman", null);
        if (progman == IntPtr.Zero)
            return new DesktopHostInfo(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, false);

        Native.SendMessageTimeout(progman, 0x052C, new UIntPtr(0xD), new IntPtr(1), 0, 1000, out _);
        var host = FindExistingDesktopHost();
        if (host.HostHwnd == IntPtr.Zero)
        {
            // Fallback for older Windows 10 builds where 0x052C(0, 0) spawns WorkerW
            Native.SendMessageTimeout(progman, 0x052C, UIntPtr.Zero, IntPtr.Zero, 0, 1000, out _);
            host = FindExistingDesktopHost();
        }
        return host;
    }

    private static Dictionary<string, float> QuerySdrWhiteLevelsOnly()
    {
        var map = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        if (Native.GetDisplayConfigBufferSizes(2, out uint pc, out uint mc) != 0)
            return map;

        var paths = new Native.DISPLAYCONFIG_PATH_INFO[pc];
        var modes = new Native.DISPLAYCONFIG_MODE_INFO[mc];
        if (Native.QueryDisplayConfig(2, ref pc, paths, ref mc, modes, IntPtr.Zero) != 0)
            return map;

        for (int i = 0; i < pc; i++)
        {
            var src = new Native.DISPLAYCONFIG_SOURCE_DEVICE_NAME();
            src.header.type = 1;
            src.header.size = (uint)Marshal.SizeOf<Native.DISPLAYCONFIG_SOURCE_DEVICE_NAME>();
            src.header.adapterId = paths[i].sourceInfo.adapterId;
            src.header.id = paths[i].sourceInfo.id;
            if (Native.DisplayConfigGetDeviceInfo(ref src) != 0) continue;

            var sdr = new Native.DISPLAYCONFIG_SDR_WHITE_LEVEL();
            sdr.header.type = 11;
            sdr.header.size = (uint)Marshal.SizeOf<Native.DISPLAYCONFIG_SDR_WHITE_LEVEL>();
            sdr.header.adapterId = paths[i].targetInfo.adapterId;
            sdr.header.id = paths[i].targetInfo.id;
            if (Native.DisplayConfigGetDeviceInfo(ref sdr) == 0 && sdr.sdrWhiteLevel >= 1000)
                map[src.viewGdiDeviceName] = sdr.sdrWhiteLevel / 1000.0f;
        }
        return map;
    }

    private List<MonitorTarget> QueryMonitors()
    {
        var map = new Dictionary<string, (string friendly, string path, bool hdr, bool hdrAuthoritative, uint bits, float sdrWhite)>(StringComparer.OrdinalIgnoreCase);
        bool is24H2OrLater = Environment.OSVersion.Version.Build >= 26100;

        if (Native.GetDisplayConfigBufferSizes(2, out uint pc, out uint mc) == 0 && pc > 0)
        {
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
                    if (Native.DisplayConfigGetDeviceInfo(ref src) != 0) continue;

                    var tgt = new Native.DISPLAYCONFIG_TARGET_DEVICE_NAME();
                    tgt.header.type = 2;
                    tgt.header.size = (uint)Marshal.SizeOf<Native.DISPLAYCONFIG_TARGET_DEVICE_NAME>();
                    tgt.header.adapterId = paths[i].targetInfo.adapterId;
                    tgt.header.id = paths[i].targetInfo.id;
                    Native.DisplayConfigGetDeviceInfo(ref tgt);

                    bool hdrEnabled = false;
                    bool hdrAuthoritative = false;
                    uint bitsPerCh = 8;

                    if (is24H2OrLater)
                    {
                        // Win11 24H2+: DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2 separates HDR (mode=2) from SDR ACM (mode=1)
                        var col2 = new Native.DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2();
                        col2.header.type = 15;
                        col2.header.size = (uint)Marshal.SizeOf<Native.DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2>();
                        col2.header.adapterId = paths[i].targetInfo.adapterId;
                        col2.header.id = paths[i].targetInfo.id;
                        if (Native.DisplayConfigGetDeviceInfo(ref col2) == 0)
                        {
                            hdrEnabled = col2.activeColorMode == 2; // DISPLAYCONFIG_ADVANCED_COLOR_MODE_HDR
                            hdrAuthoritative = true;
                            bitsPerCh = col2.bitsPerColorChannel;
                        }
                    }

                    if (!hdrAuthoritative)
                    {
                        var col = new Native.DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO();
                        col.header.type = 9;
                        col.header.size = (uint)Marshal.SizeOf<Native.DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO>();
                        col.header.adapterId = paths[i].targetInfo.adapterId;
                        col.header.id = paths[i].targetInfo.id;
                        if (Native.DisplayConfigGetDeviceInfo(ref col) == 0)
                        {
                            hdrEnabled = (col.value & 2) != 0;
                            bitsPerCh = col.bitsPerColorChannel;
                        }
                    }

                    var sdr = new Native.DISPLAYCONFIG_SDR_WHITE_LEVEL();
                    sdr.header.type = 11;
                    sdr.header.size = (uint)Marshal.SizeOf<Native.DISPLAYCONFIG_SDR_WHITE_LEVEL>();
                    sdr.header.adapterId = paths[i].targetInfo.adapterId;
                    sdr.header.id = paths[i].targetInfo.id;
                    float sdrWhiteScRgb = 2.5f;
                    if (Native.DisplayConfigGetDeviceInfo(ref sdr) == 0 && sdr.sdrWhiteLevel >= 1000)
                        sdrWhiteScRgb = sdr.sdrWhiteLevel / 1000.0f;

                    map[src.viewGdiDeviceName] = (tgt.friendlyName, tgt.path ?? "", hdrEnabled, hdrAuthoritative, bitsPerCh, sdrWhiteScRgb);
                }
            }
        }

        var peakMap = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        var dxgiHdrMap = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        if (_dxgiFactory != null && !_dxgiFactory.IsCurrent)
        {
            try
            {
                if (DXGI.CreateDXGIFactory1<IDXGIFactory4>(out var freshFactory).Success && freshFactory != null)
                {
                    _dxgiFactory.Dispose();
                    _dxgiFactory = freshFactory;
                    Program.Log("DXGI factory was stale (IsCurrent=false); recreated IDXGIFactory4");
                }
            }
            catch (Exception ex)
            {
                Program.Log($"DXGI factory refresh warning: {ex.Message}");
            }
        }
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
                                    // Distinguishes true HDR (G2084_P2020) from SDR Auto Color Management (G22_P709) on Win10/11
                                    dxgiHdrMap[d.DeviceName] = (d.ColorSpace == ColorSpaceType.RgbFullG2084NoneP2020);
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

            bool isHdr = info.hdrAuthoritative
                ? info.hdr
                : (dxgiHdrMap.TryGetValue(s.DeviceName, out bool dxgiHdr) ? dxgiHdr : info.hdr);

            list.Add(new MonitorTarget
            {
                DeviceName = s.DeviceName,
                FriendlyName = string.IsNullOrWhiteSpace(info.friendly) ? s.DeviceName : info.friendly,
                TargetPath = string.IsNullOrWhiteSpace(info.path) ? s.DeviceName : info.path,
                Bounds = s.Bounds,
                HdrEnabled = isHdr,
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
            SdrBackdropSync.CancelPendingSync();
            if (_config.RestoreWallpaperOnExit)
                SdrBackdropSync.RestoreOriginalBackdrops();

            _ipcCts.Cancel();
            _ipcCts.Dispose();
            SystemEvents.DisplaySettingsChanged -= OnSystemEvent;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            _watchdogTimer.Dispose();
            _slideshowTimer.Dispose();
            _rebuildTimer.Dispose();
            _cacheEvictTimer.Dispose();
            _nightModeTimer.Dispose();
            _pixelShiftTimer.Dispose();
            _idleBlackoutTimer.Dispose();
            MonitorIdentifyOverlay.DismissAll();
            BlackoutOverlay.DisposeStaticResources();
            _eventWatcher.UpdateHotkeys(false);
            _eventWatcher.DestroyHandle();
            _nightModeForm?.Close();
            _nightModeForm?.Dispose();
            _monitorsForm?.Close();
            _monitorsForm?.Dispose();
            DisposeThumbnailCache();
            _menuGlowHost.Dispose();
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _contextMenu.Dispose();
            _iconHandle.Dispose();
            DisposeGraphics();
            Program.Log("Exited cleanly");
        }
        base.Dispose(disposing);
    }

    private static class Native
    {
        public const int GWL_STYLE = -16;
        public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        public const uint WS_POPUP = 0x80000000;
        public const uint WS_CHILD = 0x40000000;
        public const uint WS_VISIBLE = 0x10000000;
        public const uint WS_CAPTION = 0x00C00000;
        public const uint WS_THICKFRAME = 0x00040000;
        public const uint WS_EX_TRANSPARENT = 0x00000020;
        public const uint WS_EX_TOOLWINDOW = 0x00000080;
        public const uint WS_EX_LAYERED = 0x00080000;
        public const uint WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
        public const uint WS_EX_NOACTIVATE = 0x08000000;
        public const uint LWA_ALPHA = 0x00000002;

        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_FRAMECHANGED = 0x0020;
        public const uint SWP_SHOWWINDOW = 0x0040;
        public const uint GW_HWNDNEXT = 2;
        public const uint MOD_ALT = 0x0001;
        public const uint MOD_CONTROL = 0x0002;
        public const uint MOD_SHIFT = 0x0004;
        public const uint MOD_NOREPEAT = 0x4000;

        public delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] public struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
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
        [StructLayout(LayoutKind.Sequential)] public struct DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2 { public HEADER header; public uint value; public uint colorEncoding; public uint bitsPerColorChannel; public uint activeColorMode; }
        [StructLayout(LayoutKind.Sequential)] public struct DISPLAYCONFIG_SDR_WHITE_LEVEL { public HEADER header; public uint sdrWhiteLevel; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string? lpModuleName);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern IntPtr CreateWindowEx(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
        [DllImport("user32.dll")] public static extern bool DestroyWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr hIcon);
        [DllImport("user32.dll")] public static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string lpClassName, string? lpWindowName);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string cls, string? win);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, UIntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);
        [DllImport("user32.dll")] public static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);
        [DllImport("user32.dll")] public static extern IntPtr GetParent(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);
        [DllImport("user32.dll")] public static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string lpString);
        [DllImport("user32.dll")] public static extern bool ChangeWindowMessageFilterEx(IntPtr hWnd, uint msg, uint action, IntPtr changeInfo);
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] public static extern IntPtr GetDesktopWindow();
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll")] public static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
        [DllImport("shell32.dll")] public static extern int SHQueryUserNotificationState(out int pquns);

        [DllImport("user32.dll")] public static extern int GetDisplayConfigBufferSizes(uint flags, out uint p, out uint m);
        [DllImport("user32.dll")] public static extern int QueryDisplayConfig(uint flags, ref uint p, [Out] DISPLAYCONFIG_PATH_INFO[] paths, ref uint m, [Out] DISPLAYCONFIG_MODE_INFO[] modes, IntPtr topo);
        [DllImport("user32.dll")] public static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME req);
        [DllImport("user32.dll")] public static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME req);
        [DllImport("user32.dll")] public static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO req);
        [DllImport("user32.dll")] public static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2 req);
        [DllImport("user32.dll")] public static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SDR_WHITE_LEVEL req);
    }
}
