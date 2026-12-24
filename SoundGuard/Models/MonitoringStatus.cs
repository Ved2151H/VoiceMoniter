namespace SoundGuard.Models;

public enum MonitoringStatus
{
    Starting,
    Monitoring,
    Paused,
    DeviceUnavailable,
    ExclusiveConflict,
    Error,
}

public static class MonitoringStatusTexts
{
    public static string Pill(MonitoringStatus status) => status switch
    {
        MonitoringStatus.Starting => "Starting microphone…",
        MonitoringStatus.Monitoring => "Monitoring",
        MonitoringStatus.Paused => "Paused",
        MonitoringStatus.DeviceUnavailable => "Microphone unavailable — waiting…",
        MonitoringStatus.ExclusiveConflict => "Microphone in exclusive use — waiting…",
        MonitoringStatus.Error => "Microphone error — retrying…",
        _ => "—",
    };

    public static string ModeLabel(bool useAuto, double marginDb) =>
        useAuto ? $"Auto ({(marginDb >= 0 ? "+" : "")}{marginDb:0} dB)" : "Manual";
}
