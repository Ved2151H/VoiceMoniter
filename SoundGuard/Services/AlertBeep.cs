using System.Runtime.InteropServices;
using System.Threading;

namespace SoundGuard.Services;

/// <summary>
/// Plays the alert beep with the selected sound and volume. The sound runs on a worker thread
/// and never blocks the UI thread or changes alert timers (duration, cooldown, counter).
/// </summary>
internal static class AlertBeep
{
    private const uint SndNoDefault = 0x0002;
    private const uint SndMemory = 0x0004;
    private const int SampleRate = 44100;
    private const double DurationSeconds = 0.5;
    private const double MaxAmplitude = 0.5;
    private const double AttackSeconds = 0.008;
    private const double ReleaseSeconds = 0.030;

    private static readonly object Sync = new();
    private static readonly Dictionary<(int Sound, int Volume), byte[]> Cache = new();

    /// <summary>Builds the WAV for the current sound and volume ahead of time so the alert does not wait for it.</summary>
    public static void Prepare(int soundIndex, int volumePercent)
    {
        int volume = Math.Clamp(volumePercent, 0, 100);
        if (volume == 0) return;
        int sound = Math.Clamp(soundIndex, 0, Models.ApplicationSettings.BeepSoundCount - 1);
        try { _ = GetWav(sound, volume); } catch { }
    }

    /// <summary>
    /// Starts the beep in the same call as the alert. The WAV is cached, PlaySound returns at once
    /// (asynchronous playback), and no worker thread is used, so sound and alert start together.
    /// </summary>
    public static void Play(int soundIndex, int volumePercent)
    {
        int volume = Math.Clamp(volumePercent, 0, 100);
        if (volume == 0) return;
        int sound = Math.Clamp(soundIndex, 0, Models.ApplicationSettings.BeepSoundCount - 1);

        GCHandle handle = default;
        try
        {
            byte[] wav = GetWav(sound, volume);
            handle = GCHandle.Alloc(wav, GCHandleType.Pinned);
            PlaySound(handle.AddrOfPinnedObject(), IntPtr.Zero, SndMemory | SndNoDefault);
            // Keep the buffer pinned until the 0.5 s sound has finished playing.
            _ = Task.Delay(800).ContinueWith(_ =>
            {
                try { if (handle.IsAllocated) handle.Free(); } catch { }
            });
        }
        catch
        {
            // Sound must never break an alert.
            if (handle.IsAllocated) handle.Free();
        }
    }

    private static byte[] GetWav(int sound, int volume)
    {
        var key = (sound, volume);
        lock (Sync)
        {
            if (Cache.TryGetValue(key, out byte[]? wav)) return wav;
            wav = CreateWav(sound, volume);
            if (Cache.Count >= 16) Cache.Clear();
            Cache[key] = wav;
            return wav;
        }
    }

    private static byte[] CreateWav(int soundIndex, int volumePercent)
    {
        double amplitude = MaxAmplitude * volumePercent / 100.0;
        int sampleCount = (int)(SampleRate * DurationSeconds);
        int dataBytes = sampleCount * 2;
        byte[] buffer = new byte[44 + dataBytes];

        WriteAscii(buffer, 0, "RIFF");
        WriteInt32(buffer, 4, 36 + dataBytes);
        WriteAscii(buffer, 8, "WAVE");
        WriteAscii(buffer, 12, "fmt ");
        WriteInt32(buffer, 16, 16);              // PCM chunk size
        WriteInt16(buffer, 20, 1);               // PCM format
        WriteInt16(buffer, 22, 1);               // mono
        WriteInt32(buffer, 24, SampleRate);
        WriteInt32(buffer, 28, SampleRate * 2);  // byte rate
        WriteInt16(buffer, 32, 2);               // block align
        WriteInt16(buffer, 34, 16);              // bits per sample
        WriteAscii(buffer, 36, "data");
        WriteInt32(buffer, 40, dataBytes);

        for (int i = 0; i < sampleCount; i++)
        {
            double t = (double)i / SampleRate;
            double sample = Render(soundIndex, t) * amplitude;
            short value = (short)Math.Round(Math.Clamp(sample, -1.0, 1.0) * short.MaxValue);
            buffer[44 + i * 2] = (byte)(value & 0xFF);
            buffer[44 + i * 2 + 1] = (byte)((value >> 8) & 0xFF);
        }
        return buffer;
    }

    private static double Render(int soundIndex, double t)
    {
        switch (soundIndex)
        {
            case 1: // Soft chime: 660 Hz with a slow decay
                if (t >= 0.5) return 0;
                return Sine(660.0, t) * Fade(t, 0, 0.5) * Math.Exp(-3.0 * t);
            case 2: // Double beep: two short beeps with a small gap
                if (t < 0.18) return Sine(880.0, t) * Fade(t, 0, 0.18);
                if (t >= 0.26 && t < 0.46) return Sine(880.0, t) * Fade(t, 0.26, 0.20);
                return 0;
            case 3: // Low tone: 440 Hz
                if (t >= 0.5) return 0;
                return Sine(440.0, t) * Fade(t, 0, 0.5);
            case 4: // High tone: 1175 Hz
                if (t >= 0.5) return 0;
                return Sine(1175.0, t) * Fade(t, 0, 0.5);
            default: // Classic beep: 880 Hz
                if (t >= 0.5) return 0;
                return Sine(880.0, t) * Fade(t, 0, 0.5);
        }
    }

    private static double Sine(double frequency, double t) => Math.Sin(2.0 * Math.PI * frequency * t);

    /// <summary>Linear fade in/out inside [start, start + duration] so the tone does not click.</summary>
    private static double Fade(double t, double start, double duration)
    {
        double x = t - start;
        if (x < 0 || x >= duration) return 0;
        double env = 1.0;
        if (x < AttackSeconds) env = x / AttackSeconds;
        double fromEnd = duration - x;
        if (fromEnd < ReleaseSeconds) env = Math.Min(env, fromEnd / ReleaseSeconds);
        return env;
    }

    private static void WriteAscii(byte[] buffer, int offset, string text)
    {
        for (int i = 0; i < text.Length; i++) buffer[offset + i] = (byte)text[i];
    }

    private static void WriteInt32(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)(value & 0xFF);
        buffer[offset + 1] = (byte)((value >> 8) & 0xFF);
        buffer[offset + 2] = (byte)((value >> 16) & 0xFF);
        buffer[offset + 3] = (byte)((value >> 24) & 0xFF);
    }

    private static void WriteInt16(byte[] buffer, int offset, short value)
    {
        buffer[offset] = (byte)(value & 0xFF);
        buffer[offset + 1] = (byte)((value >> 8) & 0xFF);
    }

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlaySound(IntPtr pszSound, IntPtr hmod, uint fdwSound);
}
