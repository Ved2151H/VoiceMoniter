using SoundGuard.Models;

namespace SoundGuard.Audio;

public sealed class AlertTrigger
{
    public double LevelDbfs { get; init; }
    public double ThresholdDbfs { get; init; }
    public string Mode { get; init; } = "Manual";
    public double AboveSeconds { get; init; }
}

/// <summary>Starting values for today's counters, restored from daily_stats.</summary>
public sealed class TodaySeed
{
    public string Day { get; init; } = "";
    public double MonitoredSeconds { get; init; }
    public double AboveLimitSeconds { get; init; }
    public double AvgPower { get; init; }
    public double MaxDbfs { get; init; } = -100;
    public double MinDbfs { get; init; }
    public int AlertCount { get; init; }
}

/// <summary>
/// All volume math. Thread-safe: AddChunk runs on the WASAPI callback thread;
/// snapshots, settings changes and alert reads run on the UI thread.
/// Everything is compared in dBFS. Linear powers stay linear inside the EMAs.
/// </summary>
public sealed class VolumeAnalyzer
{
    public const double DbfsFloor = -100.0;
    public const double SilenceDbfs = -90.0;
    public const double MinAutoThreshold = -60.0;
    public const double MaxAutoThreshold = -3.0;

    private const double LiveAttackTau = 0.08;
    private const double LiveReleaseTau = 0.30;
    private const double RollingTau = 15.0;
    private const double DetectionTau = 0.20;
    private const double WindowSeconds = 3600.0;

    private readonly object _sync = new();

    // Settings (written by UI thread under lock).
    private bool _useAuto;
    private double _marginDb = 13;
    private double _manualDb = -18;
    private double _sustainedSeconds = 0.5;

    // Power-domain EMAs (linear mean square).
    private bool _emaInit;
    private double _livePower;
    private double _rollingPower;
    private double _detectionPower;
    private bool _hasReading;
    private double _displayPeakDbfs = DbfsFloor;
    private double _aboveRunSeconds;
    private double _loudRunSeconds;
    private double _bucketMaxDbfs = DbfsFloor;
    private double _bucketMinDbfs = 0;

    // One-second buckets in memory (rolling 1-hour window) and the drain queue for history.
    private DateTime _bucketStart;
    private double _bucketPowerDt;
    private double _bucketSeconds;
    private readonly List<SecondBucket> _secondsWindow = new();
    private readonly List<SecondBucket> _completedSeconds = new();

    // Today's counters and session.
    private DateOnly _day = DateOnly.FromDateTime(DateTime.Now);
    private double _aboveToday;
    private double _todayPowerDt;
    private double _todaySeconds;
    private int _alertCountToday;
    private double? _loudestToday;
    private double? _quietestToday;
    private double _sessionSeconds;

    private AlertTrigger? _pendingAlert;

    public VolumeAnalyzer()
    {
        _secondsWindow.Capacity = 3700;
    }

    public void UpdateSettings(bool useAuto, double marginDb, double manualDb, double sustainedSeconds)
    {
        lock (_sync)
        {
            _useAuto = useAuto;
            _marginDb = Math.Clamp(marginDb, -25, 50);
            _manualDb = Math.Clamp(manualDb, -90, -1);
            _sustainedSeconds = sustainedSeconds <= 0 ? 0.5 : sustainedSeconds;
        }
    }

