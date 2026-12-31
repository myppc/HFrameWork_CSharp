using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace UnityToolkit
{
    // Numeric values retain compatibility with the original language setting.
    public enum LangueTag
    {
        Chinese = 0, English = 1, Russian = 2,
        Cn = Chinese, En = English, Rus = Russian
    }

    [Serializable]
    public struct LangueEntry
    {
        public long Key;
        public string Cn, En, Rus;

        public LangueEntry(long key, string cn, string en = "", string rus = "")
        {
            Key = key;
            Cn = cn ?? "";
            En = en ?? "";
            Rus = rus ?? "";
        }

        public string Text(LangueTag language)
        {
            var selected = language == LangueTag.English ? En : language == LangueTag.Russian ? Rus : Cn;
            if (string.IsNullOrEmpty(selected)) selected = Cn;
            if (string.IsNullOrEmpty(selected)) return Key.ToString(CultureInfo.InvariantCulture);
            return selected.Replace("\\n", "\n");
        }
    }

    /// <summary>Load, edit and switch languages on the Unity main thread.</summary>
    public static class Langue
    {
        static Dictionary<long, LangueEntry> entries = new Dictionary<long, LangueEntry>();
        static readonly HashSet<long> missing = new HashSet<long>();

        public static LangueTag Current { get; private set; }
        public static int Count => entries.Count;
        public static event Action Changed;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Reset()
        {
            Changed = null;
            Current = LangueTag.Chinese;
            entries.Clear();
            missing.Clear();
        }

        public static void SetLanguage(LangueTag language)
        {
            if ((uint)language > 2) throw new ArgumentOutOfRangeException(nameof(language));
            if (language == Current) return;
            Current = language;
            Changed?.Invoke();
        }

        public static void Register(long id, string cn, string en = "", string rus = "")
        {
            if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
            entries[id] = new LangueEntry(id, cn, en, rus);
            missing.Remove(id);
            Changed?.Invoke();
        }

        // Commit only after the complete import is validated. A bad sheet must leave the old table live.
        public static void Load(IEnumerable<LangueEntry> source, bool replace = true)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            var next = replace ? new Dictionary<long, LangueEntry>() : new Dictionary<long, LangueEntry>(entries);
            foreach (var item in source)
            {
                if (item.Key <= 0 || next.ContainsKey(item.Key))
                    throw new FormatException("Invalid or duplicate language ID " + item.Key);
                next.Add(item.Key, item);
            }
            entries = next;
            missing.Clear();
            Changed?.Invoke();
        }

        public static void LoadJson(string json, bool replace = true) => Load(LangueJson.Parse(json), replace);
        public static string ExportJson() => LangueJson.Serialize(entries.Values);

        public static bool TryGet(long id, out LangueEntry entry) => entries.TryGetValue(id, out entry);

        public static string ToLangue(this int id) => ToLangue((long)id);
        public static string ToLangue(this long id)
        {
            if (id == 0) return "";
            if (entries.TryGetValue(id, out var entry)) return entry.Text(Current);
            if (missing.Add(id)) Debug.LogWarning("[Langue] Missing text ID " + id);
            return id.ToString(CultureInfo.InvariantCulture);
        }

        public static string LangueFormat(this int id, params object[] args) => LangueFormat((long)id, args);
        public static string LangueFormat(this long id, params object[] args)
        {
            var text = id.ToLangue();
            try { return string.Format(CultureInfo.CurrentCulture, text, args ?? Array.Empty<object>()); }
            catch (FormatException)
            {
                Debug.LogWarning("[Langue] Format arguments do not match text ID " + id);
                return text;
            }
        }
    }
}
