using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace ScopeFind.Core.Indexing;

internal sealed class IndexPattern
{
    private readonly string wildcard;
    private readonly Regex? regex;
    private readonly bool absolute;
    private readonly bool relative;

    internal IndexPattern(string pattern, bool directory = false)
    {
        wildcard = pattern;
        if (pattern.StartsWith("regex:", StringComparison.OrdinalIgnoreCase))
        {
            if (pattern.Length == 6 || pattern.Length > 1024) throw new ArgumentException("regex: 索引规则不能为空，最多 1024 字符。");
            try
            {
                regex = new(pattern[6..], RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                    TimeSpan.FromMilliseconds(50));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            { throw new ArgumentException("索引规则的正则无效或使用了不支持的语法（如反向引用、环视）。"); }
        }
        else if (directory)
        {
            wildcard = Path.TrimEndingDirectorySeparator(pattern.Replace(Path.AltDirectorySeparatorChar, PathRules.Sep));
            absolute = Path.IsPathFullyQualified(wildcard);
            relative = wildcard.Contains(PathRules.Sep);
        }
    }

    internal static IndexPattern[] Compile(string expressions, bool directory = false)
    {
        var rules = Glob.Split(expressions);
        if (rules.Length > 128) throw new ArgumentException("每个索引过滤字段最多 128 条规则。");
        return rules.Select(p => new IndexPattern(p, directory)).ToArray();
    }

    internal bool Matches(string name) => Match(name);
    internal bool MatchesDirectory(string path, string name, string root)
    {
        // Regex rules see the full path; plain wildcard rules keep their basename/relative/absolute distinction.
        if (regex is not null) return Match(path);
        return Match(absolute ? path : relative ? path.AsSpan(PathRules.Prefix(root).Length) : name);
    }

    private bool Match(ReadOnlySpan<char> value)
    {
        if (regex is null) return Glob.Matches(value, wildcard, false);
        try { return regex.IsMatch(value); }
        catch (RegexMatchTimeoutException) { throw new IOException("索引过滤正则超时，已停止本次目录校准；请简化过滤表达式。"); }
    }
}
