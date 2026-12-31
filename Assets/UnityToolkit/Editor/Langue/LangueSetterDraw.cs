using UnityEditor;
using UnityEngine;

namespace UnityToolkit.Editor
{
    [CustomEditor(typeof(LangueSetter)), CanEditMultipleObjects]
    public sealed class LangueSetterDraw : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            if (DrawDefaultInspector() && Application.isPlaying)
                foreach (var o in targets) ((LangueSetter)o).Refresh();
            if (targets.Length == 1)
            {
                var setter = (LangueSetter)target;
                if (Langue.TryGet(setter.langueId, out var entry))
                    EditorGUILayout.HelpBox(entry.Text(Langue.Current), MessageType.Info);
                else
                    EditorGUILayout.HelpBox("运行时加载词表后显示译文。挂在输入框上仅刷新占位符。", MessageType.Info);
            }
            if (GUILayout.Button("打开多语言表")) LangueWindow.Open();
        }
    }
}
