using System.Data.SQLite;
using System.Globalization;
using NINA.Core.Utility;

namespace NinaEmptyFits;

/// <summary>Stores recent decisions and rolls older rows into daily totals.</summary>
internal sealed class FrameHistory : IDisposable {
    internal const int DetailLimit = 50_000;
    private readonly SQLiteConnection connection;

    internal static string DefaultPath => Path.Combine(CoreUtil.APPLICATIONTEMPPATH,
        "EmptyFitsGuard", "History.sqlite");

    internal FrameHistory(string databasePath, int detailLimit = DetailLimit) {
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        connection = Open(databasePath, readOnly: false);
        try {
            using var command = connection.CreateCommand();
            command.CommandText = """
                PRAGMA journal_mode=WAL;
                PRAGMA synchronous=FULL;
                PRAGMA journal_size_limit=1048576;
                CREATE TABLE IF NOT EXISTS frames (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    observed_utc TEXT NOT NULL,
                    captured_path TEXT NOT NULL,
                    profile TEXT NOT NULL,
                    mode TEXT NOT NULL,
                    stars INTEGER,
                    minimum_stars INTEGER NOT NULL,
                    sensitivity TEXT NOT NULL,
                    noise_reduction TEXT NOT NULL,
                    min_hfr REAL NOT NULL,
                    max_hfr REAL NOT NULL,
                    outcome TEXT NOT NULL,
                    destination TEXT,
                    detail TEXT
                );
                CREATE TABLE IF NOT EXISTS daily_totals (
                    day_utc TEXT NOT NULL,
                    outcome TEXT NOT NULL,
                    frames INTEGER NOT NULL,
                    PRIMARY KEY (day_utc, outcome)
                ) WITHOUT ROWID;
                CREATE TABLE IF NOT EXISTS history_settings (
                    id INTEGER PRIMARY KEY CHECK (id = 1),
                    detail_limit INTEGER NOT NULL CHECK (detail_limit >= 0)
                );
                INSERT OR IGNORE INTO history_settings (id, detail_limit) VALUES (1, @limit);
                """;
            command.Parameters.AddWithValue("@limit", detailLimit);
            command.ExecuteNonQuery();
        } catch {
            connection.Dispose();
            throw;
        }
    }

    private static SQLiteConnection Open(string databasePath, bool readOnly) {
        var connection = new SQLiteConnection(new SQLiteConnectionStringBuilder {
            DataSource = databasePath, ReadOnly = readOnly, FailIfMissing = readOnly,
            DefaultTimeout = 2, Pooling = false
        }.ConnectionString);
        try {
            connection.Open();
            return connection;
        } catch {
            connection.Dispose();
            throw;
        }
    }

    internal long Add(string path, DateTime savedUtc, string profile, Settings settings,
        int? stars, string outcome, string? detail = null) {
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO frames (observed_utc, captured_path, profile, mode, stars, minimum_stars,
                sensitivity, noise_reduction, min_hfr, max_hfr, outcome, detail)
            VALUES (@time, @path, @profile, @mode, @stars, @threshold, @sensitivity,
                @noise, @min, @max, @outcome, @detail);
            """;
        command.Parameters.AddWithValue("@time", savedUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("@path", path);
        command.Parameters.AddWithValue("@profile", profile);
        command.Parameters.AddWithValue("@mode", settings.Action.ToString());
        command.Parameters.AddWithValue("@stars", (object?)stars ?? DBNull.Value);
        command.Parameters.AddWithValue("@threshold", settings.MinimumStars);
        command.Parameters.AddWithValue("@sensitivity", settings.Sensitivity.ToString());
        command.Parameters.AddWithValue("@noise", settings.NoiseReduction.ToString());
        command.Parameters.AddWithValue("@min", settings.MinimumHfr);
        command.Parameters.AddWithValue("@max", settings.MaximumHfr);
        command.Parameters.AddWithValue("@outcome", outcome);
        command.Parameters.AddWithValue("@detail", (object?)LimitDetail(detail) ?? DBNull.Value);
        command.ExecuteNonQuery();
        long id = connection.LastInsertRowId;
        command.CommandText = "SELECT detail_limit FROM history_settings WHERE id = 1;";
        int detailLimit = ReadDetailLimit(command);
        if (detailLimit > 0 && id > detailLimit) {
            // The primary-key range is normally a single row. The same transaction
            // retains its outcome in the aggregate before reclaiming its storage.
            command.CommandText = """
                INSERT INTO daily_totals (day_utc, outcome, frames)
                SELECT substr(observed_utc, 1, 10), outcome, count(*)
                FROM frames WHERE id <= @cutoff AND outcome <> 'Pending'
                GROUP BY 1, 2
                ON CONFLICT(day_utc, outcome) DO UPDATE SET frames = frames + excluded.frames;
                DELETE FROM frames WHERE id <= @cutoff AND outcome <> 'Pending';
                """;
            command.Parameters.AddWithValue("@cutoff", id - detailLimit);
            command.ExecuteNonQuery();
        }
        transaction.Commit();
        return id;
    }

    internal void Update(long id, string outcome, string? destination = null, string? detail = null) {
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE frames SET outcome = @outcome, destination = @destination, detail = @detail
            WHERE id = @id;
            """;
        command.Parameters.AddWithValue("@id", id);
        command.Parameters.AddWithValue("@outcome", outcome);
        command.Parameters.AddWithValue("@destination", (object?)destination ?? DBNull.Value);
        command.Parameters.AddWithValue("@detail", (object?)LimitDetail(detail) ?? DBNull.Value);
        if (command.ExecuteNonQuery() != 1) {
            throw new InvalidOperationException("The history record is no longer available.");
        }
    }

