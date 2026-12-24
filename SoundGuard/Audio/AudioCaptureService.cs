using System.Buffers;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using SoundGuard.Models;

namespace SoundGuard.Audio;

/// <summary>
/// Wraps WasapiCapture in WASAPI shared mode. Converts each callback buffer to a mono
/// mix, computes mean-square power and peak, then discards the samples. No audio is stored.
/// </summary>
public sealed class AudioCaptureService : IDisposable
{
    private readonly object _sync = new();
    private readonly VoiceActivityDetector _voiceDetector = new();
    private WasapiCapture? _capture;
    private WaveFormat? _format;
    private volatile float _gain = 1f;
    private bool _disposed;

    /// <summary>Raised on the WASAPI capture thread for every chunk.</summary>
    public event Action<AudioChunk>? ChunkReady;

    /// <summary>Raised on the WASAPI capture thread when capture stops (exception on failure, null otherwise).</summary>
    public event Action<Exception?>? Stopped;

    public bool IsCapturing
    {
        get { lock (_sync) return _capture != null; }
    }

    public string FormatText { get; private set; } = "";

    public void SetGainDb(double gainDb)
    {
        double clamped = Math.Clamp(gainDb, -20, 20);
        _gain = (float)Math.Pow(10.0, clamped / 20.0);
    }

    /// <summary>
    /// Starts shared-mode capture on the device. Throws on failure (the caller classifies the error).
    /// The capture takes ownership of the device object.
    /// </summary>
    public void Start(MMDevice device, int bufferMilliseconds = 20)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(AudioCaptureService));
        Stop();
        _voiceDetector.Reset();

        // NAudio 3.x: WasapiCapture is in NAudio.CoreAudioApi.
        // ShareMode.Shared is always set. Exclusive mode is never requested.
        var capture = new WasapiCapture(device, false, bufferMilliseconds)
        {
            ShareMode = AudioClientShareMode.Shared,
        };
        WaveFormat format = capture.WaveFormat;

        capture.DataAvailable += OnDataAvailable;
        capture.RecordingStopped += OnRecordingStopped;

        lock (_sync)
        {
            _capture = capture;
            _format = format;
        }
        FormatText = format.ToString();

        try
        {
            capture.StartRecording();
        }
        catch
        {
            lock (_sync)
            {
                if (ReferenceEquals(_capture, capture))
                {
                    _capture = null;
                    _format = null;
                }
            }
            capture.DataAvailable -= OnDataAvailable;
            capture.RecordingStopped -= OnRecordingStopped;
            try { capture.Dispose(); } catch { }
            throw;
        }
    }

    /// <summary>Stops and releases the capture stream and the microphone.</summary>
    public void Stop()
    {
        WasapiCapture? capture;
        lock (_sync)
        {
            capture = _capture;
            _capture = null;
            _format = null;
        }
        if (capture == null) return;

        capture.DataAvailable -= OnDataAvailable;
        capture.RecordingStopped -= OnRecordingStopped;
        try { capture.StopRecording(); } catch { }
        try { capture.Dispose(); } catch { }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        WasapiCapture? capture;
        lock (_sync)
        {
            capture = _capture;
            if (!ReferenceEquals(sender, capture)) return;
            _capture = null;
            _format = null;
        }

        if (capture != null)
        {
            capture.DataAvailable -= OnDataAvailable;
            capture.RecordingStopped -= OnRecordingStopped;
            try { capture.Dispose(); } catch { }
        }

        Stopped?.Invoke(e.Exception);
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        WaveFormat? format;
        lock (_sync)
        {
            if (!ReferenceEquals(sender, _capture)) return;
            format = _format;
        }
        if (format == null) return;

        int bytesRecorded = e.BytesRecorded;
        if (bytesRecorded <= 0) return;
        ReadOnlySpan<byte> buffer = e.BufferSpan[..bytesRecorded];

        int channels = format.Channels;
        int bits = format.BitsPerSample;
        if (channels <= 0) return;

        bool isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat
                       || (format.Encoding == WaveFormatEncoding.Extensible && bits == 32);
        int bytesPerSample = bits / 8;
        if (bytesPerSample <= 0) return;
        if (!isFloat && bits != 16 && bits != 24 && bits != 32) return;

        int frameBytes = bytesPerSample * channels;
        int frames = buffer.Length / frameBytes;
        if (frames <= 0) return;

        float gain = _gain;
        double sumSquares = 0;
        float peak = 0;
        int offset = 0;
        float[] raw = ArrayPool<float>.Shared.Rent(frames);
        AudioChunk chunk;
        try
        {
            for (int f = 0; f < frames; f++)
            {
                float mono = 0f;
                for (int c = 0; c < channels; c++)
                {
                    float s;
                    if (isFloat)
                    {
                        s = MemoryMarshal.Read<float>(buffer.Slice(offset, 4));
                    }
                    else if (bits == 16)
                    {
                        s = MemoryMarshal.Read<short>(buffer.Slice(offset, 2)) / 32768f;
                    }
                    else if (bits == 24)
                    {
                        int v = buffer[offset] | (buffer[offset + 1] << 8) | ((sbyte)buffer[offset + 2] << 16);
                        s = v / 8388608f;
                    }
                    else
                    {
                        s = MemoryMarshal.Read<int>(buffer.Slice(offset, 4)) / 2147483648f;
                    }
                    offset += bytesPerSample;
                    mono += s;
                }
                mono /= channels;
                if (float.IsNaN(mono) || float.IsInfinity(mono)) mono = 0f;
                raw[f] = mono;

                float output = mono * gain;
                if (output > 1f) output = 1f;
                else if (output < -1f) output = -1f;

                float abs = Math.Abs(output);
                if (abs > peak) peak = abs;
                sumSquares += output * (double)output;
            }

            // The voice recognizer listens to the raw microphone mix (before gain) so sensitivity
            // changes never hide or invent speech. Non-speech sounds are dropped further down.
            bool isVoice = _voiceDetector.Process(raw.AsSpan(0, frames), format.SampleRate);

            // A chunk that finished after stop/switch must not leak into the next stream.
            lock (_sync)
            {
                if (!ReferenceEquals(sender, _capture)) return;
            }

            chunk = new AudioChunk(
                Power: sumSquares / frames,
                Peak: peak,
                Frames: frames,
                SampleRate: format.SampleRate,
                LocalTime: DateTime.Now,
                IsVoice: isVoice);
        }
        finally
        {
            ArrayPool<float>.Shared.Return(raw);
        }

        ChunkReady?.Invoke(chunk);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _voiceDetector.Dispose();
    }
}
