namespace SoundGuard.Models;

/// <summary>One shown alert. Stored in the SQLite alerts table in batches.</summary>
public sealed class AlertRecord
{
    public long Id { get; set; }
    public DateTime TimestampLocal { get; set; }
    public string Day { get; set; } = "";
    public double LevelDbfs { get; set; }
    public double ThresholdDbfs { get; set; }
    public string Mode { get; set; } = "Manual";
    public double AboveSeconds { get; set; }

    public string TimestampUtcIso => TimestampLocal.ToUniversalTime().ToString("O");
}
