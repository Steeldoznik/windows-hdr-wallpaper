using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace HdrJxrWallpaper;

internal enum GlowTheme
{
    Rainbow = 0,     // Main tray menu
    Gloam = 1,       // Gloam / MHC2 Gamma compensation
    Brightness = 2,  // Brightness & OLED Care (Solar Gold / Amber)
    Monitors = 3,    // Monitors submenu & Per-Monitor setup (OLED Cyan / Sapphire)
    Scale = 4,       // Scale mode (Precision Emerald / Teal)
    Slideshow = 5,   // Slideshow (Gallery Violet / Orchid)
    Language = 6,    // Settings (Steel Azure / Pearl)
    Night = 7,       // Night Mode (Midnight Indigo -> Twilight Violet -> Sunset Coral)
    Diagnostics = 8  // Diagnostics & Updates (Cool Slate / Platinum Silver)
}

// Renders a genuine 10-bit FP16 scRGB DirectComposition HDR glowing accent strip
// directly as a WS_CHILD at (0, 0, width, barH) inside ContextMenuStrip / ToolStripDropDown / Form.
// Moves atomically with the host window, is clipped cleanly by Win11 rounded corners, and consumes 0 VRAM when closed.
internal sealed class HdrMenuGlowHost : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct GlowParams
    {
        public float HdrScRgbBoost;
        public float ThemeId;
        public float SdrWhiteScRgb;
        public float GammaComp;
    }

    private sealed class GlowInstance : IDisposable
    {
        public IntPtr Hwnd;
        public IDXGISwapChain3 SwapChain = null!;
        public ID3D11RenderTargetView Rtv = null!;
        public IDCompositionTarget Target = null!;
        public IDCompositionVisual Visual = null!;
        public int Width;
        public int Height;

        public void Dispose()
        {
            Visual?.Dispose();
            Target?.Dispose();
            Rtv?.Dispose();
            SwapChain?.Dispose();
            if (Hwnd != IntPtr.Zero)
            {
                DestroyWindow(Hwnd);
                Hwnd = IntPtr.Zero;
            }
        }
    }

    private const string GlowClassName = "HdrJxrWallpaperMenuGlowClass";
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    private readonly Func<ID3D11Device?> _getDevice;
    private readonly Func<ID3D11DeviceContext?> _getContext;
    private readonly Func<IDXGIFactory4?> _getFactory;
    private readonly Func<IDCompositionDevice?> _getDcomp;
    private readonly Func<IntPtr, (bool isHdr, float sdrWhiteScRgb, float gammaComp)> _queryMonitorForHwnd;
    private readonly Action _onTrimRequested;

    private readonly WndProcDelegate _wndProc;
    private ID3D11Device? _cachedDevice;
    private ID3D11VertexShader? _vs;
    private ID3D11PixelShader? _ps;
    private ID3D11Buffer? _cb;
    private readonly Dictionary<IntPtr, GlowInstance> _active = new();

    public HdrMenuGlowHost(
        Func<ID3D11Device?> getDevice,
        Func<ID3D11DeviceContext?> getContext,
        Func<IDXGIFactory4?> getFactory,
        Func<IDCompositionDevice?> getDcomp,
        Func<IntPtr, (bool isHdr, float sdrWhiteScRgb, float gammaComp)> queryMonitorForHwnd,
        Action onTrimRequested)
    {
        _getDevice = getDevice;
        _getContext = getContext;
        _getFactory = getFactory;
        _getDcomp = getDcomp;
        _queryMonitorForHwnd = queryMonitorForHwnd;
        _onTrimRequested = onTrimRequested;

        _wndProc = GlowWndProc;
        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = _wndProc,
            hInstance = GetModuleHandle(null),
            lpszClassName = GlowClassName
        };
        RegisterClassEx(ref wc);
    }

    public void AttachToDropDown(ToolStripDropDown dropDown, GlowTheme theme = GlowTheme.Rainbow)
    {
        IntPtr lastHwnd = IntPtr.Zero;

        void Cleanup()
        {
            if (lastHwnd != IntPtr.Zero)
            {
                Remove(lastHwnd);
                lastHwnd = IntPtr.Zero;
            }
            else if (dropDown.IsHandleCreated)
            {
                Remove(dropDown.Handle);
            }
        }

        dropDown.Opened += (_, _) =>
        {
            if (dropDown.IsDisposed || !dropDown.IsHandleCreated) return;
            lastHwnd = dropDown.Handle;
            int barH = Math.Max(3, (int)MathF.Round(3.0f * DarkHdrMenuRenderer.GetTargetDpiScale(dropDown)));
            ShowOrUpdate(lastHwnd, dropDown.Width, barH, theme);
        };
        dropDown.SizeChanged += (_, _) =>
        {
            if (dropDown.Visible && !dropDown.IsDisposed && dropDown.IsHandleCreated)
            {
                lastHwnd = dropDown.Handle;
                int barH = Math.Max(3, (int)MathF.Round(3.0f * DarkHdrMenuRenderer.GetTargetDpiScale(dropDown)));
                ShowOrUpdate(lastHwnd, dropDown.Width, barH, theme);
            }
        };
        dropDown.Closed += (_, _) => Cleanup();
        dropDown.HandleDestroyed += (_, _) => Cleanup();
        dropDown.Disposed += (_, _) => Cleanup();
    }

    public void AttachToForm(Form form, GlowTheme theme = GlowTheme.Monitors)
    {
        IntPtr lastHwnd = IntPtr.Zero;
        IntPtr lastHmon = IntPtr.Zero;

        void Refresh(bool force)
        {
            if (form.IsDisposed || !form.IsHandleCreated || !form.Visible) return;
            IntPtr hwnd = form.Handle;
            IntPtr hmon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            // Avoid hitting DisplayConfig/DXGI on every pixel of window dragging within the same monitor
            if (!force && hwnd == lastHwnd && hmon == lastHmon)
                return;

            lastHwnd = hwnd;
            lastHmon = hmon;
            int barH = Math.Max(3, (int)MathF.Round(3.0f * (form.DeviceDpi / 96.0f)));
            ShowOrUpdate(hwnd, form.ClientSize.Width, barH, theme);
        }

        void Cleanup()
        {
            if (lastHwnd != IntPtr.Zero)
            {
                Remove(lastHwnd);
                lastHwnd = IntPtr.Zero;
                lastHmon = IntPtr.Zero;
            }
        }

        form.Shown += (_, _) => Refresh(force: true);
        form.SizeChanged += (_, _) => Refresh(force: true);
        form.DpiChanged += (_, _) => Refresh(force: true);
        form.LocationChanged += (_, _) => Refresh(force: false);
        form.FormClosed += (_, _) => Cleanup();
        form.HandleDestroyed += (_, _) => Cleanup();
    }

    public void DisposeCachedShaders()
    {
        foreach (var g in _active.Values) g.Dispose();
        _active.Clear();
        _cb?.Dispose(); _cb = null;
        _ps?.Dispose(); _ps = null;
        _vs?.Dispose(); _vs = null;
        _cachedDevice = null;
    }

    private bool EnsureShaders(ID3D11Device device)
    {
        if (ReferenceEquals(_cachedDevice, device) && _vs != null && _ps != null && _cb != null)
            return true;

        DisposeCachedShaders();
        _vs = device.CreateVertexShader(CompiledShaders.MenuGlowVS);
        _ps = device.CreatePixelShader(CompiledShaders.MenuGlowPS);
        _cb = device.CreateBuffer(new BufferDescription(
            (uint)Marshal.SizeOf<GlowParams>(),
            BindFlags.ConstantBuffer,
            ResourceUsage.Dynamic,
            CpuAccessFlags.Write));
        _cachedDevice = device;
        return true;
    }

    private void ShowOrUpdate(IntPtr parentHwnd, int width, int height, GlowTheme theme)
    {
        if (parentHwnd == IntPtr.Zero || width < 8 || height < 2) return;

        var (isHdr, sdrWhiteScRgb, gammaComp) = _queryMonitorForHwnd(parentHwnd);
        if (!isHdr)
        {
            // On SDR monitors, let the crisp GDI+ top bar handle rendering with zero overhead
            Remove(parentHwnd);
            return;
        }

        var device = _getDevice();
        var ctx = _getContext();
        var factory = _getFactory();
        var dcomp = _getDcomp();
        if (device == null || ctx == null || factory == null || dcomp == null || device.DeviceRemovedReason.Failure)
            return;

        IntPtr childHwnd = IntPtr.Zero;
        IDXGISwapChain3? sc3 = null;
        IDCompositionTarget? target = null;
        IDCompositionVisual? visual = null;
        ID3D11RenderTargetView? rtv = null;

        try
        {
            EnsureShaders(device);

            if (_active.TryGetValue(parentHwnd, out var existing))
            {
                if (existing.Width == width && existing.Height == height && IsWindow(existing.Hwnd))
                {
                    SetWindowPos(existing.Hwnd, IntPtr.Zero, 0, 0, width, height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
                    RenderGlow(ctx, dcomp, existing, sdrWhiteScRgb, gammaComp, theme);
                    return;
                }
                existing.Dispose();
                _active.Remove(parentHwnd);
            }

            uint exStyle = WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_NOREDIRECTIONBITMAP;
            childHwnd = CreateWindowEx(
                exStyle,
                GlowClassName,
                "",
                WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS,
                0, 0, width, height,
                parentHwnd,
                IntPtr.Zero,
                GetModuleHandle(null),
                IntPtr.Zero);

            if (childHwnd == IntPtr.Zero) return;

            var scDesc = new SwapChainDescription1
            {
                Width = (uint)width,
                Height = (uint)height,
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

            using var sc1 = factory.CreateSwapChainForComposition(device, scDesc);
            sc3 = sc1.QueryInterface<IDXGISwapChain3>();
            sc3.SetColorSpace1(ColorSpaceType.RgbFullG10NoneP709);

            dcomp.CreateTargetForHwnd(childHwnd, true, out target).CheckError();
            dcomp.CreateVisual(out visual).CheckError();
            visual.SetContent(sc3).CheckError();
            target.SetRoot(visual).CheckError();

            using var bb = sc3.GetBuffer<ID3D11Texture2D>(0);
            rtv = device.CreateRenderTargetView(bb);

            var inst = new GlowInstance
            {
                Hwnd = childHwnd,
                SwapChain = sc3,
                Rtv = rtv,
                Target = target,
                Visual = visual,
                Width = width,
                Height = height
            };

            // Ownership transferred to inst
            childHwnd = IntPtr.Zero;
            sc3 = null;
            target = null;
            visual = null;
            rtv = null;

            // Pin strictly to top Z-order at (0,0) inside the popup/form
            SetWindowPos(inst.Hwnd, IntPtr.Zero, 0, 0, width, height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
            try
            {
                RenderGlow(ctx, dcomp, inst, sdrWhiteScRgb, gammaComp, theme);
                _active[parentHwnd] = inst;
            }
            catch
            {
                inst.Dispose();
                throw;
            }
        }
        catch (Exception ex)
        {
            rtv?.Dispose();
            visual?.Dispose();
            target?.Dispose();
            sc3?.Dispose();
            if (childHwnd != IntPtr.Zero)
                DestroyWindow(childHwnd);
            Program.Log($"HDR menu glow warning: {ex.Message}");
        }
    }

    private void RenderGlow(
        ID3D11DeviceContext ctx,
        IDCompositionDevice dcomp,
        GlowInstance inst,
        float sdrWhiteScRgb,
        float gammaComp,
        GlowTheme theme)
    {
        // Vivid luminous HDR pop (~1.85x brighter than SDR white, capped at ~1000 nits so colors stay saturated)
        float boost = Math.Clamp(sdrWhiteScRgb * 1.85f, 4.2f, 12.5f);
        var gp = new GlowParams
        {
            HdrScRgbBoost = boost,
            ThemeId = (float)(int)theme,
            SdrWhiteScRgb = sdrWhiteScRgb,
            GammaComp = gammaComp
        };

        var mapped = ctx.Map(_cb!, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        Marshal.StructureToPtr(gp, mapped.DataPointer, false);
        ctx.Unmap(_cb!, 0);

        ctx.OMSetRenderTargets(inst.Rtv);
        ctx.RSSetViewport(new Viewport(0, 0, inst.Width, inst.Height, 0f, 1f));
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.IASetInputLayout(null);
        ctx.VSSetShader(_vs!);
        ctx.PSSetShader(_ps!);
        ctx.PSSetConstantBuffer(0, _cb!);
        ctx.Draw(3, 0);
        ctx.OMSetRenderTargets((ID3D11RenderTargetView)null!);

        inst.SwapChain.Present(0, PresentFlags.None);
        dcomp.Commit();
    }

    private void Remove(IntPtr parentHwnd)
    {
        if (_active.TryGetValue(parentHwnd, out var inst))
        {
            inst.Dispose();
            _active.Remove(parentHwnd);
            if (_active.Count == 0)
                _onTrimRequested();
        }
    }

    public void Dispose()
    {
        DisposeCachedShaders();
    }

    private static IntPtr GlowWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        const uint WM_NCHITTEST = 0x0084;
        const uint WM_ERASEBKGND = 0x0014;
        if (msg == WM_NCHITTEST) return new IntPtr(-1); // HTTRANSPARENT - never intercepts mouse hover/clicks
        if (msg == WM_ERASEBKGND) return new IntPtr(1);
        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private const uint WS_CHILD = 0x40000000;
    private const uint WS_VISIBLE = 0x10000000;
    private const uint WS_CLIPSIBLINGS = 0x04000000;
    private const uint WS_EX_TRANSPARENT = 0x00000020;
    private const uint WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
    private const uint WS_EX_NOACTIVATE = 0x08000000;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize, style;
        public WndProcDelegate lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? lpModuleName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateWindowEx(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
}
