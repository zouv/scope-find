using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using ScopeFind.Core.Configuration;

namespace ScopeFind.Core.Indexing;

internal sealed class ScopePlan
{
    internal ScopePlan(ScopeSettings settings, string? skippedTree)
    {
        Roots = settings.Folders.Select(f => new ScopeRule(f, settings.Filters, skippedTree))
            .OrderByDescending(r => r.Path.Length).ToArray();
        foreach (var root in Roots)
            root.SetNested(Roots.Where(child => PathRules.IsUnder(child.Path, root.Path)).Select(child => child.Key));
    }

    internal IReadOnlyList<ScopeRule> Roots { get; }
}

internal sealed class ScopeRule
{
    private readonly CompiledFilters global;
    private readonly CompiledFilters local;
    private readonly string? privateTree;
    private HashSet<string> nested = new(PathRules.Comparer);

    internal ScopeRule(FolderSettings settings, IndexFilters globalFilters, string? privateTree)
    {
        Settings = settings;
        Key = PathRules.Key(settings.Path);
        global = new(globalFilters);
        local = new(settings.Filters ?? new());
        this.privateTree = privateTree;
    }

    internal FolderSettings Settings { get; }
    internal string Path => Settings.Path;
    internal string Key { get; }
    internal string Fingerprint { get; private set; } = "";

    internal void SetNested(IEnumerable<string> otherRoots)
    {
        nested = new(otherRoots, PathRules.Comparer);
        Fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Settings.MaxDepth, Global = global.Source, Local = local.Source, privateTree,
            Nested = nested.Order(StringComparer.Ordinal).ToArray()
        })));
    }

    internal bool Accept(string path, string name, FileAttributes attributes)
    {
        if ((attributes & FileAttributes.ReparsePoint) != 0 || BlockAttributes(attributes) || Private(path)) return false;
        if ((attributes & FileAttributes.Directory) != 0)
            return !nested.Contains(path) && !global.BlockDirectory(path, name, Path) && !local.BlockDirectory(path, name, Path);
        return global.AcceptFile(name) && local.AcceptFile(name);
    }

    internal bool Private(string path) => privateTree is not null &&
        (PathRules.Comparer.Equals(path, privateTree) || PathRules.IsUnder(path, privateTree));

    internal bool MayReach(string path)
    {
        if (PathRules.Comparer.Equals(path, Path)) return true;
        if (!PathRules.IsUnder(path, Path) || Private(path) || nested.Contains(path)) return false;
        var depth = 1;
        for (var index = path.LastIndexOf(PathRules.Sep); index >= PathRules.Prefix(Path).Length; index = path.LastIndexOf(PathRules.Sep, index - 1))
        {
            var ancestor = path[..index];
            var name = System.IO.Path.GetFileName(ancestor);
            if (nested.Contains(ancestor) || global.BlockDirectory(ancestor, name, Path) || local.BlockDirectory(ancestor, name, Path))
                return false;
            ++depth;
        }
        return AtDepth(depth);
    }

    internal bool AtDepth(int depth) => Settings.MaxDepth == 0 || depth <= Settings.MaxDepth;
    internal bool CanRecurse(int depth) => Settings.MaxDepth == 0 || depth < Settings.MaxDepth;
    internal int DepthOf(string path)
    {
        if (PathRules.Comparer.Equals(path, Path)) return 0;
        return 1 + PathRules.RelativeTo(path, Path).Count(c => c == PathRules.Sep);
    }

    private bool BlockAttributes(FileAttributes attributes) =>
        ((global.Source.ExcludeHidden || local.Source.ExcludeHidden) && (attributes & FileAttributes.Hidden) != 0) ||
        ((global.Source.ExcludeSystem || local.Source.ExcludeSystem) && (attributes & FileAttributes.System) != 0);

    private sealed class CompiledFilters
    {
        private readonly IndexPattern[] directories;
        private readonly IndexPattern[] include;
        private readonly IndexPattern[] exclude;

        internal CompiledFilters(IndexFilters filters)
        {
            Source = filters;
            include = IndexPattern.Compile(filters.IncludeFiles);
            exclude = IndexPattern.Compile(filters.ExcludeFiles);
            directories = IndexPattern.Compile(filters.ExcludeFolders, directory: true);
        }

        internal IndexFilters Source { get; }
        internal bool AcceptFile(string name) => (include.Length == 0 || MatchAny(include, name)) && !MatchAny(exclude, name);

        internal bool BlockDirectory(string path, string name, string root)
        {
            foreach (var rule in directories)
                if (rule.MatchesDirectory(path, name, root)) return true;
            return false;
        }

        private static bool MatchAny(IndexPattern[] expressions, string name)
        {
            foreach (var expression in expressions)
                if (expression.Matches(name)) return true;
            return false;
        }
    }
}
