<p align="center">
  <img src="assets/icon.png" width="112" alt="windows-hdr-wallpaper - 10-bit HDR desktop wallpaper app for Windows 10 and Windows 11" />
</p>

<h1 align="center">windows-hdr-wallpaper</h1>

<p align="center">
  <strong>True 10-bit HDR desktop wallpapers for Windows 10 &amp; Windows 11 (22H2 / 23H2 / 24H2 / 25H2)</strong><br/>
  Set different HDR wallpapers per monitor (JXR, HDR PNG PQ/HLG, AVIF, HEIC, JXL, Ultra HDR / ISO 21496-1 Gain Map JPEG, Radiance HDR, Float TIFF) with <strong>Gloam / MHC2 Gamma 2.2 compensation</strong>, <strong>OLED Peak Nits Cap</strong>, <strong>automatic Mica/Acrylic taskbar sync</strong>, and <strong>0% idle CPU/GPU (~24 MB RAM)</strong>.
</p>

---

## What Problem Does This Solve?

If you use an **OLED monitor** or **HDR TV** on Windows with HDR enabled, native Windows desktop wallpapers have several frustrating limitations:

1. **Windows 10 and Windows 11 22H2 / 23H2 convert `.jxr` wallpapers into clipped 8-bit SDR JPEGs:** Even when a `.jxr` image looks great in Windows Photos, setting it as a desktop background silently transcodes it into an 8-bit `TranscodedWallpaper` JPEG with blown-out, oversaturated colors.
2. **Even Windows 11 24H2 / 25H2 only supports `.jxr` natively:** Windows still cannot set **HDR PNG (`cICP` PQ / HLG)**, **HDR AVIF / HEIC**, **HDR JPEG XL**, **Google / Android / iPhone / Lightroom Ultra HDR JPEG (Gain Map / ISO 21496-1)**, or **Radiance `.hdr`** photos as true HDR desktop backgrounds.
3. **No per-monitor HDR controls or OLED protection:** You cannot easily set different HDR wallpapers, different scaling modes (`Fill / Fit / Stretch`), or an **OLED Peak Nits Cap** on each display.
4. **Gloam / MHC2 Gamma 2.2 profiles crush shadows on HDR wallpapers:** If you use [**Gloam**](https://github.com/halideworks/gloam) or `win11-hdr-srgb-to-gamma2.2-icm` to fix Windows' washed-out SDR-in-HDR desktop gamma, that hardware 1D LUT also darkens native HDR wallpapers.

---

## Key Features

- **True 16-bit FP16 linear scRGB pipeline:** Renders native `DXGI_FORMAT_R16G16B16A16_FLOAT` (`G10_NONE_P709`) via **Direct3D 11 + DirectComposition** behind your desktop icons at **0% idle CPU / 0% idle GPU** and **~24 MB RAM** (using precompiled DXBC shaders and `IDXGIDevice3.Trim()`).
- **Per-Monitor HDR Wallpapers & Dedicated Dark Setup Window:** Open **Monitors -> Configure per-monitor wallpapers...** to enable/disable individual screens, assign different HDR wallpapers per monitor, and configure per-monitor **Gloam Gamma** and **Fill / Fit (OLED black) / Stretch** scaling. Disabling a monitor automatically restores its original Windows wallpaper.
- **OLED Care (Peak Nits Cap + Live Brightness Slider):**
  - **Live HDR Brightness slider (10% - 150%)** right in the tray menu (`PerMonitorV2` DPI-aware).
  - **OLED Peak Nits Cap (Unlimited / 1000 / 600 / 400 / 250 nits):** Soft highlight roll-off that tames harsh specular highlights to reduce static OLED burn-in risk without darkening shadows or midtones.
  - **Fit (OLED)** scaling mode displays mismatched aspect ratios uncropped with pure `0.0` black bars (turned-off OLED pixels).
- **Automatic Mica / Acrylic Taskbar Blur Sync (with Backup & Restore):** Renders a GPU ITU-R BT.2390 tone-mapped SDR backdrop asynchronously (zero UI lag) and applies it via `IDesktopWallpaper` only to active HDR monitor(s). Your original Windows wallpapers are backed up automatically and restored if you disable sync or turn off HDR wallpapers on a monitor.
- **Gloam / MHC2 Gamma 2.2 & 2.4 Compensation:** Mathematically cancels out Gloam's hardware LUT on your HDR wallpaper while keeping Gloam active for Windows SDR apps and UI, and automatically adapts when you move Windows' SDR content brightness slider.
- **Sharp Image Quality & EXIF Auto-Rotation:** Hardware **8x Anisotropic mipmapping** prevents aliasing/shimmering when downscaling 6K-8K HDR photos; EXIF orientation is applied automatically; estimated **Peak Nits** and gamut are shown in the tray status.
- **Zero-Flicker Slideshow & Game Mode:** Folder slideshow (`5 / 15 / 30 / 60 min`, shuffle-bag without back-to-back repeats) updates textures in place in ~1-5 ms without flickering, and **automatically pauses during fullscreen games and apps**.
- **Explorer Context Menu & Live IPC:** Optional one-click **"Set as HDR Wallpaper"** right-click entry in Windows Explorer (per-user HKCU, no admin required). Launching with CLI arguments or from Explorer updates the running tray instance instantly via Named Pipe IPC.
- **Self-Healing Attachment (Win 10 & Win 11 22H2 / 23H2 / 24H2 / 25H2):** Supports both classic `WorkerW` and Windows 11 24H2+ Raised Desktop (`Progman` child layering), automatically recovering after display hotplug/TV power cycle, sleep resume, lock screen unlock, Explorer restart, and GPU driver reset.

---

## Download (Releases)

All release binaries are built automatically from source via [GitHub Actions](.github/workflows/release.yml) and published with `SHA256SUMS.txt` on the [**Releases**](../../releases) page:

| Build | File | Requirements |
| :--- | :--- | :--- |
| **Standalone x64 (Recommended)** | `HdrJxrWallpaper-win-x64-standalone.exe` (~70 MB) | **None** - download and run on clean 64-bit Windows 10 / 11 |
| **Lightweight x64 (.NET 8)** | `HdrJxrWallpaper-win-x64-net8.exe` (~2.5 MB) | Requires [.NET 8.0 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) |
| **Lightweight ARM64 (.NET 8)** | `HdrJxrWallpaper-win-arm64-net8.exe` (~2.5 MB) | Windows 11 ARM64 + .NET 8.0 Desktop Runtime |

### Quick Start
1. Turn on **Use HDR** in `Settings -> System -> Display -> HDR`.
2. Download and run `HdrJxrWallpaper-win-x64-standalone.exe` (or the lightweight `.NET 8` build).
3. On first run, pick an HDR image from the file dialog.
4. Right-click the **HDR** icon in the system tray to:
   - Open **Monitors -> Configure per-monitor wallpapers...** for multi-monitor setups,
   - Drag the live **Brightness & OLED Care** slider or set an **OLED Peak Nits Cap**,
   - Enable **Explorer menu (Set as HDR Wallpaper)**, **Gloam Gamma 2.2 / 2.4**, **Slideshow**, or **Start with Windows**.

---

## Supported HDR Formats

| Format | Extensions | Decoding &amp; Color Pipeline |
| :--- | :--- | :--- |
| **JPEG XR** | `.jxr`, `.wdp`, `.hdp` | WIC direct `Format64bppRGBAHalf` linear scRGB (Xbox Game Bar / Windows HDR screenshots) |
| **HDR PNG** | `.png` (`cICP` / ICC `cicp`) | 16-bit `R16G16B16A16_UNorm` + HLSL ST.2084 PQ / HLG + BT.2020 / Display P3 -> scRGB |
| **HDR AVIF / HEIF** | `.avif`, `.heic`, `.heif`, `.hif` | System WIC (AV1 / HEIF Store extensions) + box-aware ISO-BMFF `pitm`/`ipma`/`colr` parser |
| **HDR JPEG XL** | `.jxl` | System WIC (`Microsoft JPEG-XL Decoder`) + ICC `cicp` / linear float detection |
| **Ultra HDR / ISO 21496-1 JPEG** | `.jpg`, `.jpeg` (Gain Map) | Pure C# MPF + ISO 21496-1 (`APP2`) &amp; XMP (`hdrgm:`) 3-channel parser + primary ICC gamut (Display P3 / BT.709) + GPU reconstruction |
| **Radiance HDR** | `.hdr` | Built-in pure C# RGBE decoder (adaptive RLE, legacy RLE, uncompressed, +/-Y) directly to linear FP16 |
| **HDR TIFF** | `.tif`, `.tiff` | WIC 16/32-bit IEEE float linear scRGB |

Standard SDR `.png`, `.jpg`, and `.webp` images are also supported and scaled to each monitor's live Windows SDR content brightness level.

---

## System Requirements & Honest Limitations

To set realistic expectations before you install:

- **Supported OS:** 64-bit **Windows 10 (1803 - 22H2)** and **Windows 11 (21H2 - 25H2)** with a Direct3D 11.0+ GPU driver (NVIDIA / AMD / Intel / Qualcomm). Older Windows 10 builds (1507 - 1709) and 32-bit Windows are not supported.
- **Windows 11 24H2 / 25H2 note:** Modern 24H2+ *Raised Desktop* (`Progman` layered child behind `SHELLDLL_DefView`) is implemented alongside classic `WorkerW`, though primary live testing is done on Windows 11 22H2. If you spot a 24H2/25H2 edge case (for example with desktop icons hidden), please open an Issue with `%APPDATA%\HdrJxrWallpaper\app.log`.
- **AVIF / HEIC codecs:** Decoding `.avif` and `.heic` relies on Microsoft's free Windows Store **AV1 Video Extension** and **HEIF Image Extensions**. On stripped Windows LTSC builds without those Store extensions, `.avif`/`.heic` will not open, while `.jxr`, HDR `.png`, Ultra HDR `.jpg`, `.hdr`, and float `.tif` work out of the box with zero extra codecs.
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
.\HdrJxrWallpaper.exe

# Apply on all HDR monitors with Gloam Gamma 2.2 compensation and 400-nit OLED peak cap
.\HdrJxrWallpaper.exe "C:\path\to\photo.jxr" --all-hdr --gamma-comp 2.2 --peak-cap 400

# Assign different HDR wallpapers to individual monitors without affecting others
.\HdrJxrWallpaper.exe --set-monitor "OLED TV" "C:\path\to\tv_hdr.jxr"
.\HdrJxrWallpaper.exe --set-monitor "G24H2" "C:\path\to\desk_hdr.png"

# Target a single monitor with Fit (OLED black letterbox) scaling
.\HdrJxrWallpaper.exe "C:\path\to\photo.png" --monitor "OLED TV" --scale fit

# Adjust exposure or advance slideshow from a hotkey or script
.\HdrJxrWallpaper.exe --exposure 0.85
.\HdrJxrWallpaper.exe --next
```

Configuration, original wallpaper backups, and rotating logs (`app.log` / `app.prev.log`) are stored in `%APPDATA%\HdrJxrWallpaper\`.

---

## FAQ

**Does this work on Windows 10 and Windows 11 22H2 / 23H2 where `.jxr` wallpapers turn 8-bit?**
Yes. It bypasses Windows' SDR `TranscodedWallpaper` JPEG transcoder completely and renders the original 10/16-bit HDR data straight through Direct3D 11 + DirectComposition.

**Does it hurt gaming FPS or use GPU in the background?**
No. It renders a single static frame only when you change the wallpaper or move a setting, so idle usage is **0% CPU / 0% GPU** and ~24 MB RAM. Slideshow automatically pauses whenever a fullscreen game or app is running.

**Why does taskbar blur / Mica match my HDR wallpaper?**
Because Windows' built-in taskbar blur reads the system SDR wallpaper instead of `WorkerW`, this app automatically generates a clean BT.2390 tone-mapped SDR backdrop behind the scenes and restores your original Windows wallpaper if you turn sync off or disable a monitor.

**Можно ли ставить разные 10-битные HDR-обои на каждый монитор на Windows 10 / 11?**
Да - в меню трея выберите **Мониторы -> Настроить обои по мониторам...**, чтобы независимо включить нужные экраны, выбрать свои HDR-обои (`.jxr`, `.png`, `.avif`, `.heic`, `.hdr`, Ultra HDR `.jpg`), задать масштаб (`Fill / Fit OLED / Stretch`) и компенсацию **Gloam Gamma 2.2 / 2.4** отдельно для каждого дисплея.

---

## Build From Source

Requires [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) on Windows 10 / 11 (shaders in `Shaders/*.hlsl` are already precompiled into `CompiledShaders.cs`):

```powershell
# Standalone single-file executable (no .NET runtime needed on target PC)
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o .\dist\standalone

# Lightweight single-file executable (requires .NET 8.0 Desktop Runtime)
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o .\dist\net8
```

## License

[MIT](LICENSE)
