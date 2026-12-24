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
    private const int WmGetMinMaxInfo = 0x0024;
    private const int MinimizeAnimMs = 190;
    private const int EntranceAnimMs = 230;

    private readonly MainViewModel _vm;
    private readonly SettingsService _settings;
    private readonly IAppShell _shell;
    private bool _uiActive;
    private bool _minimizing;
    private bool _themeReady;
    private int _animGen;

    public MainWindow(MainViewModel vm, SettingsService settings, IAppShell shell)
    {
        _vm = vm;
        _settings = settings;
        _shell = shell;

        InitializeComponent();
        DataContext = vm;

        _themeReady = false;
        if (ThemeService.IsLight) LightThemeOption.IsChecked = true;
        else DarkThemeOption.IsChecked = true;
        _themeReady = true;

        _vm.PropertyChanged += Vm_PropertyChanged;
        ThemeService.Changed += OnThemeChanged;
        SourceInitialized += OnSourceInitialized;
        StateChanged += (_, _) => OnWindowStateChanged();
        IsVisibleChanged += (_, _) => OnWindowStateChanged();
        Loaded += (_, _) => OnWindowStateChanged();
        UpdateStatusDot();
        UpdateAppIcon();
    }

    private void OnThemeChanged()
    {
        UpdateStatusDot();
        UpdateAppIcon();
    }

    private void UpdateAppIcon()
    {
        try
        {
            Icon = ThemeService.CreateAppIcon();
        }
        catch
        {
            // Keep the previous icon if the theme icon cannot be loaded.
        }
    }

    private void Vm_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsOnline)) UpdateStatusDot();
    }

    private void UpdateStatusDot()
    {
        StatusDot.Fill = _vm.IsOnline
            ? ThemeService.GetBrush("GreenBrush")
            : ThemeService.GetBrush("MuteBrush");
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

        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmGetMinMaxInfo && lParam != IntPtr.Zero)
        {
            // Maximizing is disabled. A maximize request (button, double click, snap, Win+Up)
            // gets the current window size and place, so the window does not grow to full screen.
            try
            {
                if (GetWindowRect(hwnd, out RECT r))
                {
                    MINMAXINFO info = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                    info.ptMaxPosition.X = r.Left;
                    info.ptMaxPosition.Y = r.Top;
                    info.ptMaxSize.X = r.Right - r.Left;
                    info.ptMaxSize.Y = r.Bottom - r.Top;
                    Marshal.StructureToPtr(info, lParam, false);
                }
            }
            catch
            {
                // Leave the default values if anything goes wrong.
            }
            return IntPtr.Zero;
        }
        return IntPtr.Zero;
    }

    // The tray/UI-active state is driven from App via OnTrayVisibilityChanged-style calls:
    // the window itself reports transitions between visible and hidden/minimized.
    private void OnWindowStateChanged()
    {
        if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;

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
        if (e.LeftButton != MouseButtonState.Pressed) return;
        if (e.OriginalSource is DependencyObject d && IsInsideButton(d)) return;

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

    // ------------------------------------------------------------------ Window animations
    //
    // All motion runs on the render thread through WPF animations on transforms and opacity.

    private int NextAnim()
    {
        _animGen++;
        return _animGen;
    }

    private void MinimizeAnimated()
    {
        if (_minimizing) return;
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
        if (_minimizing) return;
        NextAnim();
        ResetShellVisuals();
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        TimeSpan dur = TimeSpan.FromMilliseconds(EntranceAnimMs);
        Shell.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = ease });
        ShellScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.93, 1, dur) { EasingFunction = ease });
        ShellScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.93, 1, dur) { EasingFunction = ease });
        ShellSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, dur) { EasingFunction = ease });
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

    private void Theme_Checked(object sender, RoutedEventArgs e)
    {
        if (!_themeReady) return;
        if (sender is not RadioButton rb || rb.Tag is not string tag) return;

        bool light = string.Equals(tag, "light", StringComparison.OrdinalIgnoreCase);
        if (light == ThemeService.IsLight) return;

        ThemeService.Apply(light);
        _settings.Settings.LightTheme = light;
        _settings.Save();
    }

    private void ShowSection(int index)
    {
        // Hide the whole page host (ScrollViewer), not only the view inside it:
        // hidden pages must not stay in the hit-test tree above the visible page.
        DashScroll.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        HistScroll.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        SetScroll.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        AboutScroll.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;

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
        ThemeService.Changed -= OnThemeChanged;
        base.OnClosed(e);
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
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
}
