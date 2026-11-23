using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using ScopeFind.Core.Search;

namespace ScopeFind.Core.Configuration;

public sealed class SearchPreferencesStore(string profileDirectory)
{
    private const int HistoryLimit = 100;
    private static readonly JsonSerializerOptions Format = new() { WriteIndented = true, MaxDepth = 12 };
    private readonly string directory = Path.GetFullPath(profileDirectory);
    private string PresetsFile => Path.Combine(directory, "SearchPresets.json");
    private string HistoryFile => Path.Combine(directory, "SearchHistory.json");

    public SearchPreferences Load() => (Read<SearchPreferences>(PresetsFile) ?? SearchPreferences.Empty).Validate();
    public void Save(SearchPreferences value) => Write(PresetsFile, value.Validate());

    public IReadOnlyList<HistoryItem> LoadHistory() => Fresh(Read<HistoryItem[]>(HistoryFile) ?? [], DateTime.UtcNow);
    public void ClearHistory() { if (File.Exists(HistoryFile)) File.Delete(HistoryFile); }

    public IReadOnlyList<HistoryItem> Remember(IReadOnlyList<HistoryItem> previous, string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > SearchSyntax.MaxQueryLength) return previous;
        var now = DateTime.UtcNow;
        var next = Fresh(previous.Where(h => !string.Equals(h.Text, text, StringComparison.Ordinal)).Prepend(new(text, now)), now);
        Write(HistoryFile, next);
        return next;
    }

    private static HistoryItem[] Fresh(IEnumerable<HistoryItem> items, DateTime now) => items
        .Where(h => h is not null && !string.IsNullOrWhiteSpace(h.Text) && h.Text.Length <= SearchSyntax.MaxQueryLength && h.UsedUtc >= now.AddDays(-90))
        .DistinctBy(h => h.Text, StringComparer.Ordinal).Take(HistoryLimit).ToArray();

    private static T? Read<T>(string path)
    {
        if (!File.Exists(path)) return default;
        using var stream = File.OpenRead(path);
        if (stream.Length > 4_000_000) throw new InvalidDataException("搜索预设或历史文件超过大小限制。");
        return JsonSerializer.Deserialize<T>(stream, Format) ?? throw new InvalidDataException("搜索预设或历史文件无效。");
    }

    private void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, $".{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(file, value, Format);
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
