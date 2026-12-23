using SoundGuard.Data;
using SoundGuard.Models;

namespace SoundGuard.Services;

/// <summary>
/// In-memory rolling history for the chart plus batched SQLite writes.
/// One-second buckets feed the 1h chart; one-minute buckets feed 6h / 24h and SQLite.
/// </summary>
public sealed class HistoryService : IDisposable
{
    private readonly DatabaseService _db;
    private readonly object _queueSync = new();
    private readonly List<SecondBucket> _seconds = new();      // last hour
    private readonly List<MinuteBucket> _minutes = new();      // last 25 hours (prefilled from SQLite)
    private readonly List<MinuteBucket> _pendingMinutes = new();
    private readonly List<AlertRecord> _pendingAlerts = new();
    private readonly SemaphoreSlim _flushGate = new(1, 1);

    private DateTime _minuteStartLocal;
    private double _minutePowerDt;
    private double _minuteSeconds;
    private Task _lastFlush = Task.CompletedTask;
    private bool _disposed;

    public HistoryService(DatabaseService db)
    {
        _db = db;
    }

    /// <summary>Prefill the 24h chart data from SQLite so the chart survives restarts.</summary>
    public void Initialize(DateTime nowLocal)
    {
        try
        {
            foreach (MinuteBucket m in _db.LoadMinuteBuckets(nowLocal.AddHours(-25)))
            {
                _minutes.Add(m);
            }
        }
        catch { }
    }

    public DailySummary? GetTodayRow() =>
        _db.LoadDay(DateOnly.FromDateTime(DateTime.Now).ToString("yyyy-MM-dd"));

    public DateTime? GetLastAlertTime()
    {
        List<AlertRecord> recent = _db.LoadRecentAlerts(1);
        return recent.Count > 0 ? recent[0].TimestampLocal : null;
    }

    public List<DailySummary> LoadDailySummaries(int days) => _db.LoadDailySummaries(days);

    public List<AlertRecord> LoadRecentAlerts(int count) => _db.LoadRecentAlerts(count);

    /// <summary>Add finalized one-second buckets (called on the UI thread).</summary>
    public void AddSeconds(IReadOnlyList<SecondBucket> buckets)
    {
        if (buckets.Count == 0) return;

        DateTime newest = buckets[^1].StartLocal;
        DateTime cutoff1h = newest - TimeSpan.FromSeconds(3600);

        foreach (SecondBucket b in buckets)
        {
            _seconds.Add(b);

            DateTime minuteStart = new(b.StartLocal.Year, b.StartLocal.Month, b.StartLocal.Day,
                b.StartLocal.Hour, b.StartLocal.Minute, 0, b.StartLocal.Kind);
            if (_minuteStartLocal == default)
            {
                _minuteStartLocal = minuteStart;
            }
            else if (minuteStart != _minuteStartLocal)
            {
                FinalizeMinuteLocked();
                _minuteStartLocal = minuteStart;
            }

            _minutePowerDt += b.Power * b.Seconds;
            _minuteSeconds += b.Seconds;
        }

        int remove = 0;
        while (remove < _seconds.Count && _seconds[remove].StartLocal < cutoff1h) remove++;
        if (remove > 200) _seconds.RemoveRange(0, remove);
    }

    private void FinalizeMinuteLocked()
    {
        if (_minuteSeconds <= 0) return;
        var minute = new MinuteBucket(_minuteStartLocal, _minutePowerDt / _minuteSeconds, _minuteSeconds);
        _minutes.Add(minute);
        lock (_queueSync)
        {
            _pendingMinutes.Add(minute);
        }
        _minutePowerDt = 0;
        _minuteSeconds = 0;

        DateTime cutoff = minute.StartLocal - TimeSpan.FromHours(25);
        int remove = 0;
        while (remove < _minutes.Count && _minutes[remove].StartLocal < cutoff) remove++;
        if (remove > 100) _minutes.RemoveRange(0, remove);
    }

    public void AddAlert(AlertRecord alert)
    {
        lock (_queueSync)
        {
            _pendingAlerts.Add(alert);
        }
    }

