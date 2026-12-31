using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Profiling;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.Profiling;

namespace UnityToolkit.Editor
{
public static class ProfilerExportTool
{
    public static string OutputDirectory
    {
        get => EditorPrefs.GetString("UnityToolkit.Profiler." + Application.dataPath, Path.Combine(Path.GetDirectoryName(Application.dataPath), "Library/UnityToolkit/Profiler"));
        set => EditorPrefs.SetString("UnityToolkit.Profiler." + Application.dataPath, value);
    }
    private static string DefaultData => Path.Combine(OutputDirectory, "1.data");
    const string DefaultFilter = "Stagger.,UnityToolkit,UI.,Canvas,Scene,GC.";
    private static string[] EcoKeywords;
    public static string Keywords
    {
        get => EditorPrefs.GetString("UnityToolkit.Profiler.Filter",DefaultFilter);
        set => EditorPrefs.SetString("UnityToolkit.Profiler.Filter",value);
    }

    [MenuItem("Tools/UnityToolkit/Profiler/导出 .data 到 TSV（选择文件）")]
    public static void ExportPick()
    {
        var projectRoot = Path.GetDirectoryName(Application.dataPath);
        var dir = OutputDirectory;
        if (!Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }
        var path = EditorUtility.OpenFilePanel("选择 Profiler .data 文件", dir, "data");
        if (string.IsNullOrEmpty(path))
        {
            return;
        }
        Export(path, null);
    }

    [MenuItem("Tools/UnityToolkit/Profiler/导出默认 1.data 到 TSV")]
    public static void ExportMenu()
    {
        Export(DefaultData, null);
    }

