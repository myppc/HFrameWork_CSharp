using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace UnityToolkit.Editor
{
    public static class LangueChecks
    {
        static void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException("Langue check failed: " + label);
        }

        static void ExpectRejected(Action test)
        {
            try { test(); }
            catch (FormatException) { return; }
            throw new InvalidOperationException("Expected language table rejection");
        }

        [MenuItem("Tools/UnityToolkit/Checks/Langue")]
        public static void Run()
        {
            if (Application.isPlaying) throw new InvalidOperationException("Run the checks in Edit Mode.");
            var before = Langue.ExportJson();
            var language = Langue.Current;
            const long large = 639987654321012345L;
            try
            {
                Langue.Load(new[] { new LangueEntry(1, "中文", "English", "Русский"), new LangueEntry(large, "长编号") });
                Langue.Register(50001604, @"首行\n{0} / {1}", @"First\n{0} / {1}");
                Langue.SetLanguage(LangueTag.English);
                Check(50001604.LangueFormat(1, 2) == "First\n1 / 2", "format and line break");
                Check(large.ToLangue() == "长编号" && 0.ToLangue() == "", "fallback");
                var exported = Langue.ExportJson();
                Langue.Load(Array.Empty<LangueEntry>());
                Langue.LoadJson(exported);
                Check(Langue.TryGet(large, out var item) && item.Key == large, "64-bit ID");
                ExpectRejected(() => Langue.LoadJson(exported, false));
                Check(Langue.Count == 3, "atomic merge");
                ExpectRejected(() => LangueHelper.Validate(new[] { new LangueEntry(7, "中国 {0}", "test {1}") }));
                ExpectRejected(() => LangueHelper.Merge(new[] { item }, new[] { item }));
                Check(LangueHelper.GenerateConstants(new[] { item }).Contains("const long m" + large), "constant type");
                Langue.LoadJson("{\"langues\":{\"8\":{\"Key\":8,\"Cn\":\"a}b\"}}}", false);
                Check(8.ToLangue() == "a}b", "legacy dictionary");
                var rows = LangueHelper.ParseDelimited("1,\"a,b\",\"x\"\"y\",\"r\ns\"\r\n", ',').ToList();
                Check(rows.Count == 1 && rows[0].SequenceEqual(new[] { "1", "a,b", "x\"y", "r\ns" }), "CSV");
                CheckSpreadsheet();
                CheckLabels();
                Debug.Log("[UnityToolkit] Langue checks passed");
            }
            finally
            {
                Langue.LoadJson(before);
                Langue.SetLanguage(language);
            }
        }

        static void CheckLabels()
        {
            var root = new GameObject("Langue test", typeof(RectTransform));
            root.SetActive(false);
            try
            {
                Text Child(string name)
                {
                    var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer));
                    go.transform.SetParent(root.transform, false);
                    return go.AddComponent<Text>();
                }
                var input = root.AddComponent<InputField>();
                input.textComponent = Child("Value");
                var hint = Child("Hint");
                input.placeholder = hint;
                input.SetTextWithoutNotify("Player Input");
                var binding = root.AddComponent<LangueSetter>();
                binding.Bind(1);
                Check(hint.text == "English", "placeholder");
                Langue.SetLanguage(LangueTag.Russian);
                binding.Refresh();
                Check(input.text == "Player Input" && hint.text == "Русский", "retain typed text");
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        static void CheckSpreadsheet()
        {
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
            {
                void Write(string name, string xml)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                    writer.Write(xml);
                }
                Write("xl/workbook.xml", "<workbook xmlns:r='urn:rels'><sheets><sheet r:id='a'/></sheets></workbook>");
                Write("xl/_rels/workbook.xml.rels", "<Relationships><Relationship Id='a' Target='worksheets/sheet7.xml'/></Relationships>");
                Write("xl/sharedStrings.xml", "<sst><si><t>中文</t></si></sst>");
                Write("xl/worksheets/sheet7.xml", "<worksheet><sheetData><row><c r='B1'><v>12</v></c><c r='C1' t='s'><v>0</v></c><c r='E1' t='inlineStr'><is><t>Я</t></is></c></row></sheetData></worksheet>");
            }
            buffer.Position = 0;
            var row = SimpleExcelReader.Read(buffer).Single();
            Check(row[1] == "12" && row[2] == "中文" && row[3] == null && row[4] == "Я", "XLSX sparse row");
        }
    }
}
