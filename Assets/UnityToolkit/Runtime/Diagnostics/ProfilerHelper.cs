using System;
using UnityEngine.Profiling;

namespace UnityToolkit
{
    public static class ProfilerHelper
    {
        // 标记必须在同一线程、同一帧中闭合，不能跨 await 使用。
        public readonly struct Scope : IDisposable
        {
            public Scope(string name) { Profiler.BeginSample(name); }
            public void Dispose() { Profiler.EndSample(); }
        }
        public static Scope Sample(string name)=>new Scope(name);
        [System.Diagnostics.Conditional("ENABLE_PROFILER")]
        public static void BeginSample(string name)=>Profiler.BeginSample(name);
        [System.Diagnostics.Conditional("ENABLE_PROFILER")]
        public static void BeginActionSample(Delegate callback,string header="")
            =>Profiler.BeginSample(header+" "+(callback?.Method.Name??"(none)"));
        [System.Diagnostics.Conditional("ENABLE_PROFILER")]
        public static void EndSample()=>Profiler.EndSample();
    }

    public static class StopWatchHelper
    {
        public readonly struct Timing : IDisposable
        {
            readonly string key;
            public Timing(string name){key=name;PerfSampler.Begin(key);}
            public void Dispose()=>PerfSampler.End(key);
        }
        public static Timing Measure(string name)=>new Timing(name);
        public static void Start(string name)=>PerfSampler.Begin(name);
        public static void Stop(string name)=>PerfSampler.End(name);
        public static (int count,double totalMs,double maxMs) GetStats(string name)=>PerfSampler.Get(name);
        public static void ResetAll()=>PerfSampler.Clear();
    }
}
