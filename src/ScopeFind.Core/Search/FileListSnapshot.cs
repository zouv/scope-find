using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ScopeFind.Core.Configuration;
using ScopeFind.Core.Indexing;

namespace ScopeFind.Core.Search;

/// <summary>A private SQLite temporary DB; no listed path is accessed or enrolled in the live index.</summary>
public sealed class FileListSnapshot : IAsyncDisposable
{
    private const int MaxRecords = 2_000_000;
    private readonly IndexDatabase database;
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim gate = new(1, 1);
    private int disposed;

    private FileListSnapshot(string path, IndexDatabase database, int rows, int skipped)
    { FileName = path; this.database = database; RowsRead = rows; Skipped = skipped; }

    public string FileName { get; }
    public int RowsRead { get; }
    public int Skipped { get; }

    public static Task<FileListSnapshot> OpenAsync(string file, CancellationToken token = default) => Task.Run(() => Load(file, token), token);
    public Task<SearchPage> SearchAsync(SearchRequest request, CancellationToken token = default) => RunAsync(t => database.Search(request, t), token);
    public Task<long> CountAsync(SearchRequest request, CancellationToken token = default) => RunAsync(t => database.Count(request, t), token);
    public Task<long> ExportAsync(SearchRequest request, string destination, ResultFormat format, CancellationToken token = default) =>
        PathRules.Comparer.Equals(FileName, Path.GetFullPath(destination)) ? throw new IOException("不能覆盖当前打开的 EFU 源文件。") :
        RunAsync(t => database.Export(request, destination, format, t), token);

    private async Task<T> RunAsync<T>(Func<CancellationToken, T> run, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        await gate.WaitAsync(linked.Token).ConfigureAwait(false);
        try { return await Task.Run(() => run(linked.Token), linked.Token).ConfigureAwait(false); }
        finally { gate.Release(); }
    }

    private static FileListSnapshot Load(string file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        file = PathRules.Normalize(file);
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan);
        if (stream.Length > 1024L * 1024 * 1024) throw new InvalidDataException("EFU 文件不能超过 1 GiB。");
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true, bufferSize: 32 * 1024);
        using var rows = BoundedCsv.Read(reader).GetEnumerator();
        if (!rows.MoveNext()) throw new InvalidDataException("EFU 没有表头。");
        var header = BoundedCsv.Header(rows.Current);
        if (!header.ContainsKey("Filename")) throw new InvalidDataException("EFU 必须包含 Filename 列。");
        var directory = Path.GetDirectoryName(file)!;
        var accepted = 0;
        var skipped = 0;
        var db = new IndexDatabase(null);
        try
        {
            var batch = new List<EntryData>(1024);
            while (rows.MoveNext())
            {
                token.ThrowIfCancellationRequested();
                if (accepted + skipped >= MaxRecords) throw new InvalidDataException("EFU 最多支持 200 万条记录。");
                EntryData? entry;
                try { entry = ResultFiles.ParseEfu(directory, header, rows.Current); }
                catch (FormatException) { entry = null; }
                if (entry is not { } item) { ++skipped; continue; }
                ++accepted;
                batch.Add(item);
                if (batch.Count == 1024) Flush();
            }
            Flush();
            return new(file, db, accepted, skipped);

            void Flush()
            {
                db.UpsertBatch("efu", false, batch, token);
                batch.Clear();
            }
        }
        catch { db.Dispose(); throw; }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        lifetime.Cancel();
        await gate.WaitAsync().ConfigureAwait(false);
        database.Dispose();
        gate.Dispose();
        lifetime.Dispose();
    }
}
