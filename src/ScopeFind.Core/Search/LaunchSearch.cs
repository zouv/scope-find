using System;
using System.Collections.Generic;
using System.IO;
using ScopeFind.Core.Configuration;
using ScopeFind.Core.Indexing;

namespace ScopeFind.Core.Search;

public sealed record LaunchSearch(string? Text, string? Filter, string? FileList, string? Directory, bool DirectChildren,
    string? Filename, SearchOverrides Options, bool Help = false)
{
    public static LaunchSearch Parse(IReadOnlyList<string> args, string currentDirectory)
    {
        string? text = null, filter = null, fileList = null, folder = null, filename = null;
        var direct = false;
        var flags = new SearchOverrides();
        for (var i = 0; i < args.Count; ++i)
        {
            var arg = args[i].ToLowerInvariant();
            switch (arg)
            {
                case "-s": case "-search": case "--search": text = Next(allowEmpty: true); break;
                case "-p": case "-path": case "-parent": folder = Absolute(Next()); direct = arg == "-parent"; break;
                case "-filename": filename = Next(); break;
                case "-filter": filter = Next(); break;
                case "-filelist": fileList = Absolute(Next()); break;
                case "-case": flags = flags with { MatchCase = true }; break;
                case "-nocase": flags = flags with { MatchCase = false }; break;
                case "-matchpath": flags = flags with { MatchPath = true }; break;
                case "-nomatchpath": flags = flags with { MatchPath = false }; break;
                case "-wholeword": case "-ww": flags = flags with { WholeWord = true }; break;
                case "-nowholeword": case "-noww": flags = flags with { WholeWord = false }; break;
                case "-regex": flags = flags with { Regex = true }; break;
                case "-noregex": flags = flags with { Regex = false }; break;
                case "-help": case "--help": case "-?": return new(null, null, null, null, false, null, new(), true);
                default: throw new ArgumentException($"不支持命令行参数 {args[i]}。使用 -help 查看支持的参数。");
            }
            continue;

            string Next(bool allowEmpty = false)
            {
                if (++i == args.Count || (!allowEmpty && string.IsNullOrWhiteSpace(args[i]))) throw new ArgumentException($"{arg} 缺少值。");
                return args[i];
            }
        }
        var result = new LaunchSearch(text, filter, fileList, folder, direct, filename, flags);
        result.CheckLengths();
        return result;

        string Absolute(string raw) => PathRules.Normalize(Path.GetFullPath(raw, currentDirectory));
    }

    public void CheckLengths()
    {
        if (Text?.Length > SearchSyntax.MaxQueryLength || Filter?.Length > 80 || FileList?.Length > 32767 ||
            Directory?.Length > SearchSyntax.MaxQueryLength || Filename?.Length > SearchSyntax.MaxQueryLength || Options is null)
            throw new ArgumentException("命令行搜索或路径过长，或格式无效。");
    }

    public (string? Text, SearchOptions Options) Compose(SearchOptions current)
    {
        var options = Options.Apply(current);
        if (Directory is null && Filename is null) return (Text, options);
        var list = new List<string>();
        if (Directory is not null) list.Add((DirectChildren ? "parent:" : "under:") + SearchSyntax.Quote(Directory));
        if (Filename is not null) list.Add("nopath:wfn:nowildcards:" + SearchSyntax.Quote(Filename));
        if (!string.IsNullOrWhiteSpace(Text)) list.Add(options.Regex ? "regex:" + SearchSyntax.Quote(Text) : '<' + Text + '>');
        var combined = string.Join(' ', list);
        if (combined.Length > SearchSyntax.MaxQueryLength) throw new ArgumentException("组合后的命令行查询超过 2048 个字符。");
        return (combined, options with { Regex = false });
    }
}
