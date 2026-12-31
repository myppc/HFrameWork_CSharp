using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace UnityToolkit.Editor
{
    // The first worksheet only. Never executes macros or follows external links.
    internal static class SimpleExcelReader
    {
        static XDocument ReadXml(ZipArchiveEntry entry)
        {
            if (entry == null) throw new InvalidDataException("缺少 Excel 工作簿、首张工作表或关系定义。");
            if (entry.Length > 64L * 1024 * 1024) throw new InvalidDataException("语言表的 XML 超过 64 MiB，请拆分文件。");
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 67108864 };
            using var stream = entry.Open();
            using var reader = XmlReader.Create(stream, settings);
            return XDocument.Load(reader);
        }

        static string FirstWorksheet(ZipArchive zip)
        {
            var book = ReadXml(zip.GetEntry("xl/workbook.xml"));
            var sheet = book.Descendants().FirstOrDefault(e => e.Name.LocalName == "sheet");
            string id = sheet?.Attributes().FirstOrDefault(a => a.Name.LocalName == "id")?.Value;
            if (string.IsNullOrEmpty(id)) throw new InvalidDataException("首张工作表缺少关系编号。");
            var rels = ReadXml(zip.GetEntry("xl/_rels/workbook.xml.rels"));
            var rel = rels.Descendants().FirstOrDefault(e => (string)e.Attribute("Id") == id);
            string target = (string)rel?.Attribute("Target");
            if (string.IsNullOrEmpty(target) || (string)rel.Attribute("TargetMode") == "External")
                throw new InvalidDataException("首张工作表必须在此工作簿内。");
            return target.StartsWith("/") ? target.TrimStart('/') : "xl/" + target;
        }

        static string RichText(XElement cell)
        {
            return string.Concat(cell.Descendants().Where(x => x.Name.LocalName == "t" && x.Parent?.Name.LocalName != "rPh").Select(x => x.Value));
        }

        public static IEnumerable<string[]> Read(string path)
        {
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            foreach (var row in Read(file)) yield return row;
        }

        internal static IEnumerable<string[]> Read(Stream stream)
        {
            using var book = new ZipArchive(stream, ZipArchiveMode.Read, true);
            var strings = book.GetEntry("xl/sharedStrings.xml");
            var shared = strings == null ? Array.Empty<string>() :
                ReadXml(strings).Descendants().Where(x => x.Name.LocalName == "si").Select(RichText).ToArray();
            var sheet = ReadXml(book.GetEntry(FirstWorksheet(book)));
            foreach (var row in sheet.Descendants().Where(x => x.Name.LocalName == "row"))
            {
                var result = new string[5];
                int column = -1;
                foreach (var cell in row.Elements().Where(x => x.Name.LocalName == "c"))
                {
                    string address = (string)cell.Attribute("r");
                    if (string.IsNullOrEmpty(address)) column++;
                    else
                    {
                        column = 0;
                        foreach (var c in address)
                        {
                            if (c < 'A' || c > 'Z') break;
                            column = column * 26 + (c - 'A' + 1);
                        }
                        column--;
                    }
                    if (column < 0 || column >= result.Length) continue;
                    var kind = (string)cell.Attribute("t");
                    var value = cell.Elements().FirstOrDefault(x => x.Name.LocalName == "v")?.Value ?? "";
                    if (kind == "s")
                    {
                        if (!int.TryParse(value, out int index) || index < 0 || index >= shared.Length)
                            throw new InvalidDataException("共享字符串编号无效 " + address);
                        value = shared[index];
                    }
                    else if (kind == "inlineStr") value = RichText(cell);
                    else if (kind == "e") throw new InvalidDataException("单元格含错误值 " + address);
                    else if ((kind == null || kind == "n") && (column == 0 || column == 1 && string.IsNullOrEmpty(result[0])) && value.Length > 15)
                        throw new InvalidDataException($"请将长编号单元格 {address} 设为文本并重新录入，防止 Excel 舍入。");
                    result[column] = value;
                }
                yield return result;
            }
        }
    }
}