    /// <summary>Called from the WASAPI DataAvailable thread for every chunk.</summary>
    public void AddChunk(in AudioChunk chunk)
    {
        if (chunk.Frames <= 0 || chunk.SampleRate <= 0) return;

        double dt = chunk.Frames / (double)chunk.SampleRate;
        if (dt <= 0 || double.IsNaN(dt) || double.IsInfinity(dt)) return;

        double power = Math.Max(0.0, chunk.Power);
        if (double.IsNaN(power) || double.IsInfinity(power)) power = 0;
        float peak = float.IsNaN(chunk.Peak) || float.IsInfinity(chunk.Peak) ? 0 : Math.Abs(chunk.Peak);

        // Voice only: the voice recognizer has rejected non-speech chunks (fan or wind noise,
        // notifications, clicks and other background sounds), so treat them exactly like
        // silence. They never raise the live level, averages, history, today's counters,
        // the auto limit, or trigger alerts.
        if (!chunk.IsVoice)
        {
            power = 0.0;
            peak = 0f;
        }
        double peakDbfs = PowerToDbfs(peak * (double)peak);

        DateTime nowLocal = chunk.LocalTime;
        DateOnly day = DateOnly.FromDateTime(nowLocal);

        lock (_sync)
        {
            if (_day != day) ResetTodayLocked(day);

            // EMAs in the power domain (energy averaging).
            if (!_emaInit)
            {
                _livePower = power;
                _rollingPower = power;
                _detectionPower = power;
                _emaInit = true;
            }
            else
            {
                double liveTau = power > _livePower ? LiveAttackTau : LiveReleaseTau;
                _livePower = Ema(_livePower, power, dt, liveTau);
                _rollingPower = Ema(_rollingPower, power, dt, RollingTau);
                _detectionPower = Ema(_detectionPower, power, dt, DetectionTau);
            }
            _hasReading = true;

            double liveDbfs = PowerToDbfs(_livePower);
            if (peakDbfs > _displayPeakDbfs) _displayPeakDbfs = peakDbfs;
            if (_loudestToday is null || liveDbfs > _loudestToday) _loudestToday = liveDbfs;
            if (_quietestToday is null || liveDbfs < _quietestToday) _quietestToday = liveDbfs;

            // Today's energy average and session duration use audio time.
            _todayPowerDt += power * dt;
            _todaySeconds += dt;
            _sessionSeconds += dt;

            // Finalize one-second buckets by wall clock.
            DateTime secStart = new(nowLocal.Year, nowLocal.Month, nowLocal.Day,
                nowLocal.Hour, nowLocal.Minute, nowLocal.Second, nowLocal.Kind);
            if (_bucketStart == default)
            {
                _bucketStart = secStart;
            }
            else if (secStart != _bucketStart)
            {
                if (_bucketSeconds > 0)
                {
                    var bucket = new SecondBucket(_bucketStart, _bucketPowerDt / _bucketSeconds, _bucketSeconds, _bucketMaxDbfs, _bucketMinDbfs);
                    _secondsWindow.Add(bucket);
                    _completedSeconds.Add(bucket);
                    DateTime cutoff = bucket.StartLocal - TimeSpan.FromSeconds(WindowSeconds);
                    int remove = 0;
                    while (remove < _secondsWindow.Count && _secondsWindow[remove].StartLocal < cutoff) remove++;
                    if (remove > 512) _secondsWindow.RemoveRange(0, remove);
                }
                _bucketStart = secStart;
                _bucketPowerDt = 0;
                _bucketSeconds = 0;
                _bucketMaxDbfs = DbfsFloor;
                _bucketMinDbfs = 0;
            }
            _bucketPowerDt += power * dt;
            _bucketSeconds += dt;
            if (liveDbfs > _bucketMaxDbfs) _bucketMaxDbfs = liveDbfs;
            if (liveDbfs < _bucketMinDbfs) _bucketMinDbfs = liveDbfs;

            // Detection: compare detection dBFS with the threshold dBFS.
            double threshold = ThresholdLocked(nowLocal);
            double detectionDbfs = PowerToDbfs(_detectionPower);
            if (detectionDbfs > threshold)
            {
                _aboveRunSeconds += dt;
                _loudRunSeconds += dt;
                _aboveToday += dt;
                if (_aboveRunSeconds >= _sustainedSeconds)
                {
                    _pendingAlert = new AlertTrigger
                    {
                        LevelDbfs = detectionDbfs,
                        ThresholdDbfs = threshold,
                        Mode = _useAuto ? "Auto" : "Manual",
                        AboveSeconds = _aboveRunSeconds,
                    };
                    _aboveRunSeconds = 0; // continued loud audio needs another sustained period
                }
            }
            else
            {
                _aboveRunSeconds = 0;
                _loudRunSeconds = 0;
            }
        }
    }

