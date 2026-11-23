using System.Globalization;
using System.Windows.Media;
using ScopeFind.Core.Search;

namespace ScopeFind.App;

public sealed class DisplayRow(SearchEntry entry)
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB", "PB"];
    private static readonly Brush FolderBrush = MakeBrush(172, 111, 14);
    private static readonly Brush FileBrush = MakeBrush(83, 103, 121);
    internal SearchEntry Entry { get; } = entry;
    public string Name => Entry.Name;
    public string Parent => Entry.Parent;
    public string Size => Entry.SizeBytes is { } size ? FormatBytes(size) : "";
    public string Modified => Date(Entry.ModifiedUtc);
    public string Created => Date(Entry.CreatedUtc);
    public string Type => Entry.IsDirectory ? "文件夹" : Entry.Extension;
    private static string Date(System.DateTime? time) => time?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "";
    public string Symbol => Entry.IsDirectory ? "\uE8B7" : "\uE7C3";
    public Brush SymbolBrush => Entry.IsDirectory ? FolderBrush : FileBrush;

    private static Brush MakeBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static string FormatBytes(long size)
    {
        var n = (double)size;
        var unit = 0;
        while (n >= 1024 && unit < Units.Length - 1) { n /= 1024; ++unit; }
        return (unit == 0 ? n.ToString("N0") : n.ToString("0.##")) + " " + Units[unit];
    }
}
