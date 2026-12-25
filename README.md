<p align="center">
  <img src="assets/icon.png" width="112" alt="windows-hdr-wallpaper - 10-bit HDR desktop wallpaper app for Windows 10 and Windows 11" />
</p>

<h1 align="center">windows-hdr-wallpaper</h1>

<p align="center">
  <strong>True 10-bit HDR desktop wallpapers for Windows 10 &amp; Windows 11</strong><br/>
  Per-monitor HDR wallpapers, OLED Peak Nits Cap, Gloam Gamma 2.2 compensation, and automatic Mica/Acrylic taskbar sync.
</p>

<p align="center">
  <a href="https://github.com/Steeldoznik/windows-hdr-wallpaper/releases/latest"><img src="https://img.shields.io/github/v/release/Steeldoznik/windows-hdr-wallpaper?style=flat-square&color=38c6f4" alt="Latest Release" /></a>
  <img src="https://img.shields.io/badge/Windows-10%20%2F%2011%20(22H2--25H2)-2563eb?style=flat-square" alt="Windows 10 / 11" />
  <img src="https://img.shields.io/badge/Pipeline-10--bit%20HDR10%20PQ-0ea5e9?style=flat-square" alt="10-bit HDR10 PQ" />
  <img src="https://img.shields.io/badge/Idle%20CPU%20%2F%20GPU-0%25%20(~24%20MB%20RAM)-10b981?style=flat-square" alt="0% Idle CPU/GPU" />
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-64748b?style=flat-square" alt="MIT License" /></a>
</p>

<p align="center">
  <img src="assets/hdr_comparison.jpg" width="860" alt="Native Windows 8-bit clipped TranscodedWallpaper vs windows-hdr-wallpaper 10-bit HDR PQ" />
</p>

<p align="center">
  <em>Left: Windows 10/11 22H2-23H2 native 8-bit SDR clipping on <code>.jxr</code> &nbsp;|&nbsp; Right: 10-bit HDR10 PQ highlight &amp; color preservation</em>
</p>

## Interface &amp; Live OLED Care

<p align="center">
  <img src="assets/monitors_setup.png" width="520" alt="Per-Monitor HDR Setup window showing independent HDR wallpapers, Gloam Gamma 2.2, and Fit OLED scaling" />
</p>

<p align="center">
  <img src="assets/tray_menu.png" width="860" alt="Dark HDR system tray menu with live Brightness slider, OLED Peak Nits Cap, and Gloam compensation" />
</p>

<p align="center">
  <img src="assets/brightness_demo.webp" width="860" alt="Zero-flicker live HDR exposure slider and OLED Peak Nits Cap dimming demo" />
</p>

---

## What Problem Does This Solve?

If you use an **OLED monitor** or **HDR TV** on Windows with HDR enabled, native Windows desktop wallpapers have several frustrating limitations:

