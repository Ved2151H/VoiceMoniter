namespace SoundGuard.Models;

public sealed class MicrophonePreference
{
    public string DeviceId { get; set; } = "";
    public string DeviceName { get; set; } = "";
}

public sealed class ApplicationSettings
{
    public double[] SustainedChoices { get; } = { 0.5, 1.0, 2.0, 3.0 };
    public const int BeepSoundCount = 5;

    public int SchemaVersion { get; set; } = 1;
    public MicrophonePreference Microphone { get; set; } = new();
    public double InputGainDb { get; set; } = 0;
    public bool UseAutoThreshold { get; set; } = false;
    public double ManualThresholdDbfs { get; set; } = -18;
    public double AutoMarginDb { get; set; } = 13;
    public double SustainedSeconds { get; set; } = 0.5;
    public bool ShowNotifications { get; set; } = true;
    public int BeepSoundIndex { get; set; } = 0;
    public int BeepVolumePercent { get; set; } = 70;
    public int AlertDurationSeconds { get; set; } = 5;
    public int CooldownSeconds { get; set; } = 10;
    public bool LaunchAtStartup { get; set; } = false;
    public bool StartMonitoringAutomatically { get; set; } = true;
    public bool MinimizeToTray { get; set; } = true;
    public bool LightTheme { get; set; } = false; // false = pitch-black dark theme

    /// <summary>Clamp and repair every value to the ranges in the specification.</summary>
    public void Normalize()
    {
        Microphone ??= new MicrophonePreference();
        Microphone.DeviceId ??= "";
        Microphone.DeviceName ??= "";
        SchemaVersion = 1;

        InputGainDb = Clamp(InputGainDb, -20, 20, 0);
        // Manual limit: 10 to 99 dB on the display scale (dBFS + 100).
        ManualThresholdDbfs = Clamp(ManualThresholdDbfs, -90, -1, -18);
        AutoMarginDb = Clamp(AutoMarginDb, -25, 50, 13);
        SustainedSeconds = Nearest(SustainedSeconds, new[] { 0.5, 1.0, 2.0, 3.0 }, 0.5);
        // Alert duration: 1 to 5 seconds. Cooldown: 5 s, 10 s, 1 min, 2 min, 5 min.
        AlertDurationSeconds = Math.Clamp(AlertDurationSeconds, 1, 5);
        CooldownSeconds = NearestInt(CooldownSeconds, new[] { 5, 10, 60, 120, 300 }, 10);
        BeepSoundIndex = Math.Clamp(BeepSoundIndex, 0, BeepSoundCount - 1);
        BeepVolumePercent = Math.Clamp(BeepVolumePercent, 0, 100);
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

    private static int NearestInt(int value, int[] choices, int fallback)
    {
        if (value <= 0) return fallback;
        int best = choices[0];
        int bestDiff = int.MaxValue;
        foreach (int c in choices)
        {
            int diff = Math.Abs(c - value);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                best = c;
            }
        }
        return best;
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
