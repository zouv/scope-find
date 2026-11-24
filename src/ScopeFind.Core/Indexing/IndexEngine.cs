using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ScopeFind.Core.Configuration;
using ScopeFind.Core.Search;

namespace ScopeFind.Core.Indexing;

public enum IndexStage { Waiting, Scanning, Ready, Stale, Unavailable, NotMonitored }
public sealed record FolderStatus(string Path, IndexStage Stage, string? Detail);
public sealed record IndexStatus(IReadOnlyList<FolderStatus> Folders, bool RowsChanged, string? Error = null)
{
    public static IndexStatus Empty { get; } = new(Array.Empty<FolderStatus>(), false);
}

/// <summary>One writer loop, bounded watcher mailbox, independent cancellable query reader.</summary>
public sealed class IndexEngine : IAsyncDisposable
{
    private const int MailboxLimit = 4096;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PulseDelay = TimeSpan.FromMinutes(1);
    private readonly string profile;
    private readonly string databasePath;
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim signal = new(0, 1);
    private readonly SemaphoreSlim queryGate = new(1, 1);
    private readonly SemaphoreSlim exportGate = new(1, 1);
    private readonly ConcurrentQueue<Work> commands = new();
    private readonly object pendingLock = new();
    private readonly List<RootState> states = [];
    private readonly Task loop;
    private IndexDatabase? database;
    private DirectoryScanner scanner = null!;
    private IndexStatus status = IndexStatus.Empty;
    private Exception? terminalError;
    private bool stopping;

    public IndexEngine(string profileDirectory, string indexFile)
    {
        profile = PathRules.Normalize(profileDirectory);
        databasePath = Path.GetFullPath(indexFile);
        loop = Task.Run(RunAsync);
    }

    public event Action<IndexStatus>? Changed;
    public IndexStatus Status => Volatile.Read(ref status);

    public Task ApplyAsync(ScopeSettings settings) => Enqueue(new ScopePlan(settings.Normalize(), profile));
    public Task RefreshAsync() => Enqueue(null);

    // Reset rows transactionally on the sole writer. The rebuild scan proceeds in the background.
    public Task RebuildAsync() => Enqueue(null, rebuild: true);

    private Task Enqueue(ScopePlan? plan, bool rebuild = false)
    {
        var work = new Work(plan, rebuild);
        lock (pendingLock)
        {
            if (terminalError is { } error) return Task.FromException(error);
            ObjectDisposedException.ThrowIf(stopping, this);
            commands.Enqueue(work);
            Wake();
        }
        return work.Done.Task;
    }

    public Task<SearchPage> SearchAsync(SearchRequest request, CancellationToken token = default) =>
        ReadAsync(queryGate, (db, cancel) => db.Search(request, cancel), token);

    public Task<long> CountAsync(SearchRequest request, CancellationToken token = default) =>
        ReadAsync(exportGate, (db, cancel) => db.Count(request, cancel), token);

    public Task<long> ExportAsync(SearchRequest request, string destination, ResultFormat format, CancellationToken token = default)
    {
        destination = PathRules.Normalize(Path.GetFullPath(destination));
        if (PathRules.IsUnder(destination, profile) || PathRules.Comparer.Equals(destination, profile) || PathRules.Comparer.Equals(destination, databasePath))
            return Task.FromException<long>(new IOException("不能把导出文件写进程序配置目录或覆盖索引文件。"));
        return ReadAsync(exportGate, (db, cancel) => db.Export(request, destination, format, cancel), token);
    }

