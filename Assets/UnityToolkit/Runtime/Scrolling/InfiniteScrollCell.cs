using UnityEngine;

namespace UnityToolkit
{
    /// <summary>One recycled row. A binding token becomes invalid on every release or refresh.</summary>
    [RequireComponent(typeof(RectTransform)), DisallowMultipleComponent]
    public sealed class InfiniteScrollCell : MonoBehaviour
    {
        public int Index { get; internal set; } = -1;
        public int BindingVersion { get; internal set; }
        public RectTransform Rect => (RectTransform)transform;

        public bool IsCurrent(int index, int version) =>
            this && Index >= 0 && Index == index && BindingVersion == version;
    }
}
