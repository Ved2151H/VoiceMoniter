using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using SoundGuard.Audio;
using SoundGuard.Models;

namespace SoundGuard.Services;

/// <summary>
/// Owns the monitoring state machine: start / pause / resume, retrying capture,
/// the 100 ms UI tick, alert dispatch, history feeding and periodic SQLite flushes.
/// </summary>
public sealed class MonitoringService
{
    private const int AudclntEDeviceInvalidated = unchecked((int)0x88890004);
    private const int AudclntEDeviceInUse = unchecked((int)0x8889000A);
    private const int AudclntEExclusiveModeNotAllowed = unchecked((int)0x8889000E);

    private readonly SettingsService _settingsService;
    private readonly HistoryService _history;
    private readonly AudioDeviceManager _devices;
    private readonly AudioCaptureService _capture;
    private readonly VolumeAnalyzer _analyzer;
    private readonly AlertService _alerts;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _timer;

    private List<AudioDeviceInfo> _deviceList = new();
    private MonitoringStatus _status = MonitoringStatus.Paused;
    private string? _errorMessage;
    private string _deviceName = "";
    private string _formatText = "";
    private bool _userWantsMonitoring;
    private bool _sessionActive;
    private DateTime _nextRetryUtc = DateTime.MinValue;
    private int _retryAttempt;
    private DateTime _lastFlushUtc = DateTime.UtcNow;
    private string _deviceKey = ApplicationSettings.DefaultDeviceKey;
    private bool _shutdown;

    private ApplicationSettings Settings => _settingsService.Settings;

    public MonitoringSnapshot Snapshot { get; private set; } = new();
    public IReadOnlyList<AudioDeviceInfo> Devices => _deviceList;
    public bool IsActiveRequested => _userWantsMonitoring;
    public MonitoringStatus Status => _status;
    public string? ErrorMessage => _errorMessage;

    /// <summary>Raised every 100 ms on the UI thread after Snapshot is updated.</summary>
    public event Action? Tick;
    public event Action? DevicesChanged;
    public event Action? StateChanged;

