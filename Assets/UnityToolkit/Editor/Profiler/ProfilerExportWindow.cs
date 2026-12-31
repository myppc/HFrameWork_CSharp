using System;
using System.IO;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.Profiling;

namespace UnityToolkit.Editor
{
public class ProfilerExportWindow : EditorWindow
{
    private int m_startFrame;      // 0 = 全部（仅在取消"全部帧"勾选时生效）
    private int m_endFrame;        // 0 = 全部（同上）
    private bool m_exportFrames;    // 是否额外导出逐帧明细（_frames.tsv，文件较大）
    private bool m_exportAllFrames = true;   // 默认导出当前录制的全部帧
    private bool m_recordCallstacks;         // 录制时是否开启分配调用栈
    private bool m_exportAllocStack;         // 导出时是否解析分配调用栈

    [MenuItem("Tools/UnityToolkit/Profiler/导出窗口")]
    public static void Open()
    {
        GetWindow<ProfilerExportWindow>("Profiler 导出");
    }

    // 一键开启调用栈录制：免得忘记勾窗口开关导致 _allocstack.tsv 是空的
    [MenuItem("Tools/UnityToolkit/Profiler/开启分配调用栈录制（查GC用）")]
    public static void EnableCallstackRecording()
    {
        Profiler.enableAllocationCallstacks = true;
        ProfilerDriver.ClearAllFrames();
        ProfilerDriver.enabled = true;
        Debug.Log("[ProfilerExport] 已开启分配调用栈录制并清空旧数据。enableAllocationCallstacks=" + Profiler.enableAllocationCallstacks
            + " —— 现在去复现卡顿，然后停止+导出（勾选导出分配调用栈）。");
    }

    private void OnGUI()
    {
        EditorGUILayout.LabelField("输出目录", ProfilerExportTool.OutputDirectory);
        if (GUILayout.Button("选择输出目录"))
        {
            var folder=EditorUtility.OpenFolderPanel("选择输出目录",Application.dataPath,"");
            if (!string.IsNullOrEmpty(folder)) ProfilerExportTool.OutputDirectory=folder;
        }
        var filter=ProfilerExportTool.Keywords;
        var edited=EditorGUILayout.TextField("摘要关键词（逗号分隔）",filter);
        if (edited!=filter) ProfilerExportTool.Keywords=edited;
        var first = ProfilerDriver.firstFrameIndex;
        var last = ProfilerDriver.lastFrameIndex;
        var count = last >= first ? last - first + 1 : 0;

        EditorGUILayout.LabelField("当前 Profiler 数据", count > 0 ? first + " ~ " + last + "（" + count + " 帧）" : "无数据（请先开始录制）", EditorStyles.boldLabel);
        EditorGUILayout.LabelField("录制状态", ProfilerDriver.enabled ? "● 录制中…" : "○ 已停止");

        EditorGUILayout.Space();
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("开始录制（清空旧数据）"))
        {
            // 查 GC 时必须先开 allocation callstack，否则 GC.Alloc 样本没有调用栈
            Profiler.enableAllocationCallstacks = m_recordCallstacks;
            ProfilerDriver.ClearAllFrames();
            ProfilerDriver.enabled = true;
            Repaint();
        }
        if (GUILayout.Button("停止录制"))
        {
            ProfilerDriver.enabled = false;
            Repaint();
        }
        GUILayout.EndHorizontal();

        EditorGUILayout.Space();
        EditorGUILayout.HelpBox(
            "allocationCallstacks 当前 = " + Profiler.enableAllocationCallstacks +
            "\n（录制前勾选下面的开关再点开始录制才生效；开启后帧率会明显下降，仅排查 GC 时使用）",
            Profiler.enableAllocationCallstacks ? MessageType.Warning : MessageType.Info);
        m_recordCallstacks = EditorGUILayout.Toggle("记录分配调用栈（排查 GC 用，会拖慢帧率）", m_recordCallstacks);

