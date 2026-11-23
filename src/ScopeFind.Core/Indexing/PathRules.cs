using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ScopeFind.Core.Indexing;

internal static class PathRules
{
    internal static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;
    internal static readonly char Sep = Path.DirectorySeparatorChar;

    internal static string Normalize(string path)
    {
        // .NET adds extended syntax internally for long paths; never accept device namespaces as roots.
        path = path.Trim().Replace(Path.AltDirectorySeparatorChar, Sep);
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal) ||
            path.Any(char.IsControl) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException($"请使用普通绝对路径：{path}");
        if (OperatingSystem.IsWindows())
        {
            var offset = path.Length > 1 && path[1] == ':' ? 2 : 0;
            if (path.AsSpan(offset).IndexOfAny("<>:\"|?*") >= 0)
                throw new ArgumentException($"路径包含不支持的字符：{path}");
        }
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (OperatingSystem.IsWindows() && full.StartsWith(@"\\", StringComparison.Ordinal))
        {
            full = full.TrimEnd(Sep);
            if (full.IndexOf(Sep, 2) < 0) throw new ArgumentException($"UNC 路径必须包含共享名：{full}");
        }
        return full;
    }

    internal static int Depth(string parent)
    {
        var root = Path.GetPathRoot(parent) ?? "";
        var remainder = parent.AsSpan(root.Length).Trim(Sep);
        return remainder.IsEmpty ? 0 : 1 + remainder.Count(Sep);
    }

    internal static string Key(string path) => path.ToUpperInvariant();
    internal static string Prefix(string path) => Path.EndsInDirectorySeparator(path) ? path : path + Sep;
    internal static string PrefixEnd(string prefix) => prefix[..^1] + (char)(Sep + 1);
    internal static bool IsUnder(string path, string root) => path.Length > root.Length &&
        path.StartsWith(root, StringComparison.OrdinalIgnoreCase) &&
        (Path.EndsInDirectorySeparator(root) || path[root.Length] == Sep);

    internal static string RelativeTo(string path, string root) => path[(Path.EndsInDirectorySeparator(root) ? root.Length : root.Length + 1)..];

    internal static bool IsUncRoot(string path) => OperatingSystem.IsWindows() &&
        path.StartsWith(@"\\", StringComparison.Ordinal) && Path.GetDirectoryName(path) is null;

    // Verify all ancestors for explicitly entered roots, not just their last path component.
    internal static void ProbeDirectory(string path)
    {
        var ancestors = new Stack<string>();
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
            ancestors.Push(current);
        while (ancestors.TryPop(out var next))
        {
            if (IsUncRoot(next))
            {
                // GetFileAttributes cannot query a bare UNC share root. Probe by enumeration instead.
                if (Comparer.Equals(next, path))
                {
                    using var probe = Directory.EnumerateFileSystemEntries(next).GetEnumerator();
                    _ = probe.MoveNext();
                }
                continue;
            }
            var attributes = File.GetAttributes(next);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("索引目录或其祖先是重解析点，已跳过。");
            if ((attributes & FileAttributes.Directory) == 0)
                throw new DirectoryNotFoundException("索引根不是目录。");
        }
    }
}
