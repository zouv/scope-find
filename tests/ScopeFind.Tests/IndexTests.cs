using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ScopeFind.Core.Configuration;
using ScopeFind.Core.Indexing;
using Xunit;

namespace ScopeFind.Tests;

public sealed class IndexTests
{
    [Fact]
    public async Task RootsPruneExcludedSubtreesAndExplicitChildHasItsOwnPolicy()
    {
        using var box = new Sandbox();
        box.Put("project/build/hidden.md");
        box.Put("project/build/reports/summary.pdf");
        box.Put("project/build/reports/notes.txt");
        box.Put("project/build/reports/nested/deeper.pdf");
        box.Put("project/.git/private.txt");
        box.Put("project/src/hello.cs");
        box.Put("project/src/generated/cache.txt");
        box.Put("project/src/random.tmp");
        var child = Path.Combine(box.Data, "project", "build", "reports");
        var settings = box.Set(new(box.Data, Filters: new(@"project\src\generated", "", "*.tmp")),
            new(child, MaxDepth: 1, Filters: new("", "*.pdf"))) with { Filters = new(".git;build") };
        await using var engine = box.Engine();
        await engine.ApplyAsync(settings);
        await Sandbox.Settled(engine, 2);
        var files = (await Sandbox.Find(engine, "file:")).Entries.Select(x => x.Name).ToArray();
        Assert.Equal(new[] { "hello.cs", "summary.pdf" }, files);
        Assert.Single((await Sandbox.Find(engine, "summary")).Entries);
    }

    [Fact]
    public async Task OverlapDoesNotAddRowsTheDeepestRootRejects()
    {
        using var box = new Sandbox();
        box.Put("sub/only.pdf");
        box.Put("sub/not.txt");
        box.Put("sub/more/deep.pdf");
        await using var engine = box.Engine();
        var sub = Path.Combine(box.Data, "sub");
        await engine.ApplyAsync(box.Set(new(box.Data), new(sub, 1, Filters: new("", "*.pdf"))));
        await Sandbox.Settled(engine, 2);
        Assert.Equal("only.pdf", Assert.Single((await Sandbox.Find(engine, "file:")).Entries).Name);
        // Parent enumeration becomes the owner again after removal; the source files are unchanged.
        await engine.ApplyAsync(box.Set(new FolderSettings(box.Data)));
        await Sandbox.Settled(engine);
        Assert.Equal(3, (await Sandbox.Find(engine, "file:")).Entries.Count);
    }

    [Fact]
    public async Task WatcherHandlesCreateFolderRenameFileExtensionAndMoveOut()
    {
        using var box = new Sandbox();
        box.Put("seed/initial.txt");
        await using var engine = box.Engine();
        await engine.ApplyAsync(box.Set(new FolderSettings(box.Data)));
        await Sandbox.Settled(engine);
        Assert.Equal(IndexStage.Ready, Assert.Single(engine.Status.Folders).Stage);
        var initial = box.Put("incoming/child/changed.txt");
        await Sandbox.WaitFor(async () => (await Sandbox.Find(engine, "changed ext:txt")).Entries.Count == 1);
        var changedPath = Path.ChangeExtension(initial, ".pdf");
        File.Move(initial, changedPath);
        await Sandbox.WaitFor(async () => (await Sandbox.Find(engine, "changed ext:pdf")).Entries.Count == 1 &&
            (await Sandbox.Find(engine, "changed ext:txt")).Entries.Count == 0);
        var renamed = Path.Combine(box.Data, "renamed");
        Directory.Move(Path.Combine(box.Data, "incoming"), renamed);
        await Sandbox.WaitFor(async () =>
        {
            var rows = (await Sandbox.Find(engine, "changed")).Entries;
            return rows.Count == 1 && rows[0].Parent == Path.Combine(renamed, "child");
        });
        Directory.Move(renamed, Path.Combine(box.Root, "outside"));
        await Sandbox.WaitFor(async () => (await Sandbox.Find(engine, "changed")).Entries.Count == 0);
    }

