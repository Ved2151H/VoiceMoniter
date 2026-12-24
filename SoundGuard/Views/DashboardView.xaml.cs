using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using SoundGuard.Services;
using SoundGuard.ViewModels;

namespace SoundGuard.Views;

public partial class DashboardView : UserControl
{
    private MainViewModel? _vm;
    private DateTime _lastChartRefresh = DateTime.MinValue;
    private Brush? _ringBrush;
    private bool _loud;

    public DashboardView()
    {
        InitializeComponent();
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) RefreshChart(force: true);
        };
    }

    private void Attach()
    {
        var vm = DataContext as MainViewModel;
        if (ReferenceEquals(vm, _vm))
        {
            RefreshChart(force: true);
            return;
        }

        Detach();
        _vm = vm;
        if (_vm == null) return;

        _vm.Updated += OnVmUpdated;
        _vm.PropertyChanged += OnVmPropertyChanged;
        ThemeService.Changed += OnThemeChanged;
        BindRangeFromViewModel();
        Chart.SetLightTheme(ThemeService.IsLight);
        ApplyRing();
        RefreshChart(force: true);
    }

    private void Detach()
    {
        ThemeService.Changed -= OnThemeChanged;
        if (_vm == null) return;
        _vm.Updated -= OnVmUpdated;
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm = null;
    }

    private void OnThemeChanged()
    {
        _ringBrush = null;
        Chart.SetLightTheme(ThemeService.IsLight);
        ApplyRing();
        RefreshChart(force: true);
    }

    private void OnVmUpdated()
    {
        ApplyRing();
        if (!IsVisible) return;
        if ((DateTime.UtcNow - _lastChartRefresh).TotalMilliseconds < 950) return;
        RefreshChart(force: false);
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.ChartRange)) BindRangeFromViewModel();
    }

    private void BindRangeFromViewModel()
    {
        if (_vm == null) return;
        RadioButton target = _vm.ChartRange switch
        {
            60 => Range1m,
            300 => Range5m,
            600 => Range10m,
            21600 => Range6,
            86400 => Range24,
            _ => Range1,
        };
        if (target.IsChecked != true) target.IsChecked = true;
    }

    private void Range_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _vm == null) return;
        if (sender is not RadioButton rb || rb.IsChecked != true) return;
        int seconds = rb.Tag is string tag && int.TryParse(tag, out int parsed) ? parsed : 3600;
        if (_vm.ChartRange != seconds) _vm.ChartRange = seconds;
        RefreshChart(force: true);
    }

    private void Ring_Click(object sender, RoutedEventArgs e)
    {
        _vm?.ToggleMonitoring();
    }

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        _vm?.PreviewAlert();
    }

    private void RefreshChart(bool force)
    {
        if (_vm == null) return;
        if (!force && (!IsVisible || !IsLoaded)) return;
        _lastChartRefresh = DateTime.UtcNow;
        Chart.SetData(_vm.GetChartPoints(), _vm.GetSnapshot().ThresholdDbfs, _vm.ChartRange);
    }

    private void ApplyRing()
    {
        if (_vm == null) return;
        bool loud = _vm.IsLoud;
        if (loud == _loud && _ringBrush != null) return;
        _loud = loud;

        RingButton.ApplyTemplate();
        if (RingButton.Template.FindName("Ring", RingButton) is not Border ring) return;

        Brush brush = loud
            ? (Brush)FindResource("RedBrush")
            : (Brush)FindResource("AccentBrush");
        if (ReferenceEquals(_ringBrush, brush)) return;
        _ringBrush = brush;

        ring.BorderBrush = brush;
        ring.Effect = new DropShadowEffect
        {
            Color = loud ? ThemeService.AlertColor : ThemeService.AccentColor,
            BlurRadius = loud ? 26 : 22,
            ShadowDepth = 0,
            Opacity = loud ? 0.45 : 0.33,
        };
    }
}
