using System.Globalization;
using ScopeFind.Core.Search;

namespace ScopeFind.App;

public sealed class DisplayRow
{
    public DisplayRow(SearchEntry entry) : this(entry, null) { }
    internal DisplayRow(SearchEntry entry, ShellIcons? icons) => (Entry, Icons) = (entry, icons);

    internal ShellIcons? Icons { get; }
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB", "PB"];
    internal SearchEntry Entry { get; }
    public string Name => Entry.Name;
    public string Parent => Entry.Parent;
    public string Size => Entry.SizeBytes is { } size ? FormatBytes(size) : "";
    public string Modified => Date(Entry.ModifiedUtc);
    public string Created => Date(Entry.CreatedUtc);
    public string Type => Entry.IsDirectory ? "文件夹" : Entry.Extension;
    private static string Date(System.DateTime? time) => time?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "";
    private static string FormatBytes(long size)
    {
        var n = (double)size;
        var unit = 0;
        while (n >= 1024 && unit < Units.Length - 1) { n /= 1024; ++unit; }
        return (unit == 0 ? n.ToString("N0") : n.ToString("0.##")) + " " + Units[unit];
    }
}
