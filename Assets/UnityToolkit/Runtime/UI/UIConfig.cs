using System;
using System.Collections.Generic;
using UnityEngine;

namespace UnityToolkit
{
    /// <summary>跨工程的稳定 UI 键，项目可自行定义常量或从配置生成。</summary>
    public readonly struct UIID : IEquatable<UIID>
    {
        public readonly string Value;
        public UIID(string value) => Value=value;
        public static implicit operator UIID(string key) => new UIID(key);
        public static implicit operator UIID(int key) => new UIID(key.ToString(System.Globalization.CultureInfo.InvariantCulture));
        public bool Equals(UIID other) => string.Equals(Value,other.Value,StringComparison.Ordinal);
        public override bool Equals(object obj) => obj is UIID other && Equals(other);
        public override int GetHashCode() => Value?.GetHashCode() ?? 0;
        public override string ToString() => Value??"";
        public static bool operator ==(UIID a,UIID b) => a.Equals(b);
        public static bool operator !=(UIID a,UIID b) => !a.Equals(b);
    }

    [Serializable]
    public sealed class WindowRule
    {
        public string id;
        [Tooltip("BaseUI 的完整类型名，或调用 Register<T> 显式提供工厂")] public string controller;
        public GameObject prefab;
        public string resourcePath;
        public int layer;
        public string relativeTo;
        public int relativeOffset=1;
        public bool autoDestroy=true;
        public bool focus=true;
        public bool hideBelow;
        public bool pause;
        public bool canEsc=true;
        public bool blockBelow;
        public bool closeOnOutside;
        [Range(0,1)] public float maskAlpha=.42f;
    }

    [CreateAssetMenu(menuName="Unity Toolkit/UI Config")]
    public sealed class UIConfig : ScriptableObject
    {
        public List<WindowRule> windows=new();
    }
}