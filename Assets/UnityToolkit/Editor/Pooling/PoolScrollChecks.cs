using System;
using System.Collections.Generic;
using System.Threading;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace UnityToolkit.Editor
{
    public static class PoolScrollChecks
    {
        static void Check(bool condition, string detail)
        {
            if (!condition) throw new InvalidOperationException("[PoolScrollChecks] " + detail);
        }

        static RectTransform Rect(Transform parent, string name, float width, float height)
        {
            var rt = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rt.SetParent(parent, false);
            rt.sizeDelta = new Vector2(width, height);
            return rt;
        }

        [MenuItem("Tools/Unity Toolkit/Checks/Pool and Scroll")]
        public static void Run()
        {
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var root = Rect(null, "Pool checks", 640, 360);
                SceneManager.MoveGameObjectToScene(root.gameObject, scene);
                var template = Rect(root, "Template", 80, 40).gameObject;
                var cell = template.AddComponent<InfiniteScrollCell>();
                template.SetActive(false);
                TestPool(root, template);
                TestWindow(root, cell, false);
                TestWindow(root, cell, true);
                Debug.Log("[PoolScrollChecks] PASS ownership, prewarm, cancellation, reuse, jump, binding, resize and clearing");
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        static void TestPool(RectTransform root, GameObject template)
        {
            using var first = new GameObjectPool(template, root, 4);
            using var other = new GameObjectPool(template, root);
            first.Prewarm(1);
            var step = first.PrewarmFrames(10, 2);
            Check(step.MoveNext() && first.AvailableCount == 3, "prewarm budget");
            Check(!step.MoveNext() && first.AvailableCount == 4, "capacity");
            var a = first.Rent();
            Check(a.activeSelf && first.Owns(a) && first.IsLeased(a), "rent");
            Check(!other.Return(a) && a.activeSelf, "foreign item");
            Check(first.Return(a) && !first.Return(a) && !a.activeSelf, "double return");
            Check(first.Rent() == a, "reuse");
            var b = first.Rent(root, false);
            Check(!b.activeSelf && first.LeasedCount == 2, "inactive lease");
            first.ReturnAll();
            Check(first.AvailableCount == 4 && first.LeasedCount == 0, "return all");
            first.Clear();
            Check(first.AvailableCount == 0 && template, "clear");
            using var cancellation = new CancellationTokenSource();
            var warm = first.PrewarmFrames(4, 1, cancellation.Token);
            Check(warm.MoveNext() && first.AvailableCount == 1, "start prewarm");
            cancellation.Cancel();
            Check(!warm.MoveNext() && first.AvailableCount == 1, "cancel");
            first.Rent();
            first.Dispose();
            Check(first.IsDisposed && first.LeasedCount == 0 && first.AvailableCount == 0, "dispose");
        }

        static void TestWindow(RectTransform root, InfiniteScrollCell template, bool horizontal)
        {
            var host = Rect(root, horizontal ? "Columns" : "Rows", 160, 160);
            var view = Rect(host, "Viewport", 160, 160);
            var content = Rect(view, "Content", 160, 160);
            var scroll = host.gameObject.AddComponent<ScrollRect>();
            scroll.viewport = view;
            scroll.content = content;
            var list = host.gameObject.AddComponent<InfiniteScroll>();
            var created = new HashSet<InfiniteScrollCell>();
            int bound = 0, released = 0;
            list.Initialize(scroll, template, 40, 1, horizontal);
            list.ShowScroll(10000, (cell, i) =>
            {
                if (cell.Index == i) bound++;
                created.Add(cell);
            }, cell => { if (cell.Index >= 0) released++; });
            Check(list.Count == 10000 && list.ActiveCount == 5 && bound == 5, "first window");
            Check(list.GetVisibleIndices().Length == 4 && list.CheckIdxIsFullVisible(3) &&
                !list.CheckIdxIsFullVisible(4), "buffer exclusion");
            Check(list.TryGetCell(0, out var old), "first bound item");
            int token = old.BindingVersion;
            content.anchoredPosition = horizontal ? new Vector2(-55, 0) : new Vector2(0, 55);
            scroll.onValueChanged.Invoke(Vector2.zero);
            list.GetVisibleRange(out int start, out int end);
            Check(start == 1 && end == 6 && !list.CheckIdxIsFullVisible(1), "partial cells");
            Check(list.FocusAt(5000) && !old.IsCurrent(0, token), "invalidate and jump");
            Check(list.GetVisibleIndices()[0] == 5000 && list.ActiveCount == 6 && created.Count <= 7, "bounded reuse");
            Check(!list.FocusAt(-1) && !list.FocusAt(10000), "reject invalid index");
            list.FocusAt(9999);
            Check(list.GetVisibleIndices()[0] == 9996 && list.CheckIdxIsFullVisible(9999), "last page");
            list.Refresh(2);
            Check(list.ActiveCount == 2 && list.CheckIdxIsFullVisible(0), "shrink and clamp");
            view.sizeDelta = new Vector2(80, 80);
            list.Refresh(200);
            Check(list.GetVisibleIndices().Length == 2, "resize");
            list.Clear();
            Check(list.Count == 0 && list.ActiveCount == 0 && released == bound, "cleanup");
            list.Dispose();
        }
    }
}
