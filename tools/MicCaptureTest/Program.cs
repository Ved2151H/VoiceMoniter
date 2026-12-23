using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MicCaptureTest;

/// <summary>
/// Stage 0 microphone test tool. Uses NAudio.Wasapi in WASAPI shared mode only.
/// Tests device listing, shared-mode capture, level changes, CPU/memory and reconnection.
/// </summary>
internal static class Program
{
    private const int AudclntEDeviceInvalidated = unchecked((int)0x88890004);
    private const int AudclntEUnsupportedFormat = unchecked((int)0x88890008);
    private const int AudclntEDeviceInUse = unchecked((int)0x8889000A);
    private const int AudclntEExclusiveModeNotAllowed = unchecked((int)0x8889000E);

    private static readonly object Sync = new();
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly Process Self = Process.GetCurrentProcess();

    private static MMDeviceEnumerator? _enumerator;
    private static MMDeviceNotificationClient? _notifications;
    private static WasapiCapture? _capture;
    private static WaveFormat? _format;
    private static string? _deviceId;          // null = system default
    private static string _deviceName = "—";
    private static bool _shouldCapture;
    private static bool _autoRetry = true;
    private static bool _quiet;
    private static string _status = "Stopped";
    private static string? _lastError;
    private static Timer? _retryTimer;

    // Accumulators for the print window (protected by Sync).
    private static double _accSumSquares;
    private static long _accFrames;
    private static float _accPeak;
    private static int _accChunks;
    private static double _accChunkMs;
    private static double _lastRmsDb = -100;
    private static double _lastPeakDb = -100;
    private static TimeSpan _lastCpuTime;
    private static DateTime _lastCpuAt = DateTime.UtcNow;

    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        _enumerator = new MMDeviceEnumerator();
        _notifications = _enumerator.CreateNotificationClient(false);
        _notifications.DeviceAdded += (_, e) => Log($"device added: {e.DeviceId}");
        _notifications.DeviceRemoved += (_, e) => Log($"device removed: {e.DeviceId}");
        _notifications.DeviceStateChanged += (_, e) => Log($"device state: {e.DeviceId} -> {e.NewState}");
        _notifications.DefaultDeviceChanged += (_, e) => Log($"default {e.Flow} device changed: {e.DeviceId}");

        int exitCode = 0;
        try
        {
            if (args.Length == 0)
            {
                return InteractiveLoop();
            }

            string mode = args[0].ToLowerInvariant();
            if (mode is "--help" or "-h" or "/?")
            {
                PrintHelp();
                return 0;
            }
            if (mode == "--list")
            {
                ListDevices();
                return 0;
            }
            if (mode == "--capture")
            {
                int index = -1;
                double seconds = 5;
                _autoRetry = true;
                _quiet = false;
                for (int i = 1; i < args.Length; i++)
                {
                    switch (args[i])
                    {
                        case "--seconds" when i + 1 < args.Length:
                            seconds = double.Parse(args[++i], CultureInfo.InvariantCulture);
                            break;
                        case "--no-retry":
                            _autoRetry = false;
                            break;
                        case "--quiet":
                            _quiet = true;
                            break;
                        default:
                            if (int.TryParse(args[i], out int parsed)) index = parsed;
                            break;
                    }
                }

                var devices = GetDevices();
                if (index >= 0 && index < devices.Count)
                {
                    _deviceId = devices[index].Id;
                }
                else if (index >= 0)
                {
                    Console.Error.WriteLine($"Device index {index} is out of range.");
                    return 1;
                }

                _shouldCapture = true;
                StartCapture();

                using var printer = new Timer(_ => PrintTick(), null, 250, 250);
                Thread.Sleep(TimeSpan.FromSeconds(seconds));
                _shouldCapture = false;
                StopCapture();
                lock (Sync)
                {
                    _retryTimer?.Dispose();
                    _retryTimer = null;
                }
            }
            else
            {
                PrintHelp();
                exitCode = 1;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("fatal: " + ex.Message);
            exitCode = 1;
        }
        finally
        {
            _shouldCapture = false;
            StopCapture();
            try { _notifications?.Dispose(); } catch { }
            try { _enumerator?.Dispose(); } catch { }
        }
        return exitCode;
    }

