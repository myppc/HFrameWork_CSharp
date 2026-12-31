using System;
using System.Collections.Generic;
using UnityEngine;

namespace UnityToolkit
{
    public enum TipVisibility { All, Simple, Detail }
    public enum TipBlockType { Title, Text, IconText, KeyValue, Picture, Divider, Space }

    [Serializable]
    public sealed class TipBlock
    {
        public TipBlockType type;
        public TipVisibility visibility;
        [TextArea] public string text;
        public string value;
        public Sprite sprite;
        public float height;
        public bool newColumn;
    }

    [Serializable]
    public sealed class TipContent
    {
        [Min(100)] public float width = 370;
        public List<TipBlock> blocks = new List<TipBlock>();
        [NonSerialized] bool nextColumn;

        public TipContent Add(TipBlock block)
        {
            if (block == null) throw new ArgumentNullException(nameof(block));
            if (nextColumn) block.newColumn = true;
            nextColumn = false;
            blocks.Add(block);
            return this;
        }

        public TipContent Column() { nextColumn = true; return this; }
        public TipContent Title(string title, TipVisibility visibility = TipVisibility.All) =>
            Add(new TipBlock { type = TipBlockType.Title, text = title, visibility = visibility });
        public TipContent Text(string text, TipVisibility visibility = TipVisibility.All) =>
            Add(new TipBlock { type = TipBlockType.Text, text = text, visibility = visibility });
        public TipContent KeyValue(string label, string value, TipVisibility visibility = TipVisibility.All) =>
            Add(new TipBlock { type = TipBlockType.KeyValue, text = label, value = value, visibility = visibility });
        public TipContent IconText(Sprite icon, string text, TipVisibility visibility = TipVisibility.All) =>
            Add(new TipBlock { type = TipBlockType.IconText, sprite = icon, text = text, visibility = visibility });
        public TipContent Picture(Sprite sprite, float height = 120, TipVisibility visibility = TipVisibility.All) =>
            Add(new TipBlock { type = TipBlockType.Picture, sprite = sprite, height = height, visibility = visibility });
        public TipContent Divider(TipVisibility visibility = TipVisibility.All) =>
            Add(new TipBlock { type = TipBlockType.Divider, visibility = visibility });
        public TipContent Space(float height = 10, TipVisibility visibility = TipVisibility.All) =>
            Add(new TipBlock { type = TipBlockType.Space, height = height, visibility = visibility });
    }
}
