using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace UnityToolkit
{
    [Serializable]
    public sealed class ComponentGroupItem
    {
        public string key;
        public string type;
        public Object value;
    }

    /// <summary>Stores prefab references by stable key. Child groups own their own controls.</summary>
    [DisallowMultipleComponent]
    public sealed class ComponentGroup : MonoBehaviour
    {
        [SerializeField] List<ComponentGroupItem> items_ = new List<ComponentGroupItem>();
        [NonSerialized] Dictionary<string, ComponentGroupItem> index;

        // Retain the previous serialized layout. Prefer Bind/RemoveItem when editing at runtime.
        public IReadOnlyList<ComponentGroupItem> Items => items_;
        void OnValidate() => Invalidate();
        public void Invalidate() => index = null;

        void EnsureIndex()
        {
            if (index != null) return;
            index = new Dictionary<string, ComponentGroupItem>(StringComparer.Ordinal);
            foreach (var item in items_)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.key)) continue;
                // Ambiguous keys never select an arbitrary component.
                if (!index.TryAdd(item.key, item)) index[item.key] = null;
            }
        }

        public bool TryGetComp<T>(string key, out T value) where T : Object
        {
            EnsureIndex();
            value = null;
            if (key == null || !index.TryGetValue(key, out var item) || item == null || !item.value)
                return false;
            value = item.value as T;
            return value != null;
        }

        public T GetComp<T>(string key) where T : Object
        {
            if (TryGetComp<T>(key, out var result)) return result;
            var reason = key == null || !index.TryGetValue(key, out var entry) ? "unknown key"
                : entry == null ? "duplicate key" : !entry.value ? "missing reference"
                : "actual type " + entry.value.GetType().FullName;
            Debug.LogError($"[ComponentGroup] {name} / {key} requested {typeof(T).FullName} ({reason})", this);
            return null;
        }

        public bool IncludeComp(string key) => TryGetComp<Object>(key, out _);
        public bool IsContain(string key) => IncludeComp(key);

        public bool Bind(string key, Object value, bool replace = false)
        {
            if (string.IsNullOrWhiteSpace(key) || !value || !(value is Component || value is GameObject))
                return false;
            EnsureIndex();
            if (index.TryGetValue(key, out var item))
            {
                if (item == null || !replace) return false;
            }
            else
            {
                item = new ComponentGroupItem { key = key };
                items_.Add(item);
                index.Add(key, item);
            }
            item.type = value.GetType().FullName;
            item.value = value;
            return true;
        }

        public void RemoveItem(string key)
        {
            if (items_.RemoveAll(item => item != null && item.key == key) != 0) Invalidate();
        }

        public void SetAllHide()
        {
            foreach (var item in items_)
            {
                var target = item?.value;
                if (!target) continue;
                var go = target is Component c ? c.gameObject : target as GameObject;
                if (go) go.SetActive(false);
            }
        }

        public List<string> ValidateBindings()
        {
            var errors = new List<string>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < items_.Count; i++)
            {
                var e = items_[i];
                if (e == null || string.IsNullOrWhiteSpace(e.key))
                    errors.Add($"第 {i+1} 项缺少键名");
                else if (!keys.Add(e.key))
                    errors.Add($"第 {i+1} 项键名重复  {e.key}");
                if (e == null || !e.value)
                    errors.Add($"第 {i+1} 项引用丢失  {e?.key}");
                else if (!(e.value is Component || e.value is GameObject))
                    errors.Add($"第 {i+1} 项应引用组件或游戏对象  {e.key}");
                else if (!string.IsNullOrEmpty(e.type) && e.type != e.value.GetType().FullName)
                    errors.Add($"第 {i+1} 项类型不一致  {e.key}  {e.type} → {e.value.GetType().FullName}");
            }
            return errors;
        }

        static readonly Dictionary<Type,string> Suffix = new Dictionary<Type,string>
        {
            {typeof(GameObject),"Go"}, {typeof(ComponentGroup),"CompGroup"},
            {typeof(Transform),"Trans"}, {typeof(RectTransform),"Rect"},
            {typeof(Canvas),"Canvas"}, {typeof(CanvasGroup),"CanvasGroup"},
            {typeof(Image),"Img"}, {typeof(RawImage),"Rimg"}, {typeof(Text),"Text"},
            {typeof(Button),"Btn"}, {typeof(Slider),"Sli"}, {typeof(Scrollbar),"ScrBar"},
            {typeof(Toggle),"Tog"}, {typeof(ToggleGroup),"TogGroup"}, {typeof(InputField),"Input"},
            {typeof(ScrollRect),"Scroll"}, {typeof(GridLayoutGroup),"GridLayout"},
            {typeof(HorizontalLayoutGroup),"HLayout"}, {typeof(VerticalLayoutGroup),"VLayout"},
            {typeof(Animator),"Animater"}, {typeof(Animation),"Animation"},
            {typeof(Camera),"Camera"}, {typeof(ContentSizeFitter),"CSF"},
            {typeof(Dropdown),"Drop"}, {typeof(TMP_Dropdown),"TmpDrop"},
            {typeof(TextMeshProUGUI),"TmpText"}, {typeof(TMP_InputField),"TMPIF"}
        };

        public static void RegisterSuffix<T>(string suffix) where T : Component
        {
            if (string.IsNullOrWhiteSpace(suffix)) throw new ArgumentException(nameof(suffix));
            Suffix[typeof(T)] = suffix;
        }

        public static string SuggestKey(Object value)
        {
            if (!value) return "";
            var type = value.GetType();
            if (!Suffix.TryGetValue(type, out string suffix)) suffix = type.Name;
            var label = value.name.Trim();
            return label.EndsWith(suffix, StringComparison.Ordinal) ? label : label + suffix;
        }

        /// <summary>Incremental, including inactive children. Existing references and custom keys win.</summary>
        public int CollectChildren()
        {
            EnsureIndex();
            var bound = new HashSet<Object>();
            foreach (var item in items_) if (item != null && item.value) bound.Add(item.value);
            int added = 0;
            void Collect(Component value)
            {
                if (!value || !Suffix.ContainsKey(value.GetType()) || !bound.Add(value)) return;
                string basis = SuggestKey(value), key = basis;
                int i = 2;
                while (index.ContainsKey(key)) key = basis + i++;
                if (Bind(key, value)) added++;
            }
            void Visit(Transform t)
            {
                if (t.TryGetComponent<ComponentGroup>(out var nested))
                {
                    Collect(nested);
                    return;
                }
                foreach (var component in t.GetComponents<Component>()) Collect(component);
                for (int i = 0; i < t.childCount; i++) Visit(t.GetChild(i));
            }
            for (int i = 0; i < transform.childCount; ++i) Visit(transform.GetChild(i));
            return added;
        }
    }
}