    /// <summary>
    /// </summary>
    public static void ExportCmd()
    {
        var args = Environment.GetCommandLineArgs();
        var dataPath = DefaultData;
        string outPath = null;
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "-profileData")
            {
                dataPath = args[i + 1];
            }
            else if (args[i] == "-profileOut")
            {
                outPath = args[i + 1];
            }
        }
        Export(dataPath, outPath);
    }

    /// <summary>
    /// 从 .data 文件导出（加载后转内存导出）
    /// </summary>
    public static void Export(string dataPath, string outPath)
    {
        var projectRoot = Path.GetDirectoryName(Application.dataPath);

        // dataPath 支持绝对路径或相对项目根的路径
        string fullData;
        if (Path.IsPathRooted(dataPath))
        {
            fullData = dataPath;
        }
        else
        {
            fullData = Path.Combine(projectRoot, dataPath);
        }
        if (!File.Exists(fullData))
        {
            Debug.LogError("[ProfilerExport] 数据文件不存在: " + fullData);
            return;
        }

        // 输出路径：优先 -profileOut；否则与 .data 同目录自动命名
        var dataName = Path.GetFileNameWithoutExtension(fullData);
        if (string.IsNullOrEmpty(outPath))
        {
            outPath = Path.Combine(Path.GetDirectoryName(fullData), "export_" + dataName + ".tsv");
        }
        else if (!Path.IsPathRooted(outPath))
        {
            outPath = Path.Combine(projectRoot, outPath);
        }
        var ecoPath = Path.Combine(Path.GetDirectoryName(outPath), "export_" + dataName + "_focus.tsv");

        // 加载 .data（同步加载，大文件会卡编辑器一段时间，属正常）
        if (!ProfilerDriver.LoadProfile(fullData, false))
        {
            Debug.LogError("[ProfilerExport] LoadProfile 失败: " + fullData);
            return;
        }

        var firstFrame = ProfilerDriver.firstFrameIndex;
        var lastFrame = ProfilerDriver.lastFrameIndex;
        Debug.Log("[ProfilerExport] 帧范围: " + firstFrame + " ~ " + lastFrame + "，共 " + (lastFrame >= firstFrame ? lastFrame - firstFrame + 1 : 0) + " 帧");

        ExportMemory(firstFrame, lastFrame, outPath, ecoPath, null, null);
        Debug.Log("[ProfilerExport] 已导出 -> " + outPath + "（筛选摘要 -> " + ecoPath + "）");
    }

    /// <summary>
    /// 从 Profiler 内存数据导出（无需 .data 文件）。progress 回调返回 true 表示用户取消。
    /// framesPath 非空时额外输出逐帧明细（frame/name/selfMs/totalMs/calls，每帧每方法一行），
    /// 供后续按任意帧段分析（文件较大，按需开启）。
    /// </summary>
    public static bool ExportMemory(int firstFrame, int lastFrame, string outPath, string ecoPath, string framesPath, Func<float, string, bool> progress)
    {
        if (firstFrame < 0 || lastFrame < firstFrame)
        {
            Debug.LogError("[ProfilerExport] 没有可导出的帧（先录制 Profiler）");
            return false;
        }

        EcoKeywords = Keywords.Split(new[]{','}, StringSplitOptions.RemoveEmptyEntries).Select(x=>x.Trim()).Where(x=>x.Length>0).ToArray();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath)));
        // Keep worker-thread timings separate: summing them into main-thread totals
        // would incorrectly count work that ran in parallel as frame stalls.
        using var threadWriter = new StreamWriter(
            Path.Combine(Path.GetDirectoryName(outPath), Path.GetFileNameWithoutExtension(outPath) + "_threads.tsv"),
            false, Encoding.UTF8);
        threadWriter.WriteLine("frame\tthreadIndex\tthread\tdepth\tname\tselfMs\ttotalMs\tcalls\tgcBytes");
        using var frameWriter = string.IsNullOrEmpty(framesPath) ? null : new StreamWriter(framesPath, false, Encoding.UTF8);
        if (!string.IsNullOrEmpty(framesPath))
        {

            // depth 列用于还原调用层级：MergeSamplesWithTheSameName 下同名样本会合并，
            // depth 取首次出现的位置；当前按同名聚合。
            frameWriter.WriteLine("frame\tdepth\tname\tselfMs\ttotalMs\tcalls\tgcBytes");
        }

        var selfMs = new Dictionary<string, double>();
        var totalMs = new Dictionary<string, double>();
        var calls = new Dictionary<string, int>();
        var frames = new Dictionary<string, int>();
        // 每个方法累计的 GC 分配字节数——定位「谁在制造垃圾」的直接证据
        var gcBytes = new Dictionary<string, double>();
        var readbackPath = Path.Combine(Path.GetDirectoryName(outPath), Path.GetFileNameWithoutExtension(outPath) + "_readback.tsv");
        var readback = new ReadbackExport();
        var framesSeen = 0;
        var childList = new List<int>();
        var totalFrames = lastFrame - firstFrame + 1;

        // HierarchyFrameDataView.ViewModes 只有合并模式（MergeSamplesWithTheSameName / MergeSamples），
        // 没有"不合并"选项。这里固定同名合并，depth 列依然能还原合并后的调用树，
        // 足以看出 GC.Alloc 挂在哪个调用者下面。
        var viewMode = HierarchyFrameDataView.ViewModes.MergeSamplesWithTheSameName;

        for (var frame = firstFrame; frame <= lastFrame; frame++)
        {
            ExportThreadSamples(frame, threadWriter);
            using (var view = ProfilerDriver.GetHierarchyFrameDataView(
                frame, 0, viewMode, 0, false))
            {
                if (view == null)
                {
                    continue;
                }
                framesSeen++;
                var stack = new Stack<(int item, int depth)>();
                stack.Push((view.GetRootItemID(), 0));
                while (stack.Count > 0)
                {
                    var (item, depth) = stack.Pop();
                    var name = view.GetItemName(item);
                    if (string.IsNullOrEmpty(name))
                        readback.Visit(view, frame, item, depth, name, 0, 0);
                    else
                    {
                        var s = (double)view.GetItemColumnDataAsSingle(item, HierarchyFrameDataView.columnSelfTime);
                        var t = (double)view.GetItemColumnDataAsSingle(item, HierarchyFrameDataView.columnTotalTime);
                        var c = (double)view.GetItemColumnDataAsSingle(item, HierarchyFrameDataView.columnCalls);
                        var g = (double)view.GetItemColumnDataAsSingle(item, HierarchyFrameDataView.columnGcMemory);
                        readback.Visit(view, frame, item, depth, name, (int)c, t);
                        // 纯分配的方法可能耗时极低（如 GC.Alloc 自身），必须用 g>0 一起兜住，否则会漏掉真凶
                        if (s > 0.0 || t > 0.0 || g > 0.0)
                        {
                            double oldS;
                            selfMs.TryGetValue(name, out oldS);
                            selfMs[name] = oldS + s;
                            double oldT;
                            totalMs.TryGetValue(name, out oldT);
                            totalMs[name] = oldT + t;
                            int oldC;
                            calls.TryGetValue(name, out oldC);
                            calls[name] = oldC + (int)c;
                            int oldF;
                            frames.TryGetValue(name, out oldF);
                            frames[name] = oldF + 1;
                            double oldG;
                            gcBytes.TryGetValue(name, out oldG);
                            gcBytes[name] = oldG + g;
                            if (frameWriter != null)
                            {
                                frameWriter.WriteLine(frame + "\t" + depth + "\t" + name + "\t" + s.ToString("F2") + "\t" + t.ToString("F2") + "\t" + c + "\t" + ((long)g));
                            }
                        }
                    }
                    childList.Clear();
                    view.GetItemChildren(item, childList);
                    for (var i = childList.Count - 1; i >= 0; i--)
                    {
                        stack.Push((childList[i], depth + 1));
                    }
                }
            }
            readback.FinishFrame(frame);
            if (progress != null && (framesSeen % 20 == 0 || frame == lastFrame))
            {
                if (progress(framesSeen / (float)totalFrames, "导出中 " + framesSeen + "/" + totalFrames + " 帧"))
                {
                    if (frameWriter != null)
                    {
                        frameWriter.Dispose();
                    }
                    return false;
                }
            }
        }

        var names = new List<string>(selfMs.Keys);
        names.Sort((a, b) => totalMs[b].CompareTo(totalMs[a]));

        // 全量输出
        var sb = new StringBuilder();
        sb.AppendLine("name\tselfMs\ttotalMs\tcalls\tavgSelfMs\tframes\tgcKB");
        for (var i = 0; i < names.Count; i++)
        {
            AppendRow(sb, names[i], selfMs[names[i]], totalMs[names[i]], calls[names[i]], frames[names[i]], gcBytes[names[i]]);
        }
        File.WriteAllText(outPath, sb.ToString(), Encoding.UTF8);

        // 筛选摘要输出
        var ecoSb = new StringBuilder();
        ecoSb.AppendLine("name\tselfMs\ttotalMs\tcalls\tavgSelfMs\tframes\tgcKB");
        var ecoCount = 0;
        for (var i = 0; i < names.Count; i++)
        {
            var n = names[i];
            if (!MatchEco(n))
            {
                continue;
            }
            AppendRow(ecoSb, n, selfMs[n], totalMs[n], calls[n], frames[n], gcBytes[n]);
            ecoCount++;
        }
        File.WriteAllText(ecoPath, ecoSb.ToString(), Encoding.UTF8);
        File.WriteAllText(readbackPath, readback.Text.ToString(), Encoding.UTF8);

        if (frameWriter != null)
        {
            frameWriter.Flush();
            frameWriter.Dispose();
        }

        Debug.Log("[ProfilerExport] 已导出 " + names.Count + " 个方法 -> " + outPath + "（筛选摘要 " + ecoCount + " 条 -> " + ecoPath + "）" + (frameWriter != null ? "，逐帧明细 -> " + framesPath : "") + "，回读明细 -> " + readbackPath + "，共 " + framesSeen + " 帧");
        return true;
    }

    // 主线程专用。每个 readback 只归入一个来源，Skybox 的父级耗时包含回读，
    // 不能与 readbackCpuMs 相加。这里计的是 CPU 样本耗时，不是 GPU 命令执行时间。
    private sealed class ReadbackExport
    {
        private const string Readback = "Gfx.ReadbackImage";
        private const string Skybox = "RenderSettings.CalculateAmbientProbeFromSkybox";
        private const string Regular = "Enviro.Ambient.Regular";
        private const string Reflection = "Enviro.Ambient.Reflection";
        private const string Forced = "Enviro.Ambient.Forced";

        private struct Totals
        {
            public int ambientCalls, readbackCalls;
            public double ambientMs, readbackMs, maxSingleMs;
            public bool unknownMax;
        }

        public readonly StringBuilder Text = new StringBuilder(
            "frame\tscope\tsource\tevidence\tambientCalls\tambientInclusiveCpuMs\treadbackCalls\treadbackCpuMs\tmaxSingleReadbackCpuMs\n");

        private readonly Dictionary<(string scope, string source, string evidence), Totals> rows = new();
        private readonly List<string> path = new();
        private readonly List<int> indices = new();

        // 直接沿用原导出深度优先遍历取得的名字，不再扫描整帧的原始采样。
        public void Visit(HierarchyFrameDataView view, int frame, int item, int depth, string name, int calls, double ms)
        {
            if (depth == path.Count) path.Add(name);
            else path[depth] = name;
            if (name != Readback && name != Skybox) return;

            bool sky = name == Skybox;
            bool nested = false;
            string explicitSource = null;
            string legacy = null;
            for (int i = depth - 1; i >= 0; --i)
            {
                var parent = path[i];
                if (string.IsNullOrEmpty(parent)) continue;
                if (parent == name) nested = true;
                if (parent == Skybox) sky = true;
                if (parent == Regular || parent == Reflection || parent == Forced)
                    explicitSource ??= parent;
                else if (parent.Contains("EnviroManager.RenderGlobalReflectionProbeTimed("))
                    legacy ??= Reflection;
                else if (parent.Contains("EnviroManager.Update("))
                    legacy ??= Regular;
            }

            // 非天空盒的回读不因处于 EnviroManager.Update 就被误记为常规环境光更新。
            if (!sky) legacy = null;
            var key = (sky ? "Skybox" : "Other", explicitSource ?? legacy ?? "Unknown",
                explicitSource != null ? "marker" : legacy != null ? "legacy" : "unknown");
            rows.TryGetValue(key, out var totals);
            if (name == Skybox)
            {
                totals.ambientCalls += calls;
                if (!nested) totals.ambientMs += ms;
            }
            else
            {
                totals.readbackCalls += calls;
                if (!nested) totals.readbackMs += ms;
                if (calls == 1) totals.maxSingleMs = Math.Max(totals.maxSingleMs, ms);
                else if (calls > 1)
                {
                    // 合并项的总耗时不能当成单次峰值。只访问该项的原始样本，旧录制缺明细时留空。
                    indices.Clear();
                    view.GetItemRawFrameDataViewIndices(item, indices);
                    using var raw = ProfilerDriver.GetRawFrameDataView(frame, 0);
                    if (!raw.valid || indices.Count != calls) totals.unknownMax = true;
                    else foreach (int index in indices)
                        totals.maxSingleMs = Math.Max(totals.maxSingleMs, raw.GetSampleTimeMs(index));
                }
            }
            rows[key] = totals;
        }

        public void FinishFrame(int frame)
        {
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            foreach (var entry in rows)
            {
                var value = entry.Value;
                Text.Append(frame).Append('\t').Append(entry.Key.scope).Append('\t')
                    .Append(entry.Key.source).Append('\t').Append(entry.Key.evidence).Append('\t')
                    .Append(value.ambientCalls).Append('\t').Append(value.ambientMs.ToString("F6", culture)).Append('\t')
                    .Append(value.readbackCalls).Append('\t').Append(value.readbackMs.ToString("F6", culture)).Append('\t');
                if (value.readbackCalls > 0 && !value.unknownMax)
                    Text.Append(value.maxSingleMs.ToString("F6", culture));
                Text.AppendLine();
            }
            rows.Clear();
        }
    }


    private static void ExportThreadSamples(int frame, StreamWriter writer)
    {
        for (var threadIndex = 0; ; threadIndex++)
        {
            string threadName;
            using (var raw = ProfilerDriver.GetRawFrameDataView(frame, threadIndex))
            {
                if (!raw.valid)
                {
                    break;
                }
                threadName = raw.threadGroupName + "/" + raw.threadName;
            }

            using (var view = ProfilerDriver.GetHierarchyFrameDataView(frame, threadIndex,
                HierarchyFrameDataView.ViewModes.Default, 0, false))
            {
                if (view == null || !view.valid)
                {
                    continue;
                }
                // Export complete A* worker trees and a root summary for other threads.
                var isPathThread = threadName.IndexOf("path", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    threadName.IndexOf("astar", StringComparison.OrdinalIgnoreCase) >= 0;
                var stack = new Stack<(int item, int depth)>();
                var children = new List<int>();
                stack.Push((view.GetRootItemID(), 0));
                while (stack.Count > 0)
                {
                    var (item, depth) = stack.Pop();
                    var name = view.GetItemName(item);
                    var self = view.GetItemColumnDataAsSingle(item, HierarchyFrameDataView.columnSelfTime);
                    var total = view.GetItemColumnDataAsSingle(item, HierarchyFrameDataView.columnTotalTime);
                    var calls = view.GetItemColumnDataAsSingle(item, HierarchyFrameDataView.columnCalls);
                    var gc = view.GetItemColumnDataAsSingle(item, HierarchyFrameDataView.columnGcMemory);
                    writer.WriteLine(string.Join("\t", frame, threadIndex, threadName.Replace('\t', ' '), depth,
                        name.Replace('\t', ' '), self.ToString("F4", System.Globalization.CultureInfo.InvariantCulture),
                        total.ToString("F4", System.Globalization.CultureInfo.InvariantCulture), calls, (long)gc));
                    if (isPathThread)
                    {
                        children.Clear();
                        view.GetItemChildren(item, children);
                        for (var i = children.Count - 1; i >= 0; i--)
                        {
                            stack.Push((children[i], depth + 1));
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// 导出「GC.Alloc 分配调用栈」：把每帧所有 GC.Alloc 样本的调用栈解析出来，
    /// 按「调用栈签名」聚合，输出每个分配来源的 次数 / 字节数 / 涉及帧数。
    /// 前提：录制时打开了 Profiler.enableAllocationCallstacks。
    /// 输出 TSV：calls \t gcKB \t frames \t stack（stack 每行一级，用 " <- " 连接）
    /// </summary>
    public static bool ExportAllocCallstacks(int firstFrame, int lastFrame, string outPath, Func<float, string, bool> progress)
    {
        if (firstFrame < 0 || lastFrame < firstFrame)
        {
            Debug.LogError("[ProfilerExport] 没有可导出的帧");
            return false;
        }

        // 调用栈签名 -> 统计
        var stat = new Dictionary<string, int>();      // stack -> 分配次数
        var statBytes = new Dictionary<string, long>(); // stack -> 分配字节
        var statFrames = new Dictionary<string, HashSet<int>>(); // stack -> 出现的帧

        var totalFrames = lastFrame - firstFrame + 1;
        var seen = 0;
        var anyCallstack = false;

        for (var frame = firstFrame; frame <= lastFrame; frame++)
        {
            // 用 Default（原始层级），因为合并模式丢失单个 GC.Alloc 样本的调用栈
            using (var view = ProfilerDriver.GetHierarchyFrameDataView(
                frame, 0, HierarchyFrameDataView.ViewModes.Default, 0, false))
            {
                if (view == null) { continue; }
                seen++;
                CollectGcCallstacks(view, frame, stat, statBytes, statFrames, ref anyCallstack);
            }
            if (progress != null && (seen % 20 == 0 || frame == lastFrame))
            {
                if (progress(seen / (float)totalFrames, "解析调用栈 " + seen + "/" + totalFrames + " 帧"))
                {
                    return false;
                }
            }
        }

        if (!anyCallstack)
        {
            Debug.LogError("[ProfilerExport] 没有解析到任何分配调用栈。enableAllocationCallstacks(当前)=" + UnityEngine.Profiling.Profiler.enableAllocationCallstacks
                + "。请确认录制【开始前】勾选了「记录分配调用栈」开关（录制中再开会来不及），并重新录制。");
            return false;
        }

        // 按分配字节降序
        var keys = new List<string>(stat.Keys);
        keys.Sort((a, b) => statBytes[b].CompareTo(statBytes[a]));

        var sb = new StringBuilder();
        sb.AppendLine("calls\tgcKB\tframes\tstack");
        foreach (var k in keys)
        {
            var kb = statBytes[k] / 1024.0;
            sb.Append(stat[k]).Append('\t')
              .Append(kb.ToString("F1")).Append('\t')
              .Append(statFrames[k].Count).Append('\t')
              .Append(k.Replace("\n", " <- "))
              .AppendLine();
        }
        File.WriteAllText(outPath, sb.ToString(), Encoding.UTF8);
        Debug.Log("[ProfilerExport] 分配调用栈已导出 " + keys.Count + " 个来源 -> " + outPath);
        return true;
    }

    /// <summary>遍历层级树，找到所有 GC.Alloc 样本并解析其调用栈。</summary>
    private static void CollectGcCallstacks(
        HierarchyFrameDataView view,
        int frame,
        Dictionary<string, int> stat,
        Dictionary<string, long> statBytes,
        Dictionary<string, HashSet<int>> statFrames,
        ref bool anyCallstack)
    {
        var childList = new List<int>();
        var stack = new Stack<int>();
        stack.Push(view.GetRootItemID());
        while (stack.Count > 0)
        {
            var item = stack.Pop();
            var name = view.GetItemName(item);
            if (!string.IsNullOrEmpty(name) && name.IndexOf("GC.Alloc", StringComparison.Ordinal) >= 0)
            {
                var bytes = (long)view.GetItemColumnDataAsSingle(item, HierarchyFrameDataView.columnGcMemory);
                var calls = (int)view.GetItemColumnDataAsSingle(item, HierarchyFrameDataView.columnCalls);
                if (calls <= 0) { calls = 1; }

                // 正确 API：GetItemCallstack 拿指令指针 -> ResolveMethodInfo 转函数名。
                // ResolveItemCallstack 返回的是 0x 地址文本，必须逐个 ResolveMethodInfo 才有意义。
                var clean = ResolveCallstackNames(view, item);
                if (!string.IsNullOrEmpty(clean))
                {
                    anyCallstack = true;
                    int oldCalls;
                    stat.TryGetValue(clean, out oldCalls);
                    stat[clean] = oldCalls + calls;
                    long oldBytes;
                    statBytes.TryGetValue(clean, out oldBytes);
                    statBytes[clean] = oldBytes + bytes;
                    HashSet<int> fs;
                    if (!statFrames.TryGetValue(clean, out fs))
                    {
                        fs = new HashSet<int>();
                        statFrames[clean] = fs;
                    }
                    fs.Add(frame);
                }
            }
            childList.Clear();
            view.GetItemChildren(item, childList);
            for (var i = childList.Count - 1; i >= 0; i--)
            {
                stack.Push(childList[i]);
            }
        }
    }

    /// <summary>
    /// 用 GetItemCallstack 拿指令指针，逐个 ResolveMethodInfo 转成「方法名 (文件:行)」。
    /// 返回从栈顶到栈底用换行连接的字符串；失败返回 null。
    /// </summary>
    private static string ResolveCallstackNames(HierarchyFrameDataView view, int item)
    {
        var addrs = new List<ulong>();
        view.GetItemCallstack(item, addrs);
        if (addrs.Count == 0) { return null; }

        var kept = new List<string>();
        foreach (var addr in addrs)
        {
            var info = view.ResolveMethodInfo(addr);
            var mname = info.methodName;
            if (string.IsNullOrEmpty(mname)) { continue; }
            // 拼上文件名:行号，定位更精确
            if (!string.IsNullOrEmpty(info.sourceFileName))
            {
                mname += " (" + info.sourceFileName + ":" + info.sourceFileLine + ")";
            }
            kept.Add(mname);
            if (kept.Count >= 15) { break; } // 栈太深没意义，截前 15 层
        }
        return kept.Count > 0 ? string.Join("\n", kept.ToArray()) : null;
    }

    private static bool MatchEco(string name)
    {
        for (var i = 0; i < EcoKeywords.Length; i++)
        {
            if (name.IndexOf(EcoKeywords[i], StringComparison.Ordinal) >= 0)
            {
                return true;
            }
        }
        return false;
    }

    private static void AppendRow(StringBuilder sb, string name, double s, double t, int c, int f, double gc)
    {
        sb.Append(name).Append('\t')
          .Append(s.ToString("F2")).Append('\t')
          .Append(t.ToString("F2")).Append('\t')
          .Append(c).Append('\t')
          .Append(c > 0 ? (s / c).ToString("F4") : "0").Append('\t')
          .Append(f).Append('\t')
          .Append((gc / 1024.0).ToString("F1"))
          .AppendLine();
    }
}
}