    internal static int GetDetailLimit(string databasePath) {
        if (!File.Exists(databasePath)) {
            return DetailLimit;
        }
        using var connection = Open(databasePath, readOnly: true);
        using var command = connection.CreateCommand();
        // Existing databases from the initial history release have no settings table.
        command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = 'history_settings';";
        if (Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 0) {
            return DetailLimit;
        }
        command.CommandText = "SELECT detail_limit FROM history_settings WHERE id = 1;";
        return ReadDetailLimit(command);
    }

    private static int ReadDetailLimit(SQLiteCommand command) {
        long value = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        return value is >= 0 and <= int.MaxValue ? (int)value : DetailLimit;
    }

    // Returns the number of existing records if the change requires confirmation.
    internal static long? SetDetailLimit(string databasePath, int detailLimit, bool confirmed = false) {
        ArgumentOutOfRangeException.ThrowIfNegative(detailLimit);
        using var history = new FrameHistory(databasePath);
        using var transaction = history.connection.BeginTransaction();
        using var command = history.connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT detail_limit FROM history_settings WHERE id = 1;";
        if (!confirmed && detailLimit > 0 && detailLimit != ReadDetailLimit(command)) {
            command.CommandText = "SELECT count(*) FROM frames;";
            long count = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (count > detailLimit) {
                return count;
            }
        }
        command.CommandText = "UPDATE history_settings SET detail_limit = @limit WHERE id = 1;";
        command.Parameters.AddWithValue("@limit", detailLimit);
        command.ExecuteNonQuery();
        transaction.Commit();
        return null;
    }

    internal static IReadOnlyList<FrameHistoryRow> Search(string databasePath, string term) {
        if (!File.Exists(databasePath)) {
            return [];
        }
        using var connection = Open(databasePath, readOnly: true);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT observed_utc, captured_path, profile, mode, stars, minimum_stars,
                outcome, destination, detail, sensitivity, noise_reduction, min_hfr, max_hfr
            FROM frames WHERE @term = ''
                OR instr(lower(captured_path), lower(@term)) > 0
                OR instr(lower(coalesce(destination, '')), lower(@term)) > 0
                OR instr(lower(profile), lower(@term)) > 0
                OR instr(lower(outcome), lower(@term)) > 0
                OR instr(observed_utc, @term) > 0
            ORDER BY id DESC LIMIT 500;
            """;
        command.Parameters.AddWithValue("@term", term);
        using var reader = command.ExecuteReader();
        var rows = new List<FrameHistoryRow>();
        while (reader.Read()) {
            rows.Add(new FrameHistoryRow(
                reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetInt32(4), reader.GetInt32(5), reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.GetString(9), reader.GetString(10), reader.GetDouble(11), reader.GetDouble(12)));
        }
        return rows;
    }

    internal static IReadOnlyList<DailyHistoryRow> DailyTotals(string databasePath) {
        if (!File.Exists(databasePath)) {
            return [];
        }
        using var connection = Open(databasePath, readOnly: true);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT day_utc, outcome, frames FROM daily_totals ORDER BY day_utc DESC, outcome;
            """;
        using var reader = command.ExecuteReader();
        var rows = new List<DailyHistoryRow>();
        while (reader.Read()) {
            rows.Add(new DailyHistoryRow(reader.GetString(0), reader.GetString(1), reader.GetInt64(2)));
        }
        return rows;
    }

    private static string? LimitDetail(string? detail) => detail is { Length: > 512 } ? detail[..512] : detail;

    public void Dispose() => connection.Dispose();
}

internal sealed record FrameHistoryRow(string Utc, string Source, string Profile, string Mode,
    int? Stars, int Minimum, string Outcome, string? Destination, string? Detail,
    string Sensitivity, string NoiseReduction, double MinimumHfr, double MaximumHfr);

internal sealed record DailyHistoryRow(string UtcDay, string Outcome, long Frames);
