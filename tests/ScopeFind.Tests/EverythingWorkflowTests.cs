using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ScopeFind.Core.Configuration;
using ScopeFind.Core.Search;
using Xunit;

namespace ScopeFind.Tests;

public sealed class EverythingWorkflowTests
{
    [Fact]
    public async Task SearchAndMacrosUseIndependentOptionsAndRealDirectoryBoundaries()
    {
        using var box = new Sandbox();
        var report = box.Put("Docs/合同 Alpha.pdf", "same bytes");
        box.Put("Docs/合同 alpha.txt", "same bytes");
        box.Put("Docs/nested/合同 Alpha.pdf", "different");
        box.Put("Docs-Others/合同 Alpha.log", "different");
        box.Put("Docs/合同 final.tmp");
        box.Put("Docs/😀-one.txt");
        var folder = Path.GetDirectoryName(report)!;
        if (OperatingSystem.IsWindows()) File.SetAttributes(report, File.GetAttributes(report) | FileAttributes.Hidden);
        File.SetLastWriteTime(report, DateTime.Today.AddDays(-2).AddHours(12));
        if (OperatingSystem.IsWindows()) File.SetCreationTime(report, new DateTime(2024, 8, 4, 12, 0, 0));
        await using var index = box.Engine();
        await index.ApplyAsync(box.Set(new FolderSettings(box.Data, Monitor: false)));
        await Sandbox.Settled(index);
        var preset = new SearchFilter("我的文档", "ext:pdf;txt case:<Alpha|alpha>", "work_docs", new());
        var macros = new SearchPreferences([preset], []).Validate().BuildMacros();
        var inFolder = "under:" + SearchSyntax.Quote(folder);
        Assert.Equal(3, (await index.SearchAsync(new(inFolder + " work_docs:", new(), Macros: macros))).Entries.Count);
        Assert.Equal(2, (await index.SearchAsync(new("合同", new(), Category: SearchCategory.File,
            Filter: preset with { Text = "regex:" + SearchSyntax.Quote(@"^合同 .+\.pdf$") }, Macros: macros))).Entries.Count);
        Assert.Equal(2, (await Sandbox.Find(index, inFolder + " dupe: file:")).Entries.Count);
        Assert.Equal(2, (await Sandbox.Find(index, inFolder + " sizedupe: size:10")).Entries.Count);
        Assert.Equal("合同 Alpha.pdf", Assert.Single((await Sandbox.Find(index, "dm:last3days dm:<today ext:pdf")).Entries).Name);
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(report, Assert.Single((await Sandbox.Find(index, "dc:2024-08 attrib:h")).Entries).FullPath);
            Assert.Equal(report, Assert.Single((await Sandbox.Find(index, "<dc:20240804|dc:2024-08-04T12>")).Entries).FullPath);
        }
        Assert.Equal("😀-one.txt", Assert.Single((await Sandbox.Find(index, "startwith:😀 len:9")).Entries).Name);
        var outer = new AdvancedQuery(AnyWords: "Alpha alpha", ExcludeWords: "final", Directory: folder, Subdirectories: false,
            Extensions: "pdf;txt", Category: SearchCategory.File).Compose(new());
        Assert.Equal(2, (await Sandbox.Find(index, outer)).Entries.Count);
        var cli = LaunchSearch.Parse(["-path", folder, "-s", "^合同.+pdf$", "-regex", "-filter", "Documents"], box.Root);
        var (text, options) = cli.Compose(new());
        Assert.False(options.Regex);
        Assert.Equal("Documents", cli.Filter);
        Assert.Equal(2, (await Sandbox.Find(index, text!, options)).Entries.Count);
        var exact = LaunchSearch.Parse(["-parent", folder, "-filename", "合同 Alpha.pdf", "-case"], box.Root).Compose(new());
        Assert.Equal(report, Assert.Single((await Sandbox.Find(index, exact.Text!, exact.Options)).Entries).FullPath);
        Assert.Throws<ArgumentException>(() => LaunchSearch.Parse(["-filter"], box.Root));
        Assert.Throws<ArgumentException>(() => LaunchSearch.Parse(["-install-service"], box.Root));
    }

    [Fact]
    public async Task PagingAndExportsUseOneSearchAndRespectCountCapNotPageSize()
    {
        using var box = new Sandbox();
        foreach (var label in new[] { "a,报价", "b", "c", "d", "e" }) box.Put(label + ".pdf", "equal");
        box.Put("other.txt");
        await using var index = box.Engine();
        await index.ApplyAsync(box.Set(new FolderSettings(box.Data, Monitor: false)));
        await Sandbox.Settled(index);
        var query = new SearchRequest("ext:pdf count:5", new(), Limit: 2, Sort: SearchSort.Size);
        var first = await index.SearchAsync(query);
        var middle = await index.SearchAsync(query with { Offset = 2 });
        var last = await index.SearchAsync(query with { Offset = 4 });
        Assert.True(first.HasMore && middle.HasMore);
        Assert.False(last.HasMore);
        Assert.Equal(new[] { "a,报价.pdf", "b.pdf", "c.pdf", "d.pdf", "e.pdf" }, first.Entries.Concat(middle.Entries).Concat(last.Entries).Select(e => e.Name));
        Assert.Empty((await index.SearchAsync(query with { Offset = 6 })).Entries);
        Assert.Equal(5L, await index.CountAsync(query with { Offset = 6 }));
        Assert.Equal(3L, await index.CountAsync(query with { Text = "ext:pdf count:3" }));
        var path = Path.Combine(box.Root, "output.efu");
        Assert.Equal(5L, await index.ExportAsync(query with { Offset = 4 }, path, ResultFormat.Efu));
        Assert.Contains("\"", File.ReadAllText(path));
        await using var offline = await FileListSnapshot.OpenAsync(path);
        var offlineQuery = await offline.SearchAsync(query with { Offset = 2 });
        Assert.Equal(middle.Entries, offlineQuery.Entries);
        Assert.Equal(5, offline.RowsRead);
        Assert.Equal(0, offline.Skipped);
        var csv = Path.Combine(box.Root, "excel.csv");
        Assert.Equal(1L, ResultFiles.WriteSelection(csv, ResultFormat.Csv, last.Entries));
        Assert.True(File.ReadAllBytes(csv).AsSpan().StartsWith(Encoding.UTF8.Preamble));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => index.ExportAsync(query, path, ResultFormat.Efu, new CancellationToken(true)));
        Assert.Equal(5, File.ReadLines(path).Skip(1).Count());
        await Assert.ThrowsAsync<IOException>(() => offline.ExportAsync(query, path, ResultFormat.Csv));
        await Assert.ThrowsAsync<IOException>(() => index.ExportAsync(query, box.Store.DatabaseFile, ResultFormat.Csv));
    }

    [Fact]
    public async Task OfflineListPreservesUnknownMetadataAndNeverProbesPathsOrChangesLiveScope()
    {
        using var box = new Sandbox();
        var existing = box.Put("live only.txt");
        var path = Path.Combine(box.Root, "catalog.efu");
        File.WriteAllText(path, "Attributes,Filename,Date Modified,Other,Size\r\n" +
            "0x10,ghost folder,,ignored,\r\n" +
            "0,\"ghost folder/未连接,磁盘.txt\",2020-09-11T20:30:00Z,ignored,12\r\n" +
            "0,\"ghost folder/未连接,磁盘.txt\",2021-09-11T20:30:00Z,ignored,22\r\n" +
            ",nameless-metadata.txt,,,\r\n" +
            ",../outside.txt,,,\r\n,https://example.com/data.txt,,,\r\n" +
            "oops,invalid.txt,,,\r\n", new UTF8Encoding(true));
        await using var index = box.Engine();
        await index.ApplyAsync(box.Set(new FolderSettings(box.Data, Monitor: false)));
        await Sandbox.Settled(index);
        await using var offline = await FileListSnapshot.OpenAsync(path);
        Assert.Equal(4, offline.RowsRead);
        Assert.Equal(3, offline.Skipped);
        Assert.Equal(3, (await offline.SearchAsync(new("", new()))).Entries.Count);
        var folder = Assert.Single((await offline.SearchAsync(new("folder: attrib:d", new()))).Entries);
        Assert.Null(folder.ModifiedUtc);
        var duplicate = Assert.Single((await offline.SearchAsync(new("ext:txt size:22 dm:2021", new()))).Entries);
        Assert.Equal(new DateTime(2021, 9, 11, 20, 30, 0, DateTimeKind.Utc), duplicate.ModifiedUtc);
        Assert.Equal("nameless-metadata.txt", Assert.Single((await offline.SearchAsync(new("size:unknown dc:unknown", new()))).Entries).Name);
        Assert.Equal(existing, Assert.Single((await Sandbox.Find(index)).Entries).FullPath);
        var invalid = Path.Combine(box.Root, "invalid.efu");
        File.WriteAllText(invalid, "Filename\r\n\"unterminated");
        await Assert.ThrowsAsync<InvalidDataException>(() => FileListSnapshot.OpenAsync(invalid));
    }

    [Fact]
    public async Task SchemaOneMigratesInPlaceAndKeepsOfflineRows()
    {
        using var box = new Sandbox();
        var known = box.Put("kept.txt");
        var configuration = box.Set(new FolderSettings(box.Data, Monitor: false));
        await using (var index = box.Engine())
        {
            await index.ApplyAsync(configuration);
            await Sandbox.Settled(index);
        }
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = box.Store.DatabaseFile, Pooling = false }.ToString()))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "DROP INDEX entries_created; ALTER TABLE entries DROP COLUMN created_ticks; " +
                "ALTER TABLE entries DROP COLUMN attributes; ALTER TABLE entries DROP COLUMN path_depth; PRAGMA user_version=1;";
            cmd.ExecuteNonQuery();
        }
        Directory.Move(box.Data, Path.Combine(box.Root, "offline-data"));
        await using var restarted = box.Engine();
        await restarted.ApplyAsync(configuration);
        var migrated = Assert.Single((await Sandbox.Find(restarted, "dc:unknown attrib:unknown")).Entries);
        Assert.Equal(known, migrated.FullPath);
        Assert.NotNull(migrated.ModifiedUtc);
    }

    [Fact]
    public async Task RegexIndexRulesPruneBeforeEnumeratingAndStillWatchIncludedFiles()
    {
        using var box = new Sandbox();
        box.Put("src/allow.cs");
        box.Put("src/ignore.cs");
        box.Put("src/allow.tmp");
        box.Put("src/staging1/private.cs");
        box.Put("src/staging2/allow.cs");
        var rules = new IndexFilters(@"regex:[\\/]staging\d$", @"regex:\.cs$", "ignore*");
        await using var index = box.Engine();
        await index.ApplyAsync(box.Set(new FolderSettings(box.Data, Filters: rules)));
        await Sandbox.Settled(index);
        Assert.Equal("allow.cs", Assert.Single((await Sandbox.Find(index, "file:")).Entries).Name);
        var updated = box.Put("src/new.cs");
        await Sandbox.WaitFor(async () => (await Sandbox.Find(index, "file:")).Entries.Any(e => e.FullPath == updated));
        box.Put("src/staging2/updated.cs");
        await index.RefreshAsync();
        await Sandbox.Settled(index);
        Assert.Equal(2, (await Sandbox.Find(index, "file:")).Entries.Count);
    }
}
