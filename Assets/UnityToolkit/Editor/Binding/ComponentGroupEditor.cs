using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UnityToolkit.Editor
{
    [CustomEditor(typeof(ComponentGroup))]
    public sealed class ComponentGroupEditor : UnityEditor.Editor
    {
        static void Record(ComponentGroup group, Action apply)
        {
            Undo.RecordObject(group, "修改组件绑定");
            apply();
            PrefabUtility.RecordPrefabInstancePropertyModifications(group);
            EditorUtility.SetDirty(group);
        }

        internal static bool Bind(ComponentGroup group, string key, Object value)
        {
            bool added = false;
            Record(group, () => added = group.Bind(key, value));
            return added;
        }

        internal static string Accessor(string key, Object value)
        {
            var escaped = key.Replace("\\", "\\\\").Replace("\"", "\\\"")
                .Replace("\n", "\\n").Replace("\r", "\\r");
            var type = value.GetType().FullName.Replace('+', '.');
            return $"group.GetComp<global::{type}>(\"{escaped}\")";
        }

        static void Collect(ComponentGroup group) => Record(group, () => group.CollectChildren());

        [MenuItem("CONTEXT/ComponentGroup/收集子节点组件")]
        static void CollectFromMenu(MenuCommand command) => Collect((ComponentGroup)command.context);

        public override void OnInspectorGUI()
        {
            var group = (ComponentGroup)target;
            EditorGUILayout.HelpBox("包含隐藏节点。在嵌套组处停止。已有绑定保留，同名新键自动添加序号。", MessageType.Info);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("增量收集")) Collect(group);
                if (GUILayout.Button("手动选择  Alt+Z")) ComponentPicker.Open(group);
            }
            serializedObject.Update();
            var rows = serializedObject.FindProperty("items_");
            EditorGUILayout.LabelField("绑定项", rows.arraySize.ToString());
            int remove = -1;
            for (int i = 0; i < rows.arraySize; ++i)
            {
                var row = rows.GetArrayElementAtIndex(i);
                var key = row.FindPropertyRelative("key");
                var value = row.FindPropertyRelative("value");
                var type = row.FindPropertyRelative("type");
                using (new EditorGUILayout.HorizontalScope())
                {
                    key.stringValue = EditorGUILayout.TextField(key.stringValue, GUILayout.MinWidth(55));
                    EditorGUI.BeginChangeCheck();
                    var obj = EditorGUILayout.ObjectField(value.objectReferenceValue, typeof(Object), true, GUILayout.MinWidth(60));
                    if (EditorGUI.EndChangeCheck() && (!obj || obj is Component || obj is GameObject))
                    {
                        value.objectReferenceValue = obj;
                        type.stringValue = obj ? obj.GetType().FullName : "";
                        if (string.IsNullOrWhiteSpace(key.stringValue)) key.stringValue = ComponentGroup.SuggestKey(obj);
                    }
                    using (new EditorGUI.DisabledScope(!obj || string.IsNullOrWhiteSpace(key.stringValue)))
                    {
                        if (GUILayout.Button("复制", GUILayout.Width(43)))
                            EditorGUIUtility.systemCopyBuffer = Accessor(key.stringValue, obj);
                    }
                    if (GUILayout.Button("×", GUILayout.Width(24))) remove = i;
                }
            }
            if (remove >= 0) rows.DeleteArrayElementAtIndex(remove);
            if (GUILayout.Button("＋ 添加自定义绑定"))
            {
                int index = rows.arraySize;
                rows.arraySize++;
                var row = rows.GetArrayElementAtIndex(index);
                row.FindPropertyRelative("key").stringValue = "";
                row.FindPropertyRelative("type").stringValue = "";
                row.FindPropertyRelative("value").objectReferenceValue = null;
            }
            if (serializedObject.ApplyModifiedProperties()) group.Invalidate();
            foreach (var issue in group.ValidateBindings()) EditorGUILayout.HelpBox(issue, MessageType.Warning);
        }
    }

    public sealed class ComponentPicker : EditorWindow
    {
        [SerializeField] ComponentGroup destination;
        [SerializeField] GameObject source;
        [SerializeField] bool pinned;
        Vector2 scroll;
        string key;
        Object selected;

        [MenuItem("Tools/UnityToolkit/组件绑定/选择组件 &z")]
        public static void ShowPicker() => Open(null);

        public static void Open(ComponentGroup group)
        {
            var window = GetWindow<ComponentPicker>("组件选择器");
            window.pinned = group;
            window.destination = group;
            window.OnSelectionChange();
            window.Show();
        }

        void OnSelectionChange()
        {
            source = Selection.activeGameObject;
            selected = null;
            if (!pinned)
                destination = source ? source.GetComponentInParent<ComponentGroup>(true) : null;
            Repaint();
        }

        void Choose(Object obj)
        {
            selected = obj;
            key = ComponentGroup.SuggestKey(obj);
        }

        void Row(Object obj)
        {
            if (!obj) return;
            if (GUILayout.Button(obj.GetType().FullName)) Choose(obj);
        }

        void OnGUI()
        {
            EditorGUILayout.HelpBox("在层级中选择节点。默认绑定到最近的组件组，也可以固定目标组后选择多个节点。", MessageType.Info);
            EditorGUI.BeginChangeCheck();
            destination = (ComponentGroup)EditorGUILayout.ObjectField("目标组", destination, typeof(ComponentGroup), true);
            if (EditorGUI.EndChangeCheck()) pinned = true;
            pinned = EditorGUILayout.Toggle("固定目标组", pinned);
            if (!source || !destination) return;
            if (EditorUtility.IsPersistent(destination) || destination.gameObject.scene != source.scene)
            {
                EditorGUILayout.HelpBox("请在同一场景或预制体编辑模式下选择。", MessageType.Warning);
                return;
            }
            EditorGUILayout.LabelField("当前节点", source.name);
            scroll = EditorGUILayout.BeginScrollView(scroll);
            Row(source);
            foreach (var c in source.GetComponents<Component>()) Row(c);
            EditorGUILayout.EndScrollView();
            if (!selected) return;
            EditorGUILayout.LabelField("选中类型", selected.GetType().Name);
            key = EditorGUILayout.TextField("绑定键", key ?? "");
            bool used = destination.Items.Any(e => e != null && e.key == key);
            if (used) EditorGUILayout.HelpBox("这个键已被使用。新绑定请更换键名。", MessageType.Info);
            using (new EditorGUI.DisabledScope(used || string.IsNullOrWhiteSpace(key)))
                if (GUILayout.Button("绑定并复制代码") && ComponentGroupEditor.Bind(destination, key, selected))
                    EditorGUIUtility.systemCopyBuffer = ComponentGroupEditor.Accessor(key, selected);
            foreach (var row in destination.Items)
                if (row != null && row.value == selected && GUILayout.Button("复制已有绑定  " + row.key))
                    EditorGUIUtility.systemCopyBuffer = ComponentGroupEditor.Accessor(row.key ?? "", selected);
        }
    }
}