    private static int InteractiveLoop()
    {
        ListDevices();
        Console.WriteLine();
        Console.WriteLine("Commands: L = list devices, S <index> = select device (no index = system default), R = restart, Q = quit");

        _shouldCapture = true;
        StartCapture();

        while (true)
        {
            Console.Write("> ");
            string? line = Console.ReadLine();
            if (line == null) break;
            line = line.Trim();
            if (line.Length == 0) continue;
            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string cmd = parts[0].ToUpperInvariant();
            if (cmd == "Q") break;
            if (cmd == "L")
            {
                ListDevices();
                continue;
            }
            _shouldCapture = false;
            StopCapture();
            if (cmd == "S")
            {
                var devices = GetDevices();
                if (parts.Length > 1 && int.TryParse(parts[1], out int idx) && idx >= 0 && idx < devices.Count)
                {
                    _deviceId = devices[idx].Id;
                }
                else
                {
                    _deviceId = null;
                }
            }
            _shouldCapture = true;
            StartCapture();
        }

        _shouldCapture = false;
        StopCapture();
        return 0;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("MicCaptureTest — WASAPI shared-mode microphone test tool");
        Console.WriteLine("  MicCaptureTest.exe                     interactive mode");
        Console.WriteLine("  MicCaptureTest.exe --list              list active capture devices");
        Console.WriteLine("  MicCaptureTest.exe --capture [idx] [--seconds N] [--no-retry] [--quiet]");
        Console.WriteLine("      idx omitted or -1 = system default capture device");
    }

    private static List<(string Id, string Name, bool IsDefault)> GetDevices()
    {
        var result = new List<(string, string, bool)>();
        string? defaultId = null;
        try
        {
            if (_enumerator!.TryGetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications, out var def) && def != null)
            {
                defaultId = def.ID;
                def.Dispose();
            }
        }
        catch { }

