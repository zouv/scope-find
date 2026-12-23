using System;
using System.IO;
using System.Linq;
using ScopeFind.Core.Configuration;
using ScopeFind.Core.Search;
using Xunit;

namespace ScopeFind.Tests;

public sealed class PresetTests
{
    [Fact]
    public void HistoryIsOffByDefaultDeduplicatedAndCanBeDeletedWithoutClearingPresets()
    {
        using var box = new Sandbox();
        var store = new SearchPreferencesStore(box.Store.ProfileDirectory);
        Assert.False(store.Load().RecordHistory);
        Assert.False(Directory.Exists(box.Store.ProfileDirectory));
        var options = new SearchOverrides(true, false, false, false);
        var preferences = new SearchPreferences([new("Code", "ext:cs", "source_code", new())],
            [new("Invoices", "合同", "invoices", options, SearchSort.Modified, true, "custom:Code")], true, true, true);
        store.Save(preferences);
        var read = store.Load();
        Assert.True(read.RecordHistory && read.AlwaysOnTop && read.ShowMetadata);
        Assert.Equal(preferences.Filters, read.Filters);
        Assert.Equal(preferences.Bookmarks, read.Bookmarks);
        var history = store.Remember([new("Expired", DateTime.UtcNow.AddDays(-91))], "合同");
        history = store.Remember(history, "项目");
        history = store.Remember(history, "合同");
        Assert.Equal(new[] { "合同", "项目" }, store.LoadHistory().Select(h => h.Text));
        Assert.Equal(2, history.Count);
        store.ClearHistory();
        Assert.Empty(store.LoadHistory());
        Assert.Single(store.Load().Bookmarks);
    }

    [Fact]
    public void HistoryRetentionPrunesByAgeAndCountWithoutCreatingAnEmptyFile()
    {
        using var box = new Sandbox();
        var store = new SearchPreferencesStore(box.Store.ProfileDirectory);
        var file = Path.Combine(box.Store.ProfileDirectory, "SearchHistory.json");
        Assert.Empty(store.PruneHistory(new(8, 10)));
        Assert.False(File.Exists(file));
        var now = DateTime.UtcNow;
        var seeded = Enumerable.Range(0, 10).Select(i => new HistoryItem($"item {i}", now.AddMinutes(-i))).Append(new HistoryItem("older than 8 days", now.AddDays(-9))).ToArray();
        store.Remember(seeded, "latest");
        Assert.Equal(12, store.LoadHistory().Count);
        var pruned = store.PruneHistory(new(8, 10));
        Assert.Equal(10, pruned.Count);
        Assert.Equal("latest", pruned[0].Text);
        Assert.DoesNotContain("older than 8 days", pruned.Select(h => h.Text));
        Assert.Equal(10, store.LoadHistory().Count);
        Assert.Throws<ArgumentException>(() => store.LoadHistory(new(0, 10)));
        Assert.Throws<ArgumentException>(() => store.LoadHistory(new(8, 9)));
    }

    [Fact]
    public void EverythingCsvImportSkipsDuplicatesAndIncompatibleRowsWithoutMutatingSource()
    {
        using var box = new Sandbox();
        var path = Path.Combine(box.Root, "Filters.csv");
        const string csv = "Name,Case,Whole Word,Path,Diacritics,Regex,Search,Macro,Key\r\n" +
            "Everything,0,0,0,0,0,,,\r\n\"报告,项目\",1,0,0,1,0,\"ext:pdf;docx\",reports,ctrl+1\r\n" +
            "audio,0,0,0,0,0,ext:mp3,audio,\r\n" +
            "invalid,0,0,0,0,0,content:secrets,invalid,\r\n";
        File.WriteAllText(path, csv);
        var preview = EverythingPresets.Import(path, SearchPreferences.Empty, false);
        Assert.Equal(2, preview.Added);
        Assert.Equal(2, preview.Skipped);
        Assert.Equal("报告,项目", preview.Preferences.Filters[0].Name);
        Assert.Equal("reports", preview.Preferences.Filters[0].Macro);
        Assert.True(preview.Preferences.Filters[0].Options.MatchCase);
        Assert.Equal("audio", preview.Preferences.Filters[1].Macro);
        Assert.Equal(csv, File.ReadAllText(path));
        Assert.Equal(0, EverythingPresets.Import(path, preview.Preferences, false).Added);
        File.WriteAllText(path, "Name,Case,Whole Word,Path,Regex,Search,Macro,Sort,Filter\r\n" +
            "Resume,2,2,2,0,reports:,resume,14,\"报告,项目\"\r\n");
        var imported = Assert.Single(EverythingPresets.Import(path, preview.Preferences, true).Preferences.Bookmarks);
        Assert.Null(imported.Options.MatchCase);
        Assert.Equal(SearchSort.Modified, imported.Sort);
        Assert.True(imported.Descending);
    }

    [Fact]
    public void CyclicOrConflictingMacrosAreRejected()
    {
        var options = new SearchOverrides();
        var cyclic = new SearchPreferences([new("First", "macro2:", "macro1", options)], [new("Second", "macro1:", "macro2", options)]);
        Assert.Throws<QuerySyntaxException>(() => cyclic.Validate());
        var reserved = new SearchPreferences([new("A", "", "ext", options)], []);
        Assert.Throws<ArgumentException>(() => reserved.Validate());
        var repeated = new SearchPreferences([new("A", "", "shared", options)], [new("B", "", "Shared", options)]);
        Assert.Throws<ArgumentException>(() => repeated.Validate());
    }
}
