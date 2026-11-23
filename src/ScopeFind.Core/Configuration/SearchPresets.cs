using System;
using System.Collections.Generic;
using System.Linq;
using ScopeFind.Core.Search;

namespace ScopeFind.Core.Configuration;

public sealed record SearchOverrides(bool? MatchCase = null, bool? MatchPath = null, bool? WholeWord = null, bool? Regex = null)
{
    public SearchOptions Apply(SearchOptions current) => current with
    {
        MatchCase = MatchCase ?? current.MatchCase, MatchPath = MatchPath ?? current.MatchPath,
        WholeWord = WholeWord ?? current.WholeWord, Regex = Regex ?? current.Regex
    };

    public static SearchOverrides Capture(SearchOptions options) => new(options.MatchCase, options.MatchPath, options.WholeWord, options.Regex);
}

public sealed record SearchMacro(string Text, SearchOverrides Options);
public sealed record SearchFilter(string Name, string Text, string Macro, SearchOverrides Options);
public sealed record SearchBookmark(string Name, string Text, string Macro, SearchOverrides Options,
    SearchSort Sort = SearchSort.Name, bool Descending = false, string Filter = "");
public sealed record SearchPreferences(IReadOnlyList<SearchFilter> Filters, IReadOnlyList<SearchBookmark> Bookmarks,
    bool RecordHistory = false, bool AlwaysOnTop = false, bool ShowMetadata = false)
{
    public static SearchPreferences Empty { get; } = new([], []);
    internal const int MaxPresets = 100;

    public IReadOnlyDictionary<string, SearchMacro> BuildMacros()
    {
        var macros = new Dictionary<string, SearchMacro>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Filters) Add(item.Macro, item.Text, item.Options);
        foreach (var item in Bookmarks) Add(item.Macro, item.Text, item.Options);
        return macros;

        void Add(string macro, string text, SearchOverrides options)
        {
            if (macro.Length != 0 && !macros.TryAdd(macro, new(text, options with { Regex = options.Regex ?? false })))
                throw new ArgumentException($"宏名称重复：{macro}:");
        }
    }

    public SearchPreferences Validate()
    {
        if (Filters is null || Bookmarks is null || Filters.Count > MaxPresets || Bookmarks.Count > MaxPresets)
            throw new ArgumentException($"过滤器与书签各最多保存 {MaxPresets} 项。");
        var filterNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var bookmarkNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Filters)
        {
            if (item?.Options is null) throw new ArgumentException("过滤器设置无效。");
            ValidateFields(item.Name, item.Text, item.Macro, filterNames);
        }
        foreach (var item in Bookmarks)
        {
            if (item?.Options is null) throw new ArgumentException("书签设置无效。");
            ValidateFields(item.Name, item.Text, item.Macro, bookmarkNames);
            if (!Enum.IsDefined(item.Sort) || item.Filter is null || item.Filter.Length > 80 || item.Filter.Any(char.IsControl))
                throw new ArgumentException("书签的排序或过滤器无效。");
        }
        var macros = BuildMacros();
        foreach (var item in Filters.Concat(Bookmarks.Select(b => new SearchFilter(b.Name, b.Text, b.Macro, b.Options))))
            SearchSyntax.Validate(new(item.Text, item.Options.Apply(new()), Macros: macros));
        return this;
    }

    private static void ValidateFields(string name, string text, string macro, HashSet<string> names)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80 || name.Any(char.IsControl) || !names.Add(name))
            throw new ArgumentException("名称不能为空、重复、超过 80 字或包含控制字符。");
        if (text is null || text.Length > SearchSyntax.MaxQueryLength || text.Any(char.IsControl))
            throw new ArgumentException($"搜索式过长或包含控制字符：{name}");
        if (macro is null || !QueryParser.ValidMacroName(macro))
            throw new ArgumentException($"宏名只能是 2–32 个 ASCII 字母、数字、下划线，以字母开头，且不能占用系统关键字：{macro}");
    }
}

public sealed record HistoryItem(string Text, DateTime UsedUtc);
