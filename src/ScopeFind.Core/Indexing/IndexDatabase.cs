using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Microsoft.Data.Sqlite;
using ScopeFind.Core.Search;
using SQLitePCL;

namespace ScopeFind.Core.Indexing;

internal readonly record struct EntryData(string FullPath, string Name, string Parent, bool IsDirectory,
    long? SizeBytes, DateTime? ModifiedUtc, DateTime? CreatedUtc, FileAttributes? Attributes);

internal sealed class IndexDatabase : IDisposable
{
    private const int SchemaVersion = 3;
    private readonly string? readConnection;
    private readonly SqliteConnection writer;
    private static readonly delegate_progress CancelRead = state => state is CancellationToken token && token.IsCancellationRequested ? 1 : 0;

    internal IndexDatabase(string? path)
    {
        if (path is not null) Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var builder = new SqliteConnectionStringBuilder { DataSource = path ?? "", Pooling = false, DefaultTimeout = 3 };
        writer = new(builder.ToString());
        try
        {
            writer.Open();
            using var version = writer.CreateCommand();
            version.CommandText = "PRAGMA user_version";
            var currentVersion = (long)version.ExecuteScalar()!;
            if (currentVersion < 0 || currentVersion > SchemaVersion)
                throw new InvalidDataException("索引格式与当前版本不兼容。关闭程序后移动旧索引文件即可重建。");
            using var setup = writer.CreateCommand();
            setup.CommandText = path is null ? "PRAGMA journal_mode=MEMORY" : "PRAGMA journal_mode=WAL";
            setup.ExecuteNonQuery();
            using var tx = writer.BeginTransaction();
            if (currentVersion == 1)
                Execute(tx, """
                    ALTER TABLE entries ADD COLUMN created_ticks INTEGER;
                    ALTER TABLE entries ADD COLUMN attributes INTEGER;
                    ALTER TABLE entries ADD COLUMN path_depth INTEGER NOT NULL DEFAULT 0;
                    UPDATE entries SET path_depth=length(path_key)-length(replace(path_key, char($separator), ''))-
                        CASE WHEN substr(path_key,1,2)=char($separator)||char($separator) THEN 4 ELSE 1 END;
                    """, ("$separator", (int)PathRules.Sep));
            // SQLite already appends rowid to each secondary index. Avoid duplicating the long absolute key in all of them.
            if (currentVersion is 1 or 2)
                Execute(tx, """
                    DROP INDEX IF EXISTS entries_name;
                    DROP INDEX IF EXISTS entries_parent;
                    DROP INDEX IF EXISTS entries_extension;
                    DROP INDEX IF EXISTS entries_date;
                    DROP INDEX IF EXISTS entries_size;
                    DROP INDEX IF EXISTS entries_scope;
                    DROP INDEX IF EXISTS entries_created;
                    """);
            using var schema = writer.CreateCommand();
            schema.Transaction = tx;
            schema.CommandText = """
                PRAGMA cache_size=-4096;
                PRAGMA temp_store=FILE;
                PRAGMA temp.cache_size=-2048;
                CREATE TEMP TABLE IF NOT EXISTS observed(path_key TEXT PRIMARY KEY) WITHOUT ROWID;
                CREATE TABLE IF NOT EXISTS scopes(
                    scope_key TEXT PRIMARY KEY, fingerprint TEXT NOT NULL
                ) WITHOUT ROWID;
                CREATE TABLE IF NOT EXISTS entries(
                    path_key TEXT PRIMARY KEY, full_path TEXT NOT NULL, name TEXT NOT NULL,
                    name_key TEXT NOT NULL, parent_path TEXT NOT NULL, parent_key TEXT NOT NULL,
                    kind INTEGER NOT NULL, extension_key TEXT NOT NULL, size_bytes INTEGER,
                    modified_ticks INTEGER NOT NULL, scope_key TEXT NOT NULL,
                    created_ticks INTEGER, attributes INTEGER, path_depth INTEGER NOT NULL
                );
                CREATE INDEX IF NOT EXISTS entries_name ON entries(name_key);
                CREATE INDEX IF NOT EXISTS entries_parent ON entries(parent_key,name_key);
                CREATE INDEX IF NOT EXISTS entries_extension ON entries(extension_key,name_key);
                CREATE INDEX IF NOT EXISTS entries_date ON entries(modified_ticks,name_key);
                CREATE INDEX IF NOT EXISTS entries_size ON entries(size_bytes,name_key);
                CREATE INDEX IF NOT EXISTS entries_scope ON entries(scope_key);
                CREATE INDEX IF NOT EXISTS entries_created ON entries(created_ticks,name_key);
                PRAGMA user_version=3;
                """;
            schema.ExecuteNonQuery();
            tx.Commit();
            setup.CommandText = "PRAGMA synchronous=NORMAL";
            setup.ExecuteNonQuery();
        }
        catch { writer.Dispose(); throw; }
        builder.Mode = SqliteOpenMode.ReadOnly;
        builder.Pooling = true;
        readConnection = path is null ? null : builder.ToString();
    }

