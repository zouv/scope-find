using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace ScopeFind.Core.Configuration;

internal static class BoundedCsv
{
    // Per-row limits also cover huge quoted multiline input; never buffer a whole import.
    internal static IEnumerable<string[]> Read(TextReader reader)
    {
        var fields = new List<string>();
        var value = new StringBuilder();
        var quoted = false;
        var closed = false;
        while (reader.Read() is var code && code >= 0)
        {
            var c = (char)code;
            if (quoted)
            {
                if (c == '"')
                {
                    if (reader.Peek() == '"') { _ = reader.Read(); Append(c); }
                    else { quoted = false; closed = true; }
                }
                else Append(c);
            }
            else if (c is ',' or '\r' or '\n')
            {
                Finish();
                if (c == ',') continue;
                if (c == '\r' && reader.Peek() == '\n') _ = reader.Read();
                if (fields.Count != 1 || fields[0].Length != 0) yield return fields.ToArray();
                fields.Clear();
            }
            else if (c == '"' && value.Length == 0 && !closed) quoted = true;
            else if (closed || c == '"') throw new InvalidDataException("CSV 引号或分隔符无效。");
            else Append(c);
        }
        if (quoted) throw new InvalidDataException("CSV 引号未闭合。");
        if (value.Length != 0 || closed || fields.Count > 0)
        {
            Finish();
            yield return fields.ToArray();
        }

        void Append(char c)
        {
            if (value.Length >= 32768) throw new InvalidDataException("CSV 字段过长。");
            value.Append(c);
        }
        void Finish()
        {
            if (fields.Count >= 128) throw new InvalidDataException("CSV 列数超过 128。");
            fields.Add(value.ToString());
            value.Clear();
            closed = false;
        }
    }

    internal static Dictionary<string, int> Header(string[] fields)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < fields.Length; ++i) map[fields[i].Trim()] = i;
        return map;
    }

    internal static string Get(this Dictionary<string, int> map, string[] row, string column) =>
        map.TryGetValue(column, out var i) && i < row.Length ? row[i] : "";

    internal static void Write(TextWriter writer, params string[] fields) => writer.WriteLine(string.Join(',', fields.Select(Encode)));

    private static string Encode(string value) => value.IndexOfAny([',', '"', '\r', '\n']) >= 0 ?
        '"' + value.Replace("\"", "\"\"") + '"' : value;
}
