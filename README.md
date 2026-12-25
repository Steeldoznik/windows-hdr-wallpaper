<p align="center">
  <img src="assets/icon.png" width="112" alt="windows-hdr-wallpaper icon" />
</p>

<h1 align="center">windows-hdr-wallpaper</h1>

<p align="center">
  <strong>True 10-bit HDR desktop wallpapers for Windows 10 &amp; Windows 11 (22H2 / 23H2 / 24H2 / 25H2)</strong><br/>
  Supports JXR, HDR PNG (PQ/HLG), AVIF, HEIC, JXL, Ultra HDR JPEG, Radiance HDR, and Float TIFF - with built-in <strong>Gloam / MHC2 Gamma 2.2 &amp; 2.4 compensation</strong>.
</p>

---

## Why Use This?

Windows has three frustrating limitations when you keep HDR enabled on an OLED monitor or HDR TV:

1. **Windows 10 and Windows 11 22H2 / 23H2 downsample `.jxr` wallpapers to clipped 8-bit SDR JPEGs:** Even if `.jxr` looks great in the Windows Photos app, setting it as a desktop background silently transcodes it into an 8-bit `TranscodedWallpaper` JPEG with blown-out neon colors.
2. **Even Windows 11 24H2 / 25H2 only supports `.jxr` natively:** You still cannot set **HDR PNG (`cICP` PQ/HLG)**, **HDR AVIF / HEIC**, **HDR JPEG XL**, **Google / Android / Lightroom Ultra HDR JPEG (Gain Map)**, or **Radiance `.hdr`** photos as native HDR desktop backgrounds.
3. **Gloam / Gamma 2.2 MHC2 profiles crush shadows on HDR wallpapers:** If you use [**Gloam**](https://github.com/halideworks/gloam) or `win11-hdr-srgb-to-gamma2.2-icm` to fix Windows' washed-out SDR-in-HDR desktop gamma, that hardware LUT also darkens native HDR desktop wallpapers.

**windows-hdr-wallpaper** solves all three cleanly: it renders your HDR photo natively in 16-bit floating-point linear scRGB (`DXGI_FORMAT_R16G16B16A16_FLOAT`, `G10_NONE_P709`) via **Direct3D 11 + DirectComposition** directly behind your desktop icons (`WorkerW`), idles at **0% CPU / 0% GPU** (~18 MB RAM), and can mathematically cancel out **Gloam / MHC2 Gamma 2.2 or 2.4** on the wallpaper while keeping Gloam active for the rest of Windows.

## Download (Releases)

Two single-file 64-bit Windows builds are available on the [**Releases**](../../releases) page:

| Build | File | Requirements |
| :--- | :--- | :--- |
| **Standalone (Recommended)** | `HdrJxrWallpaper-win-x64-standalone.exe` (~70 MB) | **None** - download and run directly on clean Windows 10 / 11 |
| **Lightweight (.NET 8)** | `HdrJxrWallpaper-win-x64-net8.exe` (~2.4 MB) | Requires [.NET 8.0 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) |

### Quick Start
1. Ensure **Use HDR** is turned on in `Settings -> System -> Display -> HDR`.
2. Download and run `HdrJxrWallpaper-win-x64-standalone.exe`.
3. On first run, a file dialog opens automatically to choose your HDR image.
4. Right-click the **HDR** icon in the system tray to switch images, pick a specific monitor (or **All HDR monitors**), toggle **Gloam / MHC2 Gamma 2.2 / 2.4 compensation**, switch UI language (**Auto / Русский / English**), or enable **Start with Windows**.

## Supported HDR Formats

| Format | Extensions | Decoding &amp; Color Pipeline |
| :--- | :--- | :--- |
| **JPEG XR** | `.jxr`, `.wdp`, `.hdp` | WIC direct `Format64bppRGBAHalf` linear scRGB (Xbox Game Bar / Windows HDR captures) |
| **HDR PNG** | `.png` (`cICP` / ICC `cicp`) | 16-bit `R16G16B16A16_UNorm` + HLSL ST.2084 PQ / HLG + BT.2020 / Display P3 -> scRGB |
| **HDR AVIF / HEIF** | `.avif`, `.heic`, `.heif`, `.hif` | System WIC (AV1 / HEIF Store extensions) + ISO-BMFF `colr`/`nclx` box parser |
| **HDR JPEG XL** | `.jxl` | System WIC (`Microsoft JPEG-XL Decoder`) + ICC `cicp` / linear float detection |
| **Ultra HDR JPEG** | `.jpg`, `.jpeg` (Gain Map) | Pure C# MPF + XMP (`hdrgm:`) parser + GPU Gain Map reconstruction (BT.2408 203-nit base reference) |
| **Radiance HDR** | `.hdr` | Built-in pure C# RGBE / RLE decoder directly to linear FP16 (Poly Haven / HDRI) |
| **HDR TIFF** | `.tif`, `.tiff` | WIC 16/32-bit IEEE float linear scRGB |

Standard SDR `.png`, `.jpg`, and `.webp` images are also supported and scaled to your monitor's Windows SDR content brightness level.

## Gloam / MHC2 Gamma 2.2 &amp; 2.4 Compatibility

Tools like [**Gloam**](https://github.com/halideworks/gloam) (`halideworks/gloam`) and `win11-hdr-srgb-to-gamma2.2-icm` apply a display-wide hardware 1D LUT (`LinearToSrgb(L / W)^gamma`) across `[0, SDRWhiteLevel]` so SDR desktop UI renders at pure Gamma 2.2 instead of piecewise sRGB.

Because that LUT runs downstream of DWM on every pixel of the display, native HDR wallpapers get darkened shadows (black crush).

To fix this without disabling Gloam on your desktop:
- Open the tray menu -> **Gamma compensation (Gloam / MHC2)** -> select **Gamma 2.2** (or **Gamma 2.4**), or pass `--gamma-comp 2.2`.
- The HLSL pixel shader queries each monitor's live Windows `SDRWhiteLevel` (`DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL`) and pre-applies the exact mathematical inverse (`SrgbToLinear((L / W)^(1/gamma))`) in BT.2020 space below SDR white.
- When the frame passes through Gloam's hardware LUT, the two transforms cancel out cleanly on the wallpaper, while your taskbar, browsers, and SDR apps retain Gloam's crisp Gamma 2.2 contrast.

## Technical Overview

1. Decodes HDR images into unmanaged `NativeMemory` and uploads once to an immutable GPU texture (`R16G16B16A16_Float` or `R16G16B16A16_UNorm`), freeing CPU memory immediately (~18 MB working set).
2. Renders a single aspect-fill frame into a **DirectComposition** swapchain (`DXGI_FORMAT_R16G16B16A16_FLOAT`, `DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL`, `DXGI_COLOR_SPACE_RGB_FULL_G10_NONE_P709`).
3. Parents the `WS_EX_NOREDIRECTIONBITMAP` surface behind desktop icons via `Progman -> 0x052C -> WorkerW` (with Windows 11 24H2 child-`WorkerW` fallback), then idles at **0% CPU / 0% GPU**.
4. Automatically re-attaches and recovers on display hotplug / TV power cycle (`WM_DISPLAYCHANGE`), sleep resume (`PowerModeChanged`), Explorer restart (`TaskbarCreated`), and GPU device reset (`DXGI_ERROR_DEVICE_REMOVED`).

## CLI Options

```powershell
# Launch with saved config (or open file picker on first run)
.\HdrJxrWallpaper.exe

# Apply on all HDR monitors with Gloam Gamma 2.2 compensation
.\HdrJxrWallpaper.exe "C:\path\to\photo.jxr" --all-hdr --gamma-comp 2.2

# Target a specific monitor by friendly name or GDI device name
.\HdrJxrWallpaper.exe "C:\path\to\photo.png" --monitor "OLED TV" --gamma-comp 2.2

# Optional exposure multiplier (default: 1.0)
.\HdrJxrWallpaper.exe "C:\path\to\photo.hdr" --exposure 1.0
```

Configuration and logs are stored in `%APPDATA%\HdrJxrWallpaper\`.

## Build From Source

Requires [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) on Windows 10 / 11:

```powershell
# Standalone single-file executable (no .NET runtime needed on target PC)
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o .\dist\standalone

# Lightweight single-file executable (requires .NET 8.0 Desktop Runtime)
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o .\dist\net8
```

## Known Limitations

- **Taskbar / Mica / Acrylic blur:** Windows samples blur backdrops from the system `TranscodedWallpaper` cache rather than `WorkerW` child windows. Set a properly tone-mapped SDR copy of your wallpaper as the standard Windows background so taskbar translucency matches cleanly.
- **AVIF / HEIC codecs:** Decoding `.avif` and `.heic` relies on Microsoft's free Windows Store **AV1 Video Extension** and **HEIF Image Extensions**. All other formats (`.jxr`, HDR `.png`, Ultra HDR `.jpg`, `.hdr`, float `.tif`) work out of the box with zero extra software.

## License

[MIT](LICENSE)
