using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace ScopeFind.Core.Configuration;

public sealed record SettingsImport(ScopeSettings Settings, IReadOnlyList<string> Warnings);

public sealed class SettingsStore(string profileDirectory)
{
    public string ProfileDirectory { get; } = Path.GetFullPath(profileDirectory);
    public string FileName => Path.Combine(ProfileDirectory, "ScopeFind.ini");
    public string DatabaseFile => Path.Combine(ProfileDirectory, "Index.sqlite3");

    public ScopeSettings Load() => File.Exists(FileName) ? Parse(ReadIni(FileName)).Normalize() : ScopeSettings.Empty;

    public void Save(ScopeSettings settings)
    {
        settings = settings.Normalize();
        Directory.CreateDirectory(ProfileDirectory);
        var temp = Path.Combine(ProfileDirectory, $".{Guid.NewGuid():N}.ini.tmp");
        try
        {
            File.WriteAllText(temp, Serialize(settings), new UTF8Encoding(false));
            File.Move(temp, FileName, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    // No auto-discovery, process interaction, volume import, or writing to the source file.
    public static SettingsImport ImportEverything(string path)
    {
        var ini = ReadIni(path);
        var found = ini.TryGetValue("Everything", out var source);
        source ??= ini[""];
        if (!found && !source.Keys.Any(k => k.Equals("folders", StringComparison.OrdinalIgnoreCase) ||
                k.StartsWith("ntfs_volume_", StringComparison.OrdinalIgnoreCase) || k.StartsWith("match_", StringComparison.OrdinalIgnoreCase)))
            throw new FormatException("没有找到 Everything 配置段或可识别的设置。");
        var warnings = new List<string>();
        var filters = ReadFilters(source, csvFolders: true);
        var monitors = Csv(Get(source, "folder_monitor_changes"));
        var recurse = Csv(Get(source, "folder_subfolders", Get(source, "folder_index_subfolders")));
        var paths = Csv(Get(source, "folders"));
        var scheduleKinds = Csv(Get(source, "folder_update_types"));
        var intervals = Csv(Get(source, "folder_update_intervals"));
        var intervalUnits = Csv(Get(source, "folder_update_interval_types"));
        var folders = new List<FolderSettings>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < paths.Count; ++i)
        {
            if (string.IsNullOrWhiteSpace(paths[i])) continue;
            var minutes = 0;
            switch (scheduleKinds.ElementAtOrDefault(i))
            {
                case "1":
                    if (int.TryParse(intervals.ElementAtOrDefault(i), NumberStyles.None, CultureInfo.InvariantCulture, out var interval) &&
                        interval > 0 && interval <= (intervalUnits.ElementAtOrDefault(i) == "1" ? 168 : 10080))
                        minutes = interval * (intervalUnits.ElementAtOrDefault(i) == "1" ? 60 : 1);
                    else warnings.Add("已忽略无效或超出 7 天的定时校准周期。");
                    break;
                case "2": warnings.Add("未迁移按星期 / 时刻安排的校准，可在此设置按分钟间隔校准。"); break;
            }
            if (folders.Count >= 128) { warnings.Add("索引目录最多 128 个，已忽略余下的目录。"); break; }
            var folder = new FolderSettings(paths[i], i < recurse.Count && recurse[i] == "0" ? 1 : 0,
                i >= monitors.Count || monitors[i] != "0", minutes);
            try
            {
                var normalized = new ScopeSettings(new[] { folder }, new(), new()).Normalize().Folders[0];
                if (seen.Add(normalized.Path)) folders.Add(normalized);
                else warnings.Add($"已忽略重复的目录：{normalized.Path}");
            }
            catch (ArgumentException) { warnings.Add($"跳过不支持的目录：{paths[i]}"); }
            catch (NotSupportedException) { warnings.Add($"跳过不支持的目录：{paths[i]}"); }
        }
        if (folders.Count == 0) warnings.Add("未导入任何目录。请选择具体目录；不会把卷索引自动转成全盘扫描。");
        if (source.Keys.Any(k => k.StartsWith("ntfs_volume_", StringComparison.OrdinalIgnoreCase) ||
                k.StartsWith("refs_volume_", StringComparison.OrdinalIgnoreCase) ||
                k.StartsWith("fat_volume_", StringComparison.OrdinalIgnoreCase)))
            warnings.Add("已忽略 NTFS/ReFS/FAT 卷级配置。");
        return new(new ScopeSettings(folders, filters, ReadSearch(source)).Normalize(), warnings);
    }

    internal static ScopeSettings Parse(Dictionary<string, Dictionary<string, string>> ini)
    {
        var top = ini.GetValueOrDefault("ScopeFind") ?? ini[""];
        var paths = Csv(Get(top, "folders"));
        var folders = new List<FolderSettings>();
        for (var i = 0; i < paths.Count; ++i)
        {
            if (string.IsNullOrWhiteSpace(paths[i])) continue;
            var section = ini.GetValueOrDefault($"Folder.{i + 1}");
            folders.Add(section is null ? new(paths[i]) : new(paths[i], Number(section, "max_depth", 0),
                Flag(section, "monitor", true), Number(section, "rescan_minutes", 0), ReadFilters(section, csvFolders: false)));
        }
        return new(folders, ReadFilters(top, csvFolders: false), ReadSearch(top), Number(top, "result_limit", 200))
        {
            Desktop = ini.TryGetValue("Desktop", out var desktop) ? ReadDesktop(desktop) : null
        };
    }

    private static string Serialize(ScopeSettings settings)
    {
        var b = new StringBuilder("; ScopeFind · 空的 folders 表示不扫描任何目录。\n[ScopeFind]\n");
        b.Append("folders=").AppendJoin(',', settings.Folders.Select(f => Quote(f.Path))).AppendLine();
        AppendFilters(b, settings.Filters);
        Add(b, "match_case", settings.Search.MatchCase);
        Add(b, "match_path", settings.Search.MatchPath);
        Add(b, "match_whole_word", settings.Search.WholeWord);
        Add(b, "match_regex", settings.Search.Regex);
        Add(b, "operator_precedence", settings.Search.AndBeforeOr);
        b.AppendLine(FormattableString.Invariant($"result_limit={settings.ResultLimit}"));
        for (var i = 0; i < settings.Folders.Count; ++i)
        {
            var folder = settings.Folders[i];
            b.AppendLine().AppendLine(FormattableString.Invariant($"[Folder.{i + 1}]"));
            b.AppendLine(FormattableString.Invariant($"max_depth={folder.MaxDepth}"));
            Add(b, "monitor", folder.Monitor);
            b.AppendLine(FormattableString.Invariant($"rescan_minutes={folder.RescanMinutes}"));
            AppendFilters(b, folder.Filters ?? new());
        }
        if (settings.Desktop is { } desktop) AppendDesktop(b, desktop);
        return b.ToString();
    }

    private static DesktopSettings ReadDesktop(Dictionary<string, string> map)
    {
        if (!Enum.TryParse<DisplayTheme>(Get(map, "theme", nameof(DisplayTheme.System)), ignoreCase: true, out var theme))
            throw new FormatException("INI 设置 theme 必须是 System、Light 或 Dark。");
        var defaults = ShortcutSettings.Default;
        return new()
        {
            Theme = theme, CompactRows = Flag(map, "compact_rows", true), AlwaysOnTop = Flag(map, "always_on_top"),
            ShowMetadata = Flag(map, "show_metadata"), ShowTrayIcon = Flag(map, "show_tray_icon"),
            CloseToTray = Flag(map, "close_to_tray"),
            LiveSearch = Flag(map, "live_search", true), RecordHistory = Flag(map, "record_history"),
            History = new(Number(map, "history_days", HistoryPolicy.Default.Days), HistoryLimit(map)),
            Shortcuts = new(Get(map, "hotkey_show_window", defaults.ShowWindow), Get(map, "key_focus_search", defaults.FocusSearch),
                Get(map, "key_options", defaults.Options), Get(map, "key_advanced_search", defaults.AdvancedSearch),
                Get(map, "key_history", defaults.History), Get(map, "key_refresh", defaults.Refresh))
        };
    }

    private static void AppendDesktop(StringBuilder b, DesktopSettings desktop)
    {
        b.AppendLine().AppendLine("[Desktop]");
        b.Append("theme=").AppendLine(desktop.Theme.ToString());
        Add(b, "compact_rows", desktop.CompactRows);
        Add(b, "always_on_top", desktop.AlwaysOnTop);
        Add(b, "show_metadata", desktop.ShowMetadata);
        Add(b, "show_tray_icon", desktop.ShowTrayIcon);
        Add(b, "close_to_tray", desktop.CloseToTray);
        Add(b, "live_search", desktop.LiveSearch);
        Add(b, "record_history", desktop.RecordHistory);
        b.AppendLine(FormattableString.Invariant($"history_days={desktop.History.Days}"));
        b.AppendLine(FormattableString.Invariant($"history_limit={desktop.History.Limit}"));
        b.Append("hotkey_show_window=").AppendLine(desktop.Shortcuts.ShowWindow.Trim());
        b.Append("key_focus_search=").AppendLine(desktop.Shortcuts.FocusSearch.Trim());
        b.Append("key_options=").AppendLine(desktop.Shortcuts.Options.Trim());
        b.Append("key_advanced_search=").AppendLine(desktop.Shortcuts.AdvancedSearch.Trim());
        b.Append("key_history=").AppendLine(desktop.Shortcuts.History.Trim());
        b.Append("key_refresh=").AppendLine(desktop.Shortcuts.Refresh.Trim());
    }

    private static Dictionary<string, Dictionary<string, string>> ReadIni(string path)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (input.Length > 2_000_000) throw new FormatException("INI 文件超过 2 MB。");
        using var reader = new StreamReader(input, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var ini = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var values = NewSection(ini, "");
        while (reader.ReadLine() is { } raw)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#')) continue;
            if (line.StartsWith('[') && line.EndsWith(']')) { values = NewSection(ini, line[1..^1].Trim()); continue; }
            var equals = line.IndexOf('=');
            if (equals > 0) values[line[..equals].Trim()] = line[(equals + 1)..].Trim();
        }
        return ini;
    }

    private static Dictionary<string, string> NewSection(Dictionary<string, Dictionary<string, string>> ini, string name)
    {
        if (!ini.TryGetValue(name, out var section)) ini[name] = section = new(StringComparer.OrdinalIgnoreCase);
        return section;
    }

    private static string Quote(string value) => "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    internal static IReadOnlyList<string> Csv(string text)
    {
        var values = new List<string>();
        if (text.Length == 0) return values;
        var part = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; ++i)
        {
            var c = text[i];
            if (c == '"')
            {
                if (quoted && i + 1 < text.Length && text[i + 1] == '"') { part.Append('"'); ++i; }
                else quoted = !quoted;
            }
            else if (c == ',' && !quoted) { values.Add(part.ToString().Trim()); part.Clear(); }
            else part.Append(c);
        }
        if (quoted) throw new FormatException("INI 的目录列表包含未闭合引号。");
        values.Add(part.ToString().Trim());
        return values;
    }

