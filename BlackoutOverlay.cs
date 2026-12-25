using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace HdrJxrWallpaper;

// Pure 0.0 OLED black full-screen topmost curtain covering desktop icons, open windows, and taskbar
// on the active monitor(s) without touching HDMI/DP signal or disturbing window layout (0% GPU idle).
internal static class BlackoutOverlay
{
    private static readonly List<BlackoutCurtainForm> ActiveCurtains = new();
    private static Cursor? _blankCursor;
    private static IntPtr _blankCursorIcon;

    public static bool IsActive => ActiveCurtains.Count > 0;

    public static void ShowForMonitors(List<MonitorTarget> monitors, bool isIdleMode, Action onUserDismiss)
    {
        DismissAll();
        if (monitors.Count == 0) return;

        var cursor = GetBlankCursor();
        foreach (var mon in monitors)
        {
            var f = new BlackoutCurtainForm(mon.Bounds, isIdleMode, cursor, onUserDismiss);
            ActiveCurtains.Add(f);
            f.Show();
        }
    }

    public static void DismissAll()
    {
        foreach (var f in ActiveCurtains)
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
        ActiveCurtains.Clear();
    }

    public static void DisposeStaticResources()
    {
        DismissAll();
        _blankCursor?.Dispose();
        _blankCursor = null;
        if (_blankCursorIcon != IntPtr.Zero)
        {
            DestroyIcon(_blankCursorIcon);
            _blankCursorIcon = IntPtr.Zero;
        }
    }

    private static Cursor GetBlankCursor()
    {
        if (_blankCursor != null) return _blankCursor;
        try
        {
            using var bmp = new Bitmap(1, 1);
            bmp.SetPixel(0, 0, Color.Transparent);
            IntPtr hIcon = bmp.GetHicon();
            try
            {
                _blankCursor = new Cursor(hIcon);
                _blankCursorIcon = hIcon;
                return _blankCursor;
            }
            catch
            {
                DestroyIcon(hIcon);
            }
        }
        catch { }
        return Cursors.Default;
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private sealed class BlackoutCurtainForm : Form
    {
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        private static readonly IntPtr HWND_TOPMOST = new(-1);
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_TOPMOST = 0x00000008;

        private readonly Rectangle _targetBounds;
        private readonly bool _isIdleMode;
        private readonly Action _onDismiss;
        private readonly long _shownTickMs;
        private Point? _initialMousePos;
        private bool _dismissed;

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_TOPMOST;
                return cp;
            }
        }

        public BlackoutCurtainForm(Rectangle bounds, bool isIdleMode, Cursor cursor, Action onDismiss)
        {
            _targetBounds = bounds;
            _isIdleMode = isIdleMode;
            _onDismiss = onDismiss;
            _shownTickMs = Environment.TickCount64;

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Color.Black;
            Cursor = cursor;
            Bounds = bounds;
            KeyPreview = true;
            DoubleBuffered = true;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            // Force exact physical pixel bounds across mixed-DPI monitors and sit strictly above Shell_TrayWnd
            SetWindowPos(Handle, HWND_TOPMOST,
                _targetBounds.Left, _targetBounds.Top, _targetBounds.Width, _targetBounds.Height,
                SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }

        private void TriggerDismiss()
        {
            if (_dismissed) return;
            _dismissed = true;
            BeginInvoke(_onDismiss);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (Environment.TickCount64 - _shownTickMs >= 250)
                TriggerDismiss();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            // Brief grace period after manual menu click so releasing/clicking doesn't instantly self-dismiss
            if (Environment.TickCount64 - _shownTickMs >= (_isIdleMode ? 150 : 600))
                TriggerDismiss();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_isIdleMode) return;
            if (Environment.TickCount64 - _shownTickMs < 350) return;

            if (!_initialMousePos.HasValue)
            {
                _initialMousePos = e.Location;
                return;
            }
            int dx = Math.Abs(e.X - _initialMousePos.Value.X);
            int dy = Math.Abs(e.Y - _initialMousePos.Value.Y);
            if (dx >= 8 || dy >= 8)
                TriggerDismiss();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Color.Black);
        }
    }
}