    /// <summary>
    /// Chart data for 1h (5 s buckets), 6h (1 min buckets) or 24h (5 min buckets).
    /// Null entries mark periods with no monitoring. Called on the UI thread.
    /// </summary>
    public IReadOnlyList<ChartPoint?> GetChartPoints(int rangeHours, DateTime nowLocal)
    {
        int bucketSeconds;
        int count;
        switch (rangeHours)
        {
            case 6:
                bucketSeconds = 60;
                count = 360;
                break;
            case 24:
                bucketSeconds = 300;
                count = 288;
                break;
            default:
                bucketSeconds = 5;
                count = 720;
                break;
        }

        double totalSeconds = bucketSeconds * (double)count;
        DateTime start = nowLocal.AddSeconds(-totalSeconds);
        var sum = new double[count];
        var seconds = new double[count];

        if (rangeHours <= 1)
        {
            foreach (SecondBucket b in _seconds)
            {
                AddToBucket(b.StartLocal, b.Power, b.Seconds, start, totalSeconds, bucketSeconds, count, sum, seconds);
            }
        }
        else
        {
            foreach (MinuteBucket m in _minutes)
            {
                AddToBucket(m.StartLocal, m.Power, m.Seconds, start, totalSeconds, bucketSeconds, count, sum, seconds);
            }
        }

        var points = new ChartPoint?[count];
        for (int i = 0; i < count; i++)
        {
            points[i] = seconds[i] > 0
                ? new ChartPoint(start.AddSeconds(i * bucketSeconds), Audio.VolumeAnalyzer.PowerToDbfs(sum[i] / seconds[i]))
                : null;
        }
        return points;
    }

    private static void AddToBucket(DateTime time, double power, double sampleSeconds, DateTime start,
        double totalSeconds, int bucketSeconds, int count, double[] sum, double[] seconds)
    {
        double offset = (time - start).TotalSeconds;
        if (offset < 0 || offset >= totalSeconds) return;
        int index = (int)(offset / bucketSeconds);
        if (index < 0) index = 0;
        if (index >= count) index = count - 1;
        sum[index] += power * sampleSeconds;
        seconds[index] += sampleSeconds;
    }

    /// <summary>Queue a batched write to SQLite on a background thread. Never blocks the UI.</summary>
    public void FlushAsync(DailySummary? daily)
    {
        if (_disposed) return;

        List<MinuteBucket> minutes;
        List<AlertRecord> alerts;
        lock (_queueSync)
        {
            minutes = new List<MinuteBucket>(_pendingMinutes);
            _pendingMinutes.Clear();
            alerts = new List<AlertRecord>(_pendingAlerts);
            _pendingAlerts.Clear();
        }

        DailySummary? dailyCopy = null;
        if (daily != null)
        {
            dailyCopy = new DailySummary
            {
                Day = daily.Day,
                MonitoredSeconds = daily.MonitoredSeconds,
                AboveLimitSeconds = daily.AboveLimitSeconds,
                AvgPower = daily.AvgPower,
                AvgDbfs = daily.AvgDbfs,
                MaxDbfs = daily.MaxDbfs,
                MinDbfs = daily.MinDbfs,
                AlertCount = daily.AlertCount,
                UpdatedUtc = daily.UpdatedUtc,
            };
        }

        if (dailyCopy == null && minutes.Count == 0 && alerts.Count == 0) return;

        DateTime utcNow = DateTime.UtcNow;
        _lastFlush = FlushCoreAsync(dailyCopy, minutes, alerts, utcNow);
    }

    private async Task FlushCoreAsync(DailySummary? daily, List<MinuteBucket> minutes, List<AlertRecord> alerts, DateTime utcNow)
    {
        await _flushGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await Task.Run(() => _db.FlushBatch(daily, minutes, alerts, utcNow)).ConfigureAwait(false);
        }
        catch { }
        finally
        {
            _flushGate.Release();
        }
    }

    /// <summary>Final flush for pause and shutdown. Waits up to the timeout for SQLite.</summary>
    public void FlushAndWait(DailySummary? daily, int timeoutMilliseconds = 2000)
    {
        FlushAsync(daily);
        try
        {
            _lastFlush.Wait(timeoutMilliseconds);
        }
        catch { }
    }

    public void Dispose()
    {
        _disposed = true;
        try { _flushGate.Dispose(); } catch { }
    }
}
