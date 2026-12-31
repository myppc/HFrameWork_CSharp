using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace UnityToolkit.Editor
{
    public static class TipTools
    {
        [MenuItem("Tools/UnityToolkit/Tips/创建悬停示例")]
        public static void CreateExample()
        {
            Undo.IncrementCurrentGroup();
            var batch = Undo.GetCurrentGroup();
            var canvas = Selection.activeGameObject
                ? Selection.activeGameObject.GetComponentInParent<Canvas>() : null;
            if (!canvas)
            {
                var root = new GameObject("Tips Example", typeof(RectTransform), typeof(Canvas),
                    typeof(CanvasScaler), typeof(GraphicRaycaster));
                canvas = root.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                Undo.RegisterCreatedObjectUndo(root, "创建示例画布");
            }
            if (!canvas.GetComponent<GraphicRaycaster>()) Undo.AddComponent<GraphicRaycaster>(canvas.gameObject);
#if ENABLE_LEGACY_INPUT_MANAGER
            if (!Object.FindFirstObjectByType<EventSystem>())
            {
                var events = new GameObject("EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
                Undo.RegisterCreatedObjectUndo(events, "创建界面输入系统");
            }
#else
            if (!Object.FindFirstObjectByType<EventSystem>())
                Debug.LogWarning("Please add an EventSystem with a compatible UI input module.");
#endif
            var target = new GameObject("Hover target", typeof(RectTransform), typeof(Image), typeof(TipTrigger));
            target.layer = canvas.gameObject.layer;
            target.transform.SetParent(canvas.transform, false);
            ((RectTransform)target.transform).sizeDelta = new Vector2(260, 58);
            target.GetComponent<Image>().color = new Color(.03f, .41f, .42f);
            var label = new GameObject("Label", typeof(RectTransform), typeof(Text));
            label.layer = target.layer;
            label.transform.SetParent(target.transform, false);
            var node = (RectTransform)label.transform;
            node.anchorMin = node.offsetMin = Vector2.zero;
            node.anchorMax = node.offsetMax = Vector2.one;
            node.offsetMin = node.offsetMax = Vector2.zero;
            var text = label.GetComponent<Text>();
            text.text = "Hover here in Play Mode";
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.fontSize = 17;
            text.alignment = TextAnchor.MiddleCenter;
            text.raycastTarget = false;
            var presenter = TipPresenter.Create(canvas);
            var content = new TipContent { width = 290 };
            content.Title("Example").Divider().KeyValue("Count", "9")
                .Text("Hold Alt for details", TipVisibility.Simple)
                .Column().Title("Details", TipVisibility.Detail)
                .Text("Additional information goes here.", TipVisibility.Detail);
            target.GetComponent<TipTrigger>().Bind(presenter, content);
            Undo.RegisterCreatedObjectUndo(target, "创建提示触发器");
            Undo.RegisterCreatedObjectUndo(presenter.gameObject, "创建提示展示器");
            Undo.CollapseUndoOperations(batch);
            Selection.activeGameObject = target;
        }
    }
}
