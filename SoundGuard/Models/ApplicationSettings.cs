namespace SoundGuard.Models;

public sealed class MicrophonePreference
{
    public string DeviceId { get; set; } = "";
    public string DeviceName { get; set; } = "";
}

/// <summary>Per-microphone settings: gain, limit mode and the specific dB limit for one input.</summary>
public sealed class MicrophoneProfile
{
    public string DeviceName { get; set; } = "";
    public double InputGainDb { get; set; } = 0;
    public bool UseAutoThreshold { get; set; } = false;
    public double ManualThresholdDbfs { get; set; } = -18;
    public double AutoMarginDb { get; set; } = 13;
    public double SustainedSeconds { get; set; } = 0.5;
}

public sealed class ApplicationSettings
{
    public const string DefaultDeviceKey = "default";

    public double[] SustainedChoices { get; } = { 0.5, 1.0, 2.0, 3.0 };
    public const int BeepSoundCount = 5;

    public int SchemaVersion { get; set; } = 1;
    public MicrophonePreference Microphone { get; set; } = new();
    /// <summary>Mic settings keyed by device key ("default" for system default, otherwise device id).</summary>
    public Dictionary<string, MicrophoneProfile> MicrophoneProfiles { get; set; } = new();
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

        MicrophoneProfiles ??= new Dictionary<string, MicrophoneProfile>();
        foreach (MicrophoneProfile profile in MicrophoneProfiles.Values)
        {
            NormalizeProfile(profile);
        }
        // The active fields are authoritative for the selected microphone; keep its profile in sync.
        MicrophoneProfiles[DeviceKey(Microphone.DeviceId)] = CaptureProfile(Microphone.DeviceName);
    }

    /// <summary>Stable key for a microphone: "default" for the system default input, else the device id.</summary>
    public static string DeviceKey(string? deviceId) =>
        string.IsNullOrEmpty(deviceId) ? DefaultDeviceKey : deviceId;

    /// <summary>The current microphone settings as a profile snapshot.</summary>
    public MicrophoneProfile CaptureProfile(string deviceName) => new()
    {
        DeviceName = deviceName ?? "",
        InputGainDb = InputGainDb,
        UseAutoThreshold = UseAutoThreshold,
        ManualThresholdDbfs = ManualThresholdDbfs,
        AutoMarginDb = AutoMarginDb,
        SustainedSeconds = SustainedSeconds,
    };

    /// <summary>Store the active fields under the given microphone key.</summary>
    public void SaveCurrentProfile(string deviceId, string deviceName)
    {
        MicrophoneProfiles[DeviceKey(deviceId)] = CaptureProfile(deviceName);
    }

    /// <summary>
    /// Load the profile for the given microphone into the active fields.
    /// Unknown microphones start from factory defaults so each input keeps its own limit.
    /// </summary>
    public void LoadProfileForDevice(string deviceId, string deviceName)
    {
        string key = DeviceKey(deviceId);
        if (!MicrophoneProfiles.TryGetValue(key, out MicrophoneProfile? profile) || profile == null)
        {
            profile = new MicrophoneProfile { DeviceName = deviceName ?? "" };
            NormalizeProfile(profile);
            MicrophoneProfiles[key] = profile;
        }
        InputGainDb = profile.InputGainDb;
        UseAutoThreshold = profile.UseAutoThreshold;
        ManualThresholdDbfs = profile.ManualThresholdDbfs;
        AutoMarginDb = profile.AutoMarginDb;
        SustainedSeconds = profile.SustainedSeconds;
        Microphone.DeviceId = deviceId ?? "";
        Microphone.DeviceName = deviceName ?? "";
    }

    private static void NormalizeProfile(MicrophoneProfile profile)
    {
        profile.DeviceName ??= "";
        profile.InputGainDb = Clamp(profile.InputGainDb, -20, 20, 0);
        profile.ManualThresholdDbfs = Clamp(profile.ManualThresholdDbfs, -90, -1, -18);
        profile.AutoMarginDb = Clamp(profile.AutoMarginDb, -25, 50, 13);
        profile.SustainedSeconds = Nearest(profile.SustainedSeconds, new[] { 0.5, 1.0, 2.0, 3.0 }, 0.5);
    }

    public ApplicationSettings Clone()
    {
        var copy = (ApplicationSettings)MemberwiseClone();
        copy.Microphone = new MicrophonePreference
        {
            DeviceId = Microphone.DeviceId,
            DeviceName = Microphone.DeviceName,
        };
        copy.MicrophoneProfiles = new Dictionary<string, MicrophoneProfile>();
        foreach (KeyValuePair<string, MicrophoneProfile> kv in MicrophoneProfiles)
        {
            MicrophoneProfile p = kv.Value;
            copy.MicrophoneProfiles[kv.Key] = new MicrophoneProfile
            {
                DeviceName = p.DeviceName,
                InputGainDb = p.InputGainDb,
                UseAutoThreshold = p.UseAutoThreshold,
                ManualThresholdDbfs = p.ManualThresholdDbfs,
                AutoMarginDb = p.AutoMarginDb,
                SustainedSeconds = p.SustainedSeconds,
            };
        }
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
