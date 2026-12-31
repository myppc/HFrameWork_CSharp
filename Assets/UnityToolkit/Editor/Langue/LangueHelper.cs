using System;
using System.Globalization;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace UnityToolkit.Editor
{
    /// <summary>Editor-side conversion. No writes during scanning, parsing or preview.</summary>
    public static class LangueHelper
    {
        public static List<LangueEntry> Import(string file)
        {
            var ext = Path.GetExtension(file).ToLowerInvariant();
            switch (ext)
            {
                case ".json": return LangueJson.Parse(File.ReadAllText(file, Encoding.UTF8)).ToList();
                case ".xlsx": return ReadRows(SimpleExcelReader.Read(file));
                case ".csv":
                case ".tsv": return ReadRows(ParseDelimited(File.ReadAllText(file, Encoding.UTF8), ext == ".csv" ? ',' : '\t'));
                default: throw new NotSupportedException("请选择 .xlsx、.csv、.tsv 或 .json 文件。");
            }
        }

        public static List<LangueEntry> Merge(IEnumerable<LangueEntry> first, IEnumerable<LangueEntry> second)
        {
            var rows = first.Concat(second).OrderBy(x => x.Key).ToList();
            // Keep invalid translations in the working copy so the user can correct them.
            // Duplicate keys cannot be resolved automatically and must not replace existing data.
            ValidateKeys(rows);
            return rows;
        }

        static void ValidateKeys(IEnumerable<LangueEntry> rows)
        {
            var ids = new HashSet<long>();
            foreach (var r in rows)
            {
                if (r.Key <= 0) throw new FormatException($"无效编号 {r.Key}");
                if (!ids.Add(r.Key)) throw new FormatException($"重复编号 {r.Key}");
            }
            if (ids.Count == 0) throw new FormatException("没有可用词条。");
        }

        public static void Validate(IEnumerable<LangueEntry> rows)
        {
            var batch = rows as IList<LangueEntry> ?? rows.ToList();
            ValidateKeys(batch);
            foreach (var r in batch)
            {
                if (string.IsNullOrWhiteSpace(r.Cn)) throw new FormatException($"{r.Key} 中文内容为空");
                var expected = Slots(r.Key, r.Cn);
                if (!string.IsNullOrEmpty(r.En) && !expected.SetEquals(Slots(r.Key, r.En)))
                    throw new FormatException($"{r.Key} 英文占位符与中文不一致");
                if (!string.IsNullOrEmpty(r.Rus) && !expected.SetEquals(Slots(r.Key, r.Rus)))
                    throw new FormatException($"{r.Key} 俄文占位符与中文不一致");
            }
        }

        static HashSet<int> Slots(long key, string value)
        {
            var result = new HashSet<int>();
            // Non-format strings may contain literal braces, e.g. JSON snippets.
            foreach (Match m in Regex.Matches(value, @"\{\{|\}\}|\{([0-9]+)"))
            {
                if (!m.Groups[1].Success) continue;
                if (!int.TryParse(m.Groups[1].Value, out int n) || n >= 256)
                    throw new FormatException($"{key} 占位符序号超出范围");
                result.Add(n);
            }
            if (result.Count != 0)
            {
                try { string.Format(CultureInfo.InvariantCulture, value, new object[result.Max() + 1]); }
                catch (FormatException e) { throw new FormatException($"{key} 格式字符串无效", e); }
            }
            return result;
        }

        // A:D = Key, Cn, En, Rus. Also accepts Luban's control column plus B:E.
        static List<LangueEntry> ReadRows(IEnumerable<string[]> source)
        {
            var result = new List<LangueEntry>();
            int line = 0, offset = -1;
            foreach (var row in source)
            {
                line++;
                string Col(int index) => index < row.Length ? row[index] ?? "" : "";
                var first = Col(0).Trim().TrimStart('\uFEFF');
                if (row.All(string.IsNullOrWhiteSpace)) continue;
                if (offset < 0)
                {
                    if (IsHeading(first)) { offset = 0; continue; }
                    if (IsHeading(Col(1)) && (first == "" || first.StartsWith("##"))) { offset = 1; continue; }
                    if (first.StartsWith("##")) continue;
                    offset = first == "" ? 1 : 0;
                }
                if (first.StartsWith("##")) continue;
                if (!long.TryParse(Col(offset).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long key) || key <= 0)
                    throw new FormatException($"记录 {line} 编号无效，长编号请在 Excel 中设为文本");
                result.Add(new LangueEntry(key, Col(offset+1), Col(offset+2), Col(offset+3)));
            }
            return result;
        }

        static bool IsHeading(string s)
        {
            s = s.Trim().ToLowerInvariant();
            return s == "key" || s == "id" || s == "编号";
        }

        internal static IEnumerable<string[]> ParseDelimited(string text, char delimiter)
        {
            var row = new List<string>(5);
            var cell = new StringBuilder();
            bool quoted = false, closed = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quoted)
                {
                    if (c != '"') { cell.Append(c); continue; }
                    if (i + 1 < text.Length && text[i+1] == '"') { cell.Append('"'); i++; }
                    else { quoted = false; closed = true; }
                    continue;
                }
                if (c == delimiter || c == '\n' || c == '\r')
                {
                    row.Add(cell.ToString());
                    cell.Clear();
                    closed = false;
                    if (c == delimiter) continue;
                    if (c == '\r' && i + 1 < text.Length && text[i+1] == '\n') i++;
                    yield return row.ToArray();
                    row.Clear();
                }
                else if (closed) throw new FormatException("引号关闭后应紧跟分隔符或换行。");
                else if (c == '"' && cell.Length == 0) quoted = true;
                else cell.Append(c);
            }
            if (quoted) throw new FormatException("存在未闭合的引号。");
            if (cell.Length != 0 || row.Count != 0 || closed)
            {
                row.Add(cell.ToString());
                yield return row.ToArray();
            }
        }

        public static string GenerateConstants(IEnumerable<LangueEntry> rows)
        {
            var sb = new StringBuilder("// Generated by UnityToolkit. Keep custom code elsewhere.\nnamespace UnityToolkit\n{\n    public static class LangueID\n    {\n");
            foreach (var r in rows.OrderBy(x => x.Key))
            {
                string type = r.Key > int.MaxValue ? "long" : "int";
                string key = r.Key.ToString(CultureInfo.InvariantCulture);
                sb.Append("        public const ").Append(type).Append(" m").Append(key).Append(" = ").Append(key).Append(";\n");
            }
            return sb.Append("    }\n}\n").ToString();
        }
    }
}
