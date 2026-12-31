using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace UnityToolkit
{
    public static class LangueJson
    {
        [Serializable] sealed class Table { public LangueEntry[] entries; }

        public static string Serialize(IEnumerable<LangueEntry> rows)
        {
            var sorted = new List<LangueEntry>(rows);
            sorted.Sort((a,b) => a.Key.CompareTo(b.Key));
            ValidateKeys(sorted);
            return JsonUtility.ToJson(new Table { entries = sorted.ToArray() }, true);
        }

        public static LangueEntry[] Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) throw new FormatException("Empty language file.");
            json = json.TrimStart('\uFEFF', ' ', '\n', '\r', '\t');
            var rows = JsonUtility.FromJson<Table>(json)?.entries;
            if (rows == null) rows = ReadLegacy(json);
            ValidateKeys(rows);
            return rows;
        }

        static void ValidateKeys(IEnumerable<LangueEntry> rows)
        {
            var seen = new HashSet<long>();
            foreach (var e in rows)
                if (e.Key <= 0 || !seen.Add(e.Key))
                    throw new FormatException("Invalid or duplicate language ID " + e.Key);
        }

        // Legacy dictionaries have decimal keys outside each object. Avoid a floating-point
        // intermediate for story IDs greater than 2^53. JsonUtility decodes each value.
        static LangueEntry[] ReadLegacy(string json)
        {
            var rows = new List<LangueEntry>();
            int i = 0;
            void Skip() { while (i < json.Length && char.IsWhiteSpace(json[i])) i++; }
            bool Take(char c)
            {
                Skip();
                if (i >= json.Length || json[i] != c) return false;
                i++;
                return true;
            }
            void Need(char c)
            {
                if (!Take(c)) throw new FormatException("Unexpected language JSON at offset " + i);
            }
            string Key()
            {
                Need('"');
                var start = i;
                while (i < json.Length && json[i] != '"') i++;
                var key = json.Substring(start, i - start);
                Need('"');
                Need(':');
                return key;
            }

            Need('{');
            if (Key() != "langues") throw new FormatException("Expected entries array or langues dictionary.");
            Need('{');
            if (!Take('}'))
            {
                do
                {
                    var id = long.Parse(Key(), NumberStyles.None, CultureInfo.InvariantCulture);
                    Skip();
                    var start = i;
                    Need('{');
                    bool quoted = false;
                    int depth = 1;
                    while (i < json.Length && depth > 0)
                    {
                        char c = json[i++];
                        if (quoted && c == '\\') { i++; continue; }
                        if (c == '"') quoted = !quoted;
                        else if (!quoted && c == '{') depth++;
                        else if (!quoted && c == '}') depth--;
                    }
                    if (depth != 0) throw new FormatException("Unclosed language entry.");
                    var row = JsonUtility.FromJson<LangueEntry>(json.Substring(start, i - start));
                    if (row.Key != id) throw new FormatException("Mismatched language key " + id);
                    rows.Add(row);
                }
                while (Take(','));
                Need('}');
            }
            Need('}');
            Skip();
            if (i != json.Length) throw new FormatException("Unexpected data after language table.");
            return rows.ToArray();
        }
    }
}
