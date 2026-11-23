using System;
using System.Collections.Generic;
using System.IO;
using ScopeFind.Core.Configuration;

namespace ScopeFind.Core.Search;

public enum SearchSort { Name, ParentPath, Size, Modified, Created, Extension }
public enum SearchCategory { All, File, Folder, Document, Picture, Audio, Video, Archive, Executable }
public sealed record SearchRequest(string Text, SearchOptions Options, int Limit = 200,
    SearchSort Sort = SearchSort.Name, bool Descending = false, SearchCategory Category = SearchCategory.All,
    int Offset = 0, SearchFilter? Filter = null, IReadOnlyDictionary<string, SearchMacro>? Macros = null);

public sealed record SearchEntry(string Name, string Parent, long? SizeBytes, DateTime? ModifiedUtc, bool IsDirectory,
    DateTime? CreatedUtc = null, FileAttributes? Attributes = null)
{
    public string FullPath => Path.Combine(Parent, Name);
    public string Extension => IsDirectory ? "" : Path.GetExtension(Name).TrimStart('.');
}

public sealed record SearchPage(IReadOnlyList<SearchEntry> Entries, bool HasMore, TimeSpan Elapsed);
public sealed class QuerySyntaxException(string message) : FormatException(message);

public static class SearchSyntax
{
    public const int MaxQueryLength = 2048;

    public static void Validate(SearchRequest request) => _ = QueryParser.Parse(request);

    // The lexer treats a doubled quote within a quoted value as a literal quote.
    public static string Quote(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
}
