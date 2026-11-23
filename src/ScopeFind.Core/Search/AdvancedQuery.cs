using System;
using System.Collections.Generic;
using System.Linq;
using ScopeFind.Core.Configuration;

namespace ScopeFind.Core.Search;

public sealed record AdvancedQuery(string AllWords = "", string AnyWords = "", string Phrase = "", string ExcludeWords = "",
    string Directory = "", bool Subdirectories = true, string Extensions = "", SearchCategory Category = SearchCategory.All,
    string Size = "", string Modified = "", string Created = "")
{
    public string Compose(SearchOptions options, IReadOnlyDictionary<string, SearchMacro>? macros = null)
    {
        var terms = new List<string>();
        terms.AddRange(Words(AllWords).Select(Literal));
        var alternatives = Words(AnyWords).Select(Literal).ToArray();
        if (alternatives.Length != 0) terms.Add('<' + string.Join('|', alternatives) + '>');
        if (!string.IsNullOrWhiteSpace(Phrase)) terms.Add(Literal(Phrase.Trim()));
        terms.AddRange(Words(ExcludeWords).Select(s => '!' + Literal(s)));
        if (!string.IsNullOrWhiteSpace(Directory)) terms.Add((Subdirectories ? "under:" : "parent:") + SearchSyntax.Quote(Directory.Trim()));
        if (Category is SearchCategory.File or SearchCategory.Folder) terms.Add(Category == SearchCategory.File ? "file:" : "folder:");
        Field("ext:", Extensions);
        Field("size:", Size);
        Field("dm:", Modified);
        Field("dc:", Created);
        var query = string.Join(' ', terms);
        SearchSyntax.Validate(new(query, options with { Regex = false }, Macros: macros));
        return query;

        void Field(string prefix, string value)
        {
            if (!string.IsNullOrWhiteSpace(value)) terms.Add(prefix + SearchSyntax.Quote(value.Trim()));
        }
    }

    private static string Literal(string value) => "nowildcards:" + SearchSyntax.Quote(value);
    private static string[] Words(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