        EditorGUILayout.Space();
        m_exportAllFrames = EditorGUILayout.Toggle("导出全部帧（当前录制）", m_exportAllFrames);
        EditorGUI.BeginDisabledGroup(m_exportAllFrames);
        EditorGUILayout.LabelField("导出范围（取消勾选后生效，0 = 全部）");
        m_startFrame = Mathf.Max(0, EditorGUILayout.IntField("起始帧", m_startFrame));
        m_endFrame = Mathf.Max(0, EditorGUILayout.IntField("结束帧", m_endFrame));
        EditorGUI.EndDisabledGroup();
        m_exportFrames = EditorGUILayout.Toggle("导出逐帧明细（_frames.tsv，文件较大）", m_exportFrames);
        m_exportAllocStack = EditorGUILayout.Toggle("导出分配调用栈（_allocstack.tsv，需录制时开调用栈）", m_exportAllocStack);

        EditorGUILayout.Space();
        if (GUILayout.Button("保存 .data + 导出 TSV", GUILayout.Height(28)))
        {
            Export(true);
        }
        if (GUILayout.Button("导出 TSV（不保存 .data）"))
        {
            Export(false);
        }

        EditorGUILayout.Space();
        EditorGUILayout.HelpBox("输出为 TSV 表，时间单位为毫秒。\n每次导出自动按时间命名，不覆盖旧数据。", MessageType.Info);
    }

    private void Export(bool saveData)
    {
        try { WriteFiles(saveData); } finally { EditorUtility.ClearProgressBar(); }
    }

    private void WriteFiles(bool saveData)
    {
        int first;
        int last;
        if (m_exportAllFrames)
        {
            first = ProfilerDriver.firstFrameIndex;
            last = ProfilerDriver.lastFrameIndex;
        }
        else
        {
            first = m_startFrame > 0 ? m_startFrame : ProfilerDriver.firstFrameIndex;
            last = m_endFrame > 0 ? m_endFrame : ProfilerDriver.lastFrameIndex;
        }
        if (first < 0 || last < first)
        {
            Debug.LogError("[ProfilerExport] 没有可导出的帧，请先录制");
            return;
        }

        var dir = ProfilerExportTool.OutputDirectory;
        if (!Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
        var prefix = Path.Combine(dir, "export_" + stamp);

        if (saveData)
        {
            var dataPath = Path.Combine(dir, "profiler_" + stamp + ".data");
            ProfilerDriver.SaveProfile(dataPath);
            Debug.Log("[ProfilerExport] 已保存 .data -> " + dataPath);
        }

        var framesPath = m_exportFrames ? prefix + "_frames.tsv" : null;
        var cancelled = !ProfilerExportTool.ExportMemory(first, last, prefix + ".tsv", prefix + "_focus.tsv", framesPath,
            (f, msg) => EditorUtility.DisplayCancelableProgressBar("导出 Profiler 数据", msg, f));

        string allocStackPath = null;
        if (!cancelled && m_exportAllocStack)
        {
            allocStackPath = prefix + "_allocstack.tsv";
            cancelled = !ProfilerExportTool.ExportAllocCallstacks(first, last, allocStackPath,
                (f, msg) => EditorUtility.DisplayCancelableProgressBar("解析分配调用栈", msg, f));
        }
        EditorUtility.ClearProgressBar();

        if (cancelled)
        {
            Debug.Log("[ProfilerExport] 用户取消导出");
            return;
        }

        // 不用 DisplayDialog（模态框会阻塞 EditorApplication.update，导致其它自动桥卡死）
        // 改成状态栏提示 + Debug.Log，产出文件路径都在日志里。
        var summary = "[ProfilerExport] 导出完成: " + prefix + ".tsv"
                      + (framesPath != null ? "\n  frames: " + framesPath : "")
                      + (allocStackPath != null ? "\n  allocstack: " + allocStackPath : "");
        Debug.Log(summary);
        ShowNotification(new GUIContent("Profiler 导出完成（详见 Console）"));
    }
}
}
