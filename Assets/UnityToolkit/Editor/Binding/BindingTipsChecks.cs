using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace UnityToolkit.Editor
{
    public static class BindingTipsChecks
    {
        static RectTransform Make(string name, Transform parent)
        {
            var rt = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rt.SetParent(parent, false);
            return rt;
        }

        static void Check(bool condition, string reason)
        {
            if (!condition) throw new InvalidOperationException("[BindingTipsChecks] " + reason);
        }

        [MenuItem("Tools/UnityToolkit/Checks/Binding and Tips")]
        public static void Run()
        {
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var root = Make("Test", null);
                SceneManager.MoveGameObjectToScene(root.gameObject, scene);
                var group = root.gameObject.AddComponent<ComponentGroup>();
                var first = Make("close", root).gameObject.AddComponent<Button>();
                first.gameObject.SetActive(false);
                var second = Make("close", root).gameObject.AddComponent<Button>();
                var nested = Make("content", root).gameObject.AddComponent<ComponentGroup>();
                var label = Make("label", nested.transform).gameObject.AddComponent<Text>();
                group.CollectChildren();
                Check(group.GetComp<Button>("closeBtn") == first, "inactive child");
                Check(group.GetComp<Button>("closeBtn2") == second, "name collision");
                Check(group.GetComp<ComponentGroup>("contentCompGroup") == nested, "nested group");
                Check(!group.IncludeComp("labelText"), "nested element leaked");
                nested.CollectChildren();
                Check(nested.GetComp<Text>("labelText") == label, "child binding");
                Check(group.CollectChildren() == 0 && group.ValidateBindings().Count == 0, "scan not idempotent");
                Check(!group.TryGetComp<Image>("closeBtn", out _) && !group.TryGetComp<Button>("x", out _), "type or missing key");
                Check(!group.Bind("closeBtn", second), "duplicate should fail");
                Check(group.Bind("closeBtn", second, true) && group.GetComp<Button>("closeBtn") == second, "explicit replacement");
                Check(group.Bind("dummy", first.gameObject) && group.GetComp<GameObject>("dummy") == first.gameObject, "game object");
                group.RemoveItem("dummy");
                Check(!group.IncludeComp("dummy"), "removal");
                var a = group.Items[0];
                var b = group.Items[1];
                b.key = a.key;
                b.value = null;
                group.Invalidate();
                Check(group.ValidateBindings().Count >= 2 && !group.IncludeComp(a.key), "invalid bindings");
                Check(ComponentGroupEditor.Accessor("x\"y", second).Contains("x\\\"y"), "copy escaping");

                var canvas = root.gameObject.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.WorldSpace;
                root.sizeDelta = new Vector2(720, 360);
                var tip = TipPresenter.Create(canvas);
                var content = new TipContent { width = 260 };
                content.Title("Panel").KeyValue("Cost", "100").Text("Short", TipVisibility.Simple)
                    .Column().Text("Extra", TipVisibility.Detail);
                tip.Show(content, Vector2.zero);
                Check(tip.IsVisible && tip.ColumnCount == 1, "simple mode");
                tip.SetDetail(true);
                Check(tip.IsDetail && tip.ColumnCount == 2, "multi-column mode");
                foreach (var p in new[] {Vector2.zero, new Vector2(5000,5000), new Vector2(-5000,-5000), new Vector2(-5000,5000)})
                {
                    tip.Follow(p);
                    var pos = tip.Viewport.anchoredPosition;
                    var size = tip.Viewport.sizeDelta;
                    Check(pos.x >= 0 && pos.y <= 0 && pos.x + size.x <= 720.01f && size.y - pos.y <= 360.01f, "screen limits");
                }
                for (int i = 0; i < 100; i++) content.Text("A long section " + i);
                tip.Show(content, Vector2.zero);
                Check(tip.ScrollLimit > 0 && tip.ColumnCount == 2, "overflow");
                tip.ScrollBy(float.MaxValue);
                Check(Mathf.Approximately(((RectTransform)tip.Viewport.GetChild(0)).anchoredPosition.y, tip.ScrollLimit), "scroll clamp");
                foreach (var graphic in tip.GetComponentsInChildren<Graphic>(true))
                    Check(!graphic.raycastTarget, "tip intercepts clicks");
                tip.Hide();
                Check(!tip.IsVisible, "hide");
                Debug.Log("[BindingTipsChecks] PASS binding, nested groups, columns, overflow and edge positioning");
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }
    }
}
