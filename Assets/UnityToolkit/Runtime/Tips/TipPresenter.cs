using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace UnityToolkit
{
    /// <summary>Displays a non-interactive tooltip in the local coordinates of its canvas.</summary>
    [DisallowMultipleComponent, RequireComponent(typeof(RectTransform))]
    public sealed class TipPresenter : MonoBehaviour
    {
        public Font font;
        [Min(10)] public int fontSize = 16;
        [Min(50)] public float maxColumnHeight = 960;
        [Min(0)] public float edgePadding = 10;
        public Vector2 pointerOffset = new Vector2(18, 16);
        public Color background = new Color(.06f, .1f, .16f, .97f);
        public Color foreground = new Color(.93f, .96f, 1f);
        public Color accent = new Color(.47f, .91f, .82f);
        public bool useLegacyShortcuts = true;
        public bool IsVisible => viewport && viewport.gameObject.activeSelf && isActiveAndEnabled;
        public bool IsDetail { get; private set; }
        public float ScrollLimit { get; private set; }
        public int ColumnCount { get; private set; }
        public RectTransform Viewport => viewport;

        const float Padding = 14, RowGap = 7, ColumnGap = 12;
        RectTransform host, viewport, surface;
        Canvas canvas;
        TipContent content;
        Vector2 point, lastSize;
        float scroll;
        TipTrigger owner;
        bool altWasHeld;
        public static TipPresenter Create(Canvas target)
        {
            if (!target) throw new ArgumentNullException(nameof(target));
            var rt = CreateRect("Tips", (RectTransform)target.transform);
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.pivot = new Vector2(.5f, .5f);
            rt.offsetMin = rt.offsetMax = Vector2.zero;
            return rt.gameObject.AddComponent<TipPresenter>();
        }

        static RectTransform CreateRect(string label, RectTransform parent)
        {
            var t = (RectTransform)new GameObject(label, typeof(RectTransform)).transform;
            t.gameObject.layer = parent.gameObject.layer;
            t.SetParent(parent, false);
            t.anchorMin = t.anchorMax = t.pivot = Vector2.up;
            t.anchoredPosition = Vector2.zero;
            return t;
        }

        public void Show(TipContent data, Vector2 screenPoint, bool detail = false)
        {
            if (data == null || data.blocks == null || data.blocks.Count == 0) { Hide(); return; }
            host = (RectTransform)transform;
            canvas = GetComponentInParent<Canvas>();
            if (!canvas) throw new InvalidOperationException("TipPresenter requires a parent Canvas.");
            if (!font) font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (!viewport)
            {
                viewport = CreateRect("TipViewport", host);
                viewport.gameObject.AddComponent<RectMask2D>();
            }
            content = data;
            owner = null;
            IsDetail = detail;
            point = screenPoint;
            altWasHeld = false;
            viewport.gameObject.SetActive(true);
            host.SetAsLastSibling();
            Rebuild();
        }

        internal void ShowFor(TipTrigger source, TipContent data, Vector2 pointer)
        {
            Show(data, pointer);
            if (content != null) owner = source;
        }

        internal bool Owns(TipTrigger source) => owner == source;

        public void Hide()
        {
            if (viewport) viewport.gameObject.SetActive(false);
            content = null;
            owner = null;
            scroll = ScrollLimit = 0;
            ColumnCount = 0;
        }

        void OnDisable() => Hide();

        public void SetDetail(bool detail)
        {
            if (content == null || detail == IsDetail) return;
            IsDetail = detail;
            Rebuild();
        }

        public void ScrollBy(float pixels)
        {
            if (!surface || content == null) return;
            scroll = Mathf.Clamp(scroll + pixels, 0, ScrollLimit);
            surface.anchoredPosition = new Vector2(0, scroll);
        }

        public void Follow(Vector2 screenPoint)
        {
            point = screenPoint;
            if (IsVisible) Place();
        }

        void LateUpdate()
        {
            if (!IsVisible || content == null) return;
            if (host.rect.size != lastSize) Rebuild();
#if ENABLE_LEGACY_INPUT_MANAGER
            if (useLegacyShortcuts)
            {
                var held = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
                if (held != altWasHeld)
                {
                    altWasHeld = held;
                    SetDetail(held);
                }
                var wheel = Input.mouseScrollDelta.y;
                if (wheel != 0f) ScrollBy(-wheel * 48);
            }
#endif
            Place();
        }

        void Place()
        {
            if (!canvas) { Hide(); return; }
            var root = canvas.rootCanvas;
            var camera = root.renderMode == RenderMode.ScreenSpaceOverlay ? null : root.worldCamera;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(host, point, camera, out var local)) return;
            var rect = host.rect;
            float margin = Margin(rect);
            float x = local.x - rect.xMin, y = rect.yMax - local.y;
            var size = viewport.sizeDelta;
            float left = x + pointerOffset.x, top = y + pointerOffset.y;
            if (left + size.x > rect.width - margin) left = x - size.x - pointerOffset.x;
            if (top + size.y > rect.height - margin) top = y - size.y - pointerOffset.y;
            viewport.anchoredPosition = new Vector2(
                Mathf.Clamp(left, margin, Mathf.Max(margin, rect.width - margin - size.x)),
                -Mathf.Clamp(top, margin, Mathf.Max(margin, rect.height - margin - size.y)));
        }

        float Margin(Rect bounds) => Mathf.Clamp(edgePadding, 0, Mathf.Min(bounds.width, bounds.height) * .1f);

        // 按组件类型复用提示中的行、文字和图标。池只属于本画布，销毁窗口就释放。
        readonly Stack<RectTransform> panels = new Stack<RectTransform>();
        readonly Stack<RectTransform> labels = new Stack<RectTransform>();
        readonly Stack<RectTransform> icons = new Stack<RectTransform>();
        RectTransform spare;

        RectTransform Rent(Stack<RectTransform> group, string label, RectTransform parent)
        {
            while (group.Count > 0)
            {
                var t = group.Pop();
                if (!t) continue;
                t.name = label;
                t.SetParent(parent, false);
                t.anchoredPosition = t.sizeDelta = Vector2.zero;
                return t;
            }
            return CreateRect(label,parent);
        }

        void Recycle(RectTransform parent)
        {
            for (int i=parent.childCount-1;i>=0;i--)
            {
                var node = (RectTransform)parent.GetChild(i);
                Recycle(node);
                if (node.TryGetComponent<Image>(out var image))
                {
                    image.sprite = null;
                    icons.Push(node);
                }
                else if (node.TryGetComponent<Text>(out var text))
                {
                    text.text = "";
                    labels.Push(node);
                }
                else panels.Push(node);
                node.SetParent(spare, false);
            }
        }

        public void Rebuild()
        {
            if (content == null || !viewport) return;
            lastSize = host.rect.size;
            if (!spare)
            {
                spare = CreateRect("Pool", host);
                spare.gameObject.SetActive(false);
            }
            if (!surface) surface = CreateRect("TipContent", viewport);
            else Recycle(surface);
            surface.anchoredPosition = Vector2.zero;
            var available = lastSize - Vector2.one * (2 * Margin(host.rect));
            float width = Mathf.Clamp(content.width, 1, Mathf.Max(1, available.x));
            float height = Mathf.Clamp(maxColumnHeight, 1, Mathf.Max(1, available.y));
            var maxCols = Mathf.Max(1, Mathf.FloorToInt((available.x + ColumnGap) / (width + ColumnGap)));
            float inner = Mathf.Max(1, width - 2 * Padding);
            float totalHeight = 0, offset = 0;
            ColumnCount = 0;
            RectTransform column = null;
            bool split = false;
            foreach (var block in content.blocks)
            {
                if (block == null) continue;
                split |= block.newColumn;
                if (block.visibility == TipVisibility.Detail && !IsDetail ||
                    block.visibility == TipVisibility.Simple && IsDetail) continue;
                var row = Rent(panels, block.type.ToString(), surface);
                var rowHeight = BuildRow(row, block, inner);
                if (!column || ColumnCount < maxCols && (split || offset + rowHeight + Padding > height))
                {
                    column = Rent(icons, "Column", surface);
                    column.anchoredPosition = new Vector2((width + ColumnGap) * ColumnCount++, 0);
                    if (!column.TryGetComponent<Image>(out var bg)) bg=column.gameObject.AddComponent<Image>();
                    bg.color = background;
                    bg.raycastTarget = false;
                    offset = Padding;
                }
                split = false;
                row.SetParent(column, false);
                row.anchoredPosition = new Vector2(Padding, -offset);
                row.sizeDelta = new Vector2(inner, rowHeight);
                offset += rowHeight;
                column.sizeDelta = new Vector2(width, offset + Padding);
                totalHeight = Mathf.Max(totalHeight, offset + Padding);
                offset += RowGap;
            }
            float totalWidth = Mathf.Max(0, (width + ColumnGap) * ColumnCount - ColumnGap);
            surface.sizeDelta = new Vector2(totalWidth, totalHeight);
            viewport.sizeDelta = new Vector2(totalWidth, Mathf.Min(totalHeight, height));
            ScrollLimit = Mathf.Max(0, totalHeight - height);
            scroll = 0;
            Place();
        }

        float Label(RectTransform row, string value, float x, float width, bool title = false, bool right = false)
        {
            var node = Rent(labels, "Label", row);
            node.anchoredPosition = new Vector2(x, 0);
            node.sizeDelta = new Vector2(width, 1);
            if (!node.TryGetComponent<Text>(out var text)) text=node.gameObject.AddComponent<Text>();
            text.raycastTarget = false;
            text.font = font;
            text.color = title || right ? accent : foreground;
            text.fontSize = Mathf.Max(10, fontSize) + (title ? 4 : 0);
            text.fontStyle = title ? FontStyle.Bold : FontStyle.Normal;
            text.alignment = right ? TextAnchor.UpperRight : TextAnchor.UpperLeft;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.text = value ?? "";
            var h = Mathf.Max(text.fontSize + 3, Mathf.Ceil(text.preferredHeight) + 2);
            node.sizeDelta = new Vector2(width, h);
            return h;
        }

        void ImageRow(RectTransform parent, Sprite sprite, Color color, float width, float height)
        {
            var rt = Rent(icons, "Image", parent);
            rt.sizeDelta = new Vector2(width, height);
            if (!rt.TryGetComponent<Image>(out var image)) image=rt.gameObject.AddComponent<Image>();
            image.raycastTarget = false;
            image.sprite = sprite;
            image.preserveAspect = sprite;
            image.color = color;
        }

        float BuildRow(RectTransform row, TipBlock block, float width)
        {
            switch (block.type)
            {
                case TipBlockType.Title:
                    return Label(row, block.text, 0, width, true);
                case TipBlockType.KeyValue:
                    return Mathf.Max(Label(row, block.text, 0, width * .54f),
                        Label(row, block.value, width * .58f, width * .42f, right: true));
                case TipBlockType.IconText:
                    if (!block.sprite || width < 60) return Label(row, block.text, 0, width);
                    ImageRow(row, block.sprite, Color.white, 30, 30);
                    return Mathf.Max(30, Label(row, block.text, 39, width - 39));
                case TipBlockType.Picture:
                    var h = Mathf.Max(1, block.height);
                    ImageRow(row, block.sprite, block.sprite ? Color.white : accent, width, h);
                    return h;
                case TipBlockType.Divider:
                    ImageRow(row, null, new Color(1, 1, 1, .25f), width, 1);
                    return 1;
                case TipBlockType.Space:
                    return Mathf.Max(0, block.height);
                default: return Label(row, block.text, 0, width);
            }
        }
    }
}
