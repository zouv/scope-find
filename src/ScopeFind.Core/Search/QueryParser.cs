using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using ScopeFind.Core.Configuration;
using ScopeFind.Core.Indexing;

namespace ScopeFind.Core.Search;

internal sealed record QuerySql(string Predicate, IReadOnlyList<KeyValuePair<string, object>> Arguments,
    IReadOnlyList<Func<string, bool>> Matchers, int? Limit);

internal sealed class QueryParser
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(25);
    private static readonly string[] Comparisons = [">=", "<=", ">", "<", "="];
    private static readonly HashSet<string> Reserved = new(("file files folder folders nofileonly nofolderonly case nocase path nopath wholeword ww nowholeword noww wfn wholefilename nowfn nowholefilename regex noregex ext parent infolder nosubfolders under ancestor size dm datemodified dc datecreated attrib attributes len length depth parents startwith endwith count dupe sizedupe wildcards nowildcards quot content").Split(' '), StringComparer.OrdinalIgnoreCase);
    private readonly DateTime localNow;
    private readonly IReadOnlyDictionary<string, SearchMacro>? macros;
    private readonly List<KeyValuePair<string, object>> parameters = [];
    private readonly List<Func<string, bool>> matchers = [];
    private readonly HashSet<string> expansion = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<Token> tokens = Array.Empty<Token>();
    private int position;
    private int terms;
    private int? limit;

    private QueryParser(DateTime localNow, IReadOnlyDictionary<string, SearchMacro>? macros)
    {
        this.localNow = localNow;
        this.macros = macros;
    }

    internal static bool ValidMacroName(string name) => name.Length == 0 || (name.Length is >= 2 and <= 32 &&
        char.IsAsciiLetter(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') &&
        !Reserved.Contains(name));

    internal static QuerySql Parse(SearchRequest request, DateTime? localNow = null)
    {
        var parser = new QueryParser(localNow ?? DateTime.Now, request.Macros);
        var sql = parser.ParseText(request.Text, request.Options, 0);
        var categoryTerm = request.Category switch
        {
            SearchCategory.File => "file:", SearchCategory.Folder => "folder:", SearchCategory.Document => "doc:",
            SearchCategory.Picture => "pic:", SearchCategory.Audio => "audio:", SearchCategory.Video => "video:",
            SearchCategory.Archive => "zip:", SearchCategory.Executable => "exe:", _ => null
        };
        if (categoryTerm is not null) sql = And(sql, parser.Term(categoryTerm, true, TermOptions.From(request.Options), 0, allowMacro: false));
        if (request.Filter is { } filter)
            sql = And(sql, parser.ParseText(filter.Text, filter.Options.Apply(request.Options with { Regex = false }), 0));
        return new(sql, parser.parameters, parser.matchers, parser.limit);
    }

    private string ParseText(string text, SearchOptions options, int depth) => ParseText(text, TermOptions.From(options), options.Regex, depth);

    private string ParseText(string text, TermOptions flags, bool regex, int depth)
    {
        if (text.Any(c => char.IsControl(c) && !char.IsWhiteSpace(c))) throw new QuerySyntaxException("查询中包含不支持的控制字符。");
        if (text.Length > SearchSyntax.MaxQueryLength) throw new QuerySyntaxException("查询最多 2048 个字符。");
        if (string.IsNullOrWhiteSpace(text)) return "1";
        if (regex) return RegexSql(flags.MatchPath ? "full_path" : "name", text, flags.MatchCase);
        var previous = tokens;
        var restore = position;
        try
        {
            tokens = Lex(text);
            position = 0;
            var sql = Expression(flags, depth);
            if (Current.Kind != Kind.End) throw new QuerySyntaxException("查询的分组符号不匹配。");
            return sql;
        }
        finally { tokens = previous; position = restore; }
    }

    // Everything 1.4 defaults to OR binding before implicit AND; operator_precedence=1 reverses this.
    private string Expression(TermOptions flags, int depth)
    {
        var group = new List<string> { Tighter(flags, depth) };
        while (flags.AndBeforeOr ? Current.Kind == Kind.Or : StartsTerm(Current.Kind))
        {
            if (flags.AndBeforeOr) ++position;
            group.Add(Tighter(flags, depth));
        }
        return Join(group, flags.AndBeforeOr ? " OR " : " AND ");
    }

    private string Tighter(TermOptions flags, int depth)
    {
        var group = new List<string> { Unary(flags, depth) };
        while (flags.AndBeforeOr ? StartsTerm(Current.Kind) : Current.Kind == Kind.Or)
        {
            if (!flags.AndBeforeOr) ++position;
            group.Add(Unary(flags, depth));
        }
        return Join(group, flags.AndBeforeOr ? " AND " : " OR ");
    }

    private string Unary(TermOptions flags, int depth)
    {
        if (++terms > 512 || depth > 20) throw new QuerySyntaxException("搜索词或宏展开过多，或分组嵌套过深。");
        var negated = false;
        while (Current.Kind == Kind.Not) { negated = !negated; ++position; }
        string sql;
        if (Current.Kind == Kind.Open)
        {
            ++position;
            sql = Expression(flags, depth + 1);
            if (Current.Kind != Kind.Close) throw new QuerySyntaxException("缺少分组结束符 >。");
            ++position;
        }
        else if (Current.Kind == Kind.Word)
        {
            var token = tokens[position++];
            sql = Term(token.Text, token.Prefix, flags, depth);
        }
        else throw new QuerySyntaxException("运算符后需要搜索词或分组。");
        return negated ? $"(NOT ({sql}))" : sql;
    }

    private string Term(string text, bool allowPrefix, TermOptions flags, int depth, bool allowMacro = true)
    {
        if (depth > 20) throw new QuerySyntaxException("查询修饰符过多。");
        var colon = text.IndexOf(':');
        if (!allowPrefix || colon <= 1 || !char.IsAsciiLetter(text[0]) ||
            !text[..colon].All(c => char.IsAsciiLetterOrDigit(c) || c == '_')) return TextSql(text, flags);
        var name = text[..colon].ToLowerInvariant();
        var value = text[(colon + 1)..];
        string Modified(TermOptions next) => value.Length > 0 ? Term(value, true, next, depth + 1) :
            CurrentIsGroup() ? Unary(next, depth + 1) : throw new QuerySyntaxException($"{name}: 需要搜索词。");
        string KindOnly(string kind) => value.Length > 0 ? And(kind, Term(value, true, flags, depth + 1)) :
            CurrentIsGroup() ? And(kind, Unary(flags, depth + 1)) : kind;
        bool CurrentIsGroup() => position < tokens.Count && Current.Kind == Kind.Open;
        if (allowMacro && macros is not null && !Reserved.Contains(name) && macros.TryGetValue(name, out var macro))
            return Expand(name, value, macro, flags, depth);
        return name switch
        {
            "file" or "files" => KindOnly("kind=0"),
            "folder" or "folders" => KindOnly("kind=1"),
            "nofileonly" or "nofolderonly" => Modified(flags),
            "case" => Modified(flags with { MatchCase = true }),
            "nocase" => Modified(flags with { MatchCase = false }),
            "path" => Modified(flags with { MatchPath = true, ForcedPath = true }),
            "nopath" => Modified(flags with { MatchPath = false, ForcedPath = true }),
            "wholeword" or "ww" => Modified(flags with { WholeWord = true }),
            "nowholeword" or "noww" => Modified(flags with { WholeWord = false }),
            "wfn" or "wholefilename" => Modified(flags with { WholeName = true }),
            "nowfn" or "nowholefilename" => Modified(flags with { WholeName = false, WholeWildcard = false }),
            "regex" => RegexSql(flags.MatchPath ? "full_path" : "name", value, flags.MatchCase),
            "noregex" => Modified(flags),
            "wildcards" => Modified(flags with { Wildcards = true }),
            "nowildcards" => Modified(flags with { Wildcards = false }),
            "ext" => Extensions(value),
            "parent" or "infolder" or "nosubfolders" => Parent(value, recursive: false),
            "under" or "ancestor" => Parent(value, recursive: true),
            "size" => Size(value),
            "dm" or "datemodified" => Date("modified_ticks", value),
            "dc" or "datecreated" => Date("created_ticks", value),
            "attrib" or "attributes" => Attributes(value),
            "len" or "length" => Numeric("length(name)", value, Number),
            "depth" or "parents" => Numeric("path_depth", value, Number),
            "startwith" => Modified(flags with { StartsWith = true }),
            "endwith" => Modified(flags with { EndsWith = true }),
            "count" => Count(value),
            "dupe" => Duplicate("name_key", value),
            "sizedupe" => Duplicate("size_bytes", value),
            "audio" => FileKind(value, "aac;flac;m4a;mp3;ogg;wav;wma", flags, depth),
            "zip" or "compressed" => FileKind(value, "7z;gz;rar;tar;zip;bz2;xz", flags, depth),
            "doc" => FileKind(value, "doc;docx;md;odt;pdf;ppt;pptx;rtf;txt;xls;xlsx", flags, depth),
            "exe" or "executable" => FileKind(value, "bat;cmd;exe;msi;ps1", flags, depth),
            "pic" => FileKind(value, "avif;bmp;gif;heic;jpeg;jpg;png;svg;tif;tiff;webp", flags, depth),
            "video" => FileKind(value, "avi;m4v;mkv;mov;mp4;mpeg;webm;wmv", flags, depth),
            _ => throw new QuerySyntaxException($"暂不支持 {name}:；搜索字面文本请加双引号。")
        };
    }

    private string Expand(string name, string suffix, SearchMacro macro, TermOptions flags, int depth)
    {
        if (!expansion.Add(name)) throw new QuerySyntaxException($"宏存在循环引用：{name}:");
        try
        {
            var settings = macro.Options.Apply(new(flags.MatchCase, flags.MatchPath, flags.WholeWord, false, flags.AndBeforeOr));
            var macroFlags = flags with { MatchCase = settings.MatchCase, MatchPath = settings.MatchPath, WholeWord = settings.WholeWord,
                ForcedPath = flags.ForcedPath || macro.Options.MatchPath.HasValue };
            var result = ParseText(macro.Text, macroFlags, settings.Regex, depth + 1);
            return suffix.Length == 0 ? result : And(result, Term(suffix, true, flags, depth + 1));
        }
        finally { expansion.Remove(name); }
    }

    private string FileKind(string value, string extensions, TermOptions flags, int depth) => value.Length == 0 ?
        Extensions(extensions) : And(Extensions(extensions), Term(value, true, flags, depth + 1));

    private string TextSql(string text, TermOptions flags)
    {
        if (text.Length == 0) return "1";
        var path = flags.MatchPath || (!flags.ForcedPath && text.IndexOfAny(['\\', '/']) >= 0);
        if (path) text = text.Replace('\\', PathRules.Sep).Replace('/', PathRules.Sep);
        var column = path ? "full_path" : "name";
        var keyColumn = flags.MatchCase ? column : path ? "path_key" : "name_key";
        var needle = flags.MatchCase ? text : PathRules.Key(text);
        if (flags.Wildcards && text.IndexOfAny(['*', '?']) >= 0)
        {
            if (!flags.WholeWildcard && !flags.WholeName)
            {
                if (!flags.StartsWith) text = "*" + text;
                if (!flags.EndsWith) text += "*";
                needle = flags.MatchCase ? text : PathRules.Key(text);
            }
            var middle = needle.Trim('*');
            if (middle.Length == 0) return "1";
            if (middle.IndexOfAny(['*', '?']) >= 0)
            {
                var complex = Matcher(column, s => Glob.Matches(s, text, flags.MatchCase));
                var prefix = needle[..needle.IndexOfAny(['*', '?'])];
                return prefix.Length == 0 ? complex : And(Prefix(keyColumn, prefix), complex);
            }
            if (!needle.StartsWith('*')) return Prefix(keyColumn, middle);
            if (needle.EndsWith('*')) return $"instr({keyColumn},{Arg(middle)})>0";
            var arg = Arg(middle);
            return $"substr({keyColumn},-length({arg}))={arg}";
        }
        if (flags.WholeName) return $"{keyColumn}={Arg(needle)}";
        if (flags.WholeWord) return Matcher(column, s => HasWord(s, text, flags.MatchCase));
        if (flags.StartsWith && flags.EndsWith) return $"{keyColumn}={Arg(needle)}";
        if (flags.StartsWith) return Prefix(keyColumn, needle);
        if (flags.EndsWith) { var arg = Arg(needle); return $"substr({keyColumn},-length({arg}))={arg}"; }
        return $"instr({keyColumn},{Arg(needle)})>0";
    }

    // SQLite BINARY compares UTF-8. An exclusive successor of a Unicode prefix enables B-tree seeking.
    private string Prefix(string column, string value)
    {
        for (var end = value.Length; end > 0;)
        {
            var scalar = char.IsLowSurrogate(value[end - 1]) && end >= 2 && char.IsHighSurrogate(value[end - 2]);
            var start = end - (scalar ? 2 : 1);
            var c = scalar ? char.ConvertToUtf32(value[start], value[start + 1]) : value[start];
            if (c is >= 0xD800 and <= 0xDFFF) break;
            if (c < 0x10FFFF)
            {
                var next = char.ConvertFromUtf32(c == 0xD7FF ? 0xE000 : c + 1);
                return $"({column}>={Arg(value)} AND {column}<{Arg(value[..start] + next)})";
            }
            end = start;
        }
        return $"instr({column},{Arg(value)})=1";
    }

    private string Extensions(string text)
    {
        if (text.Length == 0) return "(kind=0 AND extension_key='')";
        var extensions = text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.TrimStart('.')).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (extensions.Length is 0 or > 128) throw new QuerySyntaxException("ext: 请用分号分隔扩展名，最多 128 项。");
        return $"(kind=0 AND extension_key IN ({string.Join(',', extensions.Select(s => Arg(PathRules.Key(s))))}))";
    }

    private string Parent(string text, bool recursive)
    {
        try
        {
            var key = PathRules.Key(PathRules.Normalize(text));
            return recursive ? Prefix("path_key", PathRules.Prefix(key)) : $"parent_key={Arg(key)}";
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        { throw new QuerySyntaxException("parent: / under: 需要有效的绝对路径。"); }
    }

    private string Count(string text)
    {
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count is < 1)
            throw new QuerySyntaxException("count: 需要正整数。");
        limit = Math.Min(limit ?? count, count);
        return "1";
    }

    private static string Duplicate(string column, string value)
    {
        if (value.Length > 0) throw new QuerySyntaxException("dupe: / sizedupe: 后请留空格再输入其他条件。");
        return $"EXISTS (SELECT 1 FROM entries AS other WHERE other.{column}=entries.{column} AND other.rowid<>entries.rowid)";
    }

    private string Attributes(string value)
    {
        if (value.Equals("unknown", StringComparison.OrdinalIgnoreCase)) return "attributes IS NULL";
        var mask = 0;
        foreach (var c in value.ToUpperInvariant()) mask |= c switch
        {
            'R' => 0x1, 'H' => 0x2, 'S' => 0x4, 'D' => 0x10, 'A' => 0x20, 'N' => 0x80, 'T' => 0x100,
            'P' => 0x200, 'L' => 0x400, 'C' => 0x800, 'O' => 0x1000, 'I' => 0x2000, 'E' => 0x4000,
            _ => throw new QuerySyntaxException("attrib: 请使用属性缩写，如 H（隐藏）、R（只读）、D（文件夹）。")
        };
        if (mask == 0) throw new QuerySyntaxException("attrib: 需要至少一个属性缩写。");
        var argument = Arg(mask);
        return $"(attributes IS NOT NULL AND (attributes & {argument})={argument})";
    }

    private string Size(string text) => text.Equals("unknown", StringComparison.OrdinalIgnoreCase) ? "(kind=0 AND size_bytes IS NULL)" :
        $"(kind=0 AND size_bytes IS NOT NULL AND ({Numeric("size_bytes", text, Bytes)}))";

    private string Numeric(string column, string text, Func<string, long> parse)
    {
        var parts = text.Split("..", StringSplitOptions.None);
        if (parts.Length == 2)
        {
            var min = parse(parts[0]); var max = parse(parts[1]);
            if (min > max) throw new QuerySyntaxException("范围起点不得大于终点。");
            return $"{column} BETWEEN {Arg(min)} AND {Arg(max)}";
        }
        if (parts.Length != 1) throw new QuerySyntaxException("无效的数值范围。");
        var (comparison, value) = Compare(text);
        return $"{column}{comparison}{Arg(parse(value))}";
    }

    private static long Number(string text) => long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var result) ? result :
        throw new QuerySyntaxException("需要非负整数或 min..max 范围。");

    private static long Bytes(string raw)
    {
        var text = raw.Trim().ToLowerInvariant();
        var i = 0;
        while (i < text.Length && (char.IsAsciiDigit(text[i]) || text[i] == '.')) ++i;
        if (!decimal.TryParse(text[..i], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
            throw new QuerySyntaxException("无效的文件大小，例如 size:>10mb。");
        long scale = text[i..].Trim() switch
        {
            "" or "b" => 1L, "k" or "kb" or "kib" => 1L << 10,
            "m" or "mb" or "mib" => 1L << 20, "g" or "gb" or "gib" => 1L << 30,
            "t" or "tb" or "tib" => 1L << 40, "p" or "pb" or "pib" => 1L << 50,
            _ => throw new QuerySyntaxException("大小单位应为 B、KB、MB、GB、TB 或 PB。")
        };
        if (value > (decimal)long.MaxValue / scale) throw new QuerySyntaxException("文件大小超过支持范围。");
        return (long)(value * scale);
    }

    private string Date(string column, string text)
    {
        var known = $"({column} IS NOT NULL AND {column}>0)";
        if (text.Equals("unknown", StringComparison.OrdinalIgnoreCase)) return $"(NOT {known})";
        var parts = text.Split("..", StringSplitOptions.None);
        if (parts.Length == 2)
        {
            var (from, _) = DateRange.Parse(parts[0], localNow);
            var (_, to) = DateRange.Parse(parts[1], localNow);
            if (from >= to) throw new QuerySyntaxException("日期范围的起点不得晚于终点。");
            return And(known, $"({column}>={Arg(from)} AND {column}<{Arg(to)})");
        }
        if (parts.Length != 1) throw new QuerySyntaxException("无效的日期范围。");
        var (op, value) = Compare(text);
        var (start, end) = DateRange.Parse(value, localNow);
        return And(known, op switch
        {
            "=" => $"({column}>={Arg(start)} AND {column}<{Arg(end)})",
            "<=" => $"{column}<{Arg(end)}",
            ">" => $"{column}>={Arg(end)}",
            _ => $"{column}{op}{Arg(start)}"
        });
    }

    private string RegexSql(string column, string text, bool matchCase)
    {
        if (text.Length == 0) throw new QuerySyntaxException("regex: 后需指定表达式。");
        try
        {
            var regex = new Regex(text, RegexOptions.CultureInvariant | (matchCase ? RegexOptions.None : RegexOptions.IgnoreCase), RegexTimeout);
            return Matcher(column, regex.IsMatch);
        }
        catch (ArgumentException) { throw new QuerySyntaxException("无效的正则表达式。请检查语法。"); }
    }

    private string Matcher(string column, Func<string, bool> matcher)
    {
        var i = matchers.Count;
        matchers.Add(matcher);
        return $"scope_match({i},{column})=1";
    }

    private string Arg(object value)
    {
        if (parameters.Count >= 2000) throw new QuerySyntaxException("搜索条件过多，请缩短查询。");
        var name = "$q" + parameters.Count.ToString(CultureInfo.InvariantCulture);
        parameters.Add(new(name, value));
        return name;
    }

    private static (string Op, string Value) Compare(string text)
    {
        foreach (var op in Comparisons)
            if (text.StartsWith(op, StringComparison.Ordinal)) return (op, text[op.Length..]);
        return ("=", text);
    }

    private static bool HasWord(string text, string term, bool matchCase)
    {
        var how = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var from = 0;
        while (from < text.Length && text.IndexOf(term, from, how) is var index && index >= 0)
        {
            var end = index + term.Length;
            if ((index == 0 || !Word(text[index - 1])) && (end == text.Length || !Word(text[end]))) return true;
            from = index + 1;
        }
        return false;
    }

    private static bool Word(char c) => char.IsLetterOrDigit(c) || c == '_';
    private static bool StartsTerm(Kind kind) => kind is Kind.Word or Kind.Not or Kind.Open;
    private static string Join(List<string> items, string op) => items.Count == 1 ? items[0] : "(" + string.Join(op, items) + ")";
    private static string And(string a, string b) => a == "1" ? b : b == "1" ? a : $"({a} AND {b})";
    private Token Current => tokens[position];
    private enum Kind { Word, Not, Or, Open, Close, End }
    private readonly record struct Token(Kind Kind, string Text = "", bool Prefix = true);
    private readonly record struct TermOptions(bool MatchCase, bool MatchPath, bool WholeWord, bool AndBeforeOr, bool ForcedPath = false,
        bool WholeName = false, bool StartsWith = false, bool EndsWith = false, bool Wildcards = true, bool WholeWildcard = true)
    {
        internal static TermOptions From(SearchOptions options) => new(options.MatchCase, options.MatchPath, options.WholeWord, options.AndBeforeOr);
    }

    private static IReadOnlyList<Token> Lex(string text)
    {
        var tokens = new List<Token>();
        for (var i = 0; i < text.Length;)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c)) { ++i; continue; }
            if (tokens.Count >= 256) throw new QuerySyntaxException("查询包含过多搜索词。");
            if (AsOperator(c) is { } op) { tokens.Add(new(op)); ++i; continue; }
            var value = new StringBuilder();
            var prefix = c != '"';
            var quoted = false;
            while (i < text.Length)
            {
                c = text[i];
                if (c == '"')
                {
                    if (quoted && i + 1 < text.Length && text[i + 1] == '"') { value.Append('"'); i += 2; continue; }
                    quoted = !quoted; ++i; continue;
                }
                if (!quoted && char.IsWhiteSpace(c)) break;
                if (!quoted && AsOperator(c) is not null)
                {
                    if (c is not ('<' or '>') || value.Length == 0 || value[^1] != ':' || !IsComparison(value)) break;
                }
                value.Append(c);
                ++i;
            }
            if (quoted) throw new QuerySyntaxException("搜索词的双引号未闭合。");
            tokens.Add(new(Kind.Word, value.ToString(), prefix));
        }
        tokens.Add(new(Kind.End));
        return tokens;
    }

    private static bool IsComparison(StringBuilder part)
    {
        var segments = part.ToString().Split(':');
        return segments.Length >= 2 && segments[^2].ToLowerInvariant() is "size" or "dm" or "datemodified" or "dc" or "datecreated" or "len" or "length" or "depth" or "parents";
    }

    private static Kind? AsOperator(char c) => c switch { '!' => Kind.Not, '|' => Kind.Or, '<' => Kind.Open, '>' => Kind.Close, _ => null };
}