    public MonitoringService(
        SettingsService settingsService,
        HistoryService history,
        AudioDeviceManager devices,
        AudioCaptureService capture,
        VolumeAnalyzer analyzer,
        AlertService alerts)
    {
        _settingsService = settingsService;
        _history = history;
        _devices = devices;
        _capture = capture;
        _analyzer = analyzer;
        _alerts = alerts;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(100),
        };
        _timer.Tick += OnTimerTick;
    }

    public void Initialize()
    {
        _deviceKey = ApplicationSettings.DeviceKey(Settings.Microphone.DeviceId);
        _capture.SetGainDb(Settings.InputGainDb);
        ApplyAnalyzerSettings();

        _devices.DevicesChanged += OnDevicesChanged;
        _capture.ChunkReady += OnChunkReady;
        _capture.Stopped += OnCaptureStopped;

        RefreshDevices();

        // Restore today's counters and the last alert time from SQLite.
        try
        {
            DailySummary? today = _history.GetTodayRow();
            if (today != null && today.MonitoredSeconds > 0)
            {
                _analyzer.SeedToday(new TodaySeed
                {
                    Day = today.Day,
                    MonitoredSeconds = today.MonitoredSeconds,
                    AboveLimitSeconds = today.AboveLimitSeconds,
                    AvgPower = today.AvgPower,
                    MaxDbfs = today.MaxDbfs,
                    MinDbfs = today.MinDbfs,
                    AlertCount = today.AlertCount,
                }, DateTime.Now);
            }
            DateTime? lastAlert = _history.GetLastAlertTime();
            if (lastAlert.HasValue) _alerts.SeedLastAlert(lastAlert.Value);
        }
        catch { }

        _lastFlushUtc = DateTime.UtcNow;

        if (Settings.StartMonitoringAutomatically)
        {
            _userWantsMonitoring = true;
            _sessionActive = true;
            _analyzer.ResetSession();
            _status = MonitoringStatus.Starting;
            TryOpenCapture();
        }
        else
        {
            _status = MonitoringStatus.Paused;
            UpdateSnapshot();
        }

        _timer.Start();
    }

    public void ApplySettings()
    {
        _capture.SetGainDb(Settings.InputGainDb);
        ApplyAnalyzerSettings();
    }

    private void ApplyAnalyzerSettings()
    {
        _analyzer.UpdateSettings(Settings.UseAutoThreshold, Settings.AutoMarginDb, Settings.ManualThresholdDbfs, Settings.SustainedSeconds);
    }

    public void StartMonitoring()
    {
        if (_shutdown) return;
        _userWantsMonitoring = true;
        if (!_sessionActive)
        {
            _analyzer.ResetSession();
            _sessionActive = true;
        }
        _retryAttempt = 0;
        _nextRetryUtc = DateTime.MinValue;
        _status = MonitoringStatus.Starting;
        _errorMessage = null;
        TryOpenCapture();
        StateChanged?.Invoke();
    }

    public void Pause()
    {
        if (_shutdown) return;
        if (!_userWantsMonitoring && _status == MonitoringStatus.Paused) return;
        _userWantsMonitoring = false;
        _nextRetryUtc = DateTime.MinValue;
        try { _capture.Stop(); } catch { }
        _analyzer.SuspendLive();
        _status = MonitoringStatus.Paused;
        _errorMessage = null;
        UpdateSnapshot();
        FlushHistory();
        StateChanged?.Invoke();
        Tick?.Invoke();
    }

    public void Resume()
    {
        if (_userWantsMonitoring) return;
        StartMonitoring();
    }

    public void Toggle()
    {
        if (_userWantsMonitoring) Pause();
        else StartMonitoring();
    }

    /// <summary>
    /// Call after the selected microphone changes in settings. The old input's history is flushed
    /// and its counters are swapped for the new input's stored records, then capture restarts.
    /// </summary>
    public void SwitchDevice(string newDeviceId)
    {
        if (_shutdown) return;

        string newKey = ApplicationSettings.DeviceKey(newDeviceId);
        bool keyChanged = !string.Equals(_deviceKey, newKey, StringComparison.Ordinal);
        DateTime nowLocal = DateTime.Now;

        if (keyChanged)
        {
            // Finalized seconds still waiting in the old analyzer belong to the old microphone.
            List<SecondBucket> seconds = _analyzer.DrainNewSeconds();
            if (seconds.Count > 0) _history.AddSeconds(seconds);

            FlushHistory(wait: true);
            _deviceKey = newKey;
            _history.SwitchDevice(_deviceKey, nowLocal);
            _analyzer.ResetForDevice(BuildTodaySeed(_history.GetTodayRow()), nowLocal);
            _alerts.ResetLastAlert(_history.GetLastAlertTime());
            _deviceName = Settings.Microphone.DeviceName;
            _formatText = "";
        }

        _capture.SetGainDb(Settings.InputGainDb);
        ApplyAnalyzerSettings();

        _retryAttempt = 0;
        _nextRetryUtc = DateTime.MinValue;
        _errorMessage = null;

        if (!_userWantsMonitoring)
        {
            UpdateSnapshot();
            StateChanged?.Invoke();
            Tick?.Invoke();
            return;
        }

        try { _capture.Stop(); } catch { }
        _analyzer.SuspendLive();
        _status = MonitoringStatus.Starting;
        TryOpenCapture();
        StateChanged?.Invoke();
        Tick?.Invoke();
    }

    private static TodaySeed? BuildTodaySeed(DailySummary? today)
    {
        if (today == null || today.MonitoredSeconds <= 0) return null;
        return new TodaySeed
        {
            Day = today.Day,
            MonitoredSeconds = today.MonitoredSeconds,
            AboveLimitSeconds = today.AboveLimitSeconds,
            AvgPower = today.AvgPower,
            MaxDbfs = today.MaxDbfs,
            MinDbfs = today.MinDbfs,
            AlertCount = today.AlertCount,
        };
    }

    public void RefreshDevices()
    {
        try
        {
            _deviceList = _devices.GetDevices();
        }
        catch
        {
            _deviceList = new List<AudioDeviceInfo>();
        }
        DevicesChanged?.Invoke();
    }

    private void TryOpenCapture()
    {
        if (_shutdown || !_userWantsMonitoring) return;

        ApplicationSettings settings = Settings;
        string? deviceId = settings.Microphone.DeviceId;
        string preferredName = settings.Microphone.DeviceName;

        NAudio.CoreAudioApi.MMDevice? device = _devices.OpenDevice(deviceId);
        if (device == null)
        {
            _analyzer.SuspendLive();
            if (!string.IsNullOrEmpty(deviceId))
            {
                _status = MonitoringStatus.DeviceUnavailable;
                _deviceName = preferredName;
                _errorMessage = "Microphone disconnected — waiting for it to return…";
            }
            else
            {
                _status = MonitoringStatus.DeviceUnavailable;
                _deviceName = "";
                _errorMessage = "No microphone found — waiting…";
            }
            ScheduleRetry();
            UpdateSnapshot();
            StateChanged?.Invoke();
            return;
        }

        string name;
        try { name = device.FriendlyName; } catch { name = preferredName; }

        try
        {
            _capture.Start(device, bufferMilliseconds: 20);
            _deviceName = name;
            _formatText = _capture.FormatText;
            _errorMessage = null;
            _status = MonitoringStatus.Monitoring;
            _retryAttempt = 0;
            _nextRetryUtc = DateTime.MinValue;
            UpdateSnapshot();
            StateChanged?.Invoke();
        }
        catch (Exception ex)
        {
            _analyzer.SuspendLive();
            _deviceName = name;
            _status = ClassifyError(ex);
            _errorMessage = DescribeError(ex, _status);
            ScheduleRetry();
            UpdateSnapshot();
            StateChanged?.Invoke();
        }
    }

    private void ScheduleRetry()
    {
        double delaySeconds = _retryAttempt switch
        {
            0 or 1 => 2.0,
            2 => 3.0,
            3 => 4.0,
            _ => 5.0,
        };
        _retryAttempt++;
        _nextRetryUtc = DateTime.UtcNow.AddSeconds(delaySeconds);
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        if (_shutdown) return;
        DateTime nowLocal = DateTime.Now;

        if (_userWantsMonitoring &&
            _status != MonitoringStatus.Monitoring &&
            _status != MonitoringStatus.Starting &&
            DateTime.UtcNow >= _nextRetryUtc)
        {
            TryOpenCapture();
        }

        // History gets finalized one-second buckets (in memory).
        List<SecondBucket> seconds = _analyzer.DrainNewSeconds();
        if (seconds.Count > 0) _history.AddSeconds(seconds);

        // Alert condition from the analyzer (sustained loud audio). Cooldown is enforced in AlertService.
        AlertTrigger? trigger = _analyzer.TakeAlertIfPending();
        if (trigger != null)
        {
            bool shown = _alerts.RaiseAlert(trigger.LevelDbfs, trigger.ThresholdDbfs, trigger.Mode, trigger.AboveSeconds, nowLocal);
            if (shown)
            {
                _analyzer.RecordAlertShown(nowLocal);
                _history.AddAlert(new AlertRecord
                {
                    TimestampLocal = nowLocal,
                    Day = DateOnly.FromDateTime(nowLocal).ToString("yyyy-MM-dd"),
                    LevelDbfs = trigger.LevelDbfs,
                    ThresholdDbfs = trigger.ThresholdDbfs,
                    Mode = trigger.Mode,
                    AboveSeconds = trigger.AboveSeconds,
                });
            }
        }

        UpdateSnapshot();

        if ((DateTime.UtcNow - _lastFlushUtc).TotalSeconds >= 60)
        {
            _lastFlushUtc = DateTime.UtcNow;
            FlushHistory();
        }

        Tick?.Invoke();
    }

    private void UpdateSnapshot()
    {
        DateTime nowLocal = DateTime.Now;
        MonitoringSnapshot a = _analyzer.Snapshot(nowLocal);
        Snapshot = new MonitoringSnapshot
        {
            Status = _status,
            DeviceName = _deviceName,
            ErrorMessage = _errorMessage,
            FormatText = _formatText,
            HasReading = a.HasReading,
            LiveDbfs = a.LiveDbfs,
            PeakDbfs = a.PeakDbfs,
            RollingAvgDbfs = a.RollingAvgDbfs,
            Avg1hDbfs = a.Avg1hDbfs,
            DetectionDbfs = a.DetectionDbfs,
            ThresholdDbfs = a.ThresholdDbfs,
            IsAuto = a.IsAuto,
            MarginDb = a.MarginDb,
            IsLoud = a.IsLoud,
            LoudRunSeconds = a.LoudRunSeconds,
            AutoWarmupSeconds = a.AutoWarmupSeconds,
            AboveSecondsToday = a.AboveSecondsToday,
            AlertCountToday = a.AlertCountToday,
            LastAlertLocal = _alerts.LastAlertLocal,
            SessionSeconds = a.SessionSeconds,
            LoudestToday = a.LoudestToday,
            QuietestToday = a.QuietestToday,
            LocalDay = a.LocalDay,
            TodayMonitoredSeconds = a.TodayMonitoredSeconds,
            TodayAboveSeconds = a.TodayAboveSeconds,
            TodayAlertCount = a.TodayAlertCount,
            TodayAvgPower = a.TodayAvgPower,
            TodayAvgDbfs = a.TodayAvgDbfs,
            TodayLoudestDbfs = a.TodayLoudestDbfs,
            TodayQuietestDbfs = a.TodayQuietestDbfs,
        };
        _alerts.UpdateLoudSeconds(Snapshot.LoudRunSeconds);
    }

    private void FlushHistory(bool wait = false)
    {
        UpdateSnapshot();
        MonitoringSnapshot s = Snapshot;
        DailySummary? daily = null;
        if (s.TodayMonitoredSeconds > 0 || s.TodayAlertCount > 0 || s.TodayAboveSeconds > 0)
        {
            daily = new DailySummary
            {
                Day = s.LocalDay.ToString("yyyy-MM-dd"),
                MonitoredSeconds = s.TodayMonitoredSeconds,
                AboveLimitSeconds = s.TodayAboveSeconds,
                AvgPower = s.TodayAvgPower,
                AvgDbfs = s.TodayAvgDbfs,
                MaxDbfs = s.TodayLoudestDbfs ?? VolumeAnalyzer.DbfsFloor,
                MinDbfs = s.TodayQuietestDbfs ?? 0,
                AlertCount = s.TodayAlertCount,
                UpdatedUtc = DateTime.UtcNow.ToString("O"),
            };
        }
        if (wait) _history.FlushAndWait(daily, 3000);
        else _history.FlushAsync(daily);
    }

    private void OnChunkReady(AudioChunk chunk)
    {
        // WASAPI thread: only the analyzer lock is taken here.
        _analyzer.AddChunk(chunk);
    }

    private void OnCaptureStopped(Exception? exception)
    {
        _dispatcher.BeginInvoke(new Action(() =>
        {
            if (_shutdown || !_userWantsMonitoring) return;
            _analyzer.SuspendLive();
            if (exception != null)
            {
                _status = ClassifyError(exception);
                _errorMessage = DescribeError(exception, _status);
            }
            else
            {
                _status = MonitoringStatus.Starting;
                _errorMessage = null;
            }
            ScheduleRetry();
            UpdateSnapshot();
            StateChanged?.Invoke();
        }));
    }

    private void OnDevicesChanged()
    {
        try
        {
            if (_dispatcher.CheckAccess()) HandleDevicesChanged();
            else _dispatcher.BeginInvoke(new Action(HandleDevicesChanged));
        }
        catch { }
    }

    private void HandleDevicesChanged()
    {
        if (_shutdown) return;
        RefreshDevices();

        if (_userWantsMonitoring && _status == MonitoringStatus.Monitoring)
        {
            string? id = Settings.Microphone.DeviceId;
            bool restart = string.IsNullOrEmpty(id) || !_devices.IsDeviceActive(id);
            if (restart)
            {
                try { _capture.Stop(); } catch { }
                _analyzer.SuspendLive();
                _retryAttempt = 0;
                _nextRetryUtc = DateTime.MinValue;
                TryOpenCapture();
            }
        }
    }

    private static MonitoringStatus ClassifyError(Exception ex)
    {
        COMException? com = ex as COMException ?? ex.InnerException as COMException;
        if (com != null)
        {
            return com.HResult switch
            {
                AudclntEDeviceInUse or AudclntEExclusiveModeNotAllowed => MonitoringStatus.ExclusiveConflict,
                AudclntEDeviceInvalidated => MonitoringStatus.DeviceUnavailable,
                _ => MonitoringStatus.Error,
            };
        }
        return MonitoringStatus.Error;
    }

    private static string DescribeError(Exception ex, MonitoringStatus status)
    {
        COMException? com = ex as COMException ?? ex.InnerException as COMException;
        if (status == MonitoringStatus.ExclusiveConflict)
        {
            return "Microphone is in exclusive use by another application — waiting…";
        }
        if (status == MonitoringStatus.DeviceUnavailable)
        {
            return "Microphone disconnected — waiting for it to return…";
        }
        string message = com != null ? $"Capture error 0x{com.HResult:X8} — retrying…" : $"Capture error: {ex.Message} — retrying…";
        return message.Length > 160 ? message[..160] : message;
    }

    /// <summary>Final stop for application exit. Releases the microphone and flushes SQLite.</summary>
    public void Shutdown()
    {
        if (_shutdown) return;
        _shutdown = true;
        _timer.Stop();
        _userWantsMonitoring = false;

        try { _devices.DevicesChanged -= OnDevicesChanged; } catch { }
        _capture.ChunkReady -= OnChunkReady;
        _capture.Stopped -= OnCaptureStopped;

        try { _capture.Stop(); } catch { }
        try { _analyzer.SuspendLive(); } catch { }

        UpdateSnapshot();
        MonitoringSnapshot s = Snapshot;
        DailySummary? daily = null;
        if (s.TodayMonitoredSeconds > 0 || s.TodayAlertCount > 0 || s.TodayAboveSeconds > 0)
        {
            daily = new DailySummary
            {
                Day = s.LocalDay.ToString("yyyy-MM-dd"),
                MonitoredSeconds = s.TodayMonitoredSeconds,
                AboveLimitSeconds = s.TodayAboveSeconds,
                AvgPower = s.TodayAvgPower,
                AvgDbfs = s.TodayAvgDbfs,
                MaxDbfs = s.TodayLoudestDbfs ?? VolumeAnalyzer.DbfsFloor,
                MinDbfs = s.TodayQuietestDbfs ?? 0,
                AlertCount = s.TodayAlertCount,
                UpdatedUtc = DateTime.UtcNow.ToString("O"),
            };
        }
        try { _history.FlushAndWait(daily); } catch { }

        try { _devices.Dispose(); } catch { }
        try { _capture.Dispose(); } catch { }
    }
}
