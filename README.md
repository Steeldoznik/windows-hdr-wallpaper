<p align="center">
  <img src="assets/icon.png" width="112" alt="windows-hdr-wallpaper - 10-bit HDR desktop wallpaper app for Windows 10 and Windows 11" />
</p>

<h1 align="center">windows-hdr-wallpaper</h1>

<p align="center">
  <strong>True 10-bit HDR desktop wallpapers and OLED care for Windows 10 &amp; Windows 11</strong><br/>
  0% idle GPU, per-monitor HDR brightness &amp; peak caps, offline Night Mode, Full-screen OLED Blackout, and Gloam Gamma 2.2 compensation.
</p>

<p align="center">
  <a href="https://github.com/Steeldoznik/windows-hdr-wallpaper/releases/latest"><img src="https://img.shields.io/github/v/release/Steeldoznik/windows-hdr-wallpaper?style=flat-square&color=38c6f4" alt="Latest Release" /></a>
  <img src="https://img.shields.io/badge/Windows-10%20%2F%2011%20(1803--25H2)-2563eb?style=flat-square" alt="Windows 10 / 11" />
  <img src="https://img.shields.io/badge/Pipeline-10--bit%20HDR10%20PQ-0ea5e9?style=flat-square" alt="10-bit HDR10 PQ" />
  <img src="https://img.shields.io/badge/Idle%20CPU%20%2F%20GPU-0%25%20(~24%20MB%20RAM)-10b981?style=flat-square" alt="0% Idle CPU/GPU" />
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-64748b?style=flat-square" alt="MIT License" /></a>
</p>

<p align="center">
  <img src="assets/hdr_comparison.jpg" width="880" alt="Native Windows 8-bit clipped TranscodedWallpaper vs windows-hdr-wallpaper 10-bit HDR PQ" />
</p>

<p align="center">
  <em>Left: Windows 10 / 11 22H2-23H2 native 8-bit SDR clipping on <code>.jxr</code> &nbsp;|&nbsp; Right: 10-bit HDR10 PQ output with intact highlights and shadows</em>
</p>

---

## Why Use This?

Windows HDR desktop wallpapers still break in obvious ways on OLED monitors and HDR TVs:

