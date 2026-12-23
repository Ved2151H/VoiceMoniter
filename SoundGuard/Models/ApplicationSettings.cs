namespace SoundGuard.Models;

public sealed class MicrophonePreference
{
    public string DeviceId { get; set; } = "";
    public string DeviceName { get; set; } = "";
}

public sealed class ApplicationSettings
{
    public double[] SustainedChoices { get; } = { 0.5, 1.0, 2.0, 3.0 };

    public int SchemaVersion { get; set; } = 1;
    public MicrophonePreference Microphone { get; set; } = new();
    public double InputGainDb { get; set; } = 0;
    public bool UseAutoThreshold { get; set; } = false;
    public double ManualThresholdDbfs { get; set; } = -18;
    public double AutoMarginDb { get; set; } = 13;
    public double SustainedSeconds { get; set; } = 0.5;
    public bool ShowNotifications { get; set; } = true;
    public int AlertDurationSeconds { get; set; } = 5;
    public int CooldownSeconds { get; set; } = 30;
    public bool LaunchAtStartup { get; set; } = false;
    public bool StartMonitoringAutomatically { get; set; } = true;
    public bool MinimizeToTray { get; set; } = true;

    /// <summary>Clamp and repair every value to the ranges in the specification.</summary>
    public void Normalize()
    {
        Microphone ??= new MicrophonePreference();
        Microphone.DeviceId ??= "";
        Microphone.DeviceName ??= "";
        SchemaVersion = 1;

        InputGainDb = Clamp(InputGainDb, -20, 20, 0);
        ManualThresholdDbfs = Clamp(ManualThresholdDbfs, -60, 0, -18);
        AutoMarginDb = Clamp(AutoMarginDb, 5, 30, 13);
        SustainedSeconds = Nearest(SustainedSeconds, new[] { 0.5, 1.0, 2.0, 3.0 }, 0.5);
        if (AlertDurationSeconds is not (3 or 5 or 8)) AlertDurationSeconds = 5;
        if (CooldownSeconds is not (10 or 30 or 120)) CooldownSeconds = 30;
    }

    public ApplicationSettings Clone()
    {
        var copy = (ApplicationSettings)MemberwiseClone();
        copy.Microphone = new MicrophonePreference
        {
            DeviceId = Microphone.DeviceId,
            DeviceName = Microphone.DeviceName,
        };
        return copy;
    }

    private static double Clamp(double value, double min, double max, double fallback)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return fallback;
        return Math.Clamp(value, min, max);
    }

    private static double Nearest(double value, double[] choices, double fallback)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return fallback;
        double best = choices[0];
        double bestDiff = double.MaxValue;
        foreach (double c in choices)
        {
            double diff = Math.Abs(c - value);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                best = c;
            }
        }
        return best;
    }
}
