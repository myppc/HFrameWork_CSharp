using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.U2D;
using Object = UnityEngine.Object;

namespace UnityToolkit.Editor
{
    /// <summary>Read-only preflight. Check() returns the number of errors, not warnings.</summary>
    public static class ToolkitConfigCheck
    {
        [MenuItem("Tools/UnityToolkit/检查 UI 与资源配置")]
        static void Run() => Check();

        public static int Check()
        {
            var audit = new Audit();
            audit.Visit<UIConfig>(audit.CheckWindows);
            audit.Visit<ResourceMapping>(audit.CheckResources);
            Debug.Log($"[UnityToolkit] 配置检查完成，{audit.count} 份资产，{audit.errors} 个错误，{audit.warnings} 个提示");
            return audit.errors;
        }

        sealed class Audit
        {
            internal int count, errors, warnings;
            readonly HashSet<GameObject> inspected = new HashSet<GameObject>();
            Object context;
            string file;

            void Error(string reason)
            {
                errors++;
                Debug.LogError($"[UnityToolkit] {file}  {reason}", context);
            }

            void Warn(string reason)
            {
                warnings++;
                Debug.LogWarning($"[UnityToolkit] {file}  {reason}", context);
            }

            internal void Visit<T>(Action<T> inspect) where T : ScriptableObject
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var guid in AssetDatabase.FindAssets("t:" + typeof(T).Name, new[] { "Assets" }))
                {
                    file = AssetDatabase.GUIDToAssetPath(guid);
                    if (!seen.Add(file)) continue;
                    foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(file))
                    {
                        if (!(asset is T typed)) continue;
                        context = asset;
                        count++;
                        try { inspect(typed); }
                        catch (Exception ex) { Error("读取异常  " + ex.Message); }
                    }
                }
            }

            internal void CheckWindows(UIConfig config)
            {
                if (config.windows == null) { Error("窗口列表为空引用"); return; }
                var index = new Dictionary<string, WindowRule>(StringComparer.Ordinal);
                using var serialized = new SerializedObject(config);
                var list = serialized.FindProperty(nameof(UIConfig.windows));
                for (int i = 0; i < config.windows.Count; ++i)
                {
                    var rule = config.windows[i];
                    if (rule == null || string.IsNullOrWhiteSpace(rule.id)) { Error($"窗口第 {i+1} 项缺少 ID 或配置"); continue; }
                    if (!index.TryAdd(rule.id, rule)) Error("界面 ID 重复  " + rule.id);
                    CheckType(rule);
                    var prop = list.GetArrayElementAtIndex(i).FindPropertyRelative(nameof(WindowRule.prefab));
                    if (!rule.prefab && prop.objectReferenceInstanceIDValue != 0)
                        Error($"{rule.id} 的预制体引用已丢失");
                    if (rule.prefab)
                    {
                        CheckPrefab(rule.prefab, rule.id);
                        if (!string.IsNullOrEmpty(rule.resourcePath)) Warn($"{rule.id} 同时配置了路径和预制体，运行时优先使用预制体");
                    }
                    else if (!string.IsNullOrEmpty(rule.resourcePath))
                    {
                        if (string.IsNullOrWhiteSpace(rule.resourcePath)) { Error($"{rule.id} 的路径只有空白字符"); continue; }
                        var prefab = Resources.Load<GameObject>(rule.resourcePath);
                        if (prefab) CheckPrefab(prefab, rule.id);
                        else Warn($"{rule.id} 在 Resources 中未找到预制体 {rule.resourcePath}，请核对加载器与资源地址");
                    }
                    else Warn($"{rule.id} 未指定预制体或路径，将由运行时创建空窗口根节点");
                }

                // Each rule has at most one parent. Mark completed chains to report a cycle only once.
                var done = new HashSet<string>();
                foreach (var key in index.Keys)
                {
                    var chain = new HashSet<string>();
                    string current = key;
                    while (!string.IsNullOrEmpty(current) && !done.Contains(current))
                    {
                        if (!chain.Add(current)) { Error("相对层存在循环，重复经过 " + current); break; }
                        if (!index.TryGetValue(current, out var rule))
                        {
                            Error($"{key} 的相对层级链缺少窗口 {current}");
                            break;
                        }
                        current = rule.relativeTo;
                    }
                    done.UnionWith(chain);
                }
            }

            void CheckType(WindowRule rule)
            {
                bool inferred = string.IsNullOrEmpty(rule.controller);
                string name = inferred ? rule.id : rule.controller;
                Type found = null;
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    var type = assembly.GetType(name, false);
                    if (type == null) continue;
                    if (found != null && found != type) { Error($"{rule.id} 存在多个同名控制器 {name}"); return; }
                    found = type;
                }
                if (found != null && !found.IsAbstract && !found.ContainsGenericParameters &&
                    typeof(BaseUI).IsAssignableFrom(found) && found.GetConstructor(Type.EmptyTypes) != null) return;
                if (inferred) Warn($"{rule.id} 无可创建的同名控制器，请核对是否通过 Register 提供了工厂");
                else Error($"{rule.id} 控制器 {name} 不存在或不满足 BaseUI 与公开无参构造要求");
            }

            void CheckPrefab(GameObject prefab, string key)
            {
                if (!inspected.Add(prefab)) return;
                foreach (var tr in prefab.GetComponentsInChildren<Transform>(true))
                {
                    if (GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(tr.gameObject) > 0)
                        Error($"{key} 预制体节点 {tr.name} 缺少脚本");
                }
                foreach (var group in prefab.GetComponentsInChildren<ComponentGroup>(true))
                {
                    foreach (var issue in group.ValidateBindings())
                        Error($"{key} 绑定 {group.name}  {issue}");
                }
            }

            internal void CheckResources(ResourceMapping mapping)
            {
                if (mapping.Entries == null) { Error("资源列表为空引用"); return; }
                var keys = new HashSet<(int, ResType)>();
                for (int i = 0; i < mapping.Entries.Count; ++i)
                {
                    var item = mapping.Entries[i];
                    var request = item?.Request;
                    if (request == null) { Error($"资源第 {i+1} 项配置或请求为空"); continue; }
                    var label = $"{item.Id}/{request.ResourceType}";
                    if (!keys.Add((item.Id, request.ResourceType))) Error($"重复资源编号和类型 {label}");
                    if (!Enum.IsDefined(typeof(ResType), request.ResourceType)) Error($"未定义的资源类型 {label}");
                    try { ResLoader.Validate(request); }
                    catch (ArgumentException e) { Error($"{label}  {e.Message}"); continue; }
                    if (string.IsNullOrWhiteSpace(request.AtlasPath))
                    {
                        Object asset = Resources.Load(request.DirectAssetPath);
                        if (!asset) Warn($"{label} 未在 Resources 中找到 {request.DirectAssetPath}，请核对自定义资源提供器");
                        else if (request.ResourceType == ResType.Prefab)
                        {
                            if (asset is GameObject prefab) CheckPrefab(prefab, label);
                            else Warn($"{label} 不是 Resources 可加载的预制体");
                        }
                        continue;
                    }
                    if (!string.IsNullOrWhiteSpace(request.DirectAssetPath))
                        Warn($"{label} 同时配置直连路径和图集，运行时优先使用图集");
                    var atlas = Resources.Load<SpriteAtlas>(request.AtlasPath);
                    if (!atlas || atlas.spriteCount == 0)
                    {
                        Warn($"{label} 无法验证图集 {request.AtlasPath}，请核对加载器及图集打包状态");
                        continue;
                    }
                    var sprite = atlas.GetSprite(request.AssetName);
                    if (!sprite) Error($"{label} 图集 {request.AtlasPath} 缺少子图 {request.AssetName}");
                    else if (!EditorUtility.IsPersistent(sprite)) Object.DestroyImmediate(sprite);
                }
            }
        }
    }
}
