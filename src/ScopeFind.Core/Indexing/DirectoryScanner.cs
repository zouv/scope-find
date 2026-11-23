using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;
using System.Threading;

namespace ScopeFind.Core.Indexing;

internal sealed class DirectoryScanner(IndexDatabase database, Action progress)
{
    private static readonly EnumerationOptions Enumeration = new()
    {
        AttributesToSkip = 0, IgnoreInaccessible = false, RecurseSubdirectories = false,
        ReturnSpecialDirectories = false, BufferSize = 16 * 1024
    };

    // A complete walk is required before unseen rows can be removed. Access errors mean stale, not deleted.
    internal bool Scan(ScopeRule rule, string start, EntryData? initial, CancellationToken token)
    {
        var subTree = initial is null ? null : start;
        var reconcile = database.BeginScan(rule.Key, subTree);
        var pending = new Stack<(string Path, int Depth)>();
        var batch = new List<EntryData>(768);
        var clock = Stopwatch.StartNew();
        var first = true;
        var complete = true;
        var changes = 0;
        var signal = Stopwatch.StartNew();
        pending.Push((start, rule.DepthOf(start)));
        if (initial is { } entry) batch.Add(entry);
        while (pending.TryPop(out var node))
        {
            token.ThrowIfCancellationRequested();
            if (!rule.CanRecurse(node.Depth)) continue;
            try
            {
                if (!PathRules.IsUncRoot(node.Path) && (File.GetAttributes(node.Path) & FileAttributes.ReparsePoint) != 0)
                    continue;
                var source = new FileSystemEnumerable<Candidate>(node.Path, (ref FileSystemEntry file) =>
                {
                    var path = file.ToFullPath();
                    var name = file.FileName.ToString();
                    return new(new(path, name, node.Path, file.IsDirectory, file.IsDirectory ? null : file.Length,
                        file.LastWriteTimeUtc.UtcDateTime, file.CreationTimeUtc.UtcDateTime, file.Attributes), file.Attributes);
                }, Enumeration);
                foreach (var candidate in source)
                {
                    token.ThrowIfCancellationRequested();
                    var item = candidate.Entry;
                    if (!rule.Accept(item.FullPath, item.Name, candidate.Attributes)) continue;
                    batch.Add(item);
                    if (item.IsDirectory && rule.CanRecurse(node.Depth + 1)) pending.Push((item.FullPath, node.Depth + 1));
                    if (batch.Count >= (first ? 96 : 768) || clock.ElapsedMilliseconds >= 180) Flush();
                }
            }
            catch (Exception ex) when (IsIo(ex)) { complete = false; }
        }
        Flush();
        if (complete && reconcile)
        {
            token.ThrowIfCancellationRequested();
            database.PruneUnseen(rule.Key, subTree);
        }
        return complete;

        void Flush()
        {
            if (batch.Count == 0) return;
            database.UpsertBatch(rule.Key, reconcile, batch, token);
            changes += batch.Count;
            batch.Clear();
            if (first || signal.ElapsedMilliseconds >= 250)
            {
                progress();
                first = false;
                signal.Restart();
            }
            clock.Restart();
            // A tiny yield for the UI and foreground I/O between bulk write batches; no idle polling.
            if (changes >= 768) { Thread.Sleep(1); changes = 0; }
        }
    }

    internal bool ApplyChanges(ScopeRule rule, IReadOnlyDictionary<string, bool> pending, CancellationToken token, out bool rowsChanged)
    {
        var changed = false;
        var upserts = new List<EntryData>();
        var removals = new List<string>();
        var complete = true;
        foreach (var (path, structural) in pending)
        {
            token.ThrowIfCancellationRequested();
            var parent = Path.GetDirectoryName(path)!;
            var name = Path.GetFileName(path);
            EntryData data;
            try
            {
                if (!rule.MayReach(path) || PathRules.Comparer.Equals(path, rule.Path)) continue;
                if (!AcceptAncestors(rule, parent)) { removals.Add(path); continue; }
                var info = new FileInfo(path);
                var attributes = info.Attributes;
                if (attributes == (FileAttributes)(-1) || !rule.Accept(path, name, attributes))
                {
                    if (attributes == (FileAttributes)(-1)) PathRules.ProbeDirectory(rule.Path);
                    removals.Add(path);
                    continue;
                }
                var directory = (attributes & FileAttributes.Directory) != 0;
                data = new(path, name, parent, directory, directory ? null : info.Length, info.LastWriteTimeUtc, info.CreationTimeUtc, attributes);
            }
            catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException)
            {
                try { PathRules.ProbeDirectory(rule.Path); removals.Add(path); }
                catch (Exception probeError) when (IsIo(probeError)) { complete = false; }
                continue;
            }
            catch (Exception ex) when (IsIo(ex)) { complete = false; continue; }

            if (data.IsDirectory && (structural || !database.ContainsDirectory(rule.Key, path)))
            {
                Flush();
                changed = true;
                if (!Scan(rule, path, data, token)) complete = false;
            }
            else
            {
                if (!data.IsDirectory && structural && database.ContainsDirectory(rule.Key, path)) removals.Add(path);
                upserts.Add(data);
            }
        }
        Flush();
        rowsChanged = changed;
        return complete;

        void Flush()
        {
            if (removals.Count == 0 && upserts.Count == 0) return;
            changed |= database.ApplyChanges(rule.Key, removals, upserts, token);
            removals.Clear();
            upserts.Clear();
        }
    }

    private static bool AcceptAncestors(ScopeRule rule, string parent)
    {
        for (var check = parent; !PathRules.Comparer.Equals(check, rule.Path); check = Path.GetDirectoryName(check)!)
        {
            var attributes = File.GetAttributes(check);
            if ((attributes & FileAttributes.Directory) == 0 || !rule.Accept(check, Path.GetFileName(check), attributes)) return false;
        }
        return true;
    }

    internal static bool IsIo(Exception ex) => ex is IOException or UnauthorizedAccessException or System.Security.SecurityException;
    private readonly record struct Candidate(EntryData Entry, FileAttributes Attributes);
}
