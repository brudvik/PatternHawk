using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using PatternHawk.Application.Abstractions;
using PatternHawk.Domain.Library;

namespace PatternHawk.Infrastructure.Library;

/// <summary>The library in SQLite, with an FTS5 index over title, artist, file name and sample names.</summary>
public sealed class SqliteModuleRepository : IModuleRepository, IDisposable
{
    private const string Columns =
        "id, path, title, artist, format, format_name, tracker, channels, duration_ms, size, search_text, added_utc, last_played_utc, play_count, favourite, rating, content_hash";

    private readonly SqliteConnection _db;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SqliteModuleRepository(string connectionString)
    {
        _db = new SqliteConnection(connectionString);
        _db.Open();
        Migrate();
    }

    public static SqliteModuleRepository OpenFile(string path) =>
        new(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate, Cache = SqliteCacheMode.Private }.ToString());

    private void Migrate()
    {
        Execute("""
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = NORMAL;
            CREATE TABLE IF NOT EXISTS modules (
                id INTEGER PRIMARY KEY,
                path TEXT NOT NULL UNIQUE,
                file_name TEXT NOT NULL,
                title TEXT NOT NULL,
                artist TEXT NOT NULL DEFAULT '',
                format TEXT NOT NULL,
                format_name TEXT NOT NULL DEFAULT '',
                tracker TEXT NOT NULL DEFAULT '',
                channels INTEGER NOT NULL DEFAULT 0,
                duration_ms INTEGER NOT NULL DEFAULT 0,
                size INTEGER NOT NULL DEFAULT 0,
                search_text TEXT NOT NULL DEFAULT '',
                added_utc TEXT NOT NULL,
                last_played_utc TEXT NULL,
                play_count INTEGER NOT NULL DEFAULT 0,
                favourite INTEGER NOT NULL DEFAULT 0
            );
            CREATE INDEX IF NOT EXISTS ix_modules_format ON modules(format);
            CREATE INDEX IF NOT EXISTS ix_modules_last_played ON modules(last_played_utc);
            CREATE VIRTUAL TABLE IF NOT EXISTS modules_fts USING fts5(
                title, artist, file_name, search_text, content='modules', content_rowid='id', tokenize='unicode61 remove_diacritics 2');
            CREATE TRIGGER IF NOT EXISTS modules_ai AFTER INSERT ON modules BEGIN
                INSERT INTO modules_fts(rowid, title, artist, file_name, search_text) VALUES (new.id, new.title, new.artist, new.file_name, new.search_text);
            END;
            CREATE TRIGGER IF NOT EXISTS modules_ad AFTER DELETE ON modules BEGIN
                INSERT INTO modules_fts(modules_fts, rowid, title, artist, file_name, search_text) VALUES ('delete', old.id, old.title, old.artist, old.file_name, old.search_text);
            END;
            CREATE TRIGGER IF NOT EXISTS modules_au AFTER UPDATE OF title, artist, file_name, search_text ON modules BEGIN
                INSERT INTO modules_fts(modules_fts, rowid, title, artist, file_name, search_text) VALUES ('delete', old.id, old.title, old.artist, old.file_name, old.search_text);
                INSERT INTO modules_fts(rowid, title, artist, file_name, search_text) VALUES (new.id, new.title, new.artist, new.file_name, new.search_text);
            END;
            """);
        // Added in 0.2: the user's stars.
        if (!HasColumn("modules", "rating"))
            Execute("ALTER TABLE modules ADD COLUMN rating INTEGER NOT NULL DEFAULT 0;");
        // Added in 0.2: finds the same module in several files.
        if (!HasColumn("modules", "content_hash"))
            Execute("ALTER TABLE modules ADD COLUMN content_hash TEXT NOT NULL DEFAULT '';");
        Execute("CREATE INDEX IF NOT EXISTS ix_modules_hash ON modules(content_hash);");
    }

    private bool HasColumn(string table, string column)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = $column";
        cmd.Parameters.AddWithValue("$column", column);
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
    }

    public async Task<LibraryModule?> GetByPathAsync(string filePath, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = $"SELECT {Columns} FROM modules WHERE path = $path";
            cmd.Parameters.AddWithValue("$path", filePath);
            using var r = await cmd.ExecuteReaderAsync(ct);
            return await r.ReadAsync(ct) ? Map(r) : null;
        }
        finally { _gate.Release(); }
    }

    public async Task<LibraryModule> UpsertAsync(LibraryModule m, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = """
                INSERT INTO modules (path, file_name, title, artist, format, format_name, tracker, channels, duration_ms, size, search_text, added_utc, content_hash)
                VALUES ($path, $file, $title, $artist, $format, $fname, $tracker, $ch, $dur, $size, $search, $added, $hash)
                ON CONFLICT(path) DO UPDATE SET
                    file_name = excluded.file_name, title = excluded.title, artist = excluded.artist, format = excluded.format,
                    format_name = excluded.format_name, tracker = excluded.tracker, channels = excluded.channels,
                    duration_ms = excluded.duration_ms, size = excluded.size, search_text = excluded.search_text,
                    content_hash = CASE WHEN excluded.content_hash = '' THEN modules.content_hash ELSE excluded.content_hash END
                RETURNING id, last_played_utc, play_count, favourite, rating;
                """;
            cmd.Parameters.AddWithValue("$path", m.FilePath);
            cmd.Parameters.AddWithValue("$file", m.FileName);
            cmd.Parameters.AddWithValue("$title", m.Title);
            cmd.Parameters.AddWithValue("$artist", m.Artist);
            cmd.Parameters.AddWithValue("$format", m.Format);
            cmd.Parameters.AddWithValue("$fname", m.FormatName);
            cmd.Parameters.AddWithValue("$tracker", m.Tracker);
            cmd.Parameters.AddWithValue("$ch", m.Channels);
            cmd.Parameters.AddWithValue("$dur", (long)m.Duration.TotalMilliseconds);
            cmd.Parameters.AddWithValue("$size", m.FileSize);
            cmd.Parameters.AddWithValue("$search", m.SearchText);
            cmd.Parameters.AddWithValue("$added", m.AddedUtc.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$hash", m.ContentHash);
            using var r = await cmd.ExecuteReaderAsync(ct);
            await r.ReadAsync(ct);
            m.Restore(r.GetInt64(0), ReadDate(r, 1), r.GetInt32(2), r.GetInt64(3) != 0, r.GetInt32(4));
            return m;
        }
        finally { _gate.Release(); }
    }

    public async Task MarkPlayedAsync(string filePath, DateTimeOffset when, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "UPDATE modules SET last_played_utc = $when, play_count = play_count + 1 WHERE path = $path";
            cmd.Parameters.AddWithValue("$when", when.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$path", filePath);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally { _gate.Release(); }
    }

    public async Task<bool> SetFavouriteAsync(string filePath, bool favourite, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "UPDATE modules SET favourite = $fav WHERE path = $path";
            cmd.Parameters.AddWithValue("$fav", favourite ? 1 : 0);
            cmd.Parameters.AddWithValue("$path", filePath);
            return await cmd.ExecuteNonQueryAsync(ct) > 0;
        }
        finally { _gate.Release(); }
    }

    public async Task<bool> SetRatingAsync(string filePath, int rating, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "UPDATE modules SET rating = $rating WHERE path = $path";
            cmd.Parameters.AddWithValue("$rating", Math.Clamp(rating, 0, LibraryModule.MaxRating));
            cmd.Parameters.AddWithValue("$path", filePath);
            return await cmd.ExecuteNonQueryAsync(ct) > 0;
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<LibraryModule>> SearchAsync(LibraryQuery query, CancellationToken ct = default)
    {
        using var cmd = _db.CreateCommand();
        var (where, order) = Filter(query, cmd);
        var sql = new StringBuilder($"SELECT {string.Join(", ", Columns.Split(", ").Select(c => "m." + c))} FROM modules m");
        if (where.Count > 0) sql.Append(" WHERE ").Append(string.Join(" AND ", where));
        sql.Append(" ORDER BY ").Append(query.Random ? "random()" : order).Append(" LIMIT $take");
        cmd.Parameters.AddWithValue("$take", Math.Clamp(query.Take, 1, 100_000));
        cmd.CommandText = sql.ToString();

        await _gate.WaitAsync(ct);
        try
        {
            var list = new List<LibraryModule>();
            using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) list.Add(Map(r));
            return list;
        }
        finally { _gate.Release(); }
    }

    public async Task<int> CountAsync(LibraryQuery query, CancellationToken ct = default)
    {
        using var cmd = _db.CreateCommand();
        var (where, _) = Filter(query, cmd);
        cmd.CommandText = "SELECT COUNT(*) FROM modules m" + (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "");
        await _gate.WaitAsync(ct);
        try
        {
            return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
        }
        finally { _gate.Release(); }
    }

    /// <summary>The WHERE clauses and ORDER BY of a search, with their parameters added to <paramref name="cmd"/>.</summary>
    private static (List<string> Where, string Order) Filter(LibraryQuery query, SqliteCommand cmd)
    {
        var where = new List<string>();
        var match = ToFtsQuery(query.Text);
        if (match is not null)
        {
            where.Add("m.id IN (SELECT rowid FROM modules_fts WHERE modules_fts MATCH $match)");
            cmd.Parameters.AddWithValue("$match", match);
        }
        if (!string.IsNullOrWhiteSpace(query.Format))
        {
            where.Add("m.format = $format");
            cmd.Parameters.AddWithValue("$format", query.Format.ToLowerInvariant());
        }
        var order = "m.title COLLATE NOCASE";
        switch (query.View)
        {
            case LibraryView.Favourites:
                where.Add("m.favourite = 1");
                break;
            case LibraryView.RecentlyPlayed:
                where.Add("m.last_played_utc IS NOT NULL");
                order = "m.last_played_utc DESC";
                break;
            case LibraryView.Duplicates:
                where.Add("m.content_hash <> '' AND m.content_hash IN (SELECT content_hash FROM modules WHERE content_hash <> '' GROUP BY content_hash HAVING COUNT(*) > 1)");
                order = "m.content_hash, m.path";
                break;
            case LibraryView.TopRated:
                where.Add("m.rating > 0");
                order = "m.rating DESC, m.title COLLATE NOCASE";
                break;
            case LibraryView.MostPlayed:
                where.Add("m.play_count > 0");
                order = "m.play_count DESC, m.title COLLATE NOCASE";
                break;
        }
        if (query.Rules is { } rules) AddRules(rules, where, cmd);
        return (where, order);
    }

    private static void AddRules(SmartRules rules, List<string> where, SqliteCommand cmd)
    {
        var formats = (rules.Formats ?? []).Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim().ToLowerInvariant()).Distinct().ToList();
        if (formats.Count > 0)
        {
            where.Add("m.format IN (" + string.Join(", ", formats.Select((_, i) => "$rf" + i)) + ")");
            for (var i = 0; i < formats.Count; i++) cmd.Parameters.AddWithValue("$rf" + i, formats[i]);
        }
        if (!string.IsNullOrWhiteSpace(rules.Artist))
        {
            where.Add(@"m.artist LIKE $rartist ESCAPE '\'");
            var escaped = rules.Artist.Trim().Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
            cmd.Parameters.AddWithValue("$rartist", "%" + escaped + "%");
        }
        if (ToFtsQuery(rules.Text) is { } text)
        {
            where.Add("m.id IN (SELECT rowid FROM modules_fts WHERE modules_fts MATCH $rtext)");
            cmd.Parameters.AddWithValue("$rtext", text);
        }
        if (rules.MinRating > 0)
        {
            where.Add("m.rating >= $rrating");
            cmd.Parameters.AddWithValue("$rrating", Math.Clamp(rules.MinRating, 1, LibraryModule.MaxRating));
        }
        if (rules.FavouritesOnly) where.Add("m.favourite = 1");
        switch (rules.Played)
        {
            case PlayedFilter.Never:
                where.Add("m.play_count = 0");
                break;
            case PlayedFilter.NotRecently:
                where.Add("(m.last_played_utc IS NULL OR m.last_played_utc < $rcutoff)");
                cmd.Parameters.AddWithValue("$rcutoff",
                    DateTimeOffset.UtcNow.AddDays(-Math.Max(1, rules.NotPlayedDays)).ToString("O", CultureInfo.InvariantCulture));
                break;
        }
        if (rules.MinMinutes > 0)
        {
            where.Add("m.duration_ms >= $rmin");
            cmd.Parameters.AddWithValue("$rmin", rules.MinMinutes * 60_000L);
        }
        if (rules.MaxMinutes > 0)
        {
            where.Add("m.duration_ms > 0 AND m.duration_ms <= $rmax");
            cmd.Parameters.AddWithValue("$rmax", rules.MaxMinutes * 60_000L);
        }
    }

    public async Task<IReadOnlyList<FormatCount>> GetFormatCountsAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT format, COUNT(*) FROM modules GROUP BY format ORDER BY COUNT(*) DESC, format";
            var list = new List<FormatCount>();
            using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) list.Add(new FormatCount(r.GetString(0), r.GetInt32(1)));
            return list;
        }
        finally { _gate.Release(); }
    }

    public async Task<int> RemoveMissingAsync(Func<string, bool> exists, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var missing = new List<long>();
            using (var cmd = _db.CreateCommand())
            {
                cmd.CommandText = "SELECT id, path FROM modules";
                using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                    if (!exists(r.GetString(1))) missing.Add(r.GetInt64(0));
            }
            using var tx = _db.BeginTransaction();
            foreach (var id in missing)
            {
                using var del = _db.CreateCommand();
                del.Transaction = tx;
                del.CommandText = "DELETE FROM modules WHERE id = $id";
                del.Parameters.AddWithValue("$id", id);
                await del.ExecuteNonQueryAsync(ct);
            }
            tx.Commit();
            return missing.Count;
        }
        finally { _gate.Release(); }
    }

    public async Task<LibraryStatistics> GetStatisticsAsync(int top = 10, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            using var totals = _db.CreateCommand();
            totals.CommandText = """
                SELECT COUNT(*), COUNT(DISTINCT CASE WHEN artist <> '' THEN lower(artist) END), COALESCE(SUM(duration_ms), 0),
                       COALESCE(SUM(size), 0), COALESCE(SUM(play_count), 0), COUNT(CASE WHEN play_count > 0 THEN 1 END),
                       COALESCE(SUM(play_count * duration_ms), 0)
                FROM modules
                """;
            int modules, artists, plays, played;
            long durationMs, bytes, listenMs;
            using (var r = await totals.ExecuteReaderAsync(ct))
            {
                await r.ReadAsync(ct);
                (modules, artists, durationMs, bytes, plays, played, listenMs) =
                    (r.GetInt32(0), r.GetInt32(1), r.GetInt64(2), r.GetInt64(3), r.GetInt32(4), r.GetInt32(5), r.GetInt64(6));
            }

            async Task<IReadOnlyList<StatItem>> Rank(string name, string groupBy)
            {
                using var cmd = _db.CreateCommand();
                cmd.CommandText = $"""
                    SELECT {name}, SUM(play_count), SUM(play_count * duration_ms) FROM modules
                    WHERE play_count > 0 {(groupBy.Length > 0 ? $"AND {groupBy} <> ''" : "")}
                    GROUP BY {(groupBy.Length > 0 ? $"lower({groupBy})" : "id")}
                    ORDER BY SUM(play_count) DESC, SUM(play_count * duration_ms) DESC LIMIT $top
                    """;
                cmd.Parameters.AddWithValue("$top", top);
                var list = new List<StatItem>();
                using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) list.Add(new StatItem(r.GetString(0), r.GetInt32(1), TimeSpan.FromMilliseconds(r.GetInt64(2))));
                return list;
            }

            return new LibraryStatistics(modules, artists, TimeSpan.FromMilliseconds(durationMs), bytes, plays, played,
                TimeSpan.FromMilliseconds(listenMs),
                await Rank("MIN(artist)", "artist"), // of "Skaven" and "skaven", the capitalised
                await Rank("upper(format)", "format"),
                await Rank("title", ""));
        }
        finally { _gate.Release(); }
    }

    public Task<IReadOnlyList<string>> GetPathsAsync(CancellationToken ct = default) => QueryPathsAsync("SELECT path FROM modules", ct);

    public Task<IReadOnlyList<string>> GetPathsWithoutHashAsync(CancellationToken ct = default) =>
        QueryPathsAsync("SELECT path FROM modules WHERE content_hash = ''", ct);

    public async Task SetContentHashAsync(string filePath, string hash, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "UPDATE modules SET content_hash = $hash WHERE path = $path";
            cmd.Parameters.AddWithValue("$hash", hash);
            cmd.Parameters.AddWithValue("$path", filePath);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally { _gate.Release(); }
    }

    public async Task<bool> RemoveAsync(string filePath, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "DELETE FROM modules WHERE path = $path";
            cmd.Parameters.AddWithValue("$path", filePath);
            return await cmd.ExecuteNonQueryAsync(ct) > 0;
        }
        finally { _gate.Release(); }
    }

    private async Task<IReadOnlyList<string>> QueryPathsAsync(string sql, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var paths = new List<string>();
            using var cmd = _db.CreateCommand();
            cmd.CommandText = sql;
            using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) paths.Add(r.GetString(0));
            return paths;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Turns free text into an FTS5 prefix query: every word must match the start of a token.</summary>
    internal static string? ToFtsQuery(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => new string(w.Where(char.IsLetterOrDigit).ToArray()))
            .Where(w => w.Length > 0)
            .Select(w => $"\"{w}\"*")
            .ToList();
        return words.Count == 0 ? null : string.Join(' ', words);
    }

    private static LibraryModule Map(SqliteDataReader r)
    {
        var m = new LibraryModule(
            filePath: r.GetString(1),
            title: r.GetString(2),
            artist: r.GetString(3),
            format: r.GetString(4),
            formatName: r.GetString(5),
            tracker: r.GetString(6),
            channels: r.GetInt32(7),
            duration: TimeSpan.FromMilliseconds(r.GetInt64(8)),
            fileSize: r.GetInt64(9),
            searchText: r.GetString(10),
            addedUtc: DateTimeOffset.Parse(r.GetString(11), CultureInfo.InvariantCulture),
            contentHash: r.GetString(16));
        m.Restore(r.GetInt64(0), ReadDate(r, 12), r.GetInt32(13), r.GetInt64(14) != 0, r.GetInt32(15));
        return m;
    }

    private static DateTimeOffset? ReadDate(SqliteDataReader r, int ordinal) =>
        r.IsDBNull(ordinal) ? null : DateTimeOffset.Parse(r.GetString(ordinal), CultureInfo.InvariantCulture);

    private void Execute(string sql)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public void Dispose()
    {
        _db.Dispose();
        _gate.Dispose();
    }
}
