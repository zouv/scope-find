using System;
using System.IO;
using System.Text;
using ScopeFind.Core.Configuration;
using Xunit;

namespace ScopeFind.Tests;

public sealed class SettingsTests
{
    [Fact]
    public void DefaultsDoNotIndexAnything()
    {
        using var box = new Sandbox();
        var settings = box.Store.Load();
        Assert.Empty(settings.Folders);
        Assert.Equal(200, settings.ResultLimit);
        Assert.False(File.Exists(box.Store.FileName));
    }

    [Fact]
    public void IniRoundTripPreservesCommaUnicodeDepthAndFlags()
    {
        using var box = new Sandbox();
        var folder = new FolderSettings(Path.Combine(box.Data, "资料,2026"), 2, false, 45, new("build", "*.pdf", "old*"));
        var config = new ScopeSettings([folder], new(".git;node_modules", "", "*.tmp", true, true), new(true, true, true, false, true), 333);
        box.Store.Save(config);
        var reloaded = box.Store.Load();
        Assert.Equal(folder, Assert.Single(reloaded.Folders));
        Assert.Equal(config.Search, reloaded.Search);
        Assert.Equal(config.Filters, reloaded.Filters);
        Assert.Equal(333, reloaded.ResultLimit);
        Assert.Contains("[Folder.1]", File.ReadAllText(box.Store.FileName));
    }

    [Fact]
    public void DesktopIniMigratesLegacyViewAndHistoryAndPreservesExplicitDisabledKeys()
    {
        using var box = new Sandbox();
        Directory.CreateDirectory(box.Store.ProfileDirectory);
        File.WriteAllText(box.Store.FileName, "[ScopeFind]\nresult_limit=40\nmatch_case=1\n");
        var old = box.Store.Load();
        Assert.Null(old.Desktop);
        var legacy = SearchPreferences.Empty with { AlwaysOnTop = true, ShowMetadata = true, RecordHistory = true };
        var desktop = DesktopSettings.FromLegacy(legacy) with
        {
            Theme = DisplayTheme.Dark, CompactRows = false, CloseToTray = true, LiveSearch = false,
            History = new(30, 140), Shortcuts = ShortcutSettings.Default with { ShowWindow = "Ctrl+Alt+Space", Refresh = "" }
        };
        box.Store.Save(old with { Desktop = desktop });
        var loaded = box.Store.Load();
        Assert.Equal(desktop, loaded.Desktop);
        Assert.Equal((40, true), (loaded.ResultLimit, loaded.Search.MatchCase));
        Assert.True(loaded.Desktop!.AlwaysOnTop && loaded.Desktop.ShowMetadata && loaded.Desktop.RecordHistory);
        var ini = File.ReadAllText(box.Store.FileName);
        Assert.Contains("key_refresh=", ini, StringComparison.Ordinal);
        Assert.Contains("close_to_tray=1", ini, StringComparison.Ordinal);
        Assert.False(loaded.Desktop.ShowTrayIcon);
    }

    [Fact]
    public void MissingDesktopKeysGetDefaultsAndInvalidNumbersAreRejected()
    {
        using var box = new Sandbox();
        Directory.CreateDirectory(box.Store.ProfileDirectory);
        File.WriteAllText(box.Store.FileName, "[Desktop]\nshow_metadata=1\n");
        Assert.Equal(DesktopSettings.Default with { ShowMetadata = true }, box.Store.Load().Desktop);
        File.WriteAllText(box.Store.FileName, "[Desktop]\nhistory_limit=8\n");
        Assert.Equal(10, box.Store.Load().Desktop!.History.Limit);
        File.WriteAllText(box.Store.FileName, "[Desktop]\nhistory_limit=1000\n");
        Assert.Equal(1000, box.Store.Load().Desktop!.History.Limit);
        File.WriteAllText(box.Store.FileName, "[Desktop]\nhistory_limit=1001\n");
        Assert.Throws<ArgumentException>(box.Store.Load);
        Assert.Throws<ArgumentException>(() => box.Store.Save(ScopeSettings.Empty with
        { Desktop = DesktopSettings.Default with { Shortcuts = ShortcutSettings.Default with { FocusSearch = "F5\nfoo=bar" } } }));
    }

    [Fact]
    public void EverythingImportIsReadOnlyAndNeverEnablesVolumeIndexing()
    {
        using var box = new Sandbox();
        var path = Path.Combine(box.Root, "Everything.ini");
        var folder = Path.Combine(box.Data, "计划, 项目");
        var ini = $"[Everything]\nfolders=\"{folder}\"\nfolder_monitor_changes=0\nfolder_subfolders=0\n" +
                  "folder_update_types=1\nfolder_update_intervals=2\nfolder_update_interval_types=1\n" +
                  "exclude_folders=\"node_modules\",\"build,cache\"\ninclude_only_files=*.pdf;*.docx\nexclude_files=regex:test;*.tmp\n" +
                  "ntfs_volume_paths=C:\\,D:\\nmatch_path=1\noperator_precedence=1\n";
        File.WriteAllText(path, ini, Encoding.Unicode);
        var config = SettingsStore.ImportEverything(path);
        Assert.Null(config.Settings.Desktop);
        var root = Assert.Single(config.Settings.Folders);
        Assert.Equal(folder, root.Path);
        Assert.False(root.Monitor);
        Assert.Equal(1, root.MaxDepth);
        Assert.Equal(120, root.RescanMinutes);
        Assert.Equal("node_modules;build,cache", config.Settings.Filters.ExcludeFolders);
        Assert.Equal("regex:test;*.tmp", config.Settings.Filters.ExcludeFiles);
        Assert.True(config.Settings.Search.AndBeforeOr);
        Assert.Contains(config.Warnings, s => s.Contains("卷级", StringComparison.Ordinal));
        Assert.Equal(ini, File.ReadAllText(path));
        Assert.False(File.Exists(box.Store.FileName));
    }

    [Fact]
    public void NormalizationRejectsRelativePathsDuplicateRootsAndInvalidRules()
    {
        using var box = new Sandbox();
        Assert.Throws<ArgumentException>(() => box.Set(new FolderSettings("relative")).Normalize());
        Assert.Throws<ArgumentException>(() => box.Set(new(box.Data), new(box.Data + Path.DirectorySeparatorChar)).Normalize());
        Assert.Throws<ArgumentException>(() => (box.Set() with { Filters = new("regex:(?=old)") }).Normalize());
        if (OperatingSystem.IsWindows())
        {
            Assert.Throws<ArgumentException>(() => box.Set(new FolderSettings(@"\\server\")).Normalize());
            Assert.Throws<ArgumentException>(() => box.Set(new FolderSettings(@"\\?\C:\temp")).Normalize());
            var unc = box.Set(new FolderSettings(@"\\server\share\")).Normalize();
            Assert.Equal(@"\\server\share", Assert.Single(unc.Folders).Path);
        }
    }
}
