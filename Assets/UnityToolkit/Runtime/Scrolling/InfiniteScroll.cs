using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace UnityToolkit
{
    /// <summary>Fixed-size virtual list attached to an existing uGUI ScrollRect.</summary>
    [DisallowMultipleComponent]
    public sealed class InfiniteScroll : MonoBehaviour, IDisposable
    {
        readonly Dictionary<int, InfiniteScrollCell> window = new Dictionary<int, InfiniteScrollCell>();
        readonly List<int> release = new List<int>();
        ScrollRect scroll;
        RectTransform viewport, content;
        GameObjectPool pool;
        Action<InfiniteScrollCell, int> bind;
        Action<InfiniteScrollCell> unbind;
        float size, previousLength = -1;
        int buffer;
        bool horizontal, updating;
        public int Count { get; private set; }
        public int ActiveCount => window.Count;
        public int RetainedCount => pool?.AvailableCount ?? 0;
        float Length => Mathf.Max(0, horizontal ? viewport.rect.width : viewport.rect.height);
        float MaxOffset => Mathf.Max(0, Count * size - Length);
        float Offset => horizontal ? -content.anchoredPosition.x : content.anchoredPosition.y;

        public void Initialize(ScrollRect scrollRect, InfiniteScrollCell cellTemplate, float cellSize,
            int overscan = 1, bool horizontal = false)
        {
            if (updating) throw new InvalidOperationException("Cannot initialize during binding.");
            if (!scrollRect || !scrollRect.content) throw new ArgumentException("ScrollRect requires content.");
            if (!cellTemplate) throw new ArgumentNullException(nameof(cellTemplate));
            if (cellSize <= 0 || float.IsNaN(cellSize) || float.IsInfinity(cellSize))
                throw new ArgumentOutOfRangeException(nameof(cellSize));
            if (overscan < 0) throw new ArgumentOutOfRangeException(nameof(overscan));
            var view = scrollRect.viewport ? scrollRect.viewport : (RectTransform)scrollRect.transform;
            if (scrollRect.content.parent != view)
                throw new ArgumentException("Content must be a direct child of the viewport.");
            if (scrollRect.content.IsChildOf(cellTemplate.transform))
                throw new ArgumentException("The cell template must not contain the list.");
            Dispose();
            scroll = scrollRect;
            viewport = view;
            content = scroll.content;
            size = cellSize;
            buffer = overscan;
            this.horizontal = horizontal;
            scroll.horizontal = horizontal;
            scroll.vertical = !horizontal;
            scroll.StopMovement();
            content.anchorMin = horizontal ? Vector2.zero : Vector2.up;
            content.anchorMax = horizontal ? Vector2.up : Vector2.one;
            content.pivot = Vector2.up;
            content.sizeDelta = Vector2.zero;
            content.anchoredPosition = Vector2.zero;
            // A prefab asset is never modified. Hide an in-scene template.
            if (cellTemplate.gameObject.scene.IsValid()) cellTemplate.gameObject.SetActive(false);
            pool = new GameObjectPool(cellTemplate.gameObject, scroll.transform);
            previousLength = Length;
            if (isActiveAndEnabled) scroll.onValueChanged.AddListener(Scrolled);
        }

        public void ShowScroll(int count, Action<InfiniteScrollCell, int> onBind,
            Action<InfiniteScrollCell> onUnbind = null)
        {
            RequireReady();
            if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
            if (onBind == null) throw new ArgumentNullException(nameof(onBind));
            Clear();
            bind = onBind;
            unbind = onUnbind;
            Refresh(count);
        }

        /// <summary>Rebind after modifying data. Keep the current offset when possible.</summary>
        public void Refresh() => Refresh(Count);

        public void Refresh(int count)
        {
            RequireReady();
            if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
            if (count > 0 && bind == null) throw new InvalidOperationException("Call ShowScroll first.");
            Count = count;
            content.sizeDelta = horizontal ? new Vector2(count * size, 0) : new Vector2(0, count * size);
            SetOffset(Offset);
            Reconcile(true);
        }

        /// <summary>0 aligns to the leading edge, .5 centers, 1 aligns to the trailing edge.</summary>
        public bool FocusAt(int index, float alignment = 0f)
        {
            RequireReady();
            if (index < 0 || index >= Count) return false;
            scroll.StopMovement();
            SetOffset(index * size - Mathf.Clamp01(alignment) * (Length - size));
            Reconcile(false);
            return true;
        }

        void SetOffset(float pixels)
        {
            pixels = Mathf.Clamp(pixels, 0, MaxOffset);
            content.anchoredPosition = horizontal ? new Vector2(-pixels, 0) : new Vector2(0, pixels);
        }

        public bool CheckIdxIsFullVisible(int index)
        {
            if (!content || !viewport || index < 0 || index >= Count) return false;
            float start = index * size - Offset;
            return start >= -.001f && start + size <= Length + .001f;
        }

        /// <summary>Intersecting indices, excluding overscan. End is exclusive.</summary>
        public void GetVisibleRange(out int first, out int end)
        {
            first = end = 0;
            if (!content || !viewport || Count == 0 || Length <= 0) return;
            float offset = Offset;
            first = Mathf.Clamp(Mathf.FloorToInt(offset / size), 0, Count);
            end = Mathf.Clamp(Mathf.CeilToInt((offset + Length) / size), first, Count);
        }

        public int[] GetVisibleIndices()
        {
            GetVisibleRange(out int first, out int end);
            var result = new int[end - first];
            for (int i = 0; i < result.Length; i++) result[i] = first + i;
            return result;
        }

        public bool TryGetCell(int index, out InfiniteScrollCell cell) =>
            window.TryGetValue(index, out cell) && cell;

        public void Clear()
        {
            if (updating) throw new InvalidOperationException("Cannot clear during binding.");
            if (pool == null) return;
            Count = 0;
            if (scroll) scroll.StopMovement();
            if (content) content.anchoredPosition = content.sizeDelta = Vector2.zero;
            Reconcile(true);
            bind = null;
            unbind = null;
        }

        void RequireReady()
        {
            if (updating) throw new InvalidOperationException("Defer changes until binding completes.");
            if (!scroll || !content || !viewport || pool == null || pool.IsDisposed)
                throw new InvalidOperationException("Call Initialize with a valid ScrollRect first.");
        }

        void OnEnable()
        {
            if (!scroll) return;
            scroll.onValueChanged.AddListener(Scrolled);
            Reconcile(false);
        }

        void OnDisable()
        {
            if (scroll) scroll.onValueChanged.RemoveListener(Scrolled);
        }

        void LateUpdate()
        {
            if (!viewport || !content || previousLength == Length) return;
            previousLength = Length;
            SetOffset(Offset);
            Reconcile(false);
        }

        void Scrolled(Vector2 _) => Reconcile(false);

        void Reconcile(bool force)
        {
            if (updating || pool == null) return;
            updating = true;
            try
            {
                GetVisibleRange(out int first, out int end);
                if (end > first)
                {
                    first -= Math.Min(first, buffer);
                    end += Math.Min(Count - end, buffer);
                }
                release.Clear();
                foreach (var pair in window)
                    if (force || !pair.Value || pair.Key < first || pair.Key >= end) release.Add(pair.Key);
                foreach (int index in release)
                {
                    var cell = window[index];
                    window.Remove(index);
                    Release(cell);
                }
                for (int i = first; i < end; i++)
                {
                    if (window.ContainsKey(i)) continue;
                    var item = pool.Rent(content, false);
                    var cell = item.GetComponent<InfiniteScrollCell>();
                    var rt = cell.Rect;
                    rt.anchorMin = horizontal ? Vector2.zero : Vector2.up;
                    rt.anchorMax = horizontal ? Vector2.up : Vector2.one;
                    rt.pivot = Vector2.up;
                    rt.sizeDelta = horizontal ? new Vector2(size, 0) : new Vector2(0, size);
                    rt.anchoredPosition = horizontal ? new Vector2(i * size, 0) : new Vector2(0, -i * size);
                    cell.Index = i;
                    cell.BindingVersion++;
                    window.Add(i, cell);
                    try
                    {
                        bind(cell, i);
                        item.SetActive(true);
                    }
                    catch (Exception e)
                    {
                        window.Remove(i);
                        Release(cell);
                        Debug.LogException(e, this);
                    }
                }
            }
            finally { updating = false; }
        }

        void Release(InfiniteScrollCell cell)
        {
            if (!cell) return;
            cell.BindingVersion++;
            try { unbind?.Invoke(cell); }
            catch (Exception e) { Debug.LogException(e, this); }
            cell.Index = -1;
            if (cell) pool.Return(cell.gameObject);
        }

        public void Dispose()
        {
            if (updating) throw new InvalidOperationException("Cannot dispose during binding.");
            if (scroll) scroll.onValueChanged.RemoveListener(Scrolled);
            if (pool == null) return;
            Clear();
            pool.Dispose();
            pool = null;
            scroll = null;
            viewport = content = null;
        }

        void OnDestroy()
        {
            if (pool == null) return;
            if (scroll) scroll.onValueChanged.RemoveListener(Scrolled);
            // Do not reparent children while an ancestor is being destroyed.
            foreach (var cell in window.Values)
            {
                if (!cell) continue;
                cell.BindingVersion++;
                try { unbind?.Invoke(cell); }
                catch (Exception e) { Debug.LogException(e); }
                cell.Index = -1;
            }
            window.Clear();
            pool.Dispose();
            pool = null;
        }
    }
}
