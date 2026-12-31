using System.Collections.Generic;
using UnityEngine;

namespace UnityToolkit
{
    [DefaultExecutionOrder(-500)]
    public sealed class LangueLoader : MonoBehaviour
    {
        public TextAsset[] tables = new TextAsset[0];
        [Range(0,2), Tooltip("0 中文 · 1 English · 2 Русский")] public int defaultLanguage;
        [Tooltip("留空时不使用 PlayerPrefs。")] public string preferenceKey = "";

        void Awake()
        {
            if (tables.Length > 0)
            {
                var rows = new List<LangueEntry>();
                foreach (var table in tables)
                {
                    if (!table) throw new System.InvalidOperationException("Missing language TextAsset.");
                    rows.AddRange(LangueJson.Parse(table.text));
                }
                Langue.Load(rows);
            }
            int language = string.IsNullOrEmpty(preferenceKey)
                ? defaultLanguage : PlayerPrefs.GetInt(preferenceKey, defaultLanguage);
            Langue.SetLanguage((LangueTag)Mathf.Clamp(language, 0, 2));
        }

        public void Select(int language)
        {
            Langue.SetLanguage((LangueTag)language);
            if (!string.IsNullOrEmpty(preferenceKey))
            {
                PlayerPrefs.SetInt(preferenceKey, language);
                PlayerPrefs.Save();
            }
        }
    }
}