    // Clear changed/removed scopes before publishing the settings snapshot (no stale out-of-scope rows).
    internal void SyncScopes(IReadOnlyList<ScopeRule> rules)
    {
        using var tx = writer.BeginTransaction();
        var prior = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var cmd = writer.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT scope_key,fingerprint FROM scopes";
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) prior.Add(reader.GetString(0), reader.GetString(1));
        }

        foreach (var rule in rules)
        {
            if (prior.Remove(rule.Key, out var existing) && existing == rule.Fingerprint) continue;
            Execute(tx, "DELETE FROM entries WHERE scope_key=$scope", ("$scope", rule.Key));
            Execute(tx, "INSERT OR REPLACE INTO scopes(scope_key,fingerprint) VALUES($scope,$fingerprint)",
                ("$scope", rule.Key), ("$fingerprint", rule.Fingerprint));
        }
        foreach (var key in prior.Keys)
        {
            Execute(tx, "DELETE FROM entries WHERE scope_key=$scope", ("$scope", key));
            Execute(tx, "DELETE FROM scopes WHERE scope_key=$scope", ("$scope", key));
        }
        tx.Commit();
    }

    internal void ClearEntries(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var tx = writer.BeginTransaction();
        Execute(tx, "DELETE FROM entries");
        token.ThrowIfCancellationRequested();
        tx.Commit();
    }

    internal void UpsertBatch(string scope, bool reconcile, IReadOnlyList<EntryData> entries, CancellationToken token)
    {
        if (entries.Count == 0) return;
        using var tx = writer.BeginTransaction();
        WriteBatch(tx, scope, reconcile, entries, token);
        tx.Commit();
    }

    internal bool ApplyChanges(string scope, IReadOnlyList<string> removals, IReadOnlyList<EntryData> entries, CancellationToken token)
    {
        if (removals.Count == 0 && entries.Count == 0) return false;
        var changes = 0;
        using var tx = writer.BeginTransaction();
        foreach (var path in removals)
        {
            token.ThrowIfCancellationRequested();
            changes += RemoveTree(tx, scope, path);
        }
        if (entries.Count != 0) changes += WriteBatch(tx, scope, false, entries, token);
        tx.Commit();
        return changes != 0;
    }

    private int WriteBatch(SqliteTransaction tx, string scope, bool reconcile, IReadOnlyList<EntryData> entries, CancellationToken token)
    {
        using var cmd = writer.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO entries(path_key,full_path,name,name_key,parent_path,parent_key,kind,extension_key,size_bytes,modified_ticks,scope_key,created_ticks,attributes,path_depth)
            VALUES($key,$path,$name,$nameKey,$parent,$parentKey,$kind,$ext,$size,$time,$scope,$created,$attributes,$depth)
            ON CONFLICT(path_key) DO UPDATE SET full_path=excluded.full_path,name=excluded.name,
                name_key=excluded.name_key,parent_path=excluded.parent_path,parent_key=excluded.parent_key,
                kind=excluded.kind,extension_key=excluded.extension_key,size_bytes=excluded.size_bytes,
                modified_ticks=excluded.modified_ticks,scope_key=excluded.scope_key,
                created_ticks=excluded.created_ticks,attributes=excluded.attributes,path_depth=excluded.path_depth
            WHERE entries.full_path<>excluded.full_path OR entries.kind<>excluded.kind OR
                entries.size_bytes IS NOT excluded.size_bytes OR entries.modified_ticks<>excluded.modified_ticks OR
                entries.scope_key<>excluded.scope_key OR entries.created_ticks IS NOT excluded.created_ticks OR
                entries.attributes IS NOT excluded.attributes OR entries.path_depth<>excluded.path_depth;
            """;
        var key = cmd.Parameters.Add("$key", SqliteType.Text);
        var path = cmd.Parameters.Add("$path", SqliteType.Text);
        var name = cmd.Parameters.Add("$name", SqliteType.Text);
        var nameKey = cmd.Parameters.Add("$nameKey", SqliteType.Text);
        var parent = cmd.Parameters.Add("$parent", SqliteType.Text);
        var parentKey = cmd.Parameters.Add("$parentKey", SqliteType.Text);
        var kind = cmd.Parameters.Add("$kind", SqliteType.Integer);
        var extension = cmd.Parameters.Add("$ext", SqliteType.Text);
        var size = cmd.Parameters.Add("$size", SqliteType.Integer);
        var date = cmd.Parameters.Add("$time", SqliteType.Integer);
        var created = cmd.Parameters.Add("$created", SqliteType.Integer);
        var attributes = cmd.Parameters.Add("$attributes", SqliteType.Integer);
        var depth = cmd.Parameters.Add("$depth", SqliteType.Integer);
        cmd.Parameters.AddWithValue("$scope", scope);
        cmd.Prepare();
        using var observe = reconcile ? writer.CreateCommand() : null;
        SqliteParameter? observedKey = null;
        if (observe is not null)
        {
            observe.Transaction = tx;
            observe.CommandText = "INSERT OR IGNORE INTO observed(path_key) VALUES($key)";
            observedKey = observe.Parameters.Add("$key", SqliteType.Text);
            observe.Prepare();
        }
        var changes = 0;
        string? lastParent = null, lastParentKey = null;
        var lastDepth = 0;
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (!string.Equals(lastParent, entry.Parent, StringComparison.Ordinal))
            {
                lastParent = entry.Parent;
                lastParentKey = PathRules.Key(entry.Parent);
                lastDepth = PathRules.Depth(entry.Parent);
            }
            key.Value = PathRules.Key(entry.FullPath);
            path.Value = entry.FullPath;
            name.Value = entry.Name;
            nameKey.Value = PathRules.Key(entry.Name);
            parent.Value = entry.Parent;
            parentKey.Value = lastParentKey;
            kind.Value = entry.IsDirectory ? 1 : 0;
            extension.Value = entry.IsDirectory ? "" : Path.GetExtension(entry.Name).TrimStart('.').ToUpperInvariant();
            size.Value = entry.SizeBytes is { } bytes ? bytes : DBNull.Value;
            date.Value = entry.ModifiedUtc?.Ticks ?? 0L;
            created.Value = entry.CreatedUtc is { } birth ? birth.Ticks : DBNull.Value;
            attributes.Value = entry.Attributes is { } flags ? (long)(uint)flags : DBNull.Value;
            depth.Value = lastDepth;
            changes += cmd.ExecuteNonQuery();
            if (observe is not null)
            {
                observedKey!.Value = key.Value;
                observe.ExecuteNonQuery();
            }
        }
        return changes;
    }

    internal bool ContainsDirectory(string scope, string path)
    {
        using var cmd = writer.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM entries WHERE path_key=$key AND scope_key=$scope AND kind=1";
        cmd.Parameters.AddWithValue("$key", PathRules.Key(path));
        cmd.Parameters.AddWithValue("$scope", scope);
        return cmd.ExecuteScalar() is not null;
    }

    private int RemoveTree(SqliteTransaction tx, string scope, string path)
    {
        var key = PathRules.Key(path);
        var prefix = PathRules.Prefix(key);
        var exact = Execute(tx, "DELETE FROM entries WHERE path_key=$key AND scope_key=$scope",
            ("$key", key), ("$scope", scope));
        return exact + Execute(tx, "DELETE FROM entries WHERE path_key>=$from AND path_key<$to AND scope_key=$scope",
            ("$from", prefix), ("$to", PathRules.PrefixEnd(prefix)), ("$scope", scope));
    }

    internal bool BeginScan(string scope, string? subTree)
    {
        using var cmd = writer.CreateCommand();
        cmd.CommandText = "DELETE FROM observed";
        cmd.ExecuteNonQuery();
        cmd.CommandText = "SELECT 1 FROM entries WHERE scope_key=$scope";
        cmd.Parameters.AddWithValue("$scope", scope);
        if (subTree is not null)
        {
            var prefix = PathRules.Prefix(PathRules.Key(subTree));
            cmd.CommandText += " AND path_key>=$from AND path_key<$to";
            cmd.Parameters.AddWithValue("$from", prefix);
            cmd.Parameters.AddWithValue("$to", PathRules.PrefixEnd(prefix));
        }
        cmd.CommandText += " LIMIT 1";
        return cmd.ExecuteScalar() is not null;
    }

    internal void PruneUnseen(string scope, string? subTree)
    {
        const string unseen = " AND NOT EXISTS(SELECT 1 FROM observed WHERE observed.path_key=entries.path_key)";
        using var tx = writer.BeginTransaction();
        if (subTree is null)
            Execute(tx, "DELETE FROM entries WHERE scope_key=$scope" + unseen, ("$scope", scope));
        else
        {
            var prefix = PathRules.Prefix(PathRules.Key(subTree));
            Execute(tx, "DELETE FROM entries WHERE path_key>=$from AND path_key<$to AND scope_key=$scope" + unseen,
                ("$from", prefix), ("$to", PathRules.PrefixEnd(prefix)), ("$scope", scope));
        }
        tx.Commit();
    }

    private int Execute(SqliteTransaction tx, string statement, params (string Name, object Value)[] args)
    {
        using var cmd = writer.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = statement;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        return cmd.ExecuteNonQuery();
    }

    internal SearchPage Search(SearchRequest request, CancellationToken token)
    {
        var timer = Stopwatch.StartNew();
        var query = QueryParser.Parse(request);
        var offset = Math.Max(0, request.Offset);
        var capacity = Math.Clamp(request.Limit, 1, 5_000);
        var remaining = query.Limit is { } limit ? Math.Max(0, limit - offset) : int.MaxValue;
        var take = Math.Min(capacity, remaining);
        if (take == 0) return new([], false, timer.Elapsed);
        var items = new List<SearchEntry>(Math.Min(256, take));
        // Probe one extra row only if count: would allow the next page.
        var hasMore = false;
        ReadRows(request, query, take < remaining ? take + 1 : take, offset, e =>
        {
            if (items.Count == take) hasMore = true;
            else items.Add(e);
        }, token);
        return new(items, hasMore, timer.Elapsed);
    }

    internal long Export(SearchRequest request, string destination, ResultFormat format, CancellationToken token)
    {
        var query = QueryParser.Parse(request);
        return ResultFiles.WriteQuery(destination, format,
            emit => ReadRows(request, query, query.Limit ?? -1, 0, emit, token), token);
    }

    internal long Count(SearchRequest request, CancellationToken token)
    {
        var query = QueryParser.Parse(request);
        return ReadQuery(query, token, cmd =>
        {
            cmd.CommandText = $"SELECT count(*) FROM (SELECT 1 FROM entries WHERE {query.Predicate} LIMIT $limit)";
            cmd.Parameters.AddWithValue("$limit", query.Limit ?? -1);
            return (long)cmd.ExecuteScalar()!;
        });
    }

    private long ReadRows(SearchRequest request, QuerySql query, long limit, int offset, Action<SearchEntry> accept, CancellationToken token) =>
        ReadQuery(query, token, cmd =>
        {
            cmd.CommandText = $"""
                SELECT name,parent_path,size_bytes,modified_ticks,kind,created_ticks,attributes FROM entries
                WHERE {query.Predicate} ORDER BY {Order(request.Sort, request.Descending)} LIMIT $limit OFFSET $offset
                """;
            cmd.Parameters.AddWithValue("$limit", limit);
            cmd.Parameters.AddWithValue("$offset", offset);
            using var reader = cmd.ExecuteReader();
            long count = 0;
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                accept(new(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetInt64(2),
                    ReadDate(3), reader.GetInt32(4) != 0, ReadDate(5),
                    reader.IsDBNull(6) ? null : (FileAttributes)(uint)reader.GetInt64(6)));
                ++count;
            }
            return count;

            DateTime? ReadDate(int c) => !reader.IsDBNull(c) && reader.GetInt64(c) > 0
                ? new DateTime(reader.GetInt64(c), DateTimeKind.Utc) : null;
        });

    private T ReadQuery<T>(QuerySql query, CancellationToken token, Func<SqliteCommand, T> execute)
    {
        token.ThrowIfCancellationRequested();
        using var readerConnection = readConnection is null ? null : new SqliteConnection(readConnection);
        var db = readerConnection ?? writer;
        if (readerConnection is not null)
        {
            db.Open();
            using var pragma = db.CreateCommand();
            pragma.CommandText = "PRAGMA cache_size=-4096; PRAGMA temp_store=FILE; PRAGMA temp.cache_size=-2048";
            pragma.ExecuteNonQuery();
        }
        var timedOut = false;
        if (query.Matchers.Count != 0)
            db.CreateFunction<long, string, long>("scope_match", (i, value) =>
            {
                token.ThrowIfCancellationRequested();
                try { return query.Matchers[(int)i](value) ? 1L : 0L; }
                catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { timedOut = true; throw; }
            }, isDeterministic: true);
        try
        {
            raw.sqlite3_progress_handler(db.Handle!, 1000, CancelRead, token);
            using var cmd = db.CreateCommand();
            foreach (var (key, value) in query.Arguments) cmd.Parameters.AddWithValue(key, value);
            var result = execute(cmd);
            token.ThrowIfCancellationRequested();
            return result;
        }
        catch (SqliteException) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        catch (SqliteException) when (timedOut) { throw new QuerySyntaxException("匹配正则超时。请简化表达式或先缩小范围。"); }
        finally
        {
            raw.sqlite3_progress_handler(db.Handle!, 0, null, null);
            if (query.Matchers.Count != 0) db.CreateFunction<long, string, long>("scope_match", null);
        }
    }

    private static string Order(SearchSort sort, bool descending)
    {
        var dir = descending ? " DESC" : " ASC";
        var first = sort switch { SearchSort.ParentPath => "parent_key", SearchSort.Size => "size_bytes",
            SearchSort.Modified => "modified_ticks", SearchSort.Created => "created_ticks", SearchSort.Extension => "extension_key", _ => null };
        return (first is null ? "" : first + dir + ",") + "name_key" + dir + ",rowid" + dir;
    }

    public void Dispose()
    {
        writer.Dispose();
        if (readConnection is null) return;
        using var reader = new SqliteConnection(readConnection);
        SqliteConnection.ClearPool(reader);
    }
}
