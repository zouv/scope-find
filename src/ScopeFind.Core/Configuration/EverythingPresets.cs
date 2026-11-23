using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using ScopeFind.Core.Search;

namespace ScopeFind.Core.Configuration;

public sealed record PresetImport(SearchPreferences Preferences, int Added, int Skipped, IReadOnlyList<string> Warnings);

public static class EverythingPresets
{
    // Read only; never replace existing presets, enable indexing or import a global hotkey.
    public static PresetImport Import(string file, SearchPreferences current, bool bookmarks)
    {
        using var stream = File.OpenRead(file);
        if (stream.Length > 2_000_000) throw new InvalidDataException("Everything 预设 CSV 不能超过 2 MB。");
        using var text = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        using var rows = BoundedCsv.Read(text).GetEnumerator();
        if (!rows.MoveNext()) throw new InvalidDataException("未找到 CSV 表头。");
        var header = BoundedCsv.Header(rows.Current);
        if (!header.ContainsKey("Name") || !header.ContainsKey("Search")) throw new InvalidDataException("CSV 必须包含 Name 和 Search 列。");
        var filters = current.Filters.ToList();
        var saved = current.Bookmarks.ToList();
        var warnings = new List<string>();
        var occupied = new HashSet<string>(current.BuildMacros().Keys, StringComparer.OrdinalIgnoreCase);
        var added = 0;
        var skipped = 0;
        while (rows.MoveNext())
        {
            var row = rows.Current;
            string Get(string field) => header.Get(row, field);
            var name = Get("Name").Trim();
            var query = Get("Search");
            var macro = Get("Macro").Trim().TrimEnd(':');
            var flags = new SearchOverrides(Flag(Get("Case")), Flag(Get("Path")), Flag(Get("Whole Word")), Flag(Get("Regex")));
            if (name.Length == 0 || name.Length > 80 || name.Any(char.IsControl) || (name.Equals("Everything", StringComparison.OrdinalIgnoreCase) && query.Length == 0) ||
                (bookmarks ? saved.Count : filters.Count) == SearchPreferences.MaxPresets ||
                (bookmarks ? saved.Any(b => b.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) : filters.Any(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase))))
            { ++skipped; continue; }
            var hasDiacritics = Flag(Get("Diacritics")) == true;
            var droppedMacro = !QueryParser.ValidMacroName(macro) || occupied.Contains(macro);
            if (droppedMacro) macro = "";
            var sort = Sort(Get("Sort"), out var descending, out var sortSupported);
            var filterName = Get("Filter").Trim();
            if (filterName.Length > 80 || filterName.Any(char.IsControl)) filterName = "";
            try
            {
                if (query.Any(char.IsControl)) throw new ArgumentException("查询中有控制字符。");
                // Validate again in the preferences transaction. References to existing macros are supported;
                // forward references in the source, not yet added here, are reported as skipped.
                SearchSyntax.Validate(new(query, flags.Apply(new()), Macros: (current with { Filters = filters, Bookmarks = saved }).BuildMacros()));
                if (bookmarks) saved.Add(new(name, query, macro, flags, sort, Flag(Get("Descending")) ?? descending, filterName));
                else filters.Add(new(name, query, macro, flags));
                if (macro.Length > 0) occupied.Add(macro);
                ++added;
                if (droppedMacro && warnings.Count < 20) warnings.Add($"{name}：宏名称不可用，已保留预设但忽略该宏。");
                if (hasDiacritics && warnings.Count < 20) warnings.Add($"{name}：未迁移重音匹配选项。");
                if (bookmarks && !sortSupported && warnings.Count < 20) warnings.Add($"{name}：排序格式未识别，已使用名称升序。");
            }
            catch (Exception ex) when (ex is ArgumentException or QuerySyntaxException)
            { ++skipped; if (warnings.Count < 20) warnings.Add($"{name}：查询语法不兼容，已跳过。"); }
        }
        return new((current with { Filters = filters.ToArray(), Bookmarks = saved.ToArray() }).Validate(), added, skipped, warnings.ToArray());
    }

    private static bool? Flag(string value) => value.Trim().ToLowerInvariant() switch
    {
        "1" or "true" => true, "0" or "false" => false, _ => null
    };

    private static SearchSort Sort(string value, out bool descending, out bool supported)
    {
        descending = false;
        supported = true;
        value = value.Trim();
        if (value.Length == 0) return SearchSort.Name;
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var code))
        {
            descending = code is 2 or 4 or 6 or 8 or 12 or 14;
            var result = code switch
            {
                1 or 2 => SearchSort.Name, 3 or 4 => SearchSort.ParentPath, 5 or 6 => SearchSort.Size,
                7 or 8 => SearchSort.Extension, 11 or 12 => SearchSort.Created, 13 or 14 => SearchSort.Modified,
                _ => (SearchSort?)null
            };
            if (result is { } sort) return sort;
        }
        else if (Enum.TryParse<SearchSort>(value, true, out var named) && Enum.IsDefined(named)) return named;
        supported = false;
        return SearchSort.Name;
    }
}
