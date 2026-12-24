using System.IO;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace SoundGuard.Audio;

/// <summary>
/// Offline neural voice activity detector (Silero VAD v5, embedded ONNX model).
/// Microphone audio is resampled to 16 kHz and classified in 32 ms frames. Only human
/// speech keeps the gate open, so fan/wind noise, notifications, clicks and other
/// non-speech sounds are treated as silence. The model is bundled with the app and
/// never downloads anything or stores audio.
/// </summary>
public sealed class VoiceActivityDetector : IDisposable
{
    private const int VadSampleRate = 16000;
    private const int FrameSamples = 512;          // 32 ms at 16 kHz
    private const int ContextSamples = 64;         // Silero v5 context carried between frames
    private const int StateFloats = 2 * 128;
    private const int InputSamples = ContextSamples + FrameSamples;
    private const float SpeechThreshold = 0.5f;
    private const int ConfirmFrames = 2;           // two speech frames (~64 ms) reject short blips
    private const int HangoverFrames = 10;         // ~320 ms keeps speech through short pauses
    private const string ModelResource = "SoundGuard.Assets.Models.silero_vad.onnx";

    private readonly object _sync = new();
    private readonly InferenceSession? _session;
    private readonly string _inputName = "input";
    private readonly string _stateInputName = "state";
    private readonly string _srInputName = "sr";
    private readonly string _outputName = "output";
    private readonly string _stateOutputName = "stateN";

    private readonly float[] _state = new float[StateFloats];
    private readonly float[] _context = new float[ContextSamples];
    private readonly float[] _frameInput = new float[InputSamples];
    private readonly long[] _sr = { VadSampleRate };
    private readonly List<float> _resampleBuffer = new(2048);
    private readonly List<float> _frameBuffer = new(FrameSamples * 2);

    private double _resamplePos;
    private int _consecutiveSpeech;
    private int _silenceFrames;
    private bool _isSpeech;
    private bool _disposed;

    public bool IsAvailable => _session != null;

    public VoiceActivityDetector()
    {
        try
        {
            using Stream? stream = typeof(VoiceActivityDetector).Assembly.GetManifestResourceStream(ModelResource);
            if (stream == null) return;
            using var model = new MemoryStream();
            stream.CopyTo(model);

            var options = new SessionOptions
            {
                IntraOpNumThreads = 1,
                InterOpNumThreads = 1,
                ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            };
            InferenceSession session = new(model.ToArray(), options);

            // Only accept the expected v5 model interface; otherwise stay disabled and pass audio through.
            bool valid = session.InputMetadata.ContainsKey(_inputName)
                && session.InputMetadata.ContainsKey(_stateInputName)
                && session.InputMetadata.ContainsKey(_srInputName)
                && session.OutputMetadata.ContainsKey(_outputName)
                && session.OutputMetadata.ContainsKey(_stateOutputName);
            if (valid)
            {
                _session = session;
            }
            else
            {
                session.Dispose();
            }
        }
        catch
        {
            _session = null;
        }
    }

    /// <summary>Clears the model state and resampler. Call when a capture stream (re)starts.</summary>
    public void Reset()
    {
        lock (_sync)
        {
            Array.Clear(_state);
            Array.Clear(_context);
            _resampleBuffer.Clear();
            _frameBuffer.Clear();
            _resamplePos = 0;
            _consecutiveSpeech = 0;
            _silenceFrames = 0;
            _isSpeech = false;
        }
    }

    /// <summary>
    /// Feeds mono PCM samples (raw, before gain) and returns whether human speech is active.
    /// If the model could not be loaded, every chunk passes so monitoring still works.
    /// </summary>
    public bool Process(ReadOnlySpan<float> samples, int sampleRate)
    {
        if (_session == null || sampleRate <= 0 || samples.Length == 0) return true;

        lock (_sync)
        {
            if (_disposed) return true;

            double step = sampleRate / (double)VadSampleRate;
            for (int i = 0; i < samples.Length; i++)
            {
                _resampleBuffer.Add(samples[i]);
            }

            // Streaming linear resampler from the capture rate to 16 kHz.
            int count = _resampleBuffer.Count;
            while ((int)_resamplePos + 1 < count)
            {
                int index = (int)_resamplePos;
                double frac = _resamplePos - index;
                float a = _resampleBuffer[index];
                float b = _resampleBuffer[index + 1];
                _frameBuffer.Add((float)(a + (b - a) * frac));
                _resamplePos += step;
            }
            int drop = (int)_resamplePos;
            if (drop > 0)
            {
                _resampleBuffer.RemoveRange(0, drop);
                _resamplePos -= drop;
            }

            while (_frameBuffer.Count >= FrameSamples)
            {
                Array.Copy(_context, 0, _frameInput, 0, ContextSamples);
                _frameBuffer.CopyTo(0, _frameInput, ContextSamples, FrameSamples);
                _frameBuffer.RemoveRange(0, FrameSamples);
                RunFrameLocked();
            }

            return _isSpeech;
        }
    }

    private void RunFrameLocked()
    {
        try
        {
            var inputTensor = new DenseTensor<float>(_frameInput, new[] { 1, InputSamples });
            var stateTensor = new DenseTensor<float>(_state, new[] { 2, 1, 128 });
            var srTensor = new DenseTensor<long>(_sr, Array.Empty<int>());

            var inputs = new[]
            {
                NamedOnnxValue.CreateFromTensor(_inputName, inputTensor),
                NamedOnnxValue.CreateFromTensor(_stateInputName, stateTensor),
                NamedOnnxValue.CreateFromTensor(_srInputName, srTensor),
            };
            using var results = _session!.Run(inputs, new[] { _outputName, _stateOutputName });

            float probability = 0f;
            foreach (float v in results[0].AsEnumerable<float>())
            {
                probability = v;
                break;
            }
            int index = 0;
            foreach (float v in results[1].AsEnumerable<float>())
            {
                if (index >= _state.Length) break;
                _state[index++] = v;
            }

            // Silero v5 expects the previous frame's last 64 samples prepended to the next frame.
            Array.Copy(_frameInput, InputSamples - ContextSamples, _context, 0, ContextSamples);

            if (probability >= SpeechThreshold)
            {
                _silenceFrames = 0;
                _consecutiveSpeech++;
                if (_consecutiveSpeech >= ConfirmFrames) _isSpeech = true;
            }
            else
            {
                _consecutiveSpeech = 0;
                if (_isSpeech)
                {
                    _silenceFrames++;
                    if (_silenceFrames > HangoverFrames) _isSpeech = false;
                }
            }
        }
        catch
        {
            // If inference fails, let the audio through rather than silently stopping alerts.
            _isSpeech = true;
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            try { _session?.Dispose(); } catch { }
        }
    }
}
