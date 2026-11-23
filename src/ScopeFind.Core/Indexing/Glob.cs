using System;

namespace ScopeFind.Core.Indexing;

internal static class Glob
{
    internal static string[] Split(string text) => text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    internal static bool Matches(ReadOnlySpan<char> value, ReadOnlySpan<char> pattern, bool matchCase)
    {
        // Backslash is a literal path separator. Avoid regex compilation/allocations for index rules.
        int i = 0, p = 0, star = -1, restart = 0;
        while (i < value.Length)
        {
            if (p < pattern.Length && pattern[p] != '*' && (pattern[p] == '?' ||
                    (matchCase ? value[i] == pattern[p] : value.Slice(i, 1).Equals(pattern.Slice(p, 1), StringComparison.OrdinalIgnoreCase))))
            {
                ++p;
                ++i;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                restart = i;
            }
            else if (star >= 0)
            {
                p = star + 1;
                i = ++restart;
            }
            else return false;
        }
        while (p < pattern.Length && pattern[p] == '*') ++p;
        return p == pattern.Length;
    }
}