    /// <summary>Snapshot for the UI tick. Also consumes the per-tick display peak.</summary>
    public MonitoringSnapshot Snapshot(DateTime nowLocal)
    {
        lock (_sync)
        {
            DateOnly today = DateOnly.FromDateTime(nowLocal);
            if (_day != today) ResetTodayLocked(today);

            double avg1h = Avg1hLocked(nowLocal, out double warmupSeconds);
            double threshold = _useAuto
                ? Math.Clamp(avg1h + _marginDb, MinAutoThreshold, MaxAutoThreshold)
                : _manualDb;
            double detectionDbfs = PowerToDbfs(_detectionPower);
            double peakDbfs = _displayPeakDbfs;
            _displayPeakDbfs = DbfsFloor;

            return new MonitoringSnapshot
            {
                HasReading = _hasReading && _emaInit,
                LiveDbfs = PowerToDbfs(_livePower),
                PeakDbfs = peakDbfs,
                RollingAvgDbfs = PowerToDbfs(_rollingPower),
                Avg1hDbfs = avg1h,
                DetectionDbfs = detectionDbfs,
                ThresholdDbfs = threshold,
                IsAuto = _useAuto,
                MarginDb = _marginDb,
                IsLoud = _emaInit && detectionDbfs > threshold,
                LoudRunSeconds = _emaInit && detectionDbfs > threshold ? _loudRunSeconds : 0,
                AutoWarmupSeconds = warmupSeconds,
                AboveSecondsToday = _aboveToday,
                AlertCountToday = _alertCountToday,
                SessionSeconds = _sessionSeconds,
                LoudestToday = _loudestToday,
                QuietestToday = _quietestToday,
                LocalDay = _day,
                TodayMonitoredSeconds = _todaySeconds,
                TodayAboveSeconds = _aboveToday,
                TodayAlertCount = _alertCountToday,
                TodayAvgPower = _todaySeconds > 0 ? _todayPowerDt / _todaySeconds : 0,
                TodayAvgDbfs = _todaySeconds > 0 ? PowerToDbfs(_todayPowerDt / _todaySeconds) : DbfsFloor,
                TodayLoudestDbfs = _loudestToday,
                TodayQuietestDbfs = _quietestToday,
            };
        }
    }

    /// <summary>Returns and clears the pending alert trigger, if a sustained condition was met.</summary>
    public AlertTrigger? TakeAlertIfPending()
    {
        lock (_sync)
        {
            AlertTrigger? trigger = _pendingAlert;
            _pendingAlert = null;
            return trigger;
        }
    }

    /// <summary>Returns finalized one-second buckets since the last call.</summary>
    public List<SecondBucket> DrainNewSeconds()
    {
        lock (_sync)
        {
            if (_completedSeconds.Count == 0) return new List<SecondBucket>(0);
            var copy = new List<SecondBucket>(_completedSeconds);
            _completedSeconds.Clear();
            return copy;
        }
    }

    public void RecordAlertShown(DateTime nowLocal)
    {
        lock (_sync)
        {
            DateOnly today = DateOnly.FromDateTime(nowLocal);
            if (_day != today) ResetTodayLocked(today);
            _alertCountToday++;
        }
    }

    /// <summary>Starts a new monitoring session (session timer). Today's totals and the 1h window stay.</summary>
    public void ResetSession()
    {
        lock (_sync)
        {
            _sessionSeconds = 0;
            SuspendLiveLocked();
        }
    }

    /// <summary>Call when capture stops (pause or error). Live EMAs restart cleanly on resume.</summary>
    public void SuspendLive()
    {
        lock (_sync)
        {
            SuspendLiveLocked();
        }
    }

    private void SuspendLiveLocked()
    {
        _emaInit = false;
        _hasReading = false;
        _aboveRunSeconds = 0;
        _loudRunSeconds = 0;
        _displayPeakDbfs = DbfsFloor;
        _bucketStart = default;
        _bucketPowerDt = 0;
        _bucketSeconds = 0;
        _bucketMaxDbfs = DbfsFloor;
        _bucketMinDbfs = 0;
    }

    /// <summary>Restore today's counters from the daily_stats row saved earlier today.</summary>
    public void SeedToday(TodaySeed seed, DateTime nowLocal)
    {
        lock (_sync)
        {
            DateOnly today = DateOnly.FromDateTime(nowLocal);
            _day = today;
            ApplySeedLocked(seed, today);
        }
    }

