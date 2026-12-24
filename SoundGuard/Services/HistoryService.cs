using System.Globalization;
using SoundGuard.Audio;
using SoundGuard.Data;
using SoundGuard.Models;

namespace SoundGuard.Services;

/// <summary>
/// In-memory rolling history for the chart, hourly statistics for the History page
/// and batched SQLite writes. One-second buckets feed the 1h chart and the hourly rows;
/// one-minute buckets feed 6h / 24h and SQLite.
/// </summary>
public sealed class HistoryService : IDisposable
{
    private sealed class HourEntry
    {
        public DateTime Hour;
        public double PowerDt;
        public double Seconds;
        public double? MaxDbfs;
        public double? MinDbfs;
        public int Alerts;
    }

    private readonly DatabaseService _db;
    private readonly object _queueSync = new();
    private readonly List<SecondBucket> _seconds = new();      // last hour
    private readonly List<MinuteBucket> _minutes = new();      // last 25 hours (prefilled from SQLite)
    private readonly List<MinuteBucket> _pendingMinutes = new();
    private readonly List<AlertRecord> _pendingAlerts = new();
    private readonly Dictionary<DateTime, HourEntry> _hours = new();
    private readonly HashSet<DateTime> _dirtyHours = new();
    private readonly SemaphoreSlim _flushGate = new(1, 1);

    private DateTime _minuteStartLocal;
    private double _minutePowerDt;
    private double _minuteSeconds;
    private string _deviceKey = ApplicationSettings.DefaultDeviceKey;
    private Task _lastFlush = Task.CompletedTask;
    private bool _disposed;

    /// <summary>Microphone whose history is currently loaded in memory and shown in the UI.</summary>
    public string DeviceKey => _deviceKey;

    public HistoryService(DatabaseService db)
    {
        _db = db;
    }

    /// <summary>Prefill the 24h chart data from SQLite for one microphone so history survives restarts.</summary>
    public void Initialize(string deviceKey, DateTime nowLocal)
    {
        _deviceKey = DatabaseService.NormalizeKey(deviceKey);
        ResetBuffers();
        LoadBuffers(nowLocal);
    }

    /// <summary>
    /// Swap the in-memory history to another microphone. Call only after the old microphone's
    /// pending batch has been flushed so records never mix between inputs.
    /// </summary>
    public void SwitchDevice(string deviceKey, DateTime nowLocal)
    {
        _deviceKey = DatabaseService.NormalizeKey(deviceKey);
        lock (_queueSync)
        {
            _pendingMinutes.Clear();
            _pendingAlerts.Clear();
            _dirtyHours.Clear();
        }
        ResetBuffers();
        LoadBuffers(nowLocal);
    }

    private void ResetBuffers()
    {
        _seconds.Clear();
        _minutes.Clear();
        _hours.Clear();
        _minuteStartLocal = default;
        _minutePowerDt = 0;
        _minuteSeconds = 0;
    }

    private void LoadBuffers(DateTime nowLocal)
    {
        try
        {
            foreach (MinuteBucket m in _db.LoadMinuteBuckets(_deviceKey, nowLocal.AddHours(-25)))
            {
                _minutes.Add(m);
            }
        }
        catch { }

        try
        {
            // Seed the current hour so averages, max/min and alert count continue after a restart or mic switch.
            DateTime hourStart = FloorHour(nowLocal);
            string key = HourKey(hourStart);
            HourlySummary? current = _db.LoadHourlySummaries(_deviceKey, hourStart).FirstOrDefault(h => h.Hour == key);
            if (current != null)
            {
                _hours[hourStart] = new HourEntry
                {
                    Hour = hourStart,
                    PowerDt = Math.Max(0, current.AvgPower) * current.SampleSeconds,
                    Seconds = Math.Max(0, current.SampleSeconds),
                    MaxDbfs = current.SampleSeconds > 0 ? current.MaxDbfs : null,
                    MinDbfs = current.SampleSeconds > 0 ? current.MinDbfs : null,
                    Alerts = Math.Max(0, current.AlertCount),
                };
            }
        }
        catch { }
    }

    public DailySummary? GetTodayRow() =>
        _db.LoadDay(_deviceKey, DateOnly.FromDateTime(DateTime.Now).ToString("yyyy-MM-dd"));

    public DateTime? GetLastAlertTime()
    {
        List<AlertRecord> recent = _db.LoadRecentAlerts(_deviceKey, 1);
        return recent.Count > 0 ? recent[0].TimestampLocal : null;
    }

    /// <summary>Hourly rows (newest first) for the History page: average, max, min and alert count per hour.
    /// Saved rows are merged with the live in-memory hours. Called on the UI thread.</summary>
    public List<HourlySummary> GetHourlySummaries(int days)
    {
        DateTime today = DateTime.Today;
        DateTime since = today.AddDays(-(Math.Max(1, days) - 1));
        var map = new Dictionary<DateTime, HourlySummary>();

        try
        {
            foreach (HourlySummary row in _db.LoadHourlySummaries(_deviceKey, since))
            {
                if (TryParseHour(row.Hour, out DateTime start)) map[start] = row;
            }
        }
        catch { }

        lock (_queueSync)
        {
            foreach (KeyValuePair<DateTime, HourEntry> kv in _hours)
            {
                if (kv.Key < since) continue;
                HourEntry e = kv.Value;
                if (e.Seconds <= 0 && e.Alerts == 0) continue;
                map[kv.Key] = ToSummary(e);
            }
        }

        return map.Values.OrderByDescending(h => h.HourStartLocal).ToList();
    }

    /// <summary>Add finalized one-second buckets (called on the UI thread).</summary>
    public void AddSeconds(IReadOnlyList<SecondBucket> buckets)
    {
        if (buckets.Count == 0) return;

        DateTime newest = buckets[^1].StartLocal;
        DateTime cutoff1h = newest - TimeSpan.FromSeconds(3600);
        DateTime hourCutoff = FloorHour(newest).AddHours(-48);

        foreach (SecondBucket b in buckets)
        {
            _seconds.Add(b);

            // Hourly statistics.
            DateTime hourStart = FloorHour(b.StartLocal);
            HourEntry entry = GetOrCreateHour(hourStart);
            entry.PowerDt += b.Power * b.Seconds;
            entry.Seconds += b.Seconds;
            if (b.Seconds > 0)
            {
                entry.MaxDbfs = entry.MaxDbfs.HasValue ? Math.Max(entry.MaxDbfs.Value, b.MaxDbfs) : b.MaxDbfs;
                entry.MinDbfs = entry.MinDbfs.HasValue ? Math.Min(entry.MinDbfs.Value, b.MinDbfs) : b.MinDbfs;
            }
            lock (_queueSync)
            {
                _dirtyHours.Add(hourStart);
            }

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

        // Drop old in-memory hours (kept in SQLite for the History page).
        var old = _hours.Keys.Where(k => k < hourCutoff).ToList();
        foreach (DateTime k in old)
        {
            bool dirty;
            lock (_queueSync)
            {
                dirty = _dirtyHours.Contains(k);
            }
            if (!dirty) _hours.Remove(k);
        }
    }

    private HourEntry GetOrCreateHour(DateTime hourStart)
    {
        if (!_hours.TryGetValue(hourStart, out HourEntry? entry))
        {
            entry = new HourEntry { Hour = hourStart };
            _hours[hourStart] = entry;
        }
        return entry;
    }

    private static HourlySummary ToSummary(HourEntry e)
    {
        double avgPower = e.Seconds > 0 ? e.PowerDt / e.Seconds : 0;
        return new HourlySummary
        {
            Hour = HourKey(e.Hour),
            HourStartLocal = e.Hour,
            AvgPower = avgPower,
            AvgDbfs = e.Seconds > 0 ? VolumeAnalyzer.PowerToDbfs(avgPower) : -100,
            MaxDbfs = e.MaxDbfs ?? -100,
            MinDbfs = e.MinDbfs ?? -100,
            SampleSeconds = e.Seconds,
            AlertCount = e.Alerts,
            UpdatedUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
        };
    }

    private static DateTime FloorHour(DateTime t) =>
        new(t.Year, t.Month, t.Day, t.Hour, 0, 0, t.Kind);

    private static string HourKey(DateTime hourStart) =>
        hourStart.ToString("yyyy-MM-dd HH:00", CultureInfo.InvariantCulture);

    private static bool TryParseHour(string text, out DateTime value) =>
        DateTime.TryParseExact(text, "yyyy-MM-dd HH:00", CultureInfo.InvariantCulture, DateTimeStyles.None, out value);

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
            DateTime hourStart = FloorHour(alert.TimestampLocal);
            if (!_hours.TryGetValue(hourStart, out HourEntry? entry))
            {
                entry = new HourEntry { Hour = hourStart };
                _hours[hourStart] = entry;
            }
            entry.Alerts++;
            _dirtyHours.Add(hourStart);
        }
    }

    /// <summary>
    /// Chart data by range in seconds, each range with its own resolution:
    /// 1m (1 s buckets, 60 pts), 5m (5 s, 60), 10m (10 s, 60),
    /// 1h (1 min, 60), 6h (5 min, 72) or 24h (30 min, 48).
    /// Null entries mark periods with no monitoring. Called on the UI thread.
    /// </summary>
    public IReadOnlyList<ChartPoint?> GetChartPoints(int rangeSeconds, DateTime nowLocal)
    {
        int bucketSeconds;
        int count;
        switch (rangeSeconds)
        {
            case 60:
                bucketSeconds = 1;
                count = 60;
                break;
            case 300:
                bucketSeconds = 5;
                count = 60;
                break;
            case 600:
                bucketSeconds = 10;
                count = 60;
                break;
            case 3600:
                bucketSeconds = 60;
                count = 60;
                break;
            case 21600:
                bucketSeconds = 300;
                count = 72;
                break;
            case 86400:
                bucketSeconds = 1800;
                count = 48;
                break;
            default:
                bucketSeconds = 60;
                count = 60;
                break;
        }

        double totalSeconds = bucketSeconds * (double)count;
        DateTime start = nowLocal.AddSeconds(-totalSeconds);
        var sum = new double[count];
        var seconds = new double[count];

        if (rangeSeconds <= 3600)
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
        var hours = new List<HourlySummary>();
        lock (_queueSync)
        {
            minutes = new List<MinuteBucket>(_pendingMinutes);
            _pendingMinutes.Clear();
            alerts = new List<AlertRecord>(_pendingAlerts);
            _pendingAlerts.Clear();
            if (_dirtyHours.Count > 0)
            {
                foreach (DateTime h in _dirtyHours)
                {
                    if (_hours.TryGetValue(h, out HourEntry? e)) hours.Add(ToSummary(e));
                }
                _dirtyHours.Clear();
            }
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

        if (dailyCopy == null && minutes.Count == 0 && alerts.Count == 0 && hours.Count == 0) return;

        DateTime utcNow = DateTime.UtcNow;
        string deviceKey = _deviceKey;
        _lastFlush = FlushCoreAsync(deviceKey, dailyCopy, minutes, alerts, hours, utcNow);
    }

    private async Task FlushCoreAsync(string deviceKey, DailySummary? daily, List<MinuteBucket> minutes, List<AlertRecord> alerts,
        List<HourlySummary> hours, DateTime utcNow)
    {
        await _flushGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await Task.Run(() => _db.FlushBatch(deviceKey, daily, minutes, alerts, hours, utcNow)).ConfigureAwait(false);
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
