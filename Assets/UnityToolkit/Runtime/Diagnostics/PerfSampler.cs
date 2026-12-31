using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace UnityToolkit
{
public static class PerfSampler
{
#if UNITY_EDITOR || DEVELOPMENT_BUILD || TOOLKIT_PROFILING
    struct Stat
    {
        public int count;       // 本帧调用次数
        public double totalMs;  // 本帧累计耗时
        public double maxMs;    // 本帧最大单次耗时
    }

    static readonly Dictionary<string, Stat> _stats = new Dictionary<string, Stat>(32);
    // 同一段代码可能嵌套/递归，用栈配对 Begin/End
    static readonly Dictionary<string, Stack<long>> _starts = new Dictionary<string, Stack<long>>(32);

    static int _lastFrame = -1;
    static float _reportTimer;
    static readonly StringBuilder _sb = new StringBuilder(1024);

    /// <summary>是否按间隔自动输出统计。默认关闭。</summary>
    public static bool AutoReport = false;

    /// <summary>自动上报间隔（秒）。0 表示每帧都报，容易刷屏，建议 >= 1。</summary>
    public static float ReportInterval = 2f;

    /// <summary>低于这个累计毫秒数的条目不上报，过滤噪音。</summary>
    public static float ReportMinTotalMs = 0.5f;

    public static void Begin(string key)
    {
        if (!_starts.TryGetValue(key, out var stack))
        {
            stack = new Stack<long>(4);
            _starts[key] = stack;
        }
        stack.Push(System.Diagnostics.Stopwatch.GetTimestamp());
    }

    public static void End(string key)
    {
        if (!_starts.TryGetValue(key, out var stack) || stack.Count == 0)
            return;

        long start = stack.Pop();
        double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0
                    / System.Diagnostics.Stopwatch.Frequency;

        if (!_stats.TryGetValue(key, out var stat))
            stat = default;

        stat.count++;
        stat.totalMs += ms;
        if (ms > stat.maxMs)
            stat.maxMs = ms;

        _stats[key] = stat;
    }

    /// <summary>在主线程调用，按配置的间隔报告统计。</summary>
    public static void Tick(float unscaledDt)
    {
        int frame = Time.frameCount;
        if (frame != _lastFrame)
        {
            _lastFrame = frame;
            if (AutoReport)
            {
                _reportTimer += unscaledDt;
                if (_reportTimer >= ReportInterval)
                {
                    _reportTimer = 0f;
                    Report();
                }
            }
            // 注意：数据在 Report 时才清，否则报出来是空表
        }
    }

    /// <summary>把当前累计的数据打一行到 Console，并清空。</summary>
    public static void Report()
    {
        if (_stats.Count == 0)
            return;

        List<KeyValuePair<string, Stat>> list = new List<KeyValuePair<string, Stat>>(_stats);
        list.Sort((a, b) => b.Value.totalMs.CompareTo(a.Value.totalMs)); // 按累计耗时降序

        _sb.Clear();
        _sb.Append("[PerfSampler] 累计耗时排行（本区间）\n");
        for (int i = 0; i < list.Count; i++)
        {
            var kv = list[i];
            if (kv.Value.totalMs < ReportMinTotalMs)
                break; // 已按降序排，后面的更小

            _sb.Append($"  {kv.Key,-34} 次数={kv.Value.count,6}  累计={kv.Value.totalMs,8:F2}ms  最大={kv.Value.maxMs,6:F2}ms\n");
        }
        Debug.Log(_sb.ToString());

        Clear();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    public static void Clear()
    {
        _stats.Clear();
        _starts.Clear();
        _lastFrame=-1; _reportTimer=0;
    }

    /// <summary>取某个 key 当前统计区间的统计数据（count, totalMs, maxMs）。</summary>
    public static (int count, double totalMs, double maxMs) Get(string key)
    {
        if (_stats.TryGetValue(key, out var s))
            return (s.count, s.totalMs, s.maxMs);
        return (0, 0, 0);
    }
#else
    public static bool AutoReport = false;
    public static float ReportInterval = 2f;
    public static float ReportMinTotalMs = 0.5f;

    public static void Begin(string key) { }
    public static void End(string key) { }
    public static void Tick(float unscaledDt) { }
    public static void Report() { }
    public static void Clear() { }
    public static (int count, double totalMs, double maxMs) Get(string key) => (0, 0, 0);
#endif
}
}
