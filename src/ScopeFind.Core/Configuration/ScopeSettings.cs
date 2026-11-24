using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ScopeFind.Core.Indexing;

namespace ScopeFind.Core.Configuration;

public sealed record SearchOptions(bool MatchCase = false, bool MatchPath = false, bool WholeWord = false,
    bool Regex = false, bool AndBeforeOr = false);

public sealed record IndexFilters(string ExcludeFolders = "", string IncludeFiles = "", string ExcludeFiles = "",
    bool ExcludeHidden = false, bool ExcludeSystem = false);

public sealed record FolderSettings(string Path, int MaxDepth = 0, bool Monitor = true,
    int RescanMinutes = 0, IndexFilters? Filters = null);

public sealed record ScopeSettings(IReadOnlyList<FolderSettings> Folders, IndexFilters Filters,
    SearchOptions Search, int ResultLimit = 200)
{
    public static ScopeSettings Empty { get; } = new(Array.Empty<FolderSettings>(), new(), new());

    // A missing [Desktop] section leaves legacy preset display/history preferences eligible for migration.
    public DesktopSettings? Desktop { get; init; }

    public ScopeSettings Normalize()
    {
        if (Folders.Count > 128) throw new ArgumentException("最多可配置 128 个索引目录。");
        if (ResultLimit is < 1 or > 5_000) throw new ArgumentException("结果上限必须在 1–5000 之间。");
        Desktop?.Validate();
        ValidateFilters(Filters);
        var paths = new HashSet<string>(PathRules.Comparer);
        var folders = new List<FolderSettings>(Folders.Count);
        foreach (var folder in Folders)
        {
            var path = PathRules.Normalize(Environment.ExpandEnvironmentVariables(folder.Path));
            if (!paths.Add(path)) throw new ArgumentException($"重复的索引目录：{path}");
            if (folder.MaxDepth is < 0 or > 1024 || folder.RescanMinutes is < 0 or > 10_080)
                throw new ArgumentException("目录深度必须为 0–1024，校准间隔必须为 0–10080 分钟。");
            ValidateFilters(folder.Filters ?? new());
            folders.Add(folder with { Path = path, Filters = folder.Filters ?? new() });
        }
        return this with { Folders = folders.ToArray() };
    }

    private static void ValidateFilters(IndexFilters filters)
    {
        foreach (var text in new[] { filters.ExcludeFolders, filters.IncludeFiles, filters.ExcludeFiles })
        {
            if (text.Length > 16_384 || text.Any(char.IsControl))
                throw new ArgumentException("过滤规则过长或包含换行/控制字符，请用分号分隔规则。");
            _ = IndexPattern.Compile(text);
        }
    }
}
