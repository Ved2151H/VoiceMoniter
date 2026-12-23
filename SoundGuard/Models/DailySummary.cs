namespace SoundGuard.Models;

/// <summary>One row of daily_stats. Day is the local date in yyyy-MM-dd form.</summary>
public sealed class DailySummary
{
    public string Day { get; set; } = "";
    public double MonitoredSeconds { get; set; }
    public double AboveLimitSeconds { get; set; }
    public double AvgPower { get; set; }
    public double AvgDbfs { get; set; } = -100;
    public double MaxDbfs { get; set; } = -100;
    public double MinDbfs { get; set; }
    public int AlertCount { get; set; }
    public string UpdatedUtc { get; set; } = "";
}
