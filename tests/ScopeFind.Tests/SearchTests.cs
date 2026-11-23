using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ScopeFind.Core.Configuration;
using ScopeFind.Core.Search;
using Xunit;

namespace ScopeFind.Tests;

public sealed class SearchTests
{
    [Fact]
    public async Task QueriesSupportUnicodeOperatorsTypesComparisonsAndParentPaths()
    {
        using var box = new Sandbox();
        var report = box.Put("Reports/合同 A.pdf", new string('a', 1536));
        box.Put("Reports/合同 B.docx");
        box.Put("Reports/合同 A.tmp");
        box.Put("Reports/archive/合同-old.pdf");
        var yesterday = box.Put("Plans/计划.pdf");
        File.SetLastWriteTime(yesterday, DateTime.Today.AddDays(-1).AddHours(12));
        File.SetLastWriteTime(report, DateTime.Today.AddHours(12));
        await using var engine = box.Engine();
        await engine.ApplyAsync(box.Set(new FolderSettings(box.Data, Monitor: false)));
        await Sandbox.Settled(engine);
        Assert.Equal(4, (await Sandbox.Find(engine, "合同")).Entries.Count);
        Assert.Equal(3, (await Sandbox.Find(engine, "合同 ext:pdf;docx")).Entries.Count);
        Assert.Equal("合同 A.pdf", Assert.Single((await Sandbox.Find(engine, "\"合同 A\" file: !*.tmp")).Entries).Name);
        Assert.Equal("合同 A.pdf", Assert.Single((await Sandbox.Find(engine, "size:>=1kb size:<2kb dm:today")).Entries).Name);
        Assert.Equal("合同 A.pdf", Assert.Single((await Sandbox.Find(engine, "size:1kb..2kb")).Entries).Name);
        Assert.Equal("计划.pdf", Assert.Single((await Sandbox.Find(engine, "dm:yesterday")).Entries).Name);
        Assert.Equal(2, (await Sandbox.Find(engine, "<ext:pdf|ext:docx> \"合同 \"")).Entries.Count);
        Assert.Equal("合同 B.docx", Assert.Single((await Sandbox.Find(engine, "合同 ?.docx|\"合同 ?.docx\"")).Entries).Name);
        var folder = Path.GetDirectoryName(report)!;
        Assert.Equal(3, (await Sandbox.Find(engine, $"parent:\"{folder}\" file:")).Entries.Count);
        Assert.Equal(2, (await Sandbox.Find(engine, $"\"{folder}{Path.DirectorySeparatorChar}\" ext:pdf")).Entries.Count);
        Assert.Equal("archive", Assert.Single((await Sandbox.Find(engine, "folder:archive")).Entries).Name);
        Assert.Equal("合同 A.pdf", Assert.Single((await engine.SearchAsync(new("A", new(), Category: SearchCategory.Document))).Entries).Name);
        Assert.Empty((await Sandbox.Find(engine, "\"x%' OR 1=1 --\"")).Entries);
    }

    [Fact]
    public async Task PrecedenceCaseWordsRegexAndExactOrderAreConsistent()
    {
        using var box = new Sandbox();
        box.Put("one/Alpha beta.txt", "1");
        box.Put("one/Alpha gamma.txt", "12");
        box.Put("two/gamma.txt", "123");
        box.Put("two/alphabet.txt", "1234");
        await using var engine = box.Engine();
        await engine.ApplyAsync(box.Set(new FolderSettings(box.Data, Monitor: false)));
        await Sandbox.Settled(engine);
        Assert.Equal(2, (await Sandbox.Find(engine, "Alpha beta|gamma")).Entries.Count);
        Assert.Equal(3, (await Sandbox.Find(engine, "Alpha beta|gamma", new(AndBeforeOr: true))).Entries.Count);
        Assert.Equal(2, (await Sandbox.Find(engine, "case:Alpha")).Entries.Count);
        Assert.Equal(2, (await Sandbox.Find(engine, "Alpha", new(WholeWord: true))).Entries.Count);
        Assert.Equal(2, (await Sandbox.Find(engine, @"regex:""^Alpha .*\.txt$""")).Entries.Count);
        Assert.Equal(2, (await Sandbox.Find(engine, @"^Alpha .*\.txt$", new(Regex: true))).Entries.Count);
        var justOne = await engine.SearchAsync(new("file: count:1", new(), Sort: SearchSort.Size, Descending: true));
        Assert.Equal("alphabet.txt", Assert.Single(justOne.Entries).Name);
        Assert.False(justOne.HasMore); // count: is a cap across pages.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.SearchAsync(new("Alpha", new()), new CancellationToken(true)));
        await Assert.ThrowsAsync<QuerySyntaxException>(() => Sandbox.Find(engine, "content:不要读取"));
        await Assert.ThrowsAsync<QuerySyntaxException>(() => Sandbox.Find(engine, "<Alpha|beta"));
        await Assert.ThrowsAsync<QuerySyntaxException>(() => Sandbox.Find(engine, "size:>???"));
        await Assert.ThrowsAsync<QuerySyntaxException>(() => Sandbox.Find(engine, "\"unfinished"));
    }
}
