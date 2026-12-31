using System;
using System.Collections.Generic;
using UnityEngine;

namespace UnityToolkit
{
    public enum ResType { Icon1, Icon2, Prefab, Audio, Video, Image, Icon3, Icon4, Text }

    [Serializable]
    public class ResourceRequest
    {
        public ResType ResourceType;
        public string AtlasPath;
        public string AssetName;
        public string DirectAssetPath;

        public ResourceRequest() { }
        public ResourceRequest(string path, ResType type = ResType.Prefab)
        {
            DirectAssetPath = path;
            ResourceType = type;
        }
    }

    /// <summary>路径是后端的资源键。内置后端使用相对于 Resources 的无扩展名路径。</summary>
    [CreateAssetMenu(menuName="Unity Toolkit/Resource Mapping")]
    public sealed class ResourceMapping : ScriptableObject
    {
        [Serializable] public class Entry
        {
            public int Id;
            public ResourceRequest Request = new ResourceRequest();
        }
        public List<Entry> Entries = new List<Entry>();

        public void ApplyTo(ResLoader loader)
        {
            var keys = new HashSet<(int,ResType)>();
            foreach (var e in Entries)
            {
                if (e == null || e.Request == null || !keys.Add((e.Id, e.Request.ResourceType)))
                    throw new ArgumentException("资源表含空记录或重复的编号与类型");
                ResLoader.Validate(e.Request);
            }
            foreach (var e in Entries) loader.Register(e.Id, e.Request);
        }
    }
}