1. **Windows 10 and Windows 11 22H2 / 23H2 convert `.jxr` wallpapers into clipped 8-bit SDR JPEGs:** Even when a `.jxr` image looks great in Windows Photos, setting it as a desktop background silently transcodes it into an 8-bit `TranscodedWallpaper` JPEG with blown-out, oversaturated colors.
2. **Even Windows 11 24H2 / 25H2 only supports `.jxr` natively:** Windows still cannot set **HDR PNG (`cICP` PQ / HLG)**, **HDR AVIF / HEIC**, **HDR JPEG XL**, **Google / Android / iPhone / Lightroom Ultra HDR JPEG (Gain Map / ISO 21496-1)**, or **Radiance `.hdr`** photos as true HDR desktop backgrounds.
3. **No per-monitor HDR controls or OLED protection:** You cannot easily set different HDR wallpapers, different scaling modes (`Fill / Fit / Stretch`), or an **OLED Peak Nits Cap** on each display.
4. **Gloam / MHC2 Gamma 2.2 profiles crush shadows on HDR wallpapers:** If you use [**Gloam**](https://github.com/halideworks/gloam) or `win11-hdr-srgb-to-gamma2.2-icm` to fix Windows' washed-out SDR-in-HDR desktop gamma, that hardware 1D LUT also darkens native HDR wallpapers.

---

## Download (Releases)

All release binaries are built automatically from source via [GitHub Actions](.github/workflows/release.yml) and published with `SHA256SUMS.txt` on the [**Releases**](../../releases) page:

| Build | File | Requirements |
| :--- | :--- | :--- |
| **Standalone x64 (Recommended)** | `WindowsHdrWallpaper-win-x64-standalone.exe` (~70 MB) | **None** - download and run on clean 64-bit Windows 10 / 11 |
| **Lightweight x64 (.NET 8)** | `WindowsHdrWallpaper-win-x64-net8.exe` (~2.5 MB) | Requires [.NET 8.0 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) |
| **Lightweight ARM64 (.NET 8)** | `WindowsHdrWallpaper-win-arm64-net8.exe` (~2.5 MB) | Windows 11 ARM64 + .NET 8.0 Desktop Runtime |

### Quick Start
1. Turn on **Use HDR** in `Settings -> System -> Display -> HDR`.
2. Download and run `WindowsHdrWallpaper-win-x64-standalone.exe` (or the lightweight `.NET 8` build).
3. On first run, pick an HDR image from the file dialog.
4. Right-click the **HDR** icon in the system tray to:
   - Open **Monitors -> Configure per-monitor wallpapers...** for multi-monitor setups,
   - Drag the live **Brightness &amp; OLED Care** slider or set an **OLED Peak Nits Cap**,
   - Enable **Explorer menu (Set as HDR Wallpaper)**, **Gloam Gamma 2.2 / 2.4**, **Slideshow**, **Restore Windows wallpaper on exit**, or **Start with Windows**.

### Recommended Windows HDR Setup (Optional, for Best Quality)
- **Enable true 10-bit RGB Full output:** Check `Settings -> System -> Display -> Advanced display` and verify **Bit depth: 10-bit**. If your GPU driver defaults to `8-bit with dithering` or `YCbCr 4:2:2` (common on HDMI TVs), switch to **10 bpc / RGB / Full** in **NVIDIA Control Panel** (`Change resolution -> Use NVIDIA color settings`) or **AMD Adrenalin** (`Display -> Color Depth & Pixel Format`) to eliminate subtle sky/gradient banding.
- **Calibrate your HDR display (Windows 11):** Run Microsoft's official [**Windows HDR Calibration**](https://apps.microsoft.com/detail/9N7F2SM5D1LR) app (also accessible via `Settings -> System -> Display -> HDR -> HDR display calibration`) to create an accurate min/max luminance profile for your monitor or OLED TV.
- **Fix washed-out Windows SDR desktop in HDR with [Gloam](https://github.com/halideworks/gloam):** Windows renders SDR apps, browsers, and the desktop in HDR mode using a piecewise sRGB curve instead of pure Gamma 2.2, which makes shadows look washed out/grey on OLEDs. [**Gloam**](https://github.com/halideworks/gloam/releases) fixes this via a hardware MHC2 Gamma 2.2 LUT (also keeping Windows HDR Calibration data). When using Gloam, enable **Gamma compensation (Gloam / MHC2) -> Gamma 2.2** in this app's tray menu so your HDR wallpaper shadows are not crushed by Gloam's LUT.

---

## Key Features

- **Optimized 10-bit HDR10 PQ pipeline (with FP16 scRGB &amp; SDR fallbacks):** Renders native `DXGI_FORMAT_R10G10B10A2_UNORM` (`G2084_NONE_P2020`) with triangular PDF dithering (preserving pure `0.0` OLED black without banding) via **Direct3D 11 + DirectComposition**, cutting SwapChain VRAM in half compared to FP16 while automatically falling back to `R16G16B16A16_FLOAT` (`G10_NONE_P709`) if needed. Manually enabled SDR displays receive smooth BT.2390 tone-mapped `B8G8R8A8_UNORM` output instead of clipping.
- **0% Idle CPU/GPU &amp; Low VRAM (~75 MB at 4K):** Renders a single static frame only on changes (zero VRR/G-Sync flicker). After 45 seconds of inactivity, decoded source textures and mipmaps are automatically evicted from GPU VRAM while the 10-bit SwapChain stays active at 0% GPU (~75 MB VRAM per 4K display, ~40-45 MB at 1440p).
- **Per-Monitor HDR Wallpapers, Thumbnails &amp; Drag-and-Drop Setup:** Open **Monitors -> Configure per-monitor wallpapers...** to enable/disable individual screens, drag-and-drop HDR files directly onto any monitor card with live tone-mapped thumbnails, and configure per-monitor **Gloam Gamma** and **Fill / Fit (OLED black) / Stretch** scaling. Accurate HDR vs SDR Auto Color Management (ACM) detection prevents Windows 11 ACM SDR monitors from being misidentified as HDR.
- **OLED Care (Peak Nits Cap, Night Mode, Blackout, Pixel Shift &amp; Live Slider):**
  - **Live HDR Brightness slider (10% - 150%)** right in the tray menu (`PerMonitorV2` DPI-aware).
  - **OLED Peak Nits Cap (Unlimited / 1000 / 600 / 400 / 250 nits):** Soft highlight roll-off that tames harsh specular highlights to reduce static OLED burn-in risk without darkening shadows or midtones.
  - **Night Mode (Schedule or Offline NOAA Sunrise/Sunset):** Automatically dims Exposure and lowers the Peak Nits Cap at night using either fixed hours or offline solar sunrise/sunset coordinates, with an optional smooth minute-by-minute transition.
  - **OLED Blackout (`0.0` Pure Black) &amp; Pixel Shift (±6 px / 5 min):** Instantly turn off OLED pixels via the tray menu (or optional `Ctrl+Alt+B` hotkey / `--blackout`), and enable subtle zero-VRAM orbital micro-shifting for static burn-in protection.
  - **Fit (OLED)** scaling mode displays mismatched aspect ratios uncropped with pure `0.0` black bars (turned-off OLED pixels).
- **Automatic Mica / Acrylic Taskbar Blur Sync (with Configurable Restore on Exit):** Renders a GPU ITU-R BT.2390 tone-mapped SDR backdrop asynchronously (or uses the authored SDR base directly for Ultra HDR JPEGs) and applies it via `IDesktopWallpaper` only to active monitor(s). Your original Windows wallpapers are backed up automatically and restored when you disable a monitor, turn off sync, or exit the app (configurable via **Restore Windows wallpaper on exit**).
- **Gloam / MHC2 Gamma 2.2 &amp; 2.4 Compensation:** Mathematically cancels out Gloam's hardware LUT on your HDR wallpaper (and HDR tray menu glow strip) in BT.2020 space while keeping Gloam active for Windows SDR apps and UI, and automatically adapts when you move Windows' SDR content brightness slider.
- **Sharp Image Quality, ICC Gamut &amp; Instant EXIF Auto-Rotation:** Hardware **8x Anisotropic mipmapping** prevents aliasing/shimmering when downscaling 6K-8K HDR photos; embedded ICC `cicp` / `rXYZ` chromaticity (Display P3 / BT.2020) and EXIF orientation are applied automatically; estimated **Peak Nits** and gamut are shown in the tray status.
- **Zero-Flicker Slideshow &amp; Fullscreen/Borderless Game Pause:** Folder slideshow (`5 / 15 / 30 / 60 min`, shuffle-bag without back-to-back repeats) updates textures in place without flickering, and **automatically pauses both slideshow and background watchdog checks during fullscreen and borderless games**.
- **Explorer Context Menu, Optional Global Hotkeys, Diagnostics &amp; On-Click Update Check:** Optional one-click **"Set as HDR Wallpaper"** right-click entry in Windows Explorer (per-user HKCU, no admin required), opt-in global hotkeys (`Ctrl+Alt+B` OLED Blackout, `Ctrl+Alt+N` next wallpaper), one-click privacy-sanitized **Copy diagnostics**, and manual on-click **Check for updates...** with zero background network traffic. Launching with CLI arguments or from Explorer forwards commands to the running tray instance via a per-session, current-user-only Named Pipe.
- **Self-Healing Attachment (Win 10 &amp; Win 11 22H2 / 23H2 / 24H2 / 25H2):** Supports both classic `WorkerW` and Windows 11 24H2+ Raised Desktop (`Progman` child layering), automatically recovering after display hotplug/TV power cycle, sleep resume, lock screen unlock, Explorer restart, and GPU driver reset (`DXGI_ERROR_DEVICE_REMOVED`).

---

## Supported Formats

| Format | Extensions | Decoding &amp; Color Pipeline |
| :--- | :--- | :--- |
| **JPEG XR** | `.jxr`, `.wdp`, `.hdp` | WIC direct `Format64bppRGBAHalf` linear scRGB (Xbox Game Bar / Windows HDR screenshots) |
| **HDR PNG** | `.png` (`cICP` / ICC `cicp` / `rXYZ`) | 16-bit `R16G16B16A16_UNorm` + HLSL ST.2084 PQ / HLG + BT.2020 / Display P3 -> 10-bit PQ HDR10 |
| **HDR AVIF / HEIF** | `.avif`, `.heic`, `.heif`, `.hif` | System WIC (AV1 / HEIF Store extensions) + box-aware ISO-BMFF `pitm`/`ipma`/`colr` parser |
| **HDR JPEG XL** | `.jxl` | System WIC (`Microsoft JPEG-XL Decoder`) + ICC `cicp` / linear float detection |
| **Ultra HDR / ISO 21496-1 JPEG** | `.jpg`, `.jpeg` (Gain Map) | Pure C# MPF + ISO 21496-1 (`APP2`) &amp; XMP (`hdrgm:`) 3-channel parser + primary/alternate ICC gamut (Display P3 / BT.709) + GPU reconstruction |
| **Radiance HDR** | `.hdr` | Built-in pure C# RGBE decoder (adaptive RLE, legacy RLE, uncompressed, +/-Y) directly to linear FP16 |
| **OpenEXR** | `.exr` | Built-in pure C# scanline decoder (None, RLE, ZIPS, ZIP, PIZ, PXR24; HALF/FLOAT + `chromaticities`) directly to linear FP16 |
| **HDR TIFF** | `.tif`, `.tiff` | WIC 16/32-bit IEEE float linear scRGB |
| **SDR &amp; Wide-Gamut SDR** | `.png`, `.jpg`, `.jpeg`, `.webp` | Scaled to each monitor's live Windows SDR content brightness level, with Display P3 / BT.2020 ICC support |

---

## Where to Get True HDR Wallpapers

Most wallpaper sites host 8-bit SDR images labeled "HDR". Below are verified sources of **real 10/16-bit HDR** images that work directly with `windows-hdr-wallpaper`:

| Source | Formats | Notes |
| :--- | :--- | :--- |
| [**HDRWallpaper.com**](https://hdrwallpaper.com) | `.jxr`, Ultra HDR `.jpg` | Free 4K HDR desktop wallpapers (includes a filter for native HDR sources vs upscaled) |
| [**Poly Haven HDRIs (CC0)**](https://polyhaven.com/hdris) | Radiance `.hdr` | Hundreds of public-domain (CC0) 4K-16K `.hdr` panoramas; open `.hdr` files directly without converting |
| [**Ultra_HDR_Samples (GitHub)**](https://github.com/MishaalRahmanGH/Ultra_HDR_Samples) | Ultra HDR `.jpg` (Gain Map) | Open collection of real camera Ultra HDR Gain Map photos |
| [**Greg Benz HDR Gallery**](https://gregbenzphotography.com/hdr/) | Gain Map / `.avif` / `.jxl` | Reference HDR landscape photography and gain-map demos |
| [**r/OLED_Gaming**](https://www.reddit.com/r/OLED_Gaming/) | `.jxr`, `.png`, `.avif` | Search for community packs such as *"301 HDR screenshots (JXR)"* and HDR OLED showcases |

> **Tip - capture your own in 1 second:** Press **`Win + Alt + PrtScn`** (Xbox Game Bar) in any HDR game or HDR video. Windows saves an uncompressed 16-bit linear scRGB `.jxr` screenshot to `Videos\Captures` that you can apply immediately via right-click -> **Set as HDR Wallpaper**.

---

## System Requirements &amp; Honest Limitations

To set realistic expectations before you install:

- **Supported OS:** 64-bit **Windows 10 (1803 - 22H2)** and **Windows 11 (21H2 - 25H2)** with a Direct3D 11.0+ GPU driver (NVIDIA / AMD / Intel / Qualcomm). Older Windows 10 builds (1507 - 1709) and 32-bit Windows are not supported.
- **Windows 11 24H2 / 25H2 note:** Modern 24H2+ *Raised Desktop* (`Progman` layered child behind `SHELLDLL_DefView`) and `DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2` (HDR vs SDR ACM separation) are implemented alongside classic `WorkerW`, though primary live testing is done on Windows 11 22H2. If you spot a 24H2/25H2 edge case (for example with desktop icons hidden), please open an Issue with `%APPDATA%\HdrJxrWallpaper\app.log`.
- **AVIF / HEIC codecs:** Decoding `.avif` and `.heic` relies on Microsoft's Windows Store **AV1 Video Extension** and **HEIF Image Extensions**. Note that Microsoft's current `HEIF Image Extension` WIC decoder internally converts 10-bit PQ `.heic` files to 8-bit SDR before handing pixels to apps; `HdrJxrWallpaper` detects this automatically and renders them safely as SDR instead of blowing highlights out to 10,000 nits. For full 10/16-bit HDR without Store codec limitations, prefer `.jxr`, HDR `.png` (`cICP`), Ultra HDR `.jpg`, `.hdr`, or float `.tif`.
- **Windows 11 context menu:** The optional per-user HKCU Explorer entry appears under **"Show more options" (`Shift+F10`)** in Windows 11 Explorer.
- **SmartScreen warning:** Because this is an unsigned free open-source release, Windows SmartScreen may show a one-time warning on first launch. All releases are compiled transparently by GitHub Actions with `SHA256SUMS.txt` verification.
- **Static HDR on OLED:** Displaying a very bright 800-1000 nit HDR image permanently on an OLED panel accelerates pixel wear. Use the built-in **OLED Peak Nits Cap (250 - 600 nits)**, brightness slider, and folder slideshow to stay OLED-safe.

---

## Gloam / MHC2 Gamma 2.2 &amp; 2.4 Compatibility

Tools like [**Gloam**](https://github.com/halideworks/gloam) (`halideworks/gloam`) and `win11-hdr-srgb-to-gamma2.2-icm` install a display-wide hardware 1D LUT (`LinearToSrgb(L / W)^gamma`) across `[0, SDRWhiteLevel]` so SDR desktop UI renders at pure Gamma 2.2 instead of piecewise sRGB.

Because that LUT runs downstream of DWM on every pixel of the display, native HDR wallpapers get darkened shadows (black crush).

To fix this per-monitor or globally without disabling Gloam:
- Enable **Gamma compensation (Gloam / MHC2) -> Gamma 2.2** (or **Gamma 2.4**) globally or on individual monitors in **Monitors -> Configure per-monitor wallpapers...**.
- The HLSL pixel shader queries each display's live Windows `SDRWhiteLevel` and pre-applies the exact mathematical inverse (`SrgbToLinear((L / W)^(1/gamma))`) in BT.2020 space below SDR white, canceling out the LUT cleanly on the wallpaper while keeping Gloam active everywhere else.

---

## CLI Options (Live IPC Supported)

Running any command below while `HdrJxrWallpaper` is already in the tray forwards the arguments to the running instance immediately with zero flicker:

```powershell
# Launch with saved config (or open file picker on first run)
.\WindowsHdrWallpaper.exe

# Apply on all HDR monitors with Gloam Gamma 2.2 compensation and 400-nit OLED peak cap
.\WindowsHdrWallpaper.exe "C:\path\to\photo.jxr" --all-hdr --gamma-comp 2.2 --peak-cap 400

# Assign different HDR wallpapers to individual monitors without affecting others
.\WindowsHdrWallpaper.exe --set-monitor "OLED TV" "C:\path\to\tv_hdr.jxr"
.\WindowsHdrWallpaper.exe --set-monitor "G24H2" "C:\path\to\desk_hdr.png"

# Target a single monitor with Fit (OLED black letterbox) scaling
.\WindowsHdrWallpaper.exe "C:\path\to\photo.png" --monitor "OLED TV" --scale fit

# Adjust exposure, toggle OLED Blackout, or advance slideshow from a hotkey or script
.\WindowsHdrWallpaper.exe --exposure 0.85
.\WindowsHdrWallpaper.exe --blackout
.\WindowsHdrWallpaper.exe --next
```

Configuration, original wallpaper backups, and rotating logs (`app.log` / `app.prev.log`) are stored in `%APPDATA%\HdrJxrWallpaper\`.

---

## FAQ

**Does this work on Windows 10 and Windows 11 22H2 / 23H2 where `.jxr` wallpapers turn 8-bit?**
Yes. It bypasses Windows' SDR `TranscodedWallpaper` JPEG transcoder completely and renders the original 10/16-bit HDR data straight through Direct3D 11 + DirectComposition.

**Does it hurt gaming FPS or use GPU in the background?**
No. It renders a single static frame only when you change the wallpaper or move a setting, so idle usage is **0% CPU / 0% GPU** (no VRR flicker), **~24 MB RAM**, and **~75 MB VRAM per 4K display** (~40-45 MB at 1440p) after source textures are automatically evicted from VRAM at 45 seconds of inactivity. Both slideshow and watchdog checks automatically pause whenever a fullscreen or borderless game is active.

**Why does taskbar blur / Mica match my HDR wallpaper?**
Because Windows' built-in taskbar blur reads the system SDR wallpaper instead of `WorkerW`, this app automatically generates a clean BT.2390 tone-mapped SDR backdrop behind the scenes and restores your original Windows wallpaper if you turn sync off, disable a monitor, or exit the app (configurable).

**Can I set different 10-bit HDR wallpapers on each monitor in Windows 10 / 11?**
Yes - in the tray menu, open **Monitors -> Configure per-monitor wallpapers...** to enable or disable individual displays, pick a custom HDR wallpaper (`.jxr`, `.png`, `.avif`, `.heic`, `.hdr`, Ultra HDR `.jpg`), and configure scaling (`Fill / Fit OLED / Stretch`) and **Gloam Gamma 2.2 / 2.4** compensation independently per display.

---

## Build From Source

Requires [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) on Windows 10 / 11. Shaders in `Shaders/*.hlsl` are precompiled into `CompiledShaders.cs` and can be reproducibly rebuilt at any time with Windows SDK `fxc.exe`:

```powershell
# (Optional) Recompile Shaders/*.hlsl -> CompiledShaders.cs using Windows SDK fxc.exe
.\scripts\Compile-Shaders.ps1

# Standalone single-file executable (no .NET runtime needed on target PC)
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o .\dist\standalone

# Lightweight single-file executable (requires .NET 8.0 Desktop Runtime)
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o .\dist\net8
```

## License

[MIT](LICENSE)
