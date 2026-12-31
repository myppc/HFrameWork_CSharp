using System;
using System.Collections.Generic;
using GameBridgeRuntime;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityToolkit.Editor
{
    public sealed class GameBridgeWindow : EditorWindow
    {
        [MenuItem("Tools/UnityToolkit/GameBridge/控制面板")]
        public static void Open() => GetWindow<GameBridgeWindow>("GameBridge");
        [MenuItem("Tools/UnityToolkit/GameBridge/离线协议自检")]
        public static void Check()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || GameBridge.IsRunning)
                throw new InvalidOperationException("退出 Play Mode 后再运行离线自检。");
            var report = GameBridgeSelfTest.Run();
            if (!report.Contains(", 0 failed")) throw new InvalidOperationException(report);
            Debug.Log("[TOOLKIT] PASS GameBridge " + report.Substring(report.LastIndexOf("RESULT:",StringComparison.Ordinal)).Trim());
        }

        // 只公开示例场景名和当前帧，无路径、用户资料或游戏存档。
        sealed class SceneProvider : IGameBridgeProvider
        {
            public GameBridgeProviderInfo Info {get;} = new GameBridgeProviderInfo {
                Type="scene", Title="Active scene", Description="Current scene name and frame"
            }.Field("id").Field("name").Field("frame",GameBridgeFieldType.Int);

            public bool TryGet(string id, out object value)
            {
                value = null;
                if(id!="current")return false;
                value = new Dictionary<string,object> {
                    {"id","current"}, {"name",SceneManager.GetActiveScene().name}, {"frame",Time.frameCount}
                };
                return true;
            }
            public GameBridgePage List(GameBridgeQuery query)
            {
                var result = new GameBridgePage{ Total=1 };
                if(query.Offset==0 && query.Limit>0 && TryGet("current",out var item))result.Items.Add(item);
                return result;
            }
        }

        public static bool StartReadOnly()
        {
            if(!Application.isPlaying || GameBridge.IsRunning) return false;
            GameBridge.AllowedPermission = GameBridgePermission.Read;
            GameBridge.WriteDiscoveryFile = false;
            GameBridge.RegisterProvider(new SceneProvider());
            return GameBridge.Start();
        }

        void OnGUI()
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("GameBridge  /  Loopback", EditorStyles.boldLabel);
            if(!GameBridge.IsRunning)
            {
                EditorGUILayout.HelpBox("默认关闭。进入播放模式后可以手动启用。仅本机、只读，必须提供会话令牌。",MessageType.Info);
                using(new EditorGUI.DisabledScope(!EditorApplication.isPlaying))
                    if(GUILayout.Button("开启只读桥接",GUILayout.Height(29))) StartReadOnly();
            }
            else
            {
                EditorGUILayout.LabelField("访问权限",GameBridge.AllowedPermission.ToString());
                EditorGUILayout.SelectableLabel("http://127.0.0.1:"+GameBridge.Port+"/v1/objects/scene/current",GUILayout.Height(24));
                EditorGUILayout.HelpBox("使用 X-Game-Bridge-Token 请求头。仅复制给受信任的本地调试工具。",MessageType.Info);
                if(GUILayout.Button("复制本次令牌"))EditorGUIUtility.systemCopyBuffer=GameBridge.Token;
                if(GUILayout.Button("停止并释放端口"))GameBridge.Stop();
            }
        }
        void OnInspectorUpdate()=>Repaint();
    }
}