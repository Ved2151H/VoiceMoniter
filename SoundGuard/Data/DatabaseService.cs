using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;
using SoundGuard.Models;

namespace SoundGuard.Data;

/// <summary>
/// SQLite storage for daily statistics, alert history and one-minute volume buckets,
/// kept separately for every microphone (device_key).
/// One connection, guarded by a lock. Writes are batched by HistoryService (never per sample).
/// </summary>
public sealed class DatabaseService : IDisposable
{
    private readonly object _sync = new();
    private SqliteConnection? _connection;
    private bool _disposed;

    public string DatabasePath { get; }

    public DatabaseService(string folder)
    {
        DatabasePath = Path.Combine(folder, "soundguard.db");
    }

    /// <summary>
    /// Opens the database and upgrades older single-microphone tables.
    /// <paramref name="legacyDeviceKey"/> owns any rows that were saved before per-microphone storage existed.
    /// </summary>
    public void Initialize(string? legacyDeviceKey = null)
    {
        string legacyKey = NormalizeKey(legacyDeviceKey);
        lock (_sync)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
            _connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = DatabasePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
            }.ToString());
            _connection.Open();

            Exec("PRAGMA journal_mode=WAL;");
            Exec("PRAGMA synchronous=NORMAL;");

            Exec(DailyTableSql("daily_stats"));
            Exec(AlertTableSql("alerts"));
            Exec(VolumeTableSql("volume_buckets"));
            Exec(HourlyTableSql("hourly_stats"));

            if (!ColumnExists("daily_stats", "device_key")) MigrateDaily(legacyKey);
            if (!ColumnExists("alerts", "device_key")) MigrateAlerts(legacyKey);
            if (!ColumnExists("volume_buckets", "device_key")) MigrateVolume(legacyKey);
            if (!ColumnExists("hourly_stats", "device_key")) MigrateHourly(legacyKey);

            Exec("CREATE INDEX IF NOT EXISTS idx_alerts_day ON alerts(device_key, day, id DESC);");
        }
    }

    public static string NormalizeKey(string? deviceKey) =>
        string.IsNullOrEmpty(deviceKey) ? ApplicationSettings.DefaultDeviceKey : deviceKey;

    private static string DailyTableSql(string name) => $"""
        CREATE TABLE IF NOT EXISTS {name} (
            device_key           TEXT NOT NULL DEFAULT 'default',
            day                  TEXT NOT NULL,
            monitored_seconds    REAL NOT NULL DEFAULT 0,
            above_limit_seconds  REAL NOT NULL DEFAULT 0,
            avg_power            REAL NOT NULL DEFAULT 0,
            avg_dbfs             REAL NOT NULL DEFAULT -100,
            max_dbfs             REAL NOT NULL DEFAULT -100,
            min_dbfs             REAL NOT NULL DEFAULT 0,
            alert_count          INTEGER NOT NULL DEFAULT 0,
            updated_utc          TEXT NOT NULL,
            PRIMARY KEY (device_key, day)
        );
        """;

    private static string AlertTableSql(string name) => $"""
        CREATE TABLE IF NOT EXISTS {name} (
            id               INTEGER PRIMARY KEY AUTOINCREMENT,
            device_key       TEXT NOT NULL DEFAULT 'default',
            timestamp_utc    TEXT NOT NULL,
            day              TEXT NOT NULL,
            level_dbfs       REAL NOT NULL,
            threshold_dbfs   REAL NOT NULL,
            mode             TEXT NOT NULL,
            above_seconds    REAL NOT NULL
        );
        """;

    private static string VolumeTableSql(string name) => $"""
        CREATE TABLE IF NOT EXISTS {name} (
            device_key       TEXT NOT NULL DEFAULT 'default',
            bucket_start_utc TEXT NOT NULL,
            avg_power        REAL NOT NULL,
            avg_dbfs         REAL NOT NULL,
            sample_seconds   REAL NOT NULL,
            PRIMARY KEY (device_key, bucket_start_utc)
        );
        """;

    private static string HourlyTableSql(string name) => $"""
        CREATE TABLE IF NOT EXISTS {name} (
            device_key       TEXT NOT NULL DEFAULT 'default',
            hour             TEXT NOT NULL,
            avg_power        REAL NOT NULL DEFAULT 0,
            avg_dbfs         REAL NOT NULL DEFAULT -100,
            max_dbfs         REAL NOT NULL DEFAULT -100,
            min_dbfs         REAL NOT NULL DEFAULT -100,
            sample_seconds   REAL NOT NULL DEFAULT 0,
            alert_count      INTEGER NOT NULL DEFAULT 0,
            updated_utc      TEXT NOT NULL,
            PRIMARY KEY (device_key, hour)
        );
        """;

    private bool ColumnExists(string table, string column)
    {
        using SqliteCommand cmd = _connection!.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info({table});";
        using SqliteDataReader r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (string.Equals(r.GetString(1), column, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    // One-time upgrades from the old global (single microphone) tables. Existing rows go to the
    // microphone that was active when the upgrade happens so the user's records stay visible.
    private void MigrateDaily(string legacyKey)
    {
        Exec("ALTER TABLE daily_stats RENAME TO daily_stats_legacy;");
        Exec(DailyTableSql("daily_stats"));
        using (SqliteCommand cmd = _connection!.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO daily_stats (device_key, day, monitored_seconds, above_limit_seconds, avg_power, avg_dbfs, max_dbfs, min_dbfs, alert_count, updated_utc)
                SELECT $key, day, monitored_seconds, above_limit_seconds, avg_power, avg_dbfs, max_dbfs, min_dbfs, alert_count, updated_utc
                FROM daily_stats_legacy;
                """;
            cmd.Parameters.AddWithValue("$key", legacyKey);
            cmd.ExecuteNonQuery();
        }
        Exec("DROP TABLE daily_stats_legacy;");
    }

    private void MigrateAlerts(string legacyKey)
    {
        Exec("ALTER TABLE alerts RENAME TO alerts_legacy;");
        Exec(AlertTableSql("alerts"));
        using (SqliteCommand cmd = _connection!.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO alerts (id, device_key, timestamp_utc, day, level_dbfs, threshold_dbfs, mode, above_seconds)
                SELECT id, $key, timestamp_utc, day, level_dbfs, threshold_dbfs, mode, above_seconds
                FROM alerts_legacy;
                """;
            cmd.Parameters.AddWithValue("$key", legacyKey);
            cmd.ExecuteNonQuery();
        }
        Exec("DROP TABLE alerts_legacy;");
    }

    private void MigrateVolume(string legacyKey)
    {
        Exec("ALTER TABLE volume_buckets RENAME TO volume_buckets_legacy;");
        Exec(VolumeTableSql("volume_buckets"));
        using (SqliteCommand cmd = _connection!.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO volume_buckets (device_key, bucket_start_utc, avg_power, avg_dbfs, sample_seconds)
                SELECT $key, bucket_start_utc, avg_power, avg_dbfs, sample_seconds
                FROM volume_buckets_legacy;
                """;
            cmd.Parameters.AddWithValue("$key", legacyKey);
            cmd.ExecuteNonQuery();
        }
        Exec("DROP TABLE volume_buckets_legacy;");
    }

    private void MigrateHourly(string legacyKey)
    {
        Exec("ALTER TABLE hourly_stats RENAME TO hourly_stats_legacy;");
        Exec(HourlyTableSql("hourly_stats"));
        using (SqliteCommand cmd = _connection!.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO hourly_stats (device_key, hour, avg_power, avg_dbfs, max_dbfs, min_dbfs, sample_seconds, alert_count, updated_utc)
                SELECT $key, hour, avg_power, avg_dbfs, max_dbfs, min_dbfs, sample_seconds, alert_count, updated_utc
                FROM hourly_stats_legacy;
                """;
            cmd.Parameters.AddWithValue("$key", legacyKey);
            cmd.ExecuteNonQuery();
        }
        Exec("DROP TABLE hourly_stats_legacy;");
    }

    private void Exec(string sql)
    {
        using SqliteCommand cmd = _connection!.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    /// <summary>Write one aggregated batch for a microphone. Runs on a background thread.</summary>
    public void FlushBatch(string deviceKey, DailySummary? daily, IReadOnlyList<MinuteBucket> minutes, IReadOnlyList<AlertRecord> alerts, IReadOnlyList<HourlySummary> hours, DateTime utcNow)
    {
        string key = NormalizeKey(deviceKey);
        lock (_sync)
        {
            if (_disposed || _connection == null) return;
            try
            {
                using SqliteTransaction tx = _connection.BeginTransaction();

                if (daily != null)
                {
                    using SqliteCommand cmd = _connection.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = """
                        INSERT INTO daily_stats (device_key, day, monitored_seconds, above_limit_seconds, avg_power, avg_dbfs, max_dbfs, min_dbfs, alert_count, updated_utc)
                        VALUES ($key, $day, $mon, $above, $pwr, $avg, $max, $min, $alerts, $upd)
                        ON CONFLICT(device_key, day) DO UPDATE SET
                            monitored_seconds = excluded.monitored_seconds,
                            above_limit_seconds = excluded.above_limit_seconds,
                            avg_power = excluded.avg_power,
                            avg_dbfs = excluded.avg_dbfs,
                            max_dbfs = excluded.max_dbfs,
                            min_dbfs = excluded.min_dbfs,
                            alert_count = excluded.alert_count,
                            updated_utc = excluded.updated_utc;
                        """;
                    cmd.Parameters.AddWithValue("$key", key);
                    cmd.Parameters.AddWithValue("$day", daily.Day);
                    cmd.Parameters.AddWithValue("$mon", daily.MonitoredSeconds);
                    cmd.Parameters.AddWithValue("$above", daily.AboveLimitSeconds);
                    cmd.Parameters.AddWithValue("$pwr", daily.AvgPower);
                    cmd.Parameters.AddWithValue("$avg", daily.AvgDbfs);
                    cmd.Parameters.AddWithValue("$max", daily.MaxDbfs);
                    cmd.Parameters.AddWithValue("$min", daily.MinDbfs);
                    cmd.Parameters.AddWithValue("$alerts", daily.AlertCount);
                    cmd.Parameters.AddWithValue("$upd", daily.UpdatedUtc);
                    cmd.ExecuteNonQuery();
                }

                if (minutes.Count > 0)
                {
                    using SqliteCommand cmd = _connection.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = """
                        INSERT INTO volume_buckets (device_key, bucket_start_utc, avg_power, avg_dbfs, sample_seconds)
                        VALUES ($key, $start, $pwr, $db, $sec)
                        ON CONFLICT(device_key, bucket_start_utc) DO UPDATE SET
                            avg_power = excluded.avg_power,
                            avg_dbfs = excluded.avg_dbfs,
                            sample_seconds = excluded.sample_seconds;
                        """;
                    var pKey = cmd.Parameters.Add("$key", SqliteType.Text);
                    var pStart = cmd.Parameters.Add("$start", SqliteType.Text);
                    var pPwr = cmd.Parameters.Add("$pwr", SqliteType.Real);
                    var pDb = cmd.Parameters.Add("$db", SqliteType.Real);
                    var pSec = cmd.Parameters.Add("$sec", SqliteType.Real);
                    foreach (MinuteBucket m in minutes)
                    {
                        pKey.Value = key;
                        pStart.Value = m.StartLocal.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
                        pPwr.Value = m.Power;
                        pDb.Value = Audio.VolumeAnalyzer.PowerToDbfs(m.Power);
                        pSec.Value = m.Seconds;
                        cmd.ExecuteNonQuery();
                    }
                }

                if (alerts.Count > 0)
                {
                    using SqliteCommand cmd = _connection.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = """
                        INSERT INTO alerts (device_key, timestamp_utc, day, level_dbfs, threshold_dbfs, mode, above_seconds)
                        VALUES ($key, $ts, $day, $level, $thr, $mode, $above);
                        """;
                    var pKey = cmd.Parameters.Add("$key", SqliteType.Text);
                    var pTs = cmd.Parameters.Add("$ts", SqliteType.Text);
                    var pDay = cmd.Parameters.Add("$day", SqliteType.Text);
                    var pLevel = cmd.Parameters.Add("$level", SqliteType.Real);
                    var pThr = cmd.Parameters.Add("$thr", SqliteType.Real);
                    var pMode = cmd.Parameters.Add("$mode", SqliteType.Text);
                    var pAbove = cmd.Parameters.Add("$above", SqliteType.Real);
                    foreach (AlertRecord a in alerts)
                    {
                        pKey.Value = key;
                        pTs.Value = a.TimestampUtcIso;
                        pDay.Value = a.Day;
                        pLevel.Value = a.LevelDbfs;
                        pThr.Value = a.ThresholdDbfs;
                        pMode.Value = a.Mode;
                        pAbove.Value = a.AboveSeconds;
                        cmd.ExecuteNonQuery();
                    }
                }

                if (hours.Count > 0)
                {
                    using SqliteCommand cmd = _connection.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = """
                        INSERT INTO hourly_stats (device_key, hour, avg_power, avg_dbfs, max_dbfs, min_dbfs, sample_seconds, alert_count, updated_utc)
                        VALUES ($key, $hour, $pwr, $avg, $max, $min, $sec, $alerts, $upd)
                        ON CONFLICT(device_key, hour) DO UPDATE SET
                            avg_power = excluded.avg_power,
                            avg_dbfs = excluded.avg_dbfs,
                            max_dbfs = excluded.max_dbfs,
                            min_dbfs = excluded.min_dbfs,
                            sample_seconds = excluded.sample_seconds,
                            alert_count = excluded.alert_count,
                            updated_utc = excluded.updated_utc;
                        """;
                    var pKey = cmd.Parameters.Add("$key", SqliteType.Text);
                    var pHour = cmd.Parameters.Add("$hour", SqliteType.Text);
                    var pPwr = cmd.Parameters.Add("$pwr", SqliteType.Real);
                    var pAvg = cmd.Parameters.Add("$avg", SqliteType.Real);
                    var pMax = cmd.Parameters.Add("$max", SqliteType.Real);
                    var pMin = cmd.Parameters.Add("$min", SqliteType.Real);
                    var pSec = cmd.Parameters.Add("$sec", SqliteType.Real);
                    var pAlerts = cmd.Parameters.Add("$alerts", SqliteType.Integer);
                    var pUpd = cmd.Parameters.Add("$upd", SqliteType.Text);
                    foreach (HourlySummary h in hours)
                    {
                        pKey.Value = key;
                        pHour.Value = h.Hour;
                        pPwr.Value = h.AvgPower;
                        pAvg.Value = h.AvgDbfs;
                        pMax.Value = h.MaxDbfs;
                        pMin.Value = h.MinDbfs;
                        pSec.Value = h.SampleSeconds;
                        pAlerts.Value = h.AlertCount;
                        pUpd.Value = h.UpdatedUtc;
                        cmd.ExecuteNonQuery();
                    }
                }

                // Prune: keep 48 h of minute buckets, 30 days of hourly rows, 365 days of daily rows.
                using (SqliteCommand prune = _connection.CreateCommand())
                {
                    prune.Transaction = tx;
                    prune.CommandText = "DELETE FROM volume_buckets WHERE bucket_start_utc < $cutoff; DELETE FROM hourly_stats WHERE hour < $hourCutoff; DELETE FROM daily_stats WHERE day < $dayCutoff;";
                    prune.Parameters.AddWithValue("$cutoff", utcNow.AddHours(-48).ToString("O", CultureInfo.InvariantCulture));
                    prune.Parameters.AddWithValue("$hourCutoff", utcNow.ToLocalTime().AddDays(-30).ToString("yyyy-MM-dd HH:00", CultureInfo.InvariantCulture));
                    prune.Parameters.AddWithValue("$dayCutoff", utcNow.ToLocalTime().Date.AddDays(-365).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                    prune.ExecuteNonQuery();
                }

                tx.Commit();
            }
            catch
            {
                // Do not crash the app on a storage problem. The next flush retries.
            }
        }
    }

    public List<DailySummary> LoadDailySummaries(string deviceKey, int days)
    {
        string key = NormalizeKey(deviceKey);
        var list = new List<DailySummary>();
        lock (_sync)
        {
            if (_disposed || _connection == null) return list;
            try
            {
                using SqliteCommand cmd = _connection.CreateCommand();
                cmd.CommandText = """
                    SELECT day, monitored_seconds, above_limit_seconds, avg_power, avg_dbfs, max_dbfs, min_dbfs, alert_count, updated_utc
                    FROM daily_stats WHERE device_key = $key ORDER BY day DESC LIMIT $limit;
                    """;
                cmd.Parameters.AddWithValue("$key", key);
                cmd.Parameters.AddWithValue("$limit", days);
                using SqliteDataReader r = cmd.ExecuteReader();
                while (r.Read())
                {
                    list.Add(new DailySummary
                    {
                        Day = r.GetString(0),
                        MonitoredSeconds = r.GetDouble(1),
                        AboveLimitSeconds = r.GetDouble(2),
                        AvgPower = r.GetDouble(3),
                        AvgDbfs = r.GetDouble(4),
                        MaxDbfs = r.GetDouble(5),
                        MinDbfs = r.GetDouble(6),
                        AlertCount = r.GetInt32(7),
                        UpdatedUtc = r.GetString(8),
                    });
                }
            }
            catch { }
        }
        return list;
    }

    public DailySummary? LoadDay(string deviceKey, string day)
    {
        string key = NormalizeKey(deviceKey);
        lock (_sync)
        {
            if (_disposed || _connection == null) return null;
            try
            {
                using SqliteCommand cmd = _connection.CreateCommand();
                cmd.CommandText = """
                    SELECT day, monitored_seconds, above_limit_seconds, avg_power, avg_dbfs, max_dbfs, min_dbfs, alert_count, updated_utc
                    FROM daily_stats WHERE device_key = $key AND day = $day;
                    """;
                cmd.Parameters.AddWithValue("$key", key);
                cmd.Parameters.AddWithValue("$day", day);
                using SqliteDataReader r = cmd.ExecuteReader();
                if (!r.Read()) return null;
                return new DailySummary
                {
                    Day = r.GetString(0),
                    MonitoredSeconds = r.GetDouble(1),
                    AboveLimitSeconds = r.GetDouble(2),
                    AvgPower = r.GetDouble(3),
                    AvgDbfs = r.GetDouble(4),
                    MaxDbfs = r.GetDouble(5),
                    MinDbfs = r.GetDouble(6),
                    AlertCount = r.GetInt32(7),
                    UpdatedUtc = r.GetString(8),
                };
            }
            catch
            {
                return null;
            }
        }
    }

    public List<AlertRecord> LoadRecentAlerts(string deviceKey, int count)
    {
        string key = NormalizeKey(deviceKey);
        var list = new List<AlertRecord>();
        lock (_sync)
        {
            if (_disposed || _connection == null) return list;
            try
            {
                using SqliteCommand cmd = _connection.CreateCommand();
                cmd.CommandText = """
                    SELECT id, timestamp_utc, day, level_dbfs, threshold_dbfs, mode, above_seconds
                    FROM alerts WHERE device_key = $key ORDER BY id DESC LIMIT $limit;
                    """;
                cmd.Parameters.AddWithValue("$key", key);
                cmd.Parameters.AddWithValue("$limit", count);
                using SqliteDataReader r = cmd.ExecuteReader();
                while (r.Read())
                {
                    list.Add(new AlertRecord
                    {
                        Id = r.GetInt64(0),
                        TimestampLocal = ParseUtc(r.GetString(1)),
                        Day = r.GetString(2),
                        LevelDbfs = r.GetDouble(3),
                        ThresholdDbfs = r.GetDouble(4),
                        Mode = r.GetString(5),
                        AboveSeconds = r.GetDouble(6),
                    });
                }
            }
            catch { }
        }
        return list;
    }

    /// <summary>Hourly rows for a microphone saved on or after the given local hour, newest first.</summary>
    public List<HourlySummary> LoadHourlySummaries(string deviceKey, DateTime sinceLocal)
    {
        string key = NormalizeKey(deviceKey);
        var list = new List<HourlySummary>();
        lock (_sync)
        {
            if (_disposed || _connection == null) return list;
            try
            {
                using SqliteCommand cmd = _connection.CreateCommand();
                cmd.CommandText = """
                    SELECT hour, avg_power, avg_dbfs, max_dbfs, min_dbfs, sample_seconds, alert_count, updated_utc
                    FROM hourly_stats WHERE device_key = $key AND hour >= $since ORDER BY hour DESC;
                    """;
                cmd.Parameters.AddWithValue("$key", key);
                cmd.Parameters.AddWithValue("$since", sinceLocal.ToString("yyyy-MM-dd HH:00", CultureInfo.InvariantCulture));
                using SqliteDataReader r = cmd.ExecuteReader();
                while (r.Read())
                {
                    string hour = r.GetString(0);
                    if (!DateTime.TryParseExact(hour, "yyyy-MM-dd HH:00", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime start)) continue;
                    list.Add(new HourlySummary
                    {
                        Hour = hour,
                        HourStartLocal = start,
                        AvgPower = r.GetDouble(1),
                        AvgDbfs = r.GetDouble(2),
                        MaxDbfs = r.GetDouble(3),
                        MinDbfs = r.GetDouble(4),
                        SampleSeconds = r.GetDouble(5),
                        AlertCount = r.GetInt32(6),
                        UpdatedUtc = r.GetString(7),
                    });
                }
            }
            catch { }
        }
        return list;
    }

    public List<MinuteBucket> LoadMinuteBuckets(string deviceKey, DateTime sinceLocal)
    {
        string key = NormalizeKey(deviceKey);
        var list = new List<MinuteBucket>();
        lock (_sync)
        {
            if (_disposed || _connection == null) return list;
            try
            {
                using SqliteCommand cmd = _connection.CreateCommand();
                cmd.CommandText = """
                    SELECT bucket_start_utc, avg_power, sample_seconds
                    FROM volume_buckets WHERE device_key = $key AND bucket_start_utc >= $since ORDER BY bucket_start_utc;
                    """;
                cmd.Parameters.AddWithValue("$key", key);
                cmd.Parameters.AddWithValue("$since", sinceLocal.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
                using SqliteDataReader r = cmd.ExecuteReader();
                while (r.Read())
                {
                    list.Add(new MinuteBucket(ParseUtc(r.GetString(0)), r.GetDouble(1), r.GetDouble(2)));
                }
            }
            catch { }
        }
        return list;
    }

    private static DateTime ParseUtc(string text)
    {
        DateTime dt = DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        return dt.Kind == DateTimeKind.Utc ? dt.ToLocalTime() : dt;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            try { _connection?.Close(); } catch { }
            try { _connection?.Dispose(); } catch { }
            _connection = null;
        }
    }
}