    private static IndexFilters ReadFilters(Dictionary<string, string> map, bool csvFolders) => new(
        csvFolders ? string.Join(';', Csv(Get(map, "exclude_folders"))) : Get(map, "exclude_folders"),
        Get(map, "include_only_files"), Get(map, "exclude_files"), Flag(map, "exclude_hidden_files_and_folders"),
        Flag(map, "exclude_system_files_and_folders"));

    private static SearchOptions ReadSearch(Dictionary<string, string> map) => new(Flag(map, "match_case"),
        Flag(map, "match_path"), Flag(map, "match_whole_word"), Flag(map, "match_regex"), Flag(map, "operator_precedence"));

    private static void AppendFilters(StringBuilder b, IndexFilters f)
    {
        b.Append("exclude_folders=").AppendLine(f.ExcludeFolders);
        b.Append("include_only_files=").AppendLine(f.IncludeFiles);
        b.Append("exclude_files=").AppendLine(f.ExcludeFiles);
        Add(b, "exclude_hidden_files_and_folders", f.ExcludeHidden);
        Add(b, "exclude_system_files_and_folders", f.ExcludeSystem);
    }

    private static void Add(StringBuilder b, string key, bool value) => b.Append(key).Append('=').AppendLine(value ? "1" : "0");
    private static string Get(Dictionary<string, string> map, string key, string fallback = "") => map.GetValueOrDefault(key, fallback);
    private static bool Flag(Dictionary<string, string> map, string key, bool fallback = false) =>
        map.TryGetValue(key, out var value) ? value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase) : fallback;
    private static int Number(Dictionary<string, string> map, string key, int fallback) => !map.TryGetValue(key, out var s) ? fallback :
        int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var num) ? num :
            throw new FormatException($"INI 设置 {key} 必须是数字。");
    // Older builds allowed 1–250; lift legacy small values into the current 10–1000 range.
    private static int HistoryLimit(Dictionary<string, string> map)
    {
        var limit = Number(map, "history_limit", HistoryPolicy.Default.Limit);
        return limit is >= 1 and < 10 ? 10 : limit;
    }
}