    [Fact]
    public async Task ReopeningKeepsLastSnapshotForOfflineRootUntilItReturns()
    {
        using var box = new Sandbox();
        var source = box.Put("cached.txt");
        var settings = box.Set(new FolderSettings(box.Data, Monitor: false));
        await using (var first = box.Engine())
        {
            await first.ApplyAsync(settings);
            await Sandbox.Settled(first);
            Assert.Single((await Sandbox.Find(first, "cached")).Entries);
        }
        var off = Path.Combine(box.Root, "offline");
        Directory.Move(box.Data, off);
        await using var second = box.Engine();
        await second.ApplyAsync(settings);
        await Sandbox.WaitFor(() => Task.FromResult(second.Status.Folders.SingleOrDefault()?.Stage == IndexStage.Unavailable));
        Assert.Single((await Sandbox.Find(second, "cached")).Entries);
        Directory.Move(off, box.Data);
        File.Delete(source);
        box.Put("return.txt");
        await second.RefreshAsync();
        await Sandbox.Settled(second);
        Assert.Empty((await Sandbox.Find(second, "cached")).Entries);
        Assert.Single((await Sandbox.Find(second, "return")).Entries);
        await second.ApplyAsync(ScopeSettings.Empty);
        Assert.Empty((await Sandbox.Find(second)).Entries);
    }

    [Fact]
    public async Task CalibrationKeepsOfflineRowsWhileRebuildClearsThemAndRescansOnlyCurrentRoots()
    {
        using var box = new Sandbox();
        box.Put("original.txt");
        var off = Path.Combine(box.Root, "offline");
        await using var engine = box.Engine();
        await engine.ApplyAsync(box.Set(new FolderSettings(box.Data, Monitor: false)));
        await Sandbox.Settled(engine);
        Directory.Move(box.Data, off);
        await engine.RefreshAsync();
        await Sandbox.WaitFor(() => Task.FromResult(engine.Status.Folders.Single().Stage == IndexStage.Unavailable));
        Assert.Equal("original.txt", Assert.Single((await Sandbox.Find(engine)).Entries).Name);
        await engine.RebuildAsync();
        await Sandbox.WaitFor(() => Task.FromResult(engine.Status.Folders.Single().Stage == IndexStage.Unavailable));
        Assert.Empty((await Sandbox.Find(engine)).Entries);
        Assert.True(File.Exists(Path.Combine(off, "original.txt")));
        box.Put("returned.txt");
        await engine.RefreshAsync();
        await Sandbox.Settled(engine);
        Assert.Equal("returned.txt", Assert.Single((await Sandbox.Find(engine)).Entries).Name);
    }

    [Fact]
    public async Task SettingsChangeDropsOldScopeRowsAndDoesNotTouchSourceFiles()
    {
        using var box = new Sandbox();
        var actual = box.Put("log.tmp");
        box.Put("report.pdf");
        await using var engine = box.Engine();
        await engine.ApplyAsync(box.Set(new FolderSettings(box.Data)));
        await Sandbox.Settled(engine);
        Assert.Single((await Sandbox.Find(engine, "ext:tmp")).Entries);
        var narrowed = box.Set(new FolderSettings(box.Data, Filters: new("", "*.pdf")));
        await engine.ApplyAsync(narrowed);
        await Sandbox.Settled(engine);
        Assert.Empty((await Sandbox.Find(engine, "ext:tmp")).Entries);
        Assert.True(File.Exists(actual));
        Assert.Single((await Sandbox.Find(engine, "file:")).Entries);
    }

    [Fact]
    public async Task OwnProfileIsNeverIndexedEvenUnderAnExplicitAncestor()
    {
        using var box = new Sandbox();
        box.Put("visible.txt");
        box.Store.Save(ScopeSettings.Empty);
        await using var engine = box.Engine();
        await engine.ApplyAsync(box.Set(new FolderSettings(box.Root)));
        await Sandbox.Settled(engine);
        Assert.Single((await Sandbox.Find(engine, "visible")).Entries);
        Assert.Empty((await Sandbox.Find(engine, "ScopeFind.ini|Index.sqlite3")).Entries);
    }
}
