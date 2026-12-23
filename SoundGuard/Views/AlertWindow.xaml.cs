using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace SoundGuard.Views;

/// <summary>
/// Separate topmost overlay window. It never takes focus (WS_EX_NOACTIVATE + WM_MOUSEACTIVATE=MA_NOACTIVATE),
/// is shown at the bottom-right corner of the monitor that contains the mouse cursor, fades and slides in, and dismisses itself.
/// </summary>
public partial class AlertWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const int WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;
    private const double FadeMs = 190;

    private readonly DispatcherTimer _timer;
    private bool _hiding;
    private bool _holding;      // true while the voice is still above the limit: the auto-dismiss timer waits
    private bool _loud;
    private int _durationSeconds = 5;
    private int _shownLoudSeconds = -1;

    /// <summary>Raised each time the loud-seconds counter moves up by one whole second.</summary>
    public event Action? LoudSecondTick;

    public AlertWindow()
    {
        InitializeComponent();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            HideAnimated();
        };
        SourceInitialized += OnSourceInitialized;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        long exStyle = GetWindowLong(hwnd, GwlExStyle).ToInt64();
        SetWindowLong(hwnd, GwlExStyle, new IntPtr(exStyle | WsExNoActivate | WsExToolWindow));
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmMouseActivate)
        {
            handled = true;
            return (IntPtr)MaNoActivate;
        }
        return IntPtr.Zero;
    }

    /// <summary>Show (or keep showing) the alert and reset the auto-dismiss timer.</summary>
    public void ShowAlert(int durationSeconds)
    {
        _timer.Stop();
        _durationSeconds = Math.Max(1, durationSeconds);
        _timer.Interval = TimeSpan.FromSeconds(_durationSeconds);
        _holding = false;
        _loud = false;

        BeginAnimation(OpacityProperty, null);
        Slide.BeginAnimation(TranslateTransform.YProperty, null);
        _hiding = false;

        bool needsEntrance = !IsVisible || Opacity < 0.01;
        _shownLoudSeconds = -1;
        LoudForText.Text = "High for 0 s";
        if (!IsVisible)
        {
            Opacity = 0;
            Slide.Y = 10;
            Show();
            UpdateLayout();
            PositionOnCursorScreen();
        }
        else if (needsEntrance)
        {
            Opacity = 0;
            Slide.Y = 10;
            PositionOnCursorScreen();
        }

        Topmost = true;

        if (needsEntrance)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(FadeMs)) { EasingFunction = ease };
            var slideIn = new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(FadeMs)) { EasingFunction = ease };
            BeginAnimation(OpacityProperty, fadeIn);
            Slide.BeginAnimation(TranslateTransform.YProperty, slideIn);
        }

        _timer.Start();
    }

    /// <summary>
    /// Update the live counter of how long the voice has been too high (whole seconds).
    /// The alert stays on screen while the counter is growing: the auto-dismiss timer is
    /// paused during loud sound and starts again from the full duration when the voice drops.
    /// </summary>
    public void SetLoudSeconds(double seconds)
    {
        double value = Math.Max(0, seconds);
        bool loud = value > 0.0;

        if (loud != _loud)
        {
            _loud = loud;
            if (loud)
            {
                _holding = true;
                _timer.Stop();
            }
            else if (_holding)
            {
                _holding = false;
                if (IsVisible && !_hiding)
                {
                    // Loud sound ended: hide after the normal alert duration counted from now.
                    _timer.Interval = TimeSpan.FromSeconds(_durationSeconds);
                    _timer.Start();
                }
            }
        }

        int whole = (int)Math.Floor(value);
        if (whole == _shownLoudSeconds) return;
        bool ticked = _shownLoudSeconds >= 0 && whole == _shownLoudSeconds + 1;
        _shownLoudSeconds = whole;
        LoudForText.Text = $"High for {whole} s";

        // A short sound on every second the counter increases while the voice stays loud.
        if (ticked && _holding && !_hiding && IsVisible)
        {
            try { LoudSecondTick?.Invoke(); } catch { }
        }
    }

    private void Dismiss_Click(object sender, RoutedEventArgs e)
    {
        _timer.Stop();
        _holding = false;
        HideAnimated();
    }

    private void HideAnimated()
    {
        if (!IsVisible)
        {
            _timer.Stop();
            return;
        }
        if (_hiding) return;
        _hiding = true;

        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var fadeOut = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease };
        var slideOut = new DoubleAnimation(Slide.Y, 10, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease };
        fadeOut.Completed += (_, _) =>
        {
            if (!_hiding) return;
            _hiding = false;
            BeginAnimation(OpacityProperty, null);
            Slide.BeginAnimation(TranslateTransform.YProperty, null);
            Opacity = 1;
            Slide.Y = 0;
            Hide();
        };
        BeginAnimation(OpacityProperty, fadeOut);
        Slide.BeginAnimation(TranslateTransform.YProperty, slideOut);
    }

    /// <summary>Called on exit: stop timers and close the window.</summary>
    public void ForceClose()
    {
        _timer.Stop();
        try
        {
            Close();
        }
        catch
        {
            // The window may already be closed during shutdown.
        }
    }

    // --- Placement on the monitor that contains the mouse cursor: bottom-right corner, 8 px inside the work area edges
    // (the window's own root grid adds a 16 px transparent margin, so the visible card sits 24 px from the edges).
    private void PositionOnCursorScreen()
    {
        Rect work = GetCursorWorkAreaInDips();
        double width = ActualWidth > 0 ? ActualWidth : Width;
        double height = ActualHeight > 0 ? ActualHeight : Height;
        double left = work.Right - width - 8.0;
        double top = work.Bottom - height - 8.0;
        Left = Math.Max(work.Left, left);
        Top = Math.Max(work.Top, top);
    }

    private static Rect GetCursorWorkAreaInDips()
    {
        try
        {
            if (GetCursorPos(out POINT pt))
            {
                IntPtr monitor = MonitorFromPoint(pt, 2 /* MONITOR_DEFAULTTONEAREST */);
                if (monitor != IntPtr.Zero)
                {
                    var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                    if (GetMonitorInfo(monitor, ref info))
                    {
                        uint dpiX = 96, dpiY = 96;
                        try
                        {
                            if (GetDpiForMonitor(monitor, 0 /* MDT_EFFECTIVE_DPI */, out uint dx, out uint dy) == 0 && dx > 0 && dy > 0)
                            {
                                dpiX = dx;
                                dpiY = dy;
                            }
                        }
                        catch
                        {
                            // Older Windows: keep 96 DPI.
                        }

                        double sx = dpiX / 96.0;
                        double sy = dpiY / 96.0;
                        return new Rect(
                            info.rcWork.Left / sx,
                            info.rcWork.Top / sy,
                            (info.rcWork.Right - info.rcWork.Left) / sx,
                            (info.rcWork.Bottom - info.rcWork.Top) / sy);
                    }
                }
            }
        }
        catch
        {
            // Fall through to the primary work area.
        }

        return SystemParameters.WorkArea;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWindowLong(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);
}