        var col = _enumerator!.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
        for (int i = 0; i < col.Count; i++)
        {
            var d = col[i];
            try
            {
                result.Add((d.ID, d.FriendlyName, d.ID == defaultId));
            }
            finally
            {
                d.Dispose();
            }
        }
        return result;
    }

    private static void ListDevices()
    {
        var devices = GetDevices();
        Console.WriteLine($"{devices.Count} active capture device(s):");
        for (int i = 0; i < devices.Count; i++)
        {
            var d = devices[i];
            Console.WriteLine($"  [{i}] {d.Name}{(d.IsDefault ? "  (default communications)" : "")}");
            Console.WriteLine($"       id: {d.Id}");
        }
    }

    private static void StartCapture()
    {
        lock (Sync)
        {
            if (_capture != null) return;
        }

        WasapiCapture? capture = null;
        try
        {
            MMDevice? device = null;
            if (_deviceId != null)
            {
                device = _enumerator!.GetDevice(_deviceId);
                if (device.State != DeviceState.Active)
                {
                    device.Dispose();
                    throw new InvalidOperationException($"Device is not active (state: {device.State}).");
                }
            }
            else
            {
                bool found = _enumerator!.TryGetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications, out device)
                             || _enumerator.TryGetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia, out device);
                if (!found || device == null)
                {
                    throw new InvalidOperationException("No default capture device found.");
                }
            }

            string name = device.FriendlyName;
            // NAudio 3.x: WasapiCapture lives in NAudio.CoreAudioApi.
            // The 20 ms buffer keeps chunks in the 20-50 ms target range.
            capture = new WasapiCapture(device, false, 20)
            {
                ShareMode = AudioClientShareMode.Shared, // WASAPI shared mode only. Never exclusive.
            };
            capture.DataAvailable += OnDataAvailable;
            capture.RecordingStopped += OnRecordingStopped;

            WaveFormat fmt = capture.WaveFormat;
            lock (Sync)
            {
                _format = fmt;
                _deviceName = name;
                _lastError = null;
                _status = "Starting";
            }

            // Give the device to the capture stream. WasapiCapture disposes the device it was given.
            device = null;

            capture.StartRecording();

            lock (Sync)
            {
                _capture = capture;
                _status = "Capturing (shared)";
            }
            Log($"capturing '{name}' | format: {fmt} | chunk buffer 20 ms");
        }
        catch (Exception ex)
        {
            capture?.Dispose();
            string msg = DescribeError(ex);
            lock (Sync)
            {
                _lastError = msg;
                _status = "Error";
            }
            Log("start failed: " + msg);
            ScheduleRetry();
        }
    }

    private static void StopCapture()
    {
        WasapiCapture? capture;
        lock (Sync)
        {
            capture = _capture;
            _capture = null;
        }
        if (capture == null) return;
        try
        {
            capture.DataAvailable -= OnDataAvailable;
            capture.RecordingStopped -= OnRecordingStopped;
            capture.StopRecording();
            capture.Dispose();
        }
        catch (Exception ex)
        {
            Log("stop: " + DescribeError(ex));
        }
        lock (Sync)
        {
            _status = "Stopped";
        }
    }

    private static void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        WasapiCapture? capture;
        lock (Sync)
        {
            capture = _capture;
            if (!ReferenceEquals(sender, _capture))
            {
                return;
            }
            _capture = null;
        }

        try
        {
            if (capture != null)
            {
                capture.DataAvailable -= OnDataAvailable;
                capture.RecordingStopped -= OnRecordingStopped;
                capture.Dispose();
            }
        }
        catch { }

        if (e.Exception != null)
        {
            string msg = DescribeError(e.Exception);
            lock (Sync)
            {
                _lastError = msg;
                _status = "Error";
            }
            Log("recording stopped: " + msg);
        }
        else
        {
            lock (Sync)
            {
                _status = "Stopped";
            }
        }

        if (_shouldCapture && _autoRetry)
        {
            ScheduleRetry();
        }
    }

    private static void ScheduleRetry()
    {
        lock (Sync)
        {
            if (_retryTimer != null || !_shouldCapture || !_autoRetry) return;
            _status = "Retrying in 2 s";
            _retryTimer = new Timer(_ =>
            {
                lock (Sync)
                {
                    _retryTimer?.Dispose();
                    _retryTimer = null;
                }
                if (_shouldCapture) StartCapture();
            }, null, 2000, Timeout.Infinite);
        }
        Log("will retry in 2 s");
    }

    private static string DescribeError(Exception ex)
    {
        if (ex is COMException com)
        {
            return com.HResult switch
            {
                AudclntEDeviceInvalidated => $"device invalidated (0x{com.HResult:X8})",
                AudclntEDeviceInUse => $"device in exclusive use by another application (0x{com.HResult:X8})",
                AudclntEExclusiveModeNotAllowed => $"exclusive mode not allowed (0x{com.HResult:X8})",
                AudclntEUnsupportedFormat => $"format not supported (0x{com.HResult:X8})",
                _ => $"{com.Message} (0x{com.HResult:X8})",
            };
        }
        return ex.Message;
    }

    private static void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        WaveFormat? fmt;
        lock (Sync) fmt = _format;
        if (fmt == null) return;

        ReadOnlySpan<byte> buffer = e.BufferSpan[..e.BytesRecorded];
        int channels = Math.Max(1, fmt.Channels);
        int bits = fmt.BitsPerSample;
        bool isFloat = fmt.Encoding == WaveFormatEncoding.IeeeFloat
                       || (fmt.Encoding == WaveFormatEncoding.Extensible && bits == 32);
        if (fmt.Encoding == WaveFormatEncoding.Extensible && bits == 32)
        {
            // The WASAPI mix format is 32-bit float. PCM32 from WASAPI shared mode is not expected.
            isFloat = true;
        }

        int bytesPerSample = bits / 8;
        if (bytesPerSample <= 0 || channels <= 0) return;
        int frameBytes = bytesPerSample * channels;
        int frames = buffer.Length / frameBytes;
        if (frames <= 0) return;

        double sumSquares = 0;
        float peak = 0;
        int offset = 0;
        for (int f = 0; f < frames; f++)
        {
            float mono = 0;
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
                else if (bits == 32)
                {
                    s = MemoryMarshal.Read<int>(buffer.Slice(offset, 4)) / 2147483648f;
                }
                else
                {
                    return; // unsupported format
                }
                offset += bytesPerSample;
                mono += s;
            }
            mono /= channels;
            if (float.IsNaN(mono) || float.IsInfinity(mono)) mono = 0;
            float abs = Math.Abs(mono);
            if (abs > peak) peak = abs;
            sumSquares += mono * (double)mono;
        }

        double chunkMs = frames * 1000.0 / Math.Max(1, fmt.SampleRate);
        lock (Sync)
        {
            if (!ReferenceEquals(sender, _capture)) return;
            _accSumSquares += sumSquares;
            _accFrames += frames;
            if (peak > _accPeak) _accPeak = peak;
            _accChunks++;
            _accChunkMs += chunkMs;
        }
    }

    private static string Dbfs(double amplitude) => (20 * Math.Log10(Math.Max(amplitude, 1e-5))).ToString("0.0", CultureInfo.InvariantCulture);

    private static void PrintTick()
    {
        double sumSquares, frames, chunkMs, rmsDb = 0, peakDb = 0;
        float peak;
        int chunks;
        string status, device; string? error;
        lock (Sync)
        {
            sumSquares = _accSumSquares; frames = _accFrames; chunks = _accChunks; chunkMs = _accChunkMs; peak = _accPeak;
            _accSumSquares = 0; _accFrames = 0; _accPeak = 0; _accChunks = 0; _accChunkMs = 0;
            status = _status; device = _deviceName; error = _lastError;
            if (frames > 0)
            {
                rmsDb = 10 * Math.Log10(Math.Max(sumSquares / frames, 1e-10));
                peakDb = 20 * Math.Log10(Math.Max(peak, 1e-5));
                _lastRmsDb = rmsDb; _lastPeakDb = peakDb;
            }
        }
        if (_quiet) return;
        string line = frames > 0
            ? $"{Clock.Elapsed.TotalSeconds,7:0.00}s | rms {rmsDb,6:0.0} dBFS | peak {peakDb,6:0.0} dBFS | chunk {chunkMs / Math.Max(1, chunks),5:0.0} ms | {chunks * 1000.0 / 250:0} chunks/s | {status}"
            : $"{Clock.Elapsed.TotalSeconds,7:0.00}s | rms    — dBFS | peak    — dBFS | {status}";
        if (error != null && status != "Capturing (shared)") line += $" | {error}";
        Console.WriteLine(line);

        double elapsed = (DateTime.UtcNow - _lastCpuAt).TotalSeconds;
        if (elapsed >= 5)
        {
            Self.Refresh();
            TimeSpan cpu = Self.TotalProcessorTime;
            double cpuCore = (cpu - _lastCpuTime).TotalSeconds / elapsed * 100.0;
            double cpuAll = cpuCore / Environment.ProcessorCount;
            _lastCpuTime = cpu; _lastCpuAt = DateTime.UtcNow;
            Console.WriteLine($"         cpu {cpuCore:0.00}% of one core ({cpuAll:0.00}% total) | working set {Self.WorkingSet64 / 1048576.0:0.0} MB | device: {device}");
        }
    }

    private static void Log(string message)
    {
        if (_quiet) return;
        Console.WriteLine($"[{Clock.Elapsed.TotalSeconds,7:0.00}s] {message}");
    }
}
