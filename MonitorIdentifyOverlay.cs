using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace HdrJxrWallpaper;

// Click-through, non-activating Win11 dark overlay badges ("1", "2", ...) shown for 2 seconds over each connected monitor.
internal static class MonitorIdentifyOverlay
{
    private static readonly List<IdentifyBadgeForm> ActiveOverlays = new();
    private static System.Windows.Forms.Timer? _dismissTimer;

    public static void ShowForMonitors(List<MonitorTarget> monitors)
    {
        DismissAll();
        if (monitors.Count == 0) return;

        for (int i = 0; i < monitors.Count; i++)
        {
            var mon = monitors[i];
            var f = new IdentifyBadgeForm(i + 1, mon);
            ActiveOverlays.Add(f);
            f.Show();
        }

        _dismissTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        _dismissTimer.Tick += (_, _) => DismissAll();
        _dismissTimer.Start();
    }

    public static void DismissAll()
    {
        if (_dismissTimer != null)
        {
            _dismissTimer.Stop();
            _dismissTimer.Dispose();
            _dismissTimer = null;
        }
        foreach (var f in ActiveOverlays)
        {
            try
            {
                if (!f.IsDisposed)
                {
                    f.Close();
                    f.Dispose();
                }
            }
            catch { }
        }
        ActiveOverlays.Clear();
    }

    private sealed class IdentifyBadgeForm : Form
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(Point pt, uint dwFlags);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        private readonly int _index;
        private readonly MonitorTarget _monitor;
        private readonly float _scale;

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE;
                return cp;
            }
        }

        public IdentifyBadgeForm(int index, MonitorTarget monitor)
        {
            _index = index;
            _monitor = monitor;
            _scale = GetMonitorDpiScale(monitor.Bounds);

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            TopMost = true;
            Opacity = 0.92;
            BackColor = Color.FromArgb(18, 21, 30);
            DoubleBuffered = true;

            int w = S(300);
            int h = S(176);
            Size = new Size(w, h);
            Location = new Point(
                monitor.Bounds.Left + (monitor.Bounds.Width - w) / 2,
                monitor.Bounds.Top + (monitor.Bounds.Height - h) / 2);

            HandleCreated += (_, _) => EnableDarkRoundedWindow(Handle);
        }

        private int S(float px) => Math.Max(1, (int)MathF.Round(px * _scale));

        private static float GetMonitorDpiScale(Rectangle bounds)
        {
            try
            {
                var center = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
                IntPtr hmon = MonitorFromPoint(center, 2);
                if (hmon != IntPtr.Zero && GetDpiForMonitor(hmon, 0, out uint dpiX, out _) == 0 && dpiX >= 96)
                    return Math.Max(1.0f, dpiX / 96.0f);
            }
            catch { }
            return 1.0f;
        }

        private static void EnableDarkRoundedWindow(IntPtr hwnd)
        {
            try
            {
                int dark = 1; DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
                int round = 2; DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
                int borderColor = 0x00E0AE34; // AccentCyan BGR
                DwmSetWindowAttribute(hwnd, 34, ref borderColor, sizeof(int));
            }
            catch { }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(BackColor);

            // Top semantic glow strip matching Monitors theme
            DarkHdrMenuRenderer.PaintTopGlowBar(g, Width, Math.Max(3, S(4)), GlowTheme.Monitors);

            using var borderPen = new Pen(_monitor.HdrEnabled ? Color.FromArgb(56, 198, 244) : Color.FromArgb(74, 86, 118), Math.Max(1f, S(1.5f)));
            g.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);

            using var fNum = new Font("Segoe UI", S(62), FontStyle.Bold, GraphicsUnit.Pixel);
            using var fName = new Font("Segoe UI Semibold", S(16), FontStyle.Regular, GraphicsUnit.Pixel);
            using var fSpec = new Font("Segoe UI", S(13), FontStyle.Regular, GraphicsUnit.Pixel);

            var numRect = new Rectangle(S(12), S(12), Width - S(24), S(78));
            TextRenderer.DrawText(g, _index.ToString(), fNum, numRect,
                _monitor.HdrEnabled ? Color.FromArgb(56, 198, 244) : Color.FromArgb(220, 228, 242),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

            var nameRect = new Rectangle(S(14), S(96), Width - S(28), S(28));
            TextRenderer.DrawText(g, _monitor.FriendlyName, fName, nameRect, Color.FromArgb(238, 242, 248),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

            string spec = _monitor.HdrEnabled
                ? $"{_monitor.Bounds.Width}x{_monitor.Bounds.Height}  ·  {_monitor.BitsPerChannel}-bit HDR  ·  {_monitor.MaxLuminanceNits:F0} {Strings.NitsUnit}"
                : $"{_monitor.Bounds.Width}x{_monitor.Bounds.Height}  ·  SDR";
            var specRect = new Rectangle(S(14), S(128), Width - S(28), S(26));
            TextRenderer.DrawText(g, spec, fSpec, specRect,
                _monitor.HdrEnabled ? Color.FromArgb(148, 214, 245) : Color.FromArgb(146, 158, 184),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }
}
