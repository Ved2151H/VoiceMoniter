namespace SoundGuard.Models;

/// <summary>Immutable snapshot of everything the UI needs for one display tick.</summary>
public sealed class MonitoringSnapshot
{
    public MonitoringStatus Status { get; init; } = MonitoringStatus.Paused;
    public string DeviceName { get; init; } = "";
    public string? ErrorMessage { get; init; }
    public string FormatText { get; init; } = "";

    public bool HasReading { get; init; }
    public double LiveDbfs { get; init; } = -100;
    public double PeakDbfs { get; init; } = -100;
    public double RollingAvgDbfs { get; init; } = -100;
    public double Avg1hDbfs { get; init; } = -100;
    public double DetectionDbfs { get; init; } = -100;
    public double ThresholdDbfs { get; init; } = -18;
    public bool IsAuto { get; init; }
    public double MarginDb { get; init; }
    public bool IsLoud { get; init; }
    /// <summary>Continuous time (seconds) the voice has been above the limit right now.</summary>
    public double LoudRunSeconds { get; init; }
    public double AutoWarmupSeconds { get; init; }

    public double AboveSecondsToday { get; init; }
    public int AlertCountToday { get; init; }
    public DateTime? LastAlertLocal { get; init; }
    public double SessionSeconds { get; init; }
    public double? LoudestToday { get; init; }
    public double? QuietestToday { get; init; }

    // Raw data for the batched SQLite daily row.
    public DateOnly LocalDay { get; init; }
    public double TodayMonitoredSeconds { get; init; }
    public double TodayAboveSeconds { get; init; }
    public int TodayAlertCount { get; init; }
    public double TodayAvgPower { get; init; }
    public double TodayAvgDbfs { get; init; }
    public double? TodayLoudestDbfs { get; init; }
    public double? TodayQuietestDbfs { get; init; }
}
