using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace HdrJxrWallpaper;

internal readonly record struct BackdropSyncItem(
    MonitorTarget Monitor,
    LoadedHdrImage Image,
    float Exposure,
    float PeakNitsCap,
    string ScaleMode);

internal static class SdrBackdropSync
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ToneMapParams
    {
        public float UvScaleX, UvScaleY;
        public float UvOffsetX, UvOffsetY;
        public float Exposure;
        public float TransferMode;
        public float PrimariesMode;
        public float UltraHdrBaseScRgb;
        public float GmWeight;
        public float GmBaseIsHdr;
        public float PeakNitsCap;
        public float SrcMaxNits;
        public Vector4 GmMin;
        public Vector4 GmMax;
        public Vector4 GmGamma;
        public Vector4 GmOffsetSdr;
        public Vector4 GmOffsetHdr;
        public Vector4 ExtraParams;
    }

    private sealed class CapturedBackdrop
    {
        public string MonitorTargetPath = "";
        public Rectangle MonitorRect;
        public string OutputPngPath = "";
        public int OutW;
        public int OutH;
        public int RowBytes;
        public IntPtr NativePixels;
    }

    private enum DESKTOP_WALLPAPER_POSITION
    {
        Center = 0,
        Tile = 1,
        Stretch = 2,
        Fit = 3,
        Fill = 4,
        Span = 5
    }

    private const string SolidColorPrefix = "__SOLID_COLOR__:";
    private const string OrigPositionKey = "__ORIG_POSITION__";

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorID, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        [return: MarshalAs(UnmanagedType.LPWStr)]
        string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorID);
        [return: MarshalAs(UnmanagedType.LPWStr)]
        string GetMonitorDevicePathAt(uint monitorIndex);
        uint GetMonitorDevicePathCount();
        void GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorID, out RECT displayRect);
        void SetBackgroundColor(uint color);
        uint GetBackgroundColor();
        void SetPosition(DESKTOP_WALLPAPER_POSITION position);
        DESKTOP_WALLPAPER_POSITION GetPosition();
    }

    [ComImport, Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")]
    private class DesktopWallpaperClass { }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    private static ID3D11Device? _cachedDevice;
    private static ID3D11VertexShader? _cachedVs;
    private static ID3D11PixelShader? _cachedPs;
    private static ID3D11Buffer? _cachedCb;
    private static int _syncGeneration;

    private static string BackupFilePath => Path.Combine(Program.GetAppDataDir(), "backdrop_backup.json");

    public static void CancelPendingSync()
    {
        Interlocked.Increment(ref _syncGeneration);
    }

    public static void DisposeCache()
    {
        _cachedCb?.Dispose(); _cachedCb = null;
        _cachedPs?.Dispose(); _cachedPs = null;
        _cachedVs?.Dispose(); _cachedVs = null;
        _cachedDevice = null;
    }

    private static void EnsureShaders(ID3D11Device device)
    {
        if (ReferenceEquals(_cachedDevice, device) && _cachedVs != null && _cachedPs != null && _cachedCb != null)
            return;

        DisposeCache();
        _cachedVs = device.CreateVertexShader(CompiledShaders.ToneMapVS);
        _cachedPs = device.CreatePixelShader(CompiledShaders.ToneMapPS);
        _cachedCb = device.CreateBuffer(new BufferDescription(
            (uint)Marshal.SizeOf<ToneMapParams>(),
            BindFlags.ConstantBuffer,
            ResourceUsage.Dynamic,
            CpuAccessFlags.Write));
        _cachedDevice = device;
    }

    // Fast GPU BT.2390 tone-mapped SDR thumbnail for MonitorsForm cards (works for every HDR/EXR/UltraHDR/SDR format)
    public static unsafe Bitmap RenderThumbnailBitmap(
        ID3D11Device device,
        ID3D11DeviceContext ctx,
        ID3D11SamplerState sampler,
        LoadedHdrImage img,
        int outW,
        int outH,
        string scaleMode = "Fill")
    {
        outW = Math.Clamp(outW, 16, 384);
        outH = Math.Clamp(outH, 16, 384);
        EnsureShaders(device);

        ComputeUvTransform(img.Width, img.Height, outW, outH, scaleMode,
            out float uvScaleX, out float uvScaleY, out float uvOffsetX, out float uvOffsetY);

        using var rtTex = device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)outW,
            Height = (uint)outH,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget
        });
        using var rtv = device.CreateRenderTargetView(rtTex);

        using var staging = device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)outW,
            Height = (uint)outH,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            CPUAccessFlags = CpuAccessFlags.Read
        });

        Vector4 gmMin = Vector4.Zero, gmMax = Vector4.One, gmGamma = Vector4.One;
        Vector4 gmOffSdr = new(1f / 64f), gmOffHdr = new(1f / 64f);
        float gmBaseIsHdr = 0f;
        float gmWeight = 1.0f;
        if (img.Transfer == TransferFunction.UltraHdrGainMap && img.GainMapParams != null)
        {
            var g = img.GainMapParams;
            gmMin = new Vector4(g.GainMapMin, 0f);
            gmMax = new Vector4(g.GainMapMax, 0f);
            gmGamma = new Vector4(g.Gamma, 1f);
            gmOffSdr = new Vector4(g.OffsetSdr, 0f);
            gmOffHdr = new Vector4(g.OffsetHdr, 0f);
            gmBaseIsHdr = g.BaseRenditionIsHdr ? 1f : 0f;
            // SDR thumbnail target: gmWeight = 0.0 -> uses SDR base (w=0) or applies full HDR->SDR gain map (w=1)
            gmWeight = 0.0f;
        }

        float srcMaxNits = img.EstimatedPeakNits > 250f ? img.EstimatedPeakNits : 1200f;
        var tp = new ToneMapParams
        {
            UvScaleX = uvScaleX,
            UvScaleY = uvScaleY,
            UvOffsetX = uvOffsetX,
            UvOffsetY = uvOffsetY,
            Exposure = 1.0f,
            TransferMode = (float)(int)img.Transfer,
            PrimariesMode = (float)(int)img.Primaries,
            UltraHdrBaseScRgb = 203.0f / 80.0f,
            GmWeight = gmWeight,
            GmBaseIsHdr = gmBaseIsHdr,
            PeakNitsCap = 0f,
            SrcMaxNits = srcMaxNits,
            GmMin = gmMin,
            GmMax = gmMax,
            GmGamma = gmGamma,
            GmOffsetSdr = gmOffSdr,
            GmOffsetHdr = gmOffHdr,
            ExtraParams = new Vector4(img.IsLimitedRange ? 1f : 0f, 0f, img.IsPreLinearized ? 1f : 0f, 0f)
        };

        var mappedCb = ctx.Map(_cachedCb!, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        Marshal.StructureToPtr(tp, mappedCb.DataPointer, false);
        ctx.Unmap(_cachedCb!, 0);

        ctx.OMSetRenderTargets(rtv);
        ctx.RSSetViewport(new Viewport(0, 0, outW, outH, 0f, 1f));
        ctx.ClearRenderTargetView(rtv, new Color4(0, 0, 0, 1));
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.IASetInputLayout(null);
        ctx.VSSetShader(_cachedVs!);
        ctx.VSSetConstantBuffer(0, _cachedCb!);
        ctx.PSSetShader(_cachedPs!);
        ctx.PSSetConstantBuffer(0, _cachedCb!);
        ctx.PSSetShaderResource(0, img.MainSrv);
        ctx.PSSetShaderResource(1, img.GainMapSrv ?? img.MainSrv);
        ctx.PSSetSampler(0, sampler);
        ctx.Draw(3, 0);
        ctx.PSSetShaderResource(0, (ID3D11ShaderResourceView)null!);
        ctx.PSSetShaderResource(1, (ID3D11ShaderResourceView)null!);
        ctx.OMSetRenderTargets((ID3D11RenderTargetView)null!);

        ctx.CopyResource(staging, rtTex);

        var bmp = new Bitmap(outW, outH, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var bmpData = bmp.LockBits(new Rectangle(0, 0, outW, outH), ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                var mapped = ctx.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
                try
                {
                    int rowBytes = outW * 4;
                    byte* srcBase = (byte*)mapped.DataPointer;
                    byte* dstBase = (byte*)bmpData.Scan0;
                    int srcPitch = (int)mapped.RowPitch;
                    int dstPitch = bmpData.Stride;
                    for (int y = 0; y < outH; y++)
                        Buffer.MemoryCopy(srcBase + (long)y * srcPitch, dstBase + (long)y * dstPitch, rowBytes, rowBytes);
                }
                finally
                {
                    ctx.Unmap(staging, 0);
                }
            }
            finally
            {
                bmp.UnlockBits(bmpData);
            }
            return bmp;
        }
        catch
        {
            bmp.Dispose();
            throw;
        }
    }

    public static unsafe void SyncBatchAsync(
        ID3D11Device device,
        ID3D11DeviceContext ctx,
        ID3D11SamplerState sampler,
        List<BackdropSyncItem> items,
        Action<Action> invokeOnUiThread)
    {
        if (items.Count == 0) return;

        int gen = Interlocked.Increment(ref _syncGeneration);
        EnsureShaders(device);

        string appDir = Program.GetAppDataDir();
        var captured = new List<CapturedBackdrop>(items.Count);
        try
        {
            for (int idx = 0; idx < items.Count; idx++)
            {
                var item = items[idx];
                var mon = item.Monitor;
                var img = item.Image;

                // Cap both width and height at 1920px (handles tall portrait monitors safely)
                int srcW = Math.Max(1, mon.Bounds.Width);
                int srcH = Math.Max(1, mon.Bounds.Height);
                double scale = Math.Min(1.0, 1920.0 / Math.Max(srcW, srcH));
                int outW = Math.Max(1, (int)Math.Round(srcW * scale));
                int outH = Math.Max(1, (int)Math.Round(srcH * scale));

                ComputeUvTransform(img.Width, img.Height, outW, outH, item.ScaleMode,
                    out float uvScaleX, out float uvScaleY, out float uvOffsetX, out float uvOffsetY);

                using var rtTex = device.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)outW,
                    Height = (uint)outH,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.RenderTarget
                });
                using var rtv = device.CreateRenderTargetView(rtTex);

                using var staging = device.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)outW,
                    Height = (uint)outH,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Staging,
                    CPUAccessFlags = CpuAccessFlags.Read
                });

                Vector4 gmMin = Vector4.Zero, gmMax = Vector4.One, gmGamma = Vector4.One;
                Vector4 gmOffSdr = new(1f / 64f), gmOffHdr = new(1f / 64f);
                float gmBaseIsHdr = 0f;
                float gmWeight = 1.0f;
                if (img.Transfer == TransferFunction.UltraHdrGainMap && img.GainMapParams != null)
                {
                    var g = img.GainMapParams;
                    gmMin = new Vector4(g.GainMapMin, 0f);
                    gmMax = new Vector4(g.GainMapMax, 0f);
                    gmGamma = new Vector4(g.Gamma, 1f);
                    gmOffSdr = new Vector4(g.OffsetSdr, 0f);
                    gmOffHdr = new Vector4(g.OffsetHdr, 0f);
                    gmBaseIsHdr = g.BaseRenditionIsHdr ? 1f : 0f;
                    // SDR backdrop target: gmWeight = 0.0 -> uses SDR base (w=0) or applies full HDR->SDR gain map (w=1)
                    gmWeight = 0.0f;
                }

                float srcMaxNits = img.EstimatedPeakNits > 250f ? img.EstimatedPeakNits : 1200f;
                var tp = new ToneMapParams
                {
                    UvScaleX = uvScaleX,
                    UvScaleY = uvScaleY,
                    UvOffsetX = uvOffsetX,
                    UvOffsetY = uvOffsetY,
                    Exposure = item.Exposure,
                    TransferMode = (float)(int)img.Transfer,
                    PrimariesMode = (float)(int)img.Primaries,
                    UltraHdrBaseScRgb = 203.0f / 80.0f,
                    GmWeight = gmWeight,
                    GmBaseIsHdr = gmBaseIsHdr,
                    PeakNitsCap = item.PeakNitsCap,
                    SrcMaxNits = srcMaxNits,
                    GmMin = gmMin,
                    GmMax = gmMax,
                    GmGamma = gmGamma,
                    GmOffsetSdr = gmOffSdr,
                    GmOffsetHdr = gmOffHdr
                };

                var mappedCb = ctx.Map(_cachedCb!, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
                Marshal.StructureToPtr(tp, mappedCb.DataPointer, false);
                ctx.Unmap(_cachedCb!, 0);

                ctx.OMSetRenderTargets(rtv);
                ctx.RSSetViewport(new Viewport(0, 0, outW, outH, 0f, 1f));
                ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
                ctx.IASetInputLayout(null);
                ctx.VSSetShader(_cachedVs!);
                ctx.VSSetConstantBuffer(0, _cachedCb!);
                ctx.PSSetShader(_cachedPs!);
                ctx.PSSetConstantBuffer(0, _cachedCb!);
                ctx.PSSetShaderResource(0, img.MainSrv);
                ctx.PSSetShaderResource(1, img.GainMapSrv ?? img.MainSrv);
                ctx.PSSetSampler(0, sampler);
                ctx.Draw(3, 0);
                ctx.PSSetShaderResource(0, (ID3D11ShaderResourceView)null!);
                ctx.PSSetShaderResource(1, (ID3D11ShaderResourceView)null!);
                ctx.OMSetRenderTargets((ID3D11RenderTargetView)null!);

                ctx.CopyResource(staging, rtTex);

                int rowBytes = outW * 4;
                nuint totalBytes = (nuint)rowBytes * (nuint)outH;
                IntPtr nativePixels = (IntPtr)NativeMemory.Alloc(totalBytes);
                var mapped = ctx.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
                try
                {
                    byte* dstBase = (byte*)nativePixels;
                    byte* srcBase = (byte*)mapped.DataPointer;
                    int srcPitch = (int)mapped.RowPitch;
                    for (int y = 0; y < outH; y++)
                    {
                        Buffer.MemoryCopy(srcBase + (long)y * srcPitch, dstBase + (long)y * rowBytes, rowBytes, rowBytes);
                    }
                }
                catch
                {
                    NativeMemory.Free((void*)nativePixels);
                    throw;
                }
                finally
                {
                    ctx.Unmap(staging, 0);
                }

                // Generation-unique filename prevents concurrent pool threads from ever clobbering the same PNG
                string uniquePngPath = Path.Combine(appDir, $"backdrop_sdr_{idx}_g{gen}.png");
                captured.Add(new CapturedBackdrop
                {
                    MonitorTargetPath = mon.TargetPath,
                    MonitorRect = mon.Bounds,
                    OutputPngPath = uniquePngPath,
                    OutW = outW,
                    OutH = outH,
                    RowBytes = rowBytes,
                    NativePixels = nativePixels
                });
            }
        }
        catch
        {
            foreach (var c in captured)
                NativeMemory.Free((void*)c.NativePixels);
            throw;
        }

        Task.Run(() =>
        {
            var createdPaths = new List<string>(captured.Count);
            try
            {
                if (Volatile.Read(ref _syncGeneration) != gen) return;

                var applyList = new List<(string targetPath, Rectangle rect, string path)>(captured.Count);
                foreach (var c in captured)
                {
                    if (Volatile.Read(ref _syncGeneration) != gen) return;
                    SaveNativePixelsToPng(c.NativePixels, c.OutW, c.OutH, c.RowBytes, c.OutputPngPath);
                    createdPaths.Add(c.OutputPngPath);
                    applyList.Add((c.MonitorTargetPath, c.MonitorRect, c.OutputPngPath));
                }

                if (Volatile.Read(ref _syncGeneration) != gen)
                {
                    DeleteFilesQuietly(createdPaths);
                    return;
                }

                invokeOnUiThread(() =>
                {
                    if (Volatile.Read(ref _syncGeneration) != gen)
                    {
                        DeleteFilesQuietly(createdPaths);
                        return;
                    }
                    ApplyBackdropsOnSta(applyList);
                    CleanupStaleBackdropFiles(createdPaths);
                });
            }
            catch (Exception ex)
            {
                DeleteFilesQuietly(createdPaths);
                Program.Log($"SDR backdrop encode warning: {ex.Message}");
            }
            finally
            {
                foreach (var c in captured)
                    NativeMemory.Free((void*)c.NativePixels);
            }
        });
    }

    private static void DeleteFilesQuietly(IEnumerable<string> paths)
    {
        foreach (var p in paths)
        {
            try { if (File.Exists(p)) File.Delete(p); }
            catch { }
        }
    }

    public static void SyncSolidBlackBackdropAsync(List<MonitorTarget> monitors, Action<Action> invokeOnUiThread)
    {
        if (monitors.Count == 0) return;

        int gen = Interlocked.Increment(ref _syncGeneration);
        var targets = new List<(string targetPath, Rectangle rect, int w, int h)>(monitors.Count);
        foreach (var m in monitors)
        {
            int srcW = Math.Max(1, m.Bounds.Width);
            int srcH = Math.Max(1, m.Bounds.Height);
            double scale = Math.Min(1.0, 1920.0 / Math.Max(srcW, srcH));
            int outW = Math.Max(64, (int)Math.Round(srcW * scale));
            int outH = Math.Max(64, (int)Math.Round(srcH * scale));
            targets.Add((m.TargetPath, m.Bounds, outW, outH));
        }

        Task.Run(() =>
        {
            var createdPaths = new List<string>(targets.Count);
            try
            {
                if (Volatile.Read(ref _syncGeneration) != gen) return;

                string appDir = Program.GetAppDataDir();
                var applyList = new List<(string targetPath, Rectangle rect, string path)>(targets.Count);
                for (int i = 0; i < targets.Count; i++)
                {
                    if (Volatile.Read(ref _syncGeneration) != gen)
                    {
                        DeleteFilesQuietly(createdPaths);
                        return;
                    }
                    // Full-aspect generation-unique pure black PNG ensures Windows DWM invalidates cached backdrop textures
                    string blackPath = Path.Combine(appDir, $"backdrop_sdr_blackout_{i}_g{gen}.png");
                    using (var bmp = new Bitmap(targets[i].w, targets[i].h, PixelFormat.Format24bppRgb))
                    {
                        using (var g = Graphics.FromImage(bmp))
                            g.Clear(System.Drawing.Color.Black);
                        bmp.Save(blackPath, ImageFormat.Png);
                    }
                    createdPaths.Add(blackPath);
                    applyList.Add((targets[i].targetPath, targets[i].rect, blackPath));
                }

                if (Volatile.Read(ref _syncGeneration) != gen)
                {
                    DeleteFilesQuietly(createdPaths);
                    return;
                }

                invokeOnUiThread(() =>
                {
                    if (Volatile.Read(ref _syncGeneration) != gen)
                    {
                        DeleteFilesQuietly(createdPaths);
                        return;
                    }
                    ApplyBackdropsOnSta(applyList);
                    CleanupStaleBackdropFiles(createdPaths);
                });
            }
            catch (Exception ex)
            {
                DeleteFilesQuietly(createdPaths);
                Program.Log($"SDR blackout backdrop sync warning: {ex.Message}");
            }
        });
    }

    private static void CleanupStaleBackdropFiles(IEnumerable<string> keepPaths)
    {
        try
        {
            var keep = new HashSet<string>(keepPaths, StringComparer.OrdinalIgnoreCase);
            foreach (var f in Directory.EnumerateFiles(Program.GetAppDataDir(), "backdrop_sdr_*.png"))
            {
                if (!keep.Contains(f))
                {
                    try { File.Delete(f); }
                    catch { }
                }
            }
        }
        catch { }
    }

    private static unsafe void SaveNativePixelsToPng(IntPtr nativePixels, int outW, int outH, int rowBytes, string outputPngPath)
    {
        using var bmp = new Bitmap(outW, outH, PixelFormat.Format32bppArgb);
        var bd = bmp.LockBits(new Rectangle(0, 0, outW, outH), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            byte* srcBase = (byte*)nativePixels;
            byte* dstBase = (byte*)bd.Scan0;
            for (int y = 0; y < outH; y++)
            {
                Buffer.MemoryCopy(srcBase + (long)y * rowBytes, dstBase + (long)y * bd.Stride, rowBytes, rowBytes);
            }
        }
        finally
        {
            bmp.UnlockBits(bd);
        }
        bmp.Save(outputPngPath, ImageFormat.Png);
    }

    private static void ApplyBackdropsOnSta(List<(string targetPath, Rectangle rect, string path)> applyList)
    {
        object? comObj = null;
        try
        {
            comObj = new DesktopWallpaperClass();
            var dw = (IDesktopWallpaper)comObj;
            var backup = LoadBackupMap();
            bool backupDirty = false;
            string appDir = Program.GetAppDataDir();

            if (!backup.ContainsKey(OrigPositionKey))
            {
                try
                {
                    backup[OrigPositionKey] = ((int)dw.GetPosition()).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    backupDirty = true;
                }
                catch { }
            }

            try
            {
                if (dw.GetPosition() != DESKTOP_WALLPAPER_POSITION.Fill)
                    dw.SetPosition(DESKTOP_WALLPAPER_POSITION.Fill);
            }
            catch { }

            uint count = dw.GetMonitorDevicePathCount();
            int applied = 0;

            // If all connected monitors share a single target path (e.g. single-monitor PC or global Blackout),
            // also update global TranscodedWallpaper cleanly when count == applyList.Count and all paths match.
            for (uint i = 0; i < count; i++)
            {
                string id = dw.GetMonitorDevicePathAt(i);
                try
                {
                    dw.GetMonitorRECT(id, out var r);
                    var monRect = new Rectangle(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
                    string? matchedPath = null;
                    foreach (var (targetPath, rect, path) in applyList)
                    {
                        if ((!string.IsNullOrWhiteSpace(targetPath) && id.Equals(targetPath, StringComparison.OrdinalIgnoreCase))
                            || rect == monRect)
                        {
                            matchedPath = path;
                            break;
                        }
                    }

                    if (matchedPath != null)
                    {
                        if (!backup.ContainsKey(id))
                        {
                            try
                            {
                                string current = "";
                                try { current = dw.GetWallpaper(id) ?? ""; } catch { current = ""; }
                                if (string.IsNullOrWhiteSpace(current))
                                {
                                    uint bgColor = 0;
                                    try { bgColor = dw.GetBackgroundColor(); } catch { }
                                    backup[id] = $"{SolidColorPrefix}0x{bgColor:X8}";
                                    backupDirty = true;
                                }
                                else if (!current.StartsWith(appDir, StringComparison.OrdinalIgnoreCase))
                                {
                                    backup[id] = current;
                                    backupDirty = true;
                                }
                            }
                            catch { }
                        }

                        if (count == 1)
                            dw.SetWallpaper(null!, matchedPath);
                        else
                            dw.SetWallpaper(id, matchedPath);
                        applied++;
                    }
                }
                catch { }
            }

            if (backupDirty)
                SaveBackupMap(backup);

            Program.Log($"SDR Mica/Acrylic backdrop synced to {applied} monitor(s)");
        }
        catch (Exception ex)
        {
            Program.Log($"SDR backdrop apply warning: {ex.Message}");
        }
        finally
        {
            if (comObj != null)
                Marshal.ReleaseComObject(comObj);
        }
    }

    private static bool TryRestoreSingleMonitor(IDesktopWallpaper dw, string monitorId, string savedValue)
    {
        if (string.IsNullOrWhiteSpace(savedValue))
            return false;

        if (savedValue.StartsWith(SolidColorPrefix, StringComparison.Ordinal))
        {
            string hex = savedValue.Substring(SolidColorPrefix.Length).Trim();
            if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                hex = hex.Substring(2);
            if (uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out uint colorRef))
                dw.SetBackgroundColor(colorRef);
            dw.SetWallpaper(monitorId, "");
            return true;
        }

        if (File.Exists(savedValue))
        {
            dw.SetWallpaper(monitorId, savedValue);
            return true;
        }
        return false;
    }

    // Automatically restores original Windows wallpaper on any monitor that was previously synced
    // by HdrJxrWallpaper but is no longer an active target monitor.
    public static void RestoreInactiveMonitors(HashSet<Rectangle> activeTargetRects)
    {
        var backup = LoadBackupMap();
        if (backup.Count == 0) return;

        object? comObj = null;
        try
        {
            comObj = new DesktopWallpaperClass();
            var dw = (IDesktopWallpaper)comObj;
            var toRemove = new List<string>();
            int restored = 0;

            uint count = dw.GetMonitorDevicePathCount();
            for (uint i = 0; i < count; i++)
            {
                string id = dw.GetMonitorDevicePathAt(i);
                if (!backup.TryGetValue(id, out string? origPath))
                    continue;

                try
                {
                    dw.GetMonitorRECT(id, out var r);
                    var monRect = new Rectangle(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
                    if (!activeTargetRects.Contains(monRect))
                    {
                        if (TryRestoreSingleMonitor(dw, id, origPath))
                            restored++;
                        toRemove.Add(id);
                    }
                }
                catch { }
            }

            if (toRemove.Count > 0)
            {
                foreach (var id in toRemove)
                    backup.Remove(id);
                SaveBackupMap(backup);
                if (restored > 0)
                    Program.Log($"Restored original Windows wallpaper on {restored} inactive monitor(s)");
            }
        }
        catch (Exception ex)
        {
            Program.Log($"Restore inactive wallpaper warning: {ex.Message}");
        }
        finally
        {
            if (comObj != null)
                Marshal.ReleaseComObject(comObj);
        }
    }

    public static void RestoreOriginalBackdrops()
    {
        // Invalidate any in-flight background encode so it cannot overwrite the restored wallpaper
        CancelPendingSync();

        var backup = LoadBackupMap();
        if (backup.Count == 0) return;

        object? comObj = null;
        try
        {
            comObj = new DesktopWallpaperClass();
            var dw = (IDesktopWallpaper)comObj;
            int restored = 0;
            foreach (var kv in backup)
            {
                if (kv.Key.StartsWith("__", StringComparison.Ordinal))
                    continue;

                try
                {
                    if (TryRestoreSingleMonitor(dw, kv.Key, kv.Value))
                        restored++;
                }
                catch { }
            }

            if (backup.TryGetValue(OrigPositionKey, out string? posStr)
                && int.TryParse(posStr, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int posVal)
                && posVal >= 0 && posVal <= (int)DESKTOP_WALLPAPER_POSITION.Span)
            {
                try { dw.SetPosition((DESKTOP_WALLPAPER_POSITION)posVal); }
                catch { }
            }

            if (restored > 0)
                Program.Log($"Restored original Windows wallpaper on {restored} monitor(s)");
        }
        catch (Exception ex)
        {
            Program.Log($"Restore wallpaper warning: {ex.Message}");
        }
        finally
        {
            if (comObj != null)
                Marshal.ReleaseComObject(comObj);
        }
    }

    private static Dictionary<string, string> LoadBackupMap()
    {
        try
        {
            if (File.Exists(BackupFilePath))
            {
                var d = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(BackupFilePath));
                if (d != null) return d;
            }
        }
        catch { }
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    private static void SaveBackupMap(Dictionary<string, string> map)
    {
        try
        {
            File.WriteAllText(BackupFilePath, JsonSerializer.Serialize(map, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    internal static void ComputeUvTransform(
        int imgW, int imgH, float dstW, float dstH, string scaleMode,
        out float uvScaleX, out float uvScaleY, out float uvOffsetX, out float uvOffsetY)
    {
        uvScaleX = 1.0f;
        uvScaleY = 1.0f;
        float imgAspect = (float)Math.Max(1, imgW) / Math.Max(1, imgH);
        float dstAspect = Math.Max(1f, dstW) / Math.Max(1f, dstH);

        if (string.Equals(scaleMode, "Stretch", StringComparison.OrdinalIgnoreCase))
        {
            uvOffsetX = 0f;
            uvOffsetY = 0f;
            return;
        }

        if (string.Equals(scaleMode, "Fit", StringComparison.OrdinalIgnoreCase))
        {
            if (imgAspect > dstAspect)
                uvScaleY = imgAspect / dstAspect;
            else
                uvScaleX = dstAspect / imgAspect;
        }
        else
        {
            if (imgAspect > dstAspect)
                uvScaleX = dstAspect / imgAspect;
            else
                uvScaleY = imgAspect / dstAspect;
        }

        uvOffsetX = (1.0f - uvScaleX) * 0.5f;
        uvOffsetY = (1.0f - uvScaleY) * 0.5f;
    }
}
