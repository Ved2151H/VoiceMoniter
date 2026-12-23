namespace SoundGuard.Models;

/// <summary>One row of hourly_stats. Hour is the local hour in "yyyy-MM-dd HH:00" form.</summary>
public sealed class HourlySummary
{
    public string Hour { get; set; } = "";
    public DateTime HourStartLocal { get; set; }
    public double AvgPower { get; set; }
    public double AvgDbfs { get; set; } = -100;
    public double MaxDbfs { get; set; } = -100;
    public double MinDbfs { get; set; } = -100;
    public double SampleSeconds { get; set; }
    public int AlertCount { get; set; }
    public string UpdatedUtc { get; set; } = "";
}
