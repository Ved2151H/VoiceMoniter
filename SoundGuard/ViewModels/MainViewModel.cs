using System.Collections.ObjectModel;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using SoundGuard.Audio;
using SoundGuard.Models;
using SoundGuard.Services;

namespace SoundGuard.ViewModels;

public sealed class DeviceOption
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string ActualName { get; init; } = "";
    public bool IsDefault => Id.Length == 0;
    public override string ToString() => Name;
}

public sealed class HourlyRowVm
{
    public string Hour { get; init; } = "";
    public string Average { get; init; } = "";
    public string Max { get; init; } = "";
    public string Min { get; init; } = "";
    public string Alerts { get; init; } = "";
}

/// <summary>
/// State and bindings for the whole UI. All members are used on the UI thread.
/// The view model never touches the network.
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;
    private readonly MonitoringService _monitoring;
    private readonly HistoryService _history;
    private readonly AudioDeviceManager _devices;
    private readonly AlertService _alerts;
    private readonly OfflineProtectionService _offline;
    private readonly IAppShell _shell;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _saveTimer;

    private ApplicationSettings S => _settingsService.Settings;

    private bool _settingsDirty;
    private bool _updatingDevices;
    private bool _uiHidden;
    private DateTime _lastTrayUpdate = DateTime.MinValue;
    private string _lastTrayStatus = "";

    public ObservableCollection<DeviceOption> DeviceOptions { get; } = new();
    public ObservableCollection<HourlyRowVm> HistoryRows { get; } = new();

    /// <summary>Raised after the snapshot values were refreshed (for the chart and views).</summary>
    public event Action? Updated;

    public MainViewModel(
        SettingsService settingsService,
        MonitoringService monitoring,
        HistoryService history,
        AudioDeviceManager devices,
        AlertService alerts,
        OfflineProtectionService offline,
        IAppShell shell)
    {
        _settingsService = settingsService;
        _monitoring = monitoring;
        _history = history;
        _devices = devices;
        _alerts = alerts;
        _offline = offline;
        _shell = shell;
        _dispatcher = Dispatcher.CurrentDispatcher;

        _saveTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(500),
        };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            SaveSettingsNow();
        };

        LoadSettingsIntoFields();
        BuildDeviceOptions();

        _monitoring.Tick += OnTick;
        _monitoring.DevicesChanged += OnDevicesChanged;
        _monitoring.StateChanged += OnStateChanged;
        ThemeService.Changed += RefreshOfflineBrush;

        RefreshFromSnapshot(updateTray: true);
    }

    // ------------------------------------------------------------------ Dashboard state

    private string _statusText = "Paused";
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }

    private bool _isOnline;
    public bool IsOnline { get => _isOnline; private set => Set(ref _isOnline, value); }

    private string _footerText = "";
    public string FooterText { get => _footerText; private set => Set(ref _footerText, value); }

    private string _liveText = "—";
    public string LiveText { get => _liveText; private set => Set(ref _liveText, value); }

    private string _peakText = "Peak —";
    public string PeakText { get => _peakText; private set => Set(ref _peakText, value); }

    private string _avgText = "—";
    public string AvgText { get => _avgText; private set => Set(ref _avgText, value); }

    private string _rollingText = "15 s: —";
    public string RollingText { get => _rollingText; private set => Set(ref _rollingText, value); }

    private string _limitText = "82.0 dB";
    public string LimitText { get => _limitText; private set => Set(ref _limitText, value); }

    private string _modeText = "Manual";
    public string ModeText { get => _modeText; private set => Set(ref _modeText, value); }

    private string _aboveText = "0:00";
    public string AboveText { get => _aboveText; private set => Set(ref _aboveText, value); }

    private string _lastAlertText = "Never";
    public string LastAlertText { get => _lastAlertText; private set => Set(ref _lastAlertText, value); }

    private string _alertCountText = "0";
    public string AlertCountText { get => _alertCountText; private set => Set(ref _alertCountText, value); }

    private string _loudestText = "—";
    public string LoudestText { get => _loudestText; private set => Set(ref _loudestText, value); }

    private string _quietestText = "—";
    public string QuietestText { get => _quietestText; private set => Set(ref _quietestText, value); }

    private string _durationText = "0:00";
    public string DurationText { get => _durationText; private set => Set(ref _durationText, value); }

    private bool _isLoud;
    public bool IsLoud { get => _isLoud; private set => Set(ref _isLoud, value); }

    private bool _isMonitoring;
    public bool IsMonitoring { get => _isMonitoring; private set => Set(ref _isMonitoring, value); }

    private int _chartRange = 3600;
    /// <summary>Chart time range in seconds: 60, 300, 600, 3600, 21600 or 86400.</summary>
    public int ChartRange
    {
        get => _chartRange;
        set
        {
            if (value is not (60 or 300 or 600 or 3600 or 21600 or 86400)) return;
            if (Set(ref _chartRange, value)) Updated?.Invoke();
        }
    }

    // ------------------------------------------------------------------ Settings bound properties

    private double _inputGainDb;
    public double InputGainDb
    {
        get => _inputGainDb;
        set
        {
            double rounded = Math.Clamp(Math.Round(value), -20, 20);
            if (!Set(ref _inputGainDb, rounded)) return;
            S.InputGainDb = rounded;
            OnPropertyChanged(nameof(InputGainText));
            SettingsChanged(applyToAnalyzer: true);
        }
    }
    public string InputGainText => FormatSignedDb(_inputGainDb);

    private bool _useAutoThreshold;
    public bool UseAutoThreshold
    {
        get => _useAutoThreshold;
        set
        {
            if (!Set(ref _useAutoThreshold, value)) return;
            S.UseAutoThreshold = value;
            OnPropertyChanged(nameof(IsManualThresholdEnabled));
            OnPropertyChanged(nameof(IsAutoMarginEnabled));
            SettingsChanged(applyToAnalyzer: true);
        }
    }
    public bool IsManualThresholdEnabled => !_useAutoThreshold;
    public bool IsAutoMarginEnabled => _useAutoThreshold;

    private double _autoMarginDb;
    public double AutoMarginDb
    {
        get => _autoMarginDb;
        set
        {
            double rounded = Math.Clamp(Math.Round(value), -25, 50);
            if (!Set(ref _autoMarginDb, rounded)) return;
            S.AutoMarginDb = rounded;
            OnPropertyChanged(nameof(MarginText));
            SettingsChanged(applyToAnalyzer: true);
        }
    }
    public string MarginText => _autoMarginDb.ToString("0", CultureInfo.InvariantCulture) + " dB";

    private double _manualThresholdDbfs;
    public double ManualThresholdDbfs
    {
        get => _manualThresholdDbfs;
        set
        {
            double rounded = Math.Clamp(Math.Round(value), -90, -1);
            if (!Set(ref _manualThresholdDbfs, rounded)) return;
            S.ManualThresholdDbfs = rounded;
            OnPropertyChanged(nameof(ManualLimitText));
            OnPropertyChanged(nameof(ManualLimitDisplay));
            SettingsChanged(applyToAnalyzer: true);
        }
    }
    public string ManualLimitText => (100.0 + _manualThresholdDbfs).ToString("0", CultureInfo.InvariantCulture) + " dB";

    /// <summary>Manual limit for the settings slider: 10..99 dB (dBFS + 100), never negative.</summary>
    public double ManualLimitDisplay
    {
        get => _manualThresholdDbfs + 100.0;
        set => ManualThresholdDbfs = Math.Clamp(Math.Round(value), 10, 99) - 100.0;
    }

    public int SustainedIndex
    {
        get
        {
            double[] choices = { 0.5, 1.0, 2.0, 3.0 };
            for (int i = 0; i < choices.Length; i++)
            {
                if (Math.Abs(choices[i] - S.SustainedSeconds) < 0.01) return i;
            }
            return 0;
        }
        set
        {
            double[] choices = { 0.5, 1.0, 2.0, 3.0 };
            if (value < 0 || value >= choices.Length) return;
            if (Math.Abs(S.SustainedSeconds - choices[value]) < 0.001) return;
            S.SustainedSeconds = choices[value];
            OnPropertyChanged();
            SettingsChanged(applyToAnalyzer: true);
        }
    }

    private static readonly int[] CooldownChoices = { 5, 10, 60, 120, 300 };

    /// <summary>Alert duration: 1 to 5 seconds (index 0 = 1 second).</summary>
    public int AlertDurationIndex
    {
        get => Math.Clamp(S.AlertDurationSeconds, 1, 5) - 1;
        set
        {
            int seconds = Math.Clamp(value + 1, 1, 5);
            if (S.AlertDurationSeconds == seconds) return;
            S.AlertDurationSeconds = seconds;
            OnPropertyChanged();
            SaveSoon();
        }
    }

    /// <summary>Alert cooldown: 5 s, 10 s, 1 min, 2 min, 5 min.</summary>
    public int CooldownIndex
    {
        get
        {
            int best = 0;
            int bestDiff = int.MaxValue;
            for (int i = 0; i < CooldownChoices.Length; i++)
            {
                int diff = Math.Abs(CooldownChoices[i] - S.CooldownSeconds);
                if (diff < bestDiff)
                {
                    bestDiff = diff;
                    best = i;
                }
            }
            return best;
        }
        set
        {
            if (value < 0 || value >= CooldownChoices.Length) return;
            int seconds = CooldownChoices[value];
            if (S.CooldownSeconds == seconds) return;
            S.CooldownSeconds = seconds;
            OnPropertyChanged();
            SaveSoon();
        }
    }

    public bool ShowNotifications
    {
        get => S.ShowNotifications;
        set
        {
            if (S.ShowNotifications == value) return;
            S.ShowNotifications = value;
            OnPropertyChanged();
            SaveSoon();
        }
    }

    public int BeepSoundIndex
    {
        get => S.BeepSoundIndex;
        set
        {
            int index = Math.Clamp(value, 0, ApplicationSettings.BeepSoundCount - 1);
            if (S.BeepSoundIndex == index) return;
            S.BeepSoundIndex = index;
            OnPropertyChanged();
            _alerts.PrepareBeep();
            SaveSoon();
        }
    }

    private double _beepVolumePercent;
    public double BeepVolumePercent
    {
        get => _beepVolumePercent;
        set
        {
            double rounded = Math.Clamp(Math.Round(value), 0, 100);
            if (!Set(ref _beepVolumePercent, rounded)) return;
            S.BeepVolumePercent = (int)rounded;
            OnPropertyChanged(nameof(BeepVolumeText));
            _alerts.PrepareBeep();
            SaveSoon();
        }
    }
    public string BeepVolumeText => _beepVolumePercent.ToString("0", CultureInfo.InvariantCulture) + "%";

    public bool LaunchAtStartup
    {
        get => S.LaunchAtStartup;
        set
        {
            if (S.LaunchAtStartup == value) return;
            S.LaunchAtStartup = value;
            if (value) StartupService.Enable(); else StartupService.Disable();
            OnPropertyChanged();
            SaveSoon();
        }
    }

    public bool StartMonitoringAutomatically
    {
        get => S.StartMonitoringAutomatically;
        set
        {
            if (S.StartMonitoringAutomatically == value) return;
            S.StartMonitoringAutomatically = value;
            OnPropertyChanged();
            SaveSoon();
        }
    }

    public bool MinimizeToTray
    {
        get => S.MinimizeToTray;
        set
        {
            if (S.MinimizeToTray == value) return;
            S.MinimizeToTray = value;
            OnPropertyChanged();
            SaveSoon();
        }
    }

    private DeviceOption? _selectedDevice;
    public DeviceOption? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (_updatingDevices || value == null || ReferenceEquals(_selectedDevice, value)) return;

            string oldId = S.Microphone.DeviceId;
            string oldName = S.Microphone.DeviceName;

            // Keep the settings we just had under the old microphone, then switch to the
            // new microphone's own profile (gain and specific dB limit).
            S.SaveCurrentProfile(oldId, oldName);
            _selectedDevice = value;
            OnPropertyChanged();
            S.LoadProfileForDevice(value.Id, value.ActualName);
            LoadSettingsIntoFields();
            NotifyProfileChanged();
            OnPropertyChanged(nameof(BluetoothHintVisibility));

            // Swap the live/daily records, chart and alert cooldown to the new microphone.
            _monitoring.SwitchDevice(value.Id);
            _settingsService.Save();
            RefreshHistoryAsync();
        }
    }

    private void NotifyProfileChanged()
    {
        OnPropertyChanged(nameof(InputGainDb));
        OnPropertyChanged(nameof(InputGainText));
        OnPropertyChanged(nameof(UseAutoThreshold));
        OnPropertyChanged(nameof(IsManualThresholdEnabled));
        OnPropertyChanged(nameof(IsAutoMarginEnabled));
        OnPropertyChanged(nameof(AutoMarginDb));
        OnPropertyChanged(nameof(MarginText));
        OnPropertyChanged(nameof(ManualThresholdDbfs));
        OnPropertyChanged(nameof(ManualLimitText));
        OnPropertyChanged(nameof(ManualLimitDisplay));
        OnPropertyChanged(nameof(SustainedIndex));
    }

    public Visibility BluetoothHintVisibility
    {
        get
        {
            string name = _selectedDevice?.ActualName ?? "";
            return AudioDeviceManager.LooksLikeBluetooth(name) ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // ------------------------------------------------------------------ History

    public bool HasHistory => HistoryRows.Count > 0;
    public bool HasNoHistory => HistoryRows.Count == 0;

    // ------------------------------------------------------------------ About / offline protection

    public string VersionText { get; } = "SoundGuard " + (Assembly.GetExecutingAssembly().GetName().Version?.ToString(2) ?? "3.12");
    public string DataFolderText => AppPaths.DataFolder;

    private string _offlineStatusText = "Offline protection not verified — status could not be read.";
    public string OfflineStatusText { get => _offlineStatusText; private set => Set(ref _offlineStatusText, value); }

    private Brush _offlineStatusBrush = ThemeService.GetBrush("MuteBrush");
    public Brush OfflineStatusBrush { get => _offlineStatusBrush; private set => Set(ref _offlineStatusBrush, value); }

    private string _offlineActionText = "Set up offline protection";
    public string OfflineActionText { get => _offlineActionText; private set => Set(ref _offlineActionText, value); }

    private bool _offlineBusy;
    public bool OfflineActionEnabled => !_offlineBusy;

    private OfflineProtectionState _offlineState = OfflineProtectionState.Unknown;

    public async Task CheckOfflineProtectionAsync()
    {
        SetOfflineBusy(true);
        try
        {
            OfflineProtectionResult result = await _offline.VerifyAsync();
            ApplyOfflineResult(result);
        }
        finally
        {
            SetOfflineBusy(false);
        }
    }

    public async Task RunOfflineActionAsync()
    {
        if (_offlineBusy) return;
        SetOfflineBusy(true);
        try
        {
            OfflineProtectionResult result;
            if (_offlineState == OfflineProtectionState.Protected)
            {
                result = await _offline.VerifyAsync();
            }
            else
            {
                result = await _offline.RunSetupAsync();
                // If setup ran but the result is not a clear state, verify once more.
                if (result.State == OfflineProtectionState.Unknown)
                {
                    result = await _offline.VerifyAsync();
                }
            }
            ApplyOfflineResult(result);
        }
        finally
        {
            SetOfflineBusy(false);
        }
    }

    private void SetOfflineBusy(bool busy)
    {
        _offlineBusy = busy;
        OnPropertyChanged(nameof(OfflineActionEnabled));
    }

    private void ApplyOfflineResult(OfflineProtectionResult result)
    {
        _offlineState = result.State;
        OfflineStatusText = result.StatusText;
        OfflineActionText = result.ActionLabel;
        RefreshOfflineBrush();
    }

    private void RefreshOfflineBrush()
    {
        OfflineStatusBrush = _offlineState switch
        {
            OfflineProtectionState.Protected => ThemeService.GetBrush("GreenBrush"),
            OfflineProtectionState.Unknown => ThemeService.GetBrush("MuteBrush"),
            _ => ThemeService.GetBrush("RedBrush"),
        };
    }

    // ------------------------------------------------------------------ Actions

    public void ToggleMonitoring()
    {
        _monitoring.Toggle();
        RefreshFromSnapshot(updateTray: true);
        Updated?.Invoke();
    }

    public void PreviewAlert()
    {
        _alerts.Preview();
    }

    /// <summary>Chart data for the selected range (1m / 5m / 10m / 1h / 6h / 24h). UI thread only.</summary>
    public IReadOnlyList<ChartPoint?> GetChartPoints() =>
        _history.GetChartPoints(_chartRange, DateTime.Now);

    public MonitoringSnapshot GetSnapshot() => _monitoring.Snapshot;

    /// <summary>Reloads the hourly history rows (average, max, min, alert count per hour).</summary>
    public void RefreshHistoryAsync()
    {
        List<HourlySummary> hours;
        try
        {
            hours = _history.GetHourlySummaries(7);
        }
        catch
        {
            return;
        }

        DateTime today = DateTime.Today;
        HistoryRows.Clear();
        foreach (HourlySummary h in hours)
        {
            bool hasAudio = h.SampleSeconds > 0;
            HistoryRows.Add(new HourlyRowVm
            {
                Hour = FormatHour(h.HourStartLocal, today),
                Average = hasAudio ? FormatDb(h.AvgDbfs) : "—",
                Max = hasAudio ? FormatDb(h.MaxDbfs) : "—",
                Min = hasAudio ? FormatDb(h.MinDbfs) : "—",
                Alerts = h.AlertCount.ToString(CultureInfo.InvariantCulture),
            });
        }
        OnPropertyChanged(nameof(HasHistory));
        OnPropertyChanged(nameof(HasNoHistory));
    }

    // ------------------------------------------------------------------ Window visibility

    public void OnWindowShown()
    {
        _uiHidden = false;
        RefreshFromSnapshot(updateTray: true);
        Updated?.Invoke();
    }

    public void OnWindowHidden()
    {
        _uiHidden = true;
    }

    // ------------------------------------------------------------------ Service events

    private void OnTick()
    {
        RefreshFromSnapshot(updateTray: false);
    }

    private void OnStateChanged()
    {
        UpdateTray(force: true);
        if (!_uiHidden)
        {
            RefreshFromSnapshot(updateTray: true);
            Updated?.Invoke();
        }
    }

    private void OnDevicesChanged()
    {
        BuildDeviceOptions();
    }

    /// <summary>Refresh the bound dashboard strings from the latest snapshot.</summary>
    private void RefreshFromSnapshot(bool updateTray)
    {
        MonitoringSnapshot s = _monitoring.Snapshot;
        bool monitoring = s.Status == MonitoringStatus.Monitoring;
        bool hasLive = monitoring && s.HasReading;

        string pill = MonitoringStatusTexts.Pill(s.Status);
        StatusText = pill;
        IsOnline = monitoring;
        IsMonitoring = monitoring;
        IsLoud = monitoring && s.IsLoud;

        LiveText = hasLive ? FormatDb(s.LiveDbfs) : "—";
        PeakText = hasLive ? "Peak " + FormatDb(s.PeakDbfs) : "Peak —";
        AvgText = s.AutoWarmupSeconds > 0 ? FormatDb(s.Avg1hDbfs) : "—";
        RollingText = hasLive ? "15 s: " + FormatDb(s.RollingAvgDbfs) : "15 s: —";
        LimitText = FormatDb(s.ThresholdDbfs);
        ModeText = MonitoringStatusTexts.ModeLabel(s.IsAuto, s.MarginDb);
        AboveText = FormatDuration(s.AboveSecondsToday);
        LastAlertText = FormatLastAlert(s.LastAlertLocal);
        AlertCountText = s.AlertCountToday.ToString(CultureInfo.InvariantCulture);
        LoudestText = FormatDbOrDash(s.LoudestToday);
        QuietestText = FormatDbOrDash(s.QuietestToday);
        DurationText = FormatDuration(s.SessionSeconds);
        FooterText = BuildFooter(s);

        if (_uiHidden)
        {
            if (updateTray) UpdateTray(force: false);
            return;
        }

        if (updateTray) UpdateTray(force: false);
        Updated?.Invoke();
    }

    private void UpdateTray(bool force)
    {
        MonitoringSnapshot s = _monitoring.Snapshot;
        DateTime now = DateTime.UtcNow;
        if (!force && (now - _lastTrayUpdate).TotalMilliseconds < 1000) return;
        _lastTrayUpdate = now;

        bool monitoring = s.Status == MonitoringStatus.Monitoring;
        string tooltip = monitoring && s.HasReading
            ? "SoundGuard — Monitoring · " + FormatDb(s.LiveDbfs)
            : "SoundGuard — " + MonitoringStatusTexts.Pill(s.Status);
        _shell.SetTrayTooltip(tooltip);

        bool paused = !_monitoring.IsActiveRequested;
        if (force || _lastTrayStatus != tooltip)
        {
            _lastTrayStatus = tooltip;
            _shell.SetTrayPaused(paused);
        }
    }

    private static string BuildFooter(MonitoringSnapshot s)
    {
        switch (s.Status)
        {
            case MonitoringStatus.Monitoring:
                string device = s.DeviceName.Length > 0 ? s.DeviceName : "microphone";
                return $"Monitoring · {device} · WASAPI shared mode";
            case MonitoringStatus.Starting:
                return "Starting microphone…";
            case MonitoringStatus.Paused:
                return "Paused · microphone released";
            default:
                return string.IsNullOrWhiteSpace(s.ErrorMessage) ? MonitoringStatusTexts.Pill(s.Status) : s.ErrorMessage!;
        }
    }

    // ------------------------------------------------------------------ Settings helpers

    private void LoadSettingsIntoFields()
    {
        _inputGainDb = S.InputGainDb;
        _useAutoThreshold = S.UseAutoThreshold;
        _autoMarginDb = S.AutoMarginDb;
        _manualThresholdDbfs = S.ManualThresholdDbfs;
        _beepVolumePercent = S.BeepVolumePercent;
    }

    private void SettingsChanged(bool applyToAnalyzer)
    {
        if (applyToAnalyzer) _monitoring.ApplySettings();
        SaveSoon();
    }

    private void SaveSoon()
    {
        _settingsDirty = true;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public void SaveSettingsNow()
    {
        _saveTimer.Stop();
        if (!_settingsDirty) return;
        _settingsDirty = false;
        _settingsService.Save();
    }

    private void BuildDeviceOptions()
    {
        _updatingDevices = true;
        try
        {
            string savedId = S.Microphone.DeviceId;
            string savedName = S.Microphone.DeviceName;

            DeviceOptions.Clear();
            IReadOnlyList<AudioDeviceInfo> devices = _monitoring.Devices;
            string? defaultId = _devices.GetDefaultDeviceId();
            AudioDeviceInfo? defaultDevice = devices.FirstOrDefault(d => d.Id == defaultId);
            DeviceOptions.Add(new DeviceOption
            {
                Id = "",
                Name = defaultDevice != null ? $"System default — {defaultDevice.Name}" : "System default",
                ActualName = defaultDevice?.Name ?? "",
            });
            foreach (AudioDeviceInfo d in devices)
            {
                DeviceOptions.Add(new DeviceOption { Id = d.Id, Name = d.Name, ActualName = d.Name });
            }

            DeviceOption? selected = null;
            if (!string.IsNullOrEmpty(savedId))
            {
                selected = DeviceOptions.FirstOrDefault(o => o.Id == savedId);
                if (selected == null)
                {
                    // Saved device is not connected right now. Keep it visible and selected.
                    selected = new DeviceOption
                    {
                        Id = savedId,
                        Name = (savedName.Length > 0 ? savedName : "Saved microphone") + " (not connected)",
                        ActualName = savedName,
                    };
                    DeviceOptions.Add(selected);
                }
            }
            selected ??= DeviceOptions[0];

            _selectedDevice = selected;
            OnPropertyChanged(nameof(SelectedDevice));
            OnPropertyChanged(nameof(BluetoothHintVisibility));
        }
        finally
        {
            _updatingDevices = false;
        }
    }

    // ------------------------------------------------------------------ Formatting

    /// <summary>
    /// Loudness shown in the UI: 0 dB (silence floor) to 100 dB (full scale). Higher = louder.
    /// Internal math stays in dBFS; the display adds 100 so no shown value is negative.
    /// </summary>
    public const double DisplayOffset = 100.0;

    private static string FormatDb(double db) =>
        Math.Clamp(db + DisplayOffset, 0.0, 100.0).ToString("0.0", CultureInfo.InvariantCulture) + " dB";

    private static string FormatDbOrDash(double? db) =>
        db.HasValue ? FormatDb(db.Value) : "—";

    private static string FormatSignedDb(double db) =>
        (db >= 0 ? "+" : "") + db.ToString("0", CultureInfo.InvariantCulture) + " dB";

    private static string FormatDuration(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0) seconds = 0;
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1
            ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}"
            : $"{t.Minutes}:{t.Seconds:00}";
    }

    private static string FormatLastAlert(DateTime? local)
    {
        if (local == null) return "Never";
        TimeSpan age = DateTime.Now - local.Value;
        if (age.TotalSeconds < 0) age = TimeSpan.Zero;
        if (age.TotalSeconds < 10) return "just now";
        if (age.TotalSeconds < 60) return $"{(int)age.TotalSeconds} s ago";
        if (age.TotalMinutes < 60) return $"{(int)age.TotalMinutes} min ago";
        if (age.TotalHours < 24) return $"{(int)age.TotalHours} h ago";
        return local.Value.ToString("d MMM, HH:mm", CultureInfo.InvariantCulture);
    }

    private static string FormatHour(DateTime hour, DateTime today)
    {
        string time = hour.ToString("HH:00", CultureInfo.InvariantCulture);
        if (hour.Date == today.Date) return "Today, " + time;
        if (hour.Date == today.Date.AddDays(-1)) return "Yesterday, " + time;
        return hour.ToString("ddd, d MMM", CultureInfo.InvariantCulture) + ", " + time;
    }
}
