using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using ScopeFind.Core.Configuration;
using ScopeFind.Core.Indexing;

namespace ScopeFind.Core.Search;

public enum ResultFormat { Csv, Efu }

public static class ResultFiles
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static long WriteSelection(string path, ResultFormat format, IReadOnlyList<SearchEntry> entries, CancellationToken token = default) =>
        WriteQuery(path, format, emit =>
        {
            foreach (var entry in entries) { token.ThrowIfCancellationRequested(); emit(entry); }
            return entries.Count;
        }, token);

    internal static long WriteQuery(string path, ResultFormat format, Func<Action<SearchEntry>, long> read, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        path = PathRules.Normalize(Path.GetFullPath(path));
        var directory = Path.GetDirectoryName(path) ?? throw new ArgumentException("请选择输出文件。", nameof(path));
        PathRules.ProbeDirectory(directory);
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("不能将搜索结果覆盖到重解析点。");
        var temp = Path.Combine(directory, $".scopefind-{Guid.NewGuid():N}.tmp");
        try
        {
            long written;
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024))
            using (var writer = new StreamWriter(file, new UTF8Encoding(encoderShouldEmitUTF8Identifier: format == ResultFormat.Csv), 32 * 1024))
            {
                writer.NewLine = "\r\n";
                writer.WriteLine("Filename,Size,Date Modified,Date Created,Attributes");
                written = read(entry => BoundedCsv.Write(writer, entry.FullPath, entry.SizeBytes?.ToString(Invariant) ?? "",
                    Date(entry.ModifiedUtc, format), Date(entry.CreatedUtc, format), Attributes(entry)));
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite: true);
            return written;
        }
        finally { File.Delete(temp); }
    }

    private static string Attributes(SearchEntry e) => e.Attributes is { } flags ? ((uint)flags).ToString(Invariant) : e.IsDirectory ? "16" : "";

    private static string Date(DateTime? time, ResultFormat format) => time is not { } date ? "" :
        format == ResultFormat.Csv || date.Year < 1601 ? date.ToString("O", Invariant) : date.ToFileTimeUtc().ToString(Invariant);

    internal static EntryData? ParseEfu(string directory, Dictionary<string, int> header, string[] row)
    {
        try
        {
            var raw = header.Get(row, "Filename");
            if (string.IsNullOrWhiteSpace(raw) || raw.Contains("://", StringComparison.Ordinal)) return null;
            var path = raw.Replace('/', PathRules.Sep).Replace('\\', PathRules.Sep);
            var isRelative = !Path.IsPathFullyQualified(path);
            if (isRelative)
            {
                if (Path.IsPathRooted(path)) return null;
                path = Path.GetFullPath(path, directory);
            }
            path = PathRules.Normalize(path);
            if (isRelative && !PathRules.IsUnder(path, directory)) return null;
            var parent = Path.GetDirectoryName(path);
            var name = Path.GetFileName(path);
            if (parent is null || name.Length == 0) return null;
            var attrText = header.Get(row, "Attributes").Trim();
            FileAttributes? attributes = null;
            if (attrText.Length > 0)
            {
                var hex = attrText.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
                if (!uint.TryParse(hex ? attrText.AsSpan(2) : attrText, hex ? NumberStyles.HexNumber : NumberStyles.Integer, Invariant, out var flags))
                    return null;
                attributes = (FileAttributes)flags;
            }
            var folder = attributes is { } attr && (attr & FileAttributes.Directory) != 0;
            var sizeText = header.Get(row, "Size").Trim();
            long? size = null;
            if (!folder && sizeText.Length > 0)
            {
                if (!long.TryParse(sizeText, NumberStyles.None, Invariant, out var bytes)) return null;
                size = bytes;
            }
            return new EntryData(path, name, parent, folder, size, ParseDate(header.Get(row, "Date Modified")),
                ParseDate(header.Get(row, "Date Created")), attributes);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return null; }
    }

    private static DateTime? ParseDate(string input)
    {
        var text = input.Trim();
        if (text.Length == 0) return null;
        if (long.TryParse(text, NumberStyles.None, Invariant, out var fileTime) && text.Length != 4)
            return fileTime == 0 ? null : DateTime.FromFileTimeUtc(fileTime);
        if (DateTime.TryParse(text, Invariant, DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal, out var date)) return date;
        throw new FormatException("无效日期。");
    }
}
