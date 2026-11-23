using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ScopeFind.Core.Configuration;
using ScopeFind.Core.Indexing;
using ScopeFind.Core.Search;
using Xunit;

namespace ScopeFind.Tests;

internal sealed class Sandbox : IDisposable
{
    private const string Prefix = "scope-find-tests-";
    internal string Root { get; } = Directory.CreateTempSubdirectory(Prefix).FullName;
    internal string Data => Path.Combine(Root, "files");
    internal SettingsStore Store => new(Path.Combine(Root, "profile"));
    internal IndexEngine Engine() => new(Store.ProfileDirectory, Store.DatabaseFile);

    internal string Put(string relative, string text = "fixture")
    {
        var full = Path.GetFullPath(Path.Combine(Data, relative));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        return full;
    }

    internal ScopeSettings Set(params FolderSettings[] folders) => new(folders, new(), new());

    internal static Task<SearchPage> Find(IndexEngine engine, string query = "", SearchOptions? options = null, int limit = 200) =>
        engine.SearchAsync(new(query, options ?? new(), limit));

    internal static async Task WaitFor(Func<Task<bool>> condition)
    {
        using var cancellation = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(12));
        while (!await condition())
        {
            if (cancellation.IsCancellationRequested) Assert.Fail("Index condition was not reached before timeout.");
            try { await Task.Delay(45, cancellation.Token); }
            catch (OperationCanceledException) { Assert.Fail("Index condition was not reached before timeout."); }
        }
    }

    internal static Task Settled(IndexEngine engine, int n = 1) => WaitFor(() => Task.FromResult(
        engine.Status.Folders.Count == n && engine.Status.Folders.All(x => x.Stage is IndexStage.Ready or IndexStage.NotMonitored)));

    public void Dispose()
    {
        var actual = Path.GetFullPath(Root);
        var relative = Path.GetRelativePath(Path.GetFullPath(Path.GetTempPath()), actual);
        if (!relative.StartsWith(Prefix, StringComparison.Ordinal) || relative.Contains(Path.DirectorySeparatorChar))
            throw new InvalidOperationException("Refusing to clean a path outside the named test directory.");
        Directory.Delete(actual, recursive: true);
    }
}