1. **Windows 10 and Windows 11 22H2 / 23H2 crush `.jxr` wallpapers into 8-bit SDR JPEGs.** Even when a `.jxr` file looks right in Windows Photos, setting it as a desktop background silently transcodes it to `TranscodedWallpaper` with clipped skies and oversaturated colors.
2. **Even Windows 11 24H2 / 25H2 only supports `.jxr`.** You still cannot set **HDR PNG (`cICP` PQ / HLG)**, **HDR AVIF / HEIC**, **HDR JPEG XL**, **Ultra HDR Gain Map JPEG (ISO 21496-1)**, **Radiance `.hdr`**, or **OpenEXR `.exr`** directly as HDR desktop backgrounds.
3. **No OLED safety controls.** Leaving a 1000-nit static image on an OLED panel invites burn-in. Windows gives you no per-monitor peak luminance cap, no night dimming schedule, and no instant blackout without toggling HDMI or shuffling desktop windows.
4. **Gloam / MHC2 Gamma 2.2 profiles crush HDR wallpaper shadows.** If you use [Gloam](https://github.com/halideworks/gloam) to fix Windows' washed-out SDR-in-HDR desktop gamma, its hardware 1D LUT also darkens native HDR wallpapers.

`windows-hdr-wallpaper` renders a single static 10-bit HDR10 PQ frame via Direct3D 11 + DirectComposition and then stops. Idle load is **0% CPU, 0% GPU, ~24 MB RAM, ~75 MB VRAM at 4K**, with **0 background network requests**.

---

## Interface &amp; OLED Care

<p align="center">
  <img src="assets/brightness_demo.webp" width="880" alt="Live HDR exposure slider, Night Mode preview, built-in 10-bit HDR test pattern, and Full-screen OLED Blackout" />
</p>

<p align="center">
  <em>Live Exposure &amp; Peak Cap roll-off, Night Mode Preview, built-in HLSL 10-bit HDR Test Pattern, and 0.0-nit Full-screen OLED Blackout</em>
</p>

<table>
  <tr>
    <td align="center" width="54%">
      <img src="assets/monitors_setup.png" alt="Per-Monitor HDR Setup window with Identify, 10-bit HDR Test, per-monitor Brightness, Peak Cap, Gloam, and Scale" /><br/>
      <em>Per-Monitor Setup: drag-and-drop cards, Identify (1 / 2), HDR Test (10-bit), and per-monitor Brightness / Peak Cap / Gloam / Scale</em>
    </td>
    <td align="center" width="46%">
      <img src="assets/night_mode.png" alt="Offline Night Mode window with 48 built-in cities, timezone estimator, NOAA sunrise/sunset, and live Preview Night" /><br/>
      <em>Offline Night Mode: 48 built-in cities, By timezone estimator, NOAA solar schedule, and live Preview Night</em>
    </td>
  </tr>
</table>

<p align="center">
  <img src="assets/tray_menu.png" width="880" alt="Dark HDR system tray menu with top-level Blackout, Brightness & OLED Care slider, Blackout scope, Idle Blackout selector, and Monitors menu" />
</p>

<p align="center">
  <em>Tray menu: top-level Blackout toggle, live Exposure slider, Peak Nits Cap, Full-screen vs Wallpaper Blackout scope, inline Idle Blackout timer, and Monitors quick-actions</em>
</p>

---

## Download

Release builds are compiled from source by [GitHub Actions](.github/workflows/release.yml) and published with `SHA256SUMS.txt` on the [**Releases**](../../releases) page:

| Build | File | Requirements |
| :--- | :--- | :--- |
| **Standalone x64 (Recommended)** | `WindowsHdrWallpaper-win-x64-standalone.exe` (~70 MB) | None - runs on clean 64-bit Windows 10 / 11 |
| **Standalone ARM64** | `WindowsHdrWallpaper-win-arm64-standalone.exe` (~70 MB) | None - runs on clean Windows 11 ARM64 |
| **Lightweight x64 (.NET 8)** | `WindowsHdrWallpaper-win-x64-net8.exe` (~2.5 MB) | [.NET 8.0 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) |
| **Lightweight ARM64 (.NET 8)** | `WindowsHdrWallpaper-win-arm64-net8.exe` (~2.5 MB) | Windows 11 ARM64 + .NET 8.0 Desktop Runtime |

### Quick Start
1. Turn on **Use HDR** in `Settings -> System -> Display -> HDR`.
2. Download and run `WindowsHdrWallpaper-win-x64-standalone.exe` (or the `.NET 8` / `ARM64` build).
3. On first run, the **Per-Monitor HDR Setup** window opens directly: drop an HDR image onto any monitor card, or click **HDR Test (10-bit)** to verify your display signal immediately without needing a file first.
4. Right-click the **HDR** tray icon for **Pure Black (Blackout)**, **Brightness &amp; OLED Care**, **Slideshow**, **Monitors**, and **Settings** (Gloam Gamma 2.2 / 2.4, Explorer right-click menu, global hotkeys, autostart, and restore-on-exit).

### Recommended Display Settings (Optional)
- **Use 10-bit RGB Full output:** In `Settings -> System -> Display -> Advanced display`, confirm **Bit depth: 10-bit**. On HDMI TVs, GPU drivers often default to 8-bit or YCbCr 4:2:2; switch to **10 bpc / RGB / Full** in NVIDIA Control Panel or AMD Adrenalin to avoid gradient banding.
- **Calibrate min/max luminance (Windows 11):** Run Microsoft's [Windows HDR Calibration](https://apps.microsoft.com/detail/9N7F2SM5D1LR) app so Windows reports accurate peak nits to DWM and this app.
- **Using [Gloam](https://github.com/halideworks/gloam) for SDR-in-HDR Gamma 2.2:** Enable **Settings -> Gamma 2.2 compensation (for Gloam Gamma 2.2)** globally or per monitor. The shader inverts Gloam's 1D LUT strictly below `SDRWhiteLevel` in BT.2020 space so HDR wallpaper shadows stay accurate while Gloam remains active for desktop apps.

---

## Features

### 10-bit HDR Pipeline &amp; Zero-Idle Resource Budget
- **Native 10-bit PQ BT.2020 output (`R10G10B10A2_UNORM`):** Renders directly in HDMI/DP HDR10 wire format via Direct3D 11 + DirectComposition with 1.0 LSB TPDF dithering (keeps pure `0.0` OLED black without shadow quantization). Automatically falls back to `R16G16B16A16_FLOAT` (`scRGB`) if PQ10 is unavailable, and applies ITU-R BT.2390 tone mapping on manually enabled SDR displays.
- **0% idle GPU &amp; automatic VRAM eviction:** Draws one static frame on changes only (no render loop, zero VRR / G-Sync flicker). After 45 seconds of inactivity, decoded source textures and mipmaps are evicted from GPU VRAM while SwapChains remain displayed (~75 MB VRAM at 4K, ~40-45 MB at 1440p).
- **Color accuracy fixes:** Expands `VideoFullRangeFlag = 0` (Limited Range 16-235 / 64-940) to Full Range before EOTF so AVIF/HEIC/PNG blacks hit true `0.0` on OLED instead of lifted dark grey. Generates hardware mipmaps in linear light (`R8G8B8A8_UNorm_SRgb` or FP16 LUT linearization before `GenerateMips`) with 8x anisotropic filtering so downscaling 6K-8K photos does not darken bright specular highlights.

### Per-Monitor Setup, Identify &amp; Built-In 10-bit HDR Test
- **Independent per-monitor configuration:** Enable or disable displays individually, drag and drop files onto any card with tone-mapped thumbnails, and override **Gloam Gamma**, **Scale (`Fill` / `Fit` OLED black / `Stretch`)**, **Brightness (`Exposure`)**, and **Peak Nits Cap** per display (while automatically respecting Windows 11 SDR Auto Color Management vs true HDR).
- **Identify monitors (1 / 2):** Shows click-through (`WS_EX_TRANSPARENT | WS_EX_NOACTIVATE`) badges for 2 seconds on each display with its index, model name, HDR/SDR mode, and peak luminance.
- **Built-in 10-bit HDR Test Pattern:** Procedural HLSL pattern (0 external assets) with a pure `0.0` OLED black bar, `0-10` nit near-black smooth ramp + 10 discrete steps (ideal for checking shadow lift or Gloam calibration), labeled `100 / 203 / 400 / 1000` nit reference patches, and BT.2020 R/G/B/W ramps.

### OLED Care Suite
- **Live Brightness slider (10% - 150%) &amp; Peak Nits Cap (`Unlimited / 1000 / 600 / 400 / 250` nits):** Smooth highlight roll-off caps specular peaks without crushing shadows or midtones.
- **Offline Night Mode:** Automatically lowers Exposure and Peak Nits Cap using fixed hours or offline NOAA sunrise/sunset math. Includes 48 built-in cities, a zero-network **By timezone** coordinate estimator, optional smooth minute-by-minute ramp, and a live **Preview Night** button that rolls back automatically if you cancel.
- **OLED Blackout (Full screen or Wallpaper only) &amp; Idle Blackout:**
  - **Full screen (default):** Covers active monitor(s) - desktop icons, windows, and taskbar - with a pure `0.0` `#000000` OLED curtain and hides the cursor on that screen at 0% GPU, without turning off HDMI or scrambling window layouts. Any click or key exits immediately.
  - **Wallpaper only:** Blanks the wallpaper layer while leaving windows visible, with an optional pure-black SDR taskbar backdrop sync.
  - **Idle Blackout (`Off / 5m / 10m / 15m / 30m`):** Inline selector in **Brightness &amp; OLED Care** using `GetLastInputInfo`. Pauses automatically during fullscreen or borderless games/video and wakes on the first mouse movement or keypress.
- **Uniform OLED Pixel Shift (`+/-6 px` every 5 min):** Zero-VRAM orbital micro-shift with uniform aspect-preserving scaling.

### Everyday Desktop Integration
- **Mica / Acrylic taskbar blur sync:** Asynchronously renders a BT.2390 SDR backdrop (or uses the authored SDR base on Ultra HDR JPEGs) and sets it only on active monitor(s), backing up and restoring your original Windows wallpapers on disable or exit.
- **Zero-flicker folder slideshow:** `5 / 15 / 30 / 60 min` intervals with shuffle-bag ordering (no immediate repeats) and automatic pause during fullscreen/borderless games.
- **Self-healing desktop attachment:** Supports both classic `WorkerW` and Windows 11 24H2+ Raised Desktop (`Progman` layered child), recovering cleanly after display hotplug, TV power cycles, sleep/lock, Explorer restart, and GPU driver reset (`DXGI_ERROR_DEVICE_REMOVED`).
- **Explorer menu, optional hotkeys &amp; diagnostics:** Per-user HKCU `"Set as HDR Wallpaper"` right-click item (no admin needed), opt-in global hotkeys (`Ctrl+Shift+Alt+B` Blackout, `Ctrl+Shift+Alt+N` next wallpaper), privacy-sanitized **Copy diagnostics**, and manual on-click **Check for updates...**.

---

## Supported Formats

| Format | Extensions | Pipeline Details |
| :--- | :--- | :--- |
| **JPEG XR** | `.jxr`, `.wdp`, `.hdp` | WIC `Format64bppRGBAHalf` linear scRGB (Xbox Game Bar / Windows HDR captures) |
| **HDR PNG** | `.png` (`cICP` / ICC `cicp` / `rXYZ`) | 16-bit `R16G16B16A16_UNorm` + PQ / HLG + Limited Range expansion + BT.2020 / Display P3 |
| **HDR AVIF / HEIF** | `.avif`, `.heic`, `.heif`, `.hif` | System WIC (AV1 / HEIF Store extensions) + ISO-BMFF `pitm`/`ipma`/`colr`/`nclx` + `VideoFullRangeFlag` |
| **HDR JPEG XL** | `.jxl` | System WIC (`Microsoft JPEG-XL Decoder`) + ICC `cicp` / linear float detection |
| **Ultra HDR JPEG** | `.jpg`, `.jpeg` (Gain Map) | Pure C# MPF + ISO 21496-1 (`APP2`, incl. `BaseRenditionIsHDR` and `0x08` common denominator) &amp; XMP (`hdrgm:`) + GPU reconstruction |
| **Radiance HDR** | `.hdr` | Built-in pure C# RGBE decoder (adaptive/legacy RLE, uncompressed, +/-Y) to linear FP16 |
| **OpenEXR** | `.exr` | Built-in pure C# scanline decoder (None, RLE, ZIPS, ZIP, PIZ, PXR24; HALF/FLOAT, `chromaticities` incl. **ACEScg AP1**, and `whiteLuminance`) |
| **HDR TIFF** | `.tif`, `.tiff` | WIC 16/32-bit IEEE float linear scRGB |
| **SDR &amp; Wide-Gamut SDR** | `.png`, `.jpg`, `.jpeg`, `.webp` | Scaled to each display's live Windows `SDRWhiteLevel`, with Display P3 / BT.2020 ICC support |

---

## Where to Find Real HDR Wallpapers

Most wallpaper sites serve 8-bit SDR JPEGs tagged "HDR". These sources provide genuine 10/16-bit HDR files:

| Source | Formats | Notes |
| :--- | :--- | :--- |
| [**HDRWallpaper.com**](https://hdrwallpaper.com) | `.jxr`, Ultra HDR `.jpg` | Free 4K HDR desktop wallpapers (filterable by native HDR vs upscaled) |
| [**Poly Haven HDRIs (CC0)**](https://polyhaven.com/hdris) | Radiance `.hdr`, `.exr` | Public-domain (CC0) 4K-16K panoramas; open `.hdr` or `.exr` directly |
| [**Ultra_HDR_Samples (GitHub)**](https://github.com/MishaalRahmanGH/Ultra_HDR_Samples) | Ultra HDR `.jpg` | Real camera ISO 21496-1 / XMP Gain Map photos |
| [**Greg Benz HDR Gallery**](https://gregbenzphotography.com/hdr/) | Gain Map, `.avif`, `.jxl` | Reference HDR landscape photography |
| [**r/OLED_Gaming**](https://www.reddit.com/r/OLED_Gaming/) | `.jxr`, `.png`, `.avif` | Community packs such as *"301 HDR screenshots (JXR)"* |

> **Capture your own:** Press **`Win + Alt + PrtScn`** (Xbox Game Bar) in any HDR game or video. Windows writes an uncompressed 16-bit scRGB `.jxr` to `Videos\Captures` that you can drop straight onto a monitor card.

---

## System Requirements &amp; Known Limitations

- **OS &amp; GPU:** 64-bit **Windows 10 (1803 - 22H2)** or **Windows 11 (21H2 - 25H2)** with a Direct3D 11.0+ GPU (NVIDIA, AMD, Intel, Qualcomm). 32-bit Windows and Win 10 builds older than 1803 are not supported.
- **Windows 11 24H2 / 25H2:** Raised Desktop (`Progman` child layering) and `DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2` (HDR vs SDR ACM separation) are implemented alongside classic `WorkerW`. Primary hardware testing is performed on Windows 11 22H2; if you hit a 24H2/25H2 edge case (e.g. hidden desktop icons), please attach `%APPDATA%\HdrJxrWallpaper\app.log` in an Issue.
- **AVIF / HEIC Store codecs:** `.avif` and `.heic` rely on Microsoft's **AV1 Video Extension** and **HEIF Image Extensions**. Microsoft's current HEIF WIC codec internally converts 10-bit PQ `.heic` files to 8-bit SDR; the app detects this and renders them safely as SDR instead of over-boosting highlights. For guaranteed 10/16-bit HDR with no Store codec quirks, use `.jxr`, HDR `.png`, Ultra HDR `.jpg`, `.hdr`, `.exr`, or float `.tif`.
- **Windows 11 Explorer menu:** The optional HKCU right-click entry lives under **"Show more options" (`Shift+F10`)** in Windows 11 Explorer.
- **SmartScreen:** Releases are unsigned open-source executables, so Windows SmartScreen may prompt once on first run. Every release is built in public via GitHub Actions with verifiable `SHA256SUMS.txt`.

---

## CLI &amp; Live IPC

Passing flags while `WindowsHdrWallpaper.exe` is already running forwards commands over a current-user-only Named Pipe with no restart or flicker:

```powershell
# Launch with saved config (opens Per-Monitor Setup on first run)
.\WindowsHdrWallpaper.exe

# Apply on all HDR displays with Gloam Gamma 2.2 and a 400-nit OLED peak cap
.\WindowsHdrWallpaper.exe "C:\path\to\photo.jxr" --all-hdr --gamma-comp 2.2 --peak-cap 400

# Assign different wallpapers to specific monitors without touching others
.\WindowsHdrWallpaper.exe --set-monitor "LG C4 OLED" "C:\path\to\tv_hdr.jxr"
.\WindowsHdrWallpaper.exe --set-monitor "ASUS ROG" "C:\path\to\desk_hdr.png"

# Target one monitor with Fit (pure 0.0 OLED black bars)
.\WindowsHdrWallpaper.exe "C:\path\to\photo.png" --monitor "LG C4 OLED" --scale fit

# Scriptable exposure, Blackout toggle, and slideshow advance
.\WindowsHdrWallpaper.exe --exposure 0.85
.\WindowsHdrWallpaper.exe --blackout
.\WindowsHdrWallpaper.exe --next
```

Config, original wallpaper backups, and rotating logs (`app.log` / `app.prev.log`) are stored in `%APPDATA%\HdrJxrWallpaper\`.

---

## Build &amp; Test From Source

Requires [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) on Windows 10 / 11. HLSL shaders in `Shaders/*.hlsl` are precompiled into `CompiledShaders.cs` and can be rebuilt with Windows SDK `fxc.exe`.

```powershell
# (Optional) Recompile Shaders/*.hlsl -> CompiledShaders.cs
.\scripts\Compile-Shaders.ps1

# Build Release (0 warnings) and run all 29 xUnit tests (including D3D11 shader verification)
dotnet build HdrJxrWallpaper.csproj -c Release -warnaserror
dotnet test tests\HdrJxrWallpaper.Tests\HdrJxrWallpaper.Tests.csproj -c Release

# Publish standalone single-file exe (win-x64 or win-arm64)
dotnet publish HdrJxrWallpaper.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o .\dist\standalone

# Publish lightweight .NET 8 single-file exe
dotnet publish HdrJxrWallpaper.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o .\dist\net8
```

## License

[MIT](LICENSE)