    /// <summary>
    /// Start fresh for another microphone: clears live EMAs, the 1h chart window, today's counters
    /// and session time, then restores that microphone's saved row for today (if any).
    /// </summary>
    public void ResetForDevice(TodaySeed? seed, DateTime nowLocal)
    {
        lock (_sync)
        {
            DateOnly today = DateOnly.FromDateTime(nowLocal);
            _day = today;
            _emaInit = false;
            _hasReading = false;
            _livePower = 0;
            _rollingPower = 0;
            _detectionPower = 0;
            _displayPeakDbfs = DbfsFloor;
            _aboveRunSeconds = 0;
            _loudRunSeconds = 0;
            _bucketStart = default;
            _bucketPowerDt = 0;
            _bucketSeconds = 0;
            _bucketMaxDbfs = DbfsFloor;
            _bucketMinDbfs = 0;
            _secondsWindow.Clear();
            _completedSeconds.Clear();
            _aboveToday = 0;
            _todayPowerDt = 0;
            _todaySeconds = 0;
            _alertCountToday = 0;
            _loudestToday = null;
            _quietestToday = null;
            _sessionSeconds = 0;
            _pendingAlert = null;
            if (seed != null) ApplySeedLocked(seed, today);
        }
    }

    private void ApplySeedLocked(TodaySeed seed, DateOnly today)
    {
        if (!string.Equals(seed.Day, today.ToString("yyyy-MM-dd"), StringComparison.Ordinal)) return;
        if (seed.MonitoredSeconds <= 0) return;

        _todaySeconds = seed.MonitoredSeconds;
        _todayPowerDt = Math.Max(0, seed.AvgPower) * seed.MonitoredSeconds;
        _aboveToday = Math.Max(0, seed.AboveLimitSeconds);
        _alertCountToday = Math.Max(0, seed.AlertCount);
        _loudestToday = seed.MaxDbfs > DbfsFloor ? seed.MaxDbfs : null;
        _quietestToday = seed.MinDbfs > DbfsFloor && seed.MinDbfs <= 0 ? seed.MinDbfs : null;
    }

    private void ResetTodayLocked(DateOnly newDay)
    {
        _day = newDay;
        _aboveToday = 0;
        _todayPowerDt = 0;
        _todaySeconds = 0;
        _alertCountToday = 0;
        _loudestToday = null;
        _quietestToday = null;
    }

    private double ThresholdLocked(DateTime nowLocal)
    {
        if (!_useAuto) return _manualDb;
        double avg1h = Avg1hLocked(nowLocal, out _);
        return Math.Clamp(avg1h + _marginDb, MinAutoThreshold, MaxAutoThreshold);
    }

    private double Avg1hLocked(DateTime nowLocal, out double warmupSeconds)
    {
        DateTime cutoff = nowLocal - TimeSpan.FromSeconds(WindowSeconds);
        double sum = 0;
        double seconds = 0;
        for (int i = _secondsWindow.Count - 1; i >= 0; i--)
        {
            SecondBucket b = _secondsWindow[i];
            if (b.StartLocal < cutoff) break;
            sum += b.Power * b.Seconds;
            seconds += b.Seconds;
        }
        warmupSeconds = seconds;
        if (seconds <= 0) return DbfsFloor;
        return PowerToDbfs(sum / seconds);
    }

    private static double Ema(double current, double target, double dt, double tau)
    {
        double alpha = 1.0 - Math.Exp(-dt / tau);
        double next = current + alpha * (target - current);
        return next < 0 ? 0 : next;
    }

    /// <summary>Linear mean-square power to dBFS, floored at -100 dBFS and capped at 0 dBFS.</summary>
    public static double PowerToDbfs(double power)
    {
        if (power <= 1e-10) return DbfsFloor;
        double db = 10.0 * Math.Log10(power);
        return Math.Clamp(db, DbfsFloor, 0.0);
    }

    /// <summary>Amplitude (0..1+) to dBFS, floored at -100 dBFS and capped at 0 dBFS.</summary>
    public static double AmplitudeToDbfs(double amplitude)
    {
        if (amplitude <= 1e-5) return DbfsFloor;
        double db = 20.0 * Math.Log10(amplitude);
        return Math.Clamp(db, DbfsFloor, 0.0);
    }
}
