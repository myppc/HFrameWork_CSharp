using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace UnityToolkit.Editor
{
    public sealed class LangueWindow : EditorWindow
    {
        const int PageSize = 25;
        [SerializeField] List<LangueEntry> rows = new List<LangueEntry>();
        [SerializeField] string query = "";
        [SerializeField] bool onlyUntranslated;
        [SerializeField] DefaultAsset scanFolder;
        [SerializeField] bool dirty;
        readonly List<int> visibleRows = new List<int>();
        Vector2 scroll;
        int page;
        string issue;
        string report;
        bool refresh = true;

        [MenuItem("Tools/UnityToolkit/多语言表")]
        public static void Open()
        {
            var w = GetWindow<LangueWindow>("多语言表");
            w.minSize = new Vector2(680, 350);
        }

        void OnEnable() => refresh = true;

        void OnGUI()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                if (GUILayout.Button("导入表格或 JSON", EditorStyles.toolbarButton)) Import(false);
                if (GUILayout.Button("合并分表", EditorStyles.toolbarButton)) Import(true);
                if (GUILayout.Button("+ 新词条", EditorStyles.toolbarButton))
                {
                    rows.Add(new LangueEntry(0, ""));
                    query = "";
                    onlyUntranslated = false;
                    page = (rows.Count - 1) / PageSize;
                    scroll.y = 100000f;
                    Changed();
                }
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(!string.IsNullOrEmpty(issue) || rows.Count == 0))
                {
                    if (GUILayout.Button("导出 JSON…", EditorStyles.toolbarButton)) ExportJson();
                    if (GUILayout.Button("常量预览…", EditorStyles.toolbarButton)) CodePreviewWindow.Open(rows);
                }
            }

            EditorGUILayout.HelpBox("首行按 Key、Cn、En、Rus 排列，也支持原有 Luban 分表。Excel 只读第一张表，超过 15 位的编号请以文本保存。合并时同一编号只能出现一次。", MessageType.Info);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                query = EditorGUILayout.TextField(query, EditorStyles.toolbarSearchField);
                onlyUntranslated = GUILayout.Toggle(onlyUntranslated, "有空白译文", GUILayout.Width(110));
                if (EditorGUI.EndChangeCheck()) { refresh = true; page = 0; scroll = Vector2.zero; }
                GUILayout.Label(dirty ? "待导出" : "工作副本", EditorStyles.miniLabel, GUILayout.Width(64));
            }
            if (refresh) RefreshIndex();
            if (rows.Count > 0 && !string.IsNullOrEmpty(issue)) EditorGUILayout.HelpBox(issue, MessageType.Error);
            if (!string.IsNullOrEmpty(report)) EditorGUILayout.HelpBox(report, MessageType.Info);

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("编号", EditorStyles.boldLabel, GUILayout.Width(164));
                foreach (var l in new[] { "简体中文", "English", "Русский" }) GUILayout.Label(l, EditorStyles.boldLabel, GUILayout.ExpandWidth(true));
                GUILayout.Space(85);
            }
            int remove = -1;
            using (var area = new EditorGUILayout.ScrollViewScope(scroll))
            {
                scroll = area.scrollPosition;
                for (int n = page * PageSize; n < Math.Min(visibleRows.Count, (page + 1) * PageSize); n++)
                {
                    int index = visibleRows[n];
                    var row = rows[index];
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        EditorGUI.BeginChangeCheck();
                        row.Key = EditorGUILayout.LongField(row.Key, GUILayout.Width(164));
                        row.Cn = Cell(row.Cn);
                        row.En = Cell(row.En);
                        row.Rus = Cell(row.Rus);
                        if (EditorGUI.EndChangeCheck()) { rows[index] = row; Changed(); }
                        if (GUILayout.Button("复制", GUILayout.Width(46)))
                            EditorGUIUtility.systemCopyBuffer = row.Key + ".ToLangue()";
                        if (GUILayout.Button("－", GUILayout.Width(26))) remove = index;
                    }
                }
            }
            if (remove >= 0 && EditorUtility.DisplayDialog("移除词条", "从工作副本中移除 " + rows[remove].Key + "？", "移除", "取消"))
            {
                rows.RemoveAt(remove);
                Changed();
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                int pages = Pages;
                GUILayout.Label($"{visibleRows.Count}/{rows.Count} 条  ·  第 {page + 1}/{pages} 页");
                using (new EditorGUI.DisabledScope(page == 0))
                    if (GUILayout.Button("上一页", GUILayout.Width(72))) { page--; scroll = Vector2.zero; }
                using (new EditorGUI.DisabledScope(page + 1 >= pages))
                    if (GUILayout.Button("下一页", GUILayout.Width(72))) { page++; scroll = Vector2.zero; }
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                scanFolder = (DefaultAsset)EditorGUILayout.ObjectField("预制体目录", scanFolder, typeof(DefaultAsset), false);
                using (new EditorGUI.DisabledScope(!scanFolder || !AssetDatabase.IsValidFolder(AssetDatabase.GetAssetPath(scanFolder)) || rows.Count == 0))
                    if (GUILayout.Button("只读检查绑定", GUILayout.Width(114))) Inspect();
            }
        }

        int Pages => Math.Max(1, (visibleRows.Count + PageSize - 1) / PageSize);
        static string Cell(string text) => EditorGUILayout.TextArea(text ?? "", GUILayout.MinWidth(72), GUILayout.Height(38), GUILayout.ExpandWidth(true));

        void Changed()
        {
            refresh = true;
            dirty = true;
            report = null;
        }

        void RefreshIndex()
        {
            refresh = false;
            visibleRows.Clear();
            issue = "";
            try { LangueHelper.Validate(rows); } catch (FormatException ex) { issue = ex.Message; }
            bool Match(string s) => s != null && s.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                if (onlyUntranslated && !string.IsNullOrWhiteSpace(r.Cn) &&
                    !string.IsNullOrWhiteSpace(r.En) && !string.IsNullOrWhiteSpace(r.Rus)) continue;
                if (string.IsNullOrEmpty(query) || Match(r.Key.ToString()) || Match(r.Cn) || Match(r.En) || Match(r.Rus))
                    visibleRows.Add(i);
            }
            page = Mathf.Clamp(page, 0, Pages - 1);
        }

        void Import(bool append)
        {
            var file = EditorUtility.OpenFilePanelWithFilters("选择语言表", "", new[] { "语言表", "xlsx,csv,tsv,json" });
            if (string.IsNullOrEmpty(file)) return;
            if (!append && dirty && !EditorUtility.DisplayDialog("替换工作副本", "工作副本包含未导出的修改。是否继续？", "继续", "取消")) return;
            try
            {
                IEnumerable<LangueEntry> old = append ? rows : Array.Empty<LangueEntry>();
                var next = LangueHelper.Merge(old, LangueHelper.Import(file));
                rows = next;
                dirty = append;
                query = "";
                page = 0;
                scroll = Vector2.zero;
                onlyUntranslated = false;
                refresh = true;
                report = $"已读取 {Path.GetFileName(file)}，共 {rows.Count} 条。";
            }
            catch (Exception ex) { EditorUtility.DisplayDialog("未导入，原数据保留", ex.Message, "关闭"); }
        }

        void ExportJson()
        {
            var file = EditorUtility.SaveFilePanel("导出语言 JSON", "", "Langue", "json");
            if (string.IsNullOrEmpty(file)) return;
            try
            {
                LangueHelper.Validate(rows);
                File.WriteAllText(file, LangueJson.Serialize(rows), new UTF8Encoding(false));
                dirty = false;
                report = "已导出 " + file;
                AssetDatabase.Refresh();
            }
            catch (Exception ex) { EditorUtility.DisplayDialog("无法导出", ex.Message, "关闭"); }
        }

        void Inspect()
        {
            var ids = new HashSet<long>(rows.Select(x => x.Key));
            var assets = AssetDatabase.FindAssets("t:Prefab", new[] { AssetDatabase.GetAssetPath(scanFolder) });
            int errors = 0, setters = 0;
            foreach (string guid in assets)
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (!prefab) continue;
                foreach (var s in prefab.GetComponentsInChildren<LangueSetter>(true))
                {
                    if (!s.useLangue) continue;
                    setters++;
                    if (ids.Contains(s.langueId) && s.langueId > 0) continue;
                    errors++;
                    Debug.LogWarning($"[Langue] 找不到 ID {s.langueId}  {path}/{AnimationUtility.CalculateTransformPath(s.transform, prefab.transform)}", prefab);
                }
            }
            report = $"已检查 {assets.Length} 个预制体和 {setters} 个启用的绑定。缺失 {errors} 项，详见 Console。";
        }
    }
}
