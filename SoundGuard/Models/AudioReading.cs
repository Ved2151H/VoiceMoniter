namespace SoundGuard.Models;

/// <summary>One processed capture chunk. Raw samples are discarded after this is built.</summary>
public readonly record struct AudioChunk(
    double Power,        // mean square of the mono mix, gain applied, samples clamped to [-1, 1]
    float Peak,          // max |sample| of the mono mix, gain applied
    int Frames,
    int SampleRate,
    DateTime LocalTime,
    bool IsVoice = true); // true when the voice recognizer heard human speech in this chunk

/// <summary>One finalized one-second bucket. Held in memory and rolled up to minutes and hours.
/// Power is the mean square for the second; MaxDbfs / MinDbfs are the loudest and quietest live levels in it.</summary>
public readonly record struct SecondBucket(DateTime StartLocal, double Power, double Seconds, double MaxDbfs = -100, double MinDbfs = -100);

/// <summary>One finalized one-minute bucket for the 6h / 24h chart and SQLite.</summary>
public readonly record struct MinuteBucket(DateTime StartLocal, double Power, double Seconds);

/// <summary>One point of chart data. A null value means "not monitoring in this bucket".</summary>
public readonly record struct ChartPoint(DateTime Time, double? Dbfs);
