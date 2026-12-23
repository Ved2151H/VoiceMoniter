using System.Runtime.InteropServices;
using System.Threading;

namespace SoundGuard.Services;

/// <summary>
/// Plays a short 0.5 s beep when an alert appears. The sound runs on a worker thread and
/// never blocks the UI thread or changes alert timers (duration, cooldown, counter).
/// </summary>
internal static class AlertBeep
{
    private const uint SndNoDefault = 0x0002;
    private const uint SndMemory = 0x0004;
    private const int SampleRate = 44100;
    private const double DurationSeconds = 0.5;
    private const double FrequencyHz = 880.0;
    private const double Amplitude = 0.35;

    private static readonly Lazy<byte[]> Wav = new(CreateWav, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Starts the beep asynchronously. Safe to call on the UI thread; never throws.</summary>
    public static void Play()
    {
        byte[] wav;
        try
        {
            wav = Wav.Value;
        }
        catch
        {
            return;
        }

        _ = Task.Run(() =>
        {
            GCHandle handle = default;
            try
            {
                handle = GCHandle.Alloc(wav, GCHandleType.Pinned);
                PlaySound(handle.AddrOfPinnedObject(), IntPtr.Zero, SndMemory | SndNoDefault);
            }
            catch
            {
                // Sound must never break an alert.
            }
            finally
            {
                if (handle.IsAllocated) handle.Free();
            }
        });
    }

    private static byte[] CreateWav()
    {
        int sampleCount = (int)(SampleRate * DurationSeconds);
        int dataBytes = sampleCount * 2;
        byte[] buffer = new byte[44 + dataBytes];

        WriteAscii(buffer, 0, "RIFF");
        WriteInt32(buffer, 4, 36 + dataBytes);
        WriteAscii(buffer, 8, "WAVE");
        WriteAscii(buffer, 12, "fmt ");
        WriteInt32(buffer, 16, 16);          // PCM chunk size
        WriteInt16(buffer, 20, 1);           // PCM format
        WriteInt16(buffer, 22, 1);           // mono
        WriteInt32(buffer, 24, SampleRate);
        WriteInt32(buffer, 28, SampleRate * 2); // byte rate
        WriteInt16(buffer, 32, 2);           // block align
        WriteInt16(buffer, 34, 16);          // bits per sample
        WriteAscii(buffer, 36, "data");
        WriteInt32(buffer, 40, dataBytes);

        const double attackSeconds = 0.008;
        const double releaseSeconds = 0.030;
        double attack = SampleRate * attackSeconds;
        double release = SampleRate * releaseSeconds;

        for (int i = 0; i < sampleCount; i++)
        {
            double envelope = 1.0;
            if (i < attack) envelope = i / attack;
            int fromEnd = sampleCount - i;
            if (fromEnd < release) envelope = Math.Min(envelope, fromEnd / release);

            double sample = Math.Sin(2.0 * Math.PI * FrequencyHz * i / SampleRate) * Amplitude * envelope;
            short value = (short)Math.Round(Math.Clamp(sample, -1.0, 1.0) * short.MaxValue);
            buffer[44 + i * 2] = (byte)(value & 0xFF);
            buffer[44 + i * 2 + 1] = (byte)((value >> 8) & 0xFF);
        }
        return buffer;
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