    private async Task<T> ReadAsync<T>(SemaphoreSlim gate, Func<IndexDatabase, CancellationToken, T> execute, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        await gate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            var db = Volatile.Read(ref database) ?? throw new InvalidOperationException("索引尚未就绪。");
            return await Task.Run(() => execute(db, linked.Token), linked.Token).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    private async Task RunAsync()
    {
        var token = lifetime.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            var store = new IndexDatabase(databasePath);
            Volatile.Write(ref database, store);
            scanner = new(store, () => Publish(true));
            while (!token.IsCancellationRequested)
            {
                while (commands.TryDequeue(out var work))
                {
                    try
                    {
                        if (work.Plan is { } plan) ApplyPlan(store, plan);
                        else
                        {
                            if (work.Rebuild) store.ClearEntries(token);
                            foreach (var state in states) Schedule(state);
                        }
                        Publish(work.Plan is not null || work.Rebuild);
                        work.Done.TrySetResult();
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    { work.Done.TrySetCanceled(token); throw; }
                    catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
                    { work.Done.TrySetException(ex); }
                }

                var now = DateTime.UtcNow;
                var progressed = false;
                foreach (var state in states)
                {
                    token.ThrowIfCancellationRequested();
                    var overflow = HasOverflow(state);
                    if (overflow || state.Due <= now)
                    {
                        ScanRoot(state, token);
                        progressed = true;
                        break; // Give configuration commands priority between roots.
                    }
                    if (state.ProbeDue <= now) ProbeRoot(state);
                }
                if (progressed) continue;

                if (TakeEvents())
                {
                    // Collapse editors' rename/write bursts without any polling at idle.
                    await Task.Delay(90, token).ConfigureAwait(false);
                    foreach (var state in states)
                    {
                        token.ThrowIfCancellationRequested();
                        var events = Drain(state);
                        if (events is null) continue;
                        var healthy = scanner.ApplyChanges(state.Rule, events, token, out var changed);
                        if (!healthy) SetStale(state, "有路径暂不可校准，保留上次结果。");
                        if (changed || !healthy) Publish(changed);
                    }
                    continue;
                }

                var due = states.Count == 0 ? DateTime.MaxValue : states.Min(r => r.Due < r.ProbeDue ? r.Due : r.ProbeDue);
                if (due == DateTime.MaxValue) await signal.WaitAsync(token).ConfigureAwait(false);
                else await signal.WaitAsync(TimeSpan.FromMilliseconds(Math.Clamp((due - DateTime.UtcNow).TotalMilliseconds, 1, int.MaxValue - 1)), token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            lock (pendingLock) terminalError = ex;
            Publish(false, "索引后台任务已停止：" + ex.Message);
        }
        finally
        {
            foreach (var state in states) CloseWatcher(state);
            while (commands.TryDequeue(out var work))
            {
                if (terminalError is { } error) work.Done.TrySetException(error);
                else work.Done.TrySetCanceled(token);
            }
        }
    }

    private void ApplyPlan(IndexDatabase store, ScopePlan plan)
    {
        store.SyncScopes(plan.Roots);
        var saved = states.ToDictionary(s => s.Rule.Key, StringComparer.Ordinal);
        states.Clear();
        foreach (var root in plan.Roots)
        {
            if (saved.Remove(root.Key, out var old))
            {
                if (old.Rule.Fingerprint == root.Fingerprint && old.Rule.Settings.Monitor == root.Settings.Monitor &&
                    old.Rule.Settings.RescanMinutes == root.Settings.RescanMinutes)
                { states.Add(old); continue; }
                CloseWatcher(old);
            }
            states.Add(new(root));
        }
        foreach (var old in saved.Values) CloseWatcher(old);
    }

    private static void Schedule(RootState state)
    {
        state.Due = DateTime.MinValue;
        state.ProbeDue = DateTime.MaxValue;
        state.Stage = IndexStage.Waiting;
        state.Detail = null;
    }

    private void ScanRoot(RootState state, CancellationToken token)
    {
        state.Due = state.ProbeDue = DateTime.MaxValue;
        state.Stage = IndexStage.Scanning;
        state.Detail = null;
        Publish(false);
        try
        {
            if (state.Rule.Private(state.Rule.Path)) throw new IOException("不能索引 ScopeFind 自己的数据目录。");
            PathRules.ProbeDirectory(state.Rule.Path);
            if (HasOverflow(state)) CloseWatcher(state);
            EnsureWatcher(state);
            var complete = scanner.Scan(state.Rule, state.Rule.Path, null, token);
            if (!complete) SetStale(state, "部分目录无法读取；未删除旧索引记录。");
            else
            {
                state.Stage = state.Watcher is null ? IndexStage.NotMonitored : IndexStage.Ready;
                state.Detail = state.Watcher is null ? state.Rule.Settings.Monitor ? "监听不可用，将定期校准。" : "目录监听已关闭。" : null;
                if (state.Rule.Settings.RescanMinutes != 0) state.Due = DateTime.UtcNow.AddMinutes(state.Rule.Settings.RescanMinutes);
                if (state.Watcher is not null) state.ProbeDue = DateTime.UtcNow + PulseDelay;
                else if (state.Rule.Settings.Monitor) state.Due = Earlier(state.Due, DateTime.UtcNow.AddMinutes(2));
            }
        }
        catch (Exception ex) when (DirectoryScanner.IsIo(ex))
        {
            CloseWatcher(state);
            SetUnavailable(state);
        }
        catch (SqliteException ex) { SetStale(state, "索引写入失败：" + ex.Message); }
        Publish(true);
    }

    private void ProbeRoot(RootState state)
    {
        try
        {
            PathRules.ProbeDirectory(state.Rule.Path);
            state.ProbeDue = DateTime.UtcNow + PulseDelay;
        }
        catch (Exception ex) when (DirectoryScanner.IsIo(ex))
        {
            CloseWatcher(state);
            SetUnavailable(state);
            Publish(false);
        }
    }

    private static void SetUnavailable(RootState s)
    {
        s.Stage = IndexStage.Unavailable;
        s.Detail = "目录不可访问、已离线或为重解析点；保留上次结果。";
        s.ProbeDue = DateTime.MaxValue;
        s.Due = s.Rule.Settings.Monitor || s.Rule.Settings.RescanMinutes > 0 ? DateTime.UtcNow + RetryDelay : DateTime.MaxValue;
    }

    private static void SetStale(RootState s, string detail)
    {
        s.Stage = IndexStage.Stale;
        s.Detail = detail;
        s.Due = DateTime.UtcNow + RetryDelay;
    }

    private static DateTime Earlier(DateTime x, DateTime y) => x < y ? x : y;

    private void EnsureWatcher(RootState state)
    {
        if (!state.Rule.Settings.Monitor || state.Watcher is not null) return;
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(state.Rule.Path)
            {
                IncludeSubdirectories = state.Rule.Settings.MaxDepth != 1,
                InternalBufferSize = 16 * 1024,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.Attributes | NotifyFilters.CreationTime
            };
            var stamp = state.WatchStamp;
            watcher.Created += (_, e) => Mark(state, stamp, e.FullPath, true);
            watcher.Changed += (_, e) => Mark(state, stamp, e.FullPath, false);
            watcher.Deleted += (_, e) => Mark(state, stamp, e.FullPath, true);
            watcher.Renamed += (_, e) => { Mark(state, stamp, e.OldFullPath, true); Mark(state, stamp, e.FullPath, true); };
            watcher.Error += (_, _) => Mark(state, stamp, null, true);
            state.Watcher = watcher;
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (DirectoryScanner.IsIo(ex) || ex is ArgumentException or PlatformNotSupportedException)
        {
            if (state.Watcher is not null) CloseWatcher(state);
            else watcher?.Dispose();
        }
    }

    private void Mark(RootState state, int stamp, string? path, bool structural)
    {
        try
        {
            if (path is not null && (!state.Rule.MayReach(path) || PathRules.Comparer.Equals(path, state.Rule.Path))) return;
        }
        catch (IOException) { path = null; } // Request a conservative reconciliation after a matching timeout.
        lock (pendingLock)
        {
            if (stopping || stamp != state.WatchStamp || state.Overflow) return;
            if (path is null || state.Events.Count >= MailboxLimit)
            {
                state.Overflow = true;
                state.Events.Clear();
            }
            else state.Events[path] = structural || state.Events.GetValueOrDefault(path);
            Wake();
        }
    }

    private bool HasOverflow(RootState state)
    {
        lock (pendingLock) return state.Overflow;
    }

    private bool TakeEvents()
    {
        lock (pendingLock) return states.Any(s => s.Overflow || s.Events.Count > 0);
    }

    private Dictionary<string, bool>? Drain(RootState state)
    {
        lock (pendingLock)
        {
            if (state.Overflow || state.Events.Count == 0) return null;
            var result = state.Events;
            state.Events = new(PathRules.Comparer);
            return result;
        }
    }

    private void CloseWatcher(RootState state)
    {
        lock (pendingLock)
        {
            ++state.WatchStamp;
            state.Events.Clear();
            state.Overflow = false;
        }
        state.Watcher?.Dispose();
        state.Watcher = null;
    }

    private void Wake()
    {
        // Every producer holds pendingLock; a pending pulse already wakes the consumer.
        if (signal.CurrentCount == 0) signal.Release();
    }

    private void Publish(bool rowsChanged, string? error = null)
    {
        var snapshot = new IndexStatus(states.Select(s => new FolderStatus(s.Rule.Path, s.Stage, s.Detail)).ToArray(), rowsChanged, error);
        Volatile.Write(ref status, snapshot);
        Changed?.Invoke(snapshot);
    }

    public async ValueTask DisposeAsync()
    {
        lock (pendingLock)
        {
            if (stopping) return;
            stopping = true;
        }
        lifetime.Cancel();
        await loop.ConfigureAwait(false);
        await queryGate.WaitAsync().ConfigureAwait(false);
        await exportGate.WaitAsync().ConfigureAwait(false);
        database?.Dispose();
        signal.Dispose();
        queryGate.Dispose();
        exportGate.Dispose();
        lifetime.Dispose();
    }

    private sealed class Work(ScopePlan? plan, bool rebuild)
    {
        internal ScopePlan? Plan { get; } = plan;
        internal bool Rebuild { get; } = rebuild;
        internal TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class RootState(ScopeRule rule)
    {
        internal ScopeRule Rule { get; } = rule;
        internal FileSystemWatcher? Watcher { get; set; }
        internal int WatchStamp { get; set; }
        internal bool Overflow { get; set; }
        internal Dictionary<string, bool> Events { get; set; } = new(PathRules.Comparer);
        internal DateTime Due { get; set; } = DateTime.MinValue;
        internal DateTime ProbeDue { get; set; } = DateTime.MaxValue;
        internal IndexStage Stage { get; set; } = IndexStage.Waiting;
        internal string? Detail { get; set; }
    }
}
