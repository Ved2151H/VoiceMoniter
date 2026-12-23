using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using SoundGuard.Services;
using SoundGuard.ViewModels;

namespace SoundGuard;

public partial class MainWindow : Window
{
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;
    private const int MinimizeAnimMs = 190;
    private const int EntranceAnimMs = 230;
    private const int WindowAnimMs = 220;

    private readonly MainViewModel _vm;
    private readonly SettingsService _settings;
    private readonly IAppShell _shell;
    private bool _uiActive;
    private bool _animatingWindow;
    private bool _minimizing;
    private int _animGen;

    public MainWindow(MainViewModel vm, SettingsService settings, IAppShell shell)
    {
        _vm = vm;
        _settings = settings;
        _shell = shell;

        InitializeComponent();
        DataContext = vm;

        _vm.PropertyChanged += Vm_PropertyChanged;
        SourceInitialized += OnSourceInitialized;
        StateChanged += (_, _) => OnWindowStateChanged();
        IsVisibleChanged += (_, _) => OnWindowStateChanged();
        Loaded += (_, _) => OnWindowStateChanged();
        UpdateStatusDot();
    }

    private void Vm_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsOnline)) UpdateStatusDot();
    }

    private void UpdateStatusDot()
    {
        StatusDot.Fill = _vm.IsOnline
            ? (Brush)FindResource("GreenBrush")
            : (Brush)FindResource("MuteBrush");
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        try
        {
            int pref = DwmwcpRound;
            DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref pref, sizeof(int));
        }
        catch
        {
            // Older Windows without DWM corner support; the rounded Border is enough.
        }
    }

    // The tray/UI-active state is driven from App via OnTrayVisibilityChanged-style calls:
    // the window itself reports transitions between visible and hidden/minimized.
    private void OnWindowStateChanged()
    {
        bool minimized = WindowState == WindowState.Minimized;
        bool active = IsVisible && !minimized;
        if (active != _uiActive)
        {
            _uiActive = active;
            if (active)
            {
                _vm.OnWindowShown();
                PlayEntrance();
            }
            else
            {
                _vm.OnWindowHidden();
            }
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }
        if (e.LeftButton != MouseButtonState.Pressed) return;
        if (e.OriginalSource is DependencyObject d && IsInsideButton(d)) return;

        if (WindowState == WindowState.Maximized)
        {
            // Un-maximize under the cursor (macOS style): keep the pointer at the same relative spot on the title bar.
            CancelWindowAnimation();
            Point inWindow = e.GetPosition(this);
            double fx = ActualWidth > 0 ? Math.Clamp(inWindow.X / ActualWidth, 0.02, 0.98) : 0.5;
            double fh = Math.Min(inWindow.Y, 40.0);
            Rect restore = RestoreBounds;
            bool hasCursor = TryGetCursorScreenDip(out double cursorX, out double cursorY);
            WindowState = WindowState.Normal;
            if (hasCursor && !restore.IsEmpty && restore.Width >= MinWidth)
            {
                Left = cursorX - fx * restore.Width;
                Top = cursorY - fh;
            }
            ResetShellVisuals();
            PopAnimation(NextAnim());
        }
        try
        {
            DragMove();
        }
        catch
        {
            // DragMove throws if the mouse button is already released.
        }
    }

    private static bool IsInsideButton(DependencyObject d)
    {
        while (d != null)
        {
            if (d is Button) return true;
            d = VisualTreeHelper.GetParent(d);
        }
        return false;
    }

    private void Minimize_Click(object sender, RoutedEventArgs e)
    {
        MinimizeAnimated();
    }

    private void Maximize_Click(object sender, RoutedEventArgs e)
    {
        ToggleMaximize();
    }

    private void ToggleMaximize()
    {
        if (_animatingWindow || _minimizing) return;
        if (WindowState == WindowState.Maximized)
        {
            RestoreAnimated();
        }
        else
        {
            MaximizeAnimated();
        }
    }

    // ------------------------------------------------------------------ Window animations
    //
    // All motion runs on the render thread through WPF animations on transforms and opacity.
    // The window rectangle itself is never resized step by step: the round-trip maximize/restore
    // is drawn as a GPU transform of the content, which keeps it smooth at high refresh rates.

    private int NextAnim()
    {
        _animGen++;
        return _animGen;
    }

    private void CancelWindowAnimation()
    {
        _animatingWindow = false;
        NextAnim();
    }

    private Rect CurrentBounds()
    {
        double w = ActualWidth > 0 ? ActualWidth : Width;
        double h = ActualHeight > 0 ? ActualHeight : Height;
        return new Rect(Left, Top, w, h);
    }

    private void MaximizeAnimated()
    {
        if (_animatingWindow || _minimizing) return;
        _animatingWindow = true;
        int gen = NextAnim();
        Rect from = CurrentBounds();

        WindowState = WindowState.Maximized;
        Rect to = CurrentBounds();
        if (to.Width <= from.Width + 1 && to.Height <= from.Height + 1)
        {
            // The state change is applied on the next message; use the monitor work area as the target.
            to = GetWindowWorkAreaDips();
        }

        double sx = Math.Clamp(from.Width / to.Width, 0.05, 4);
        double sy = Math.Clamp(from.Height / to.Height, 0.05, 4);
        double dx = (from.Left + from.Width / 2) - (to.Left + to.Width / 2);
        double dy = (from.Top + from.Height / 2) - (to.Top + to.Height / 2);

        Shell.BeginAnimation(UIElement.OpacityProperty, null);
        Shell.Opacity = 1;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        TimeSpan dur = TimeSpan.FromMilliseconds(WindowAnimMs);
        var ax = new DoubleAnimation(sx, 1, dur) { EasingFunction = ease };
        ax.Completed += (_, _) =>
        {
            if (gen != _animGen) return;
            _animatingWindow = false;
            ResetShellVisuals();
        };
        ShellScale.BeginAnimation(ScaleTransform.ScaleXProperty, ax);
        ShellScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(sy, 1, dur) { EasingFunction = ease });
        ShellSlide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(dx, 0, dur) { EasingFunction = ease });
        ShellSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(dy, 0, dur) { EasingFunction = ease });
    }

    private void RestoreAnimated()
    {
        if (_animatingWindow || _minimizing) return;
        Rect from = CurrentBounds();
        Rect to = RestoreBounds;
        if (to.IsEmpty || to.Width < MinWidth || to.Height < MinHeight)
        {
            WindowState = WindowState.Normal;
            return;
        }
        _animatingWindow = true;
        int gen = NextAnim();

        double sx = Math.Clamp(to.Width / from.Width, 0.05, 4);
        double sy = Math.Clamp(to.Height / from.Height, 0.05, 4);
        double dx = (to.Left + to.Width / 2) - (from.Left + from.Width / 2);
        double dy = (to.Top + to.Height / 2) - (from.Top + from.Height / 2);

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        TimeSpan dur = TimeSpan.FromMilliseconds(WindowAnimMs);
        var ax = new DoubleAnimation(1, sx, dur) { EasingFunction = ease };
        ax.Completed += (_, _) =>
        {
            if (gen != _animGen) return;
            _animatingWindow = false;
            // The content now sits exactly on the restored rectangle; switching the window state is invisible.
            WindowState = WindowState.Normal;
            ResetShellVisuals();
        };
        ShellScale.BeginAnimation(ScaleTransform.ScaleXProperty, ax);
        ShellScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, sy, dur) { EasingFunction = ease });
        ShellSlide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, dx, dur) { EasingFunction = ease });
        ShellSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, dy, dur) { EasingFunction = ease });
    }

    private void MinimizeAnimated()
    {
        if (_minimizing) return;
        _animatingWindow = false;
        int gen = NextAnim();
        _minimizing = true;
        bool toTray = _settings.Settings.MinimizeToTray;

        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        TimeSpan dur = TimeSpan.FromMilliseconds(MinimizeAnimMs);
        var fade = new DoubleAnimation(1, 0, dur) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            if (gen != _animGen) return;
            try
            {
                if (toTray) _shell.HideMainWindow();
                else WindowState = WindowState.Minimized;
            }
            catch
            {
                // Never leave the window stuck mid-animation.
            }
            ResetShellVisuals();
            _minimizing = false;
        };

        Shell.BeginAnimation(UIElement.OpacityProperty, fade);
        ShellScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 0.2, dur) { EasingFunction = ease });
        ShellScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 0.2, dur) { EasingFunction = ease });
        ShellSlide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, 140, dur) { EasingFunction = ease });
        ShellSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, 110, dur) { EasingFunction = ease });
    }

    private void PlayEntrance()
    {
        if (_minimizing || _animatingWindow) return;
        NextAnim();
        ResetShellVisuals();
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        TimeSpan dur = TimeSpan.FromMilliseconds(EntranceAnimMs);
        Shell.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = ease });
        ShellScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.93, 1, dur) { EasingFunction = ease });
        ShellScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.93, 1, dur) { EasingFunction = ease });
        ShellSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, dur) { EasingFunction = ease });
    }

    private void PopAnimation(int gen)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        TimeSpan dur = TimeSpan.FromMilliseconds(190);
        var ax = new DoubleAnimation(0.96, 1, dur) { EasingFunction = ease };
        ax.Completed += (_, _) =>
        {
            if (gen != _animGen) return;
            ResetShellVisuals();
        };
        ShellScale.BeginAnimation(ScaleTransform.ScaleXProperty, ax);
        ShellScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.96, 1, dur) { EasingFunction = ease });
    }

    private void ResetShellVisuals()
    {
        Shell.BeginAnimation(UIElement.OpacityProperty, null);
        ShellScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        ShellScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        ShellSlide.BeginAnimation(TranslateTransform.XProperty, null);
        ShellSlide.BeginAnimation(TranslateTransform.YProperty, null);
        Shell.Opacity = 1;
        ShellScale.ScaleX = 1;
        ShellScale.ScaleY = 1;
        ShellSlide.X = 0;
        ShellSlide.Y = 0;
    }

    private Rect GetWindowWorkAreaDips()
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                IntPtr monitor = MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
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

    private bool TryGetCursorScreenDip(out double x, out double y)
    {
        x = 0;
        y = 0;
        try
        {
            if (!GetCursorPos(out POINT pt)) return false;
            DpiScale dpi = VisualTreeHelper.GetDpi(this);
            double sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1;
            double sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1;
            x = pt.X / sx;
            y = pt.Y / sy;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_settings.Settings.MinimizeToTray) MinimizeAnimated();
        else _shell.ExitApplication();
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (DashView == null) return;
        if (sender is not RadioButton rb || rb.Tag is not string tag || !int.TryParse(tag, out int index)) return;
        ShowSection(index);
    }

    private void ShowSection(int index)
    {
        DashView.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        HistView.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        SetView.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        AboutViewCtl.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;

        UIElement shown = index switch
        {
            0 => DashView,
            1 => HistView,
            2 => SetView,
            _ => AboutViewCtl,
        };
        AnimateSection(shown);

        if (index == 1) _vm.RefreshHistoryAsync();
        if (index == 3) _ = _vm.CheckOfflineProtectionAsync();
    }

    private static void AnimateSection(UIElement view)
    {
        var translate = new TranslateTransform(0, 10);
        view.RenderTransform = translate;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        view.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
    }

    protected override void OnClosed(EventArgs e)
    {
        NextAnim();
        _vm.PropertyChanged -= Vm_PropertyChanged;
        base.OnClosed(e);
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

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);
}
