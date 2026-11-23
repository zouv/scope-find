using System;
using System.Collections.Generic;
using System.Linq;
using ScopeFind.Core.Configuration;
using ScopeFind.Core.Search;

namespace ScopeFind.App;

internal sealed record SearchChoice(string Key, string Label, SearchCategory Category = SearchCategory.All, SearchFilter? Filter = null, string? Alias = null)
{
    internal static IReadOnlyList<SearchChoice> Build(SearchPreferences p) => new SearchChoice[]
    {
        BuiltIn(SearchCategory.All, "全部", "Everything"), BuiltIn(SearchCategory.File, "文件", "Files"),
        BuiltIn(SearchCategory.Folder, "文件夹", "Folders"), BuiltIn(SearchCategory.Document, "文档", "Doc"),
        BuiltIn(SearchCategory.Picture, "图片", "Pic"), BuiltIn(SearchCategory.Audio, "音频"),
        BuiltIn(SearchCategory.Video, "视频"), BuiltIn(SearchCategory.Archive, "压缩包", "Compressed"),
        BuiltIn(SearchCategory.Executable, "可执行文件", "Exe")
    }.Concat(p.Filters.Select(f => new SearchChoice("custom:" + f.Name, f.Name, Filter: f, Alias: f.Macro))).ToArray();

    internal static SearchChoice? Find(IReadOnlyList<SearchChoice> choices, string? value)
    {
        if (string.IsNullOrEmpty(value)) return choices[0];
        bool Equals(string? label) => string.Equals(label, value, StringComparison.OrdinalIgnoreCase);
        return choices.FirstOrDefault(c => Equals(c.Key)) ??
            choices.FirstOrDefault(c => c.Filter is not null && (Equals(c.Label) || Equals(c.Alias))) ??
            choices.FirstOrDefault(c => Equals(c.Label) || Equals(c.Alias) || (c.Filter is null && Equals(c.Category.ToString())));
    }

    private static SearchChoice BuiltIn(SearchCategory category, string label, string? alias = null) => new("builtin:" + category, label, category, Alias: alias);
}
