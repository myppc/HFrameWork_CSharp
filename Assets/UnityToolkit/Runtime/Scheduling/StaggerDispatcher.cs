using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Profiling;

namespace UnityToolkit
{
    public interface IStaggerTask { void Execute(); }
    public interface IStaggerSequenceTask : IStaggerTask
    {
        bool ExecuteStep(bool first);
        bool FinishPendingSteps();
    }
    public interface IStaggerPipelineTask
    {
        int StageCount { get; }
        void Execute(int stage);
    }
    public enum StaggerDrainPolicy { DrainAll, Cancel }
    public interface IFrameQueue : IDisposable
    {
        int PendingCount { get; }
        void Tick(int frame);
        void DrainAll();
    }

    /// <summary>主线程 FIFO，显式 Tick，或交给 StaggerDispatcherComponent 托管。</summary>
    public sealed class StaggerDispatcher : IFrameQueue
    {
        readonly Queue<IStaggerTask> queue = new();
        readonly string sample;
        readonly int limit, stride, phase, saveLimit;
        readonly float milliseconds;
        readonly StaggerDrainPolicy policy;
        IStaggerSequenceTask active;
        bool stopped, processing;
        int lastFrame=int.MinValue;
        public int PendingCount => queue.Count+(active==null?0:1);
        public Func<bool> CanRun { get; set; }
        public Func<bool> WaitingForSnapshot { get; set; }
        public Action<Exception> OnError { get; set; } = Debug.LogException;

        public StaggerDispatcher(int batchLimit=100,string name="Queue",
            StaggerDrainPolicy drainPolicy=StaggerDrainPolicy.DrainAll,float timeBudgetMs=0,
            int frameStride=1,int frameOffset=0,int autoSaveBatchLimit=0)
        {
            limit=Math.Max(1,batchLimit);
            stride=Math.Max(1,frameStride);
            phase=frameOffset;
            policy=drainPolicy;
            milliseconds=timeBudgetMs;
            sample="Stagger."+name;
            saveLimit=autoSaveBatchLimit;
        }

        public void Enqueue(IStaggerTask task)
        {
            if(stopped)throw new ObjectDisposedException(sample);
            if(task!=null)queue.Enqueue(task);
        }
        public void Enqueue(Action action)=>Enqueue(new Callback(action));
        sealed class Callback:IStaggerTask
        {
            readonly Action action;
            public Callback(Action a)=>action=a??throw new ArgumentNullException(nameof(a));
            public void Execute()=>action();
        }

        public void Tick(int frame)
        {
            if(stopped||processing||PendingCount==0||lastFrame==frame||((long)frame+phase)%stride!=0||CanRun?.Invoke()==false)return;
            lastFrame=frame;
            var max=saveLimit>0&&WaitingForSnapshot?.Invoke()==true?saveLimit:limit;
            double end=Time.realtimeSinceStartupAsDouble+milliseconds*.001;
            processing=true;
            Profiler.BeginSample(sample);
            try
            {
                for(int count=0;count<max&&PendingCount>0&&!stopped;count++)
                {
                    if(count>0&&milliseconds>0&&Time.realtimeSinceStartupAsDouble>=end)break;
                    bool first=active==null;
                    var task=first?queue.Dequeue():active;
                    try
                    {
                        if(task is IStaggerSequenceTask sequence)
                        {
                            active=sequence;
                            if(sequence.ExecuteStep(first)||stopped)active=null;
                            else break;
                        }
                        else task.Execute();
                    }
                    catch(Exception ex){active=null;OnError?.Invoke(ex);}
                }
            }
            finally{Profiler.EndSample();processing=false;}
        }

        public bool FinishActiveSequence()
        {
            if(processing)return false;
            if(active==null)return true;
            processing=true;
            try
            {
                if(!active.FinishPendingSteps())return false;
                active=null;
                return true;
            }
            finally{processing=false;}
        }

        public void DrainAll()
        {
            if(processing)throw new InvalidOperationException("任务执行中不能递归排空队列");
            if(policy==StaggerDrainPolicy.Cancel){Clear();return;}
            if(!FinishActiveSequence())throw new InvalidOperationException("分步任务尚未收尾");
            processing=true;
            try
            {
                int count=queue.Count;
                while(count-->0&&queue.Count!=0)queue.Dequeue().Execute();
                if(queue.Count>0)throw new InvalidOperationException("收尾时产生了新任务，请停止生产者并重试");
            }
            finally{processing=false;}
        }
        public void Clear(){queue.Clear();active=null;}
        public void Dispose(){stopped=true;Clear();}
    }

    /// <summary>各阶段分别限量，任务按顺序流转。默认可在同帧进入下一阶段。</summary>
    public sealed class StaggerPipeline : IFrameQueue
    {
        readonly int[] limits;
        readonly StaggerDrainPolicy[] policies;
        readonly Queue<IStaggerPipelineTask>[] queues;
        readonly string[] names;
        int lastFrame=int.MinValue;
        bool disposed, processing;
        public bool SeparateFrames {get;set;}
        public Func<bool> CanRun {get;set;}
        public Action<Exception> OnError {get;set;}=Debug.LogException;
        public int PendingCount
        {
            get {int n=0;foreach(var q in queues)n+=q.Count;return n;}
        }

        public StaggerPipeline(string name,int[] batchLimits,StaggerDrainPolicy[] drainPolicies)
        {
            if(batchLimits==null||batchLimits.Length==0||drainPolicies?.Length!=batchLimits.Length)
                throw new ArgumentException("流水线阶段与收尾策略数量不一致");
            limits=(int[])batchLimits.Clone();
            policies=(StaggerDrainPolicy[])drainPolicies.Clone();
            queues=new Queue<IStaggerPipelineTask>[limits.Length];names=new string[limits.Length];
            for(int i=0;i<limits.Length;i++)
            {
                queues[i]=new Queue<IStaggerPipelineTask>();
                limits[i]=Math.Max(1,limits[i]);
                names[i]=$"Stagger.{name}.S{i}";
            }
        }

        public void Enqueue(IStaggerPipelineTask task)
        {
            if(disposed)throw new ObjectDisposedException(nameof(StaggerPipeline));
            if(task==null||task.StageCount!=limits.Length)throw new ArgumentException("任务阶段数与流水线不一致");
            queues[0].Enqueue(task);
        }

        public void Tick(int frame)
        {
            if(processing||disposed||lastFrame==frame||PendingCount==0||CanRun?.Invoke()==false)return;
            lastFrame=frame;
            Process(false);
        }
        void Process(bool drain)
        {
            if(processing)throw new InvalidOperationException("流水线不支持重入");
            processing=true;
            try
            {
                for(int i=0;i<queues.Length&&!disposed;i++)
                {
                    int s=!drain&&SeparateFrames?queues.Length-1-i:i;
                    var queue=queues[s];
                    if(drain&&policies[s]==StaggerDrainPolicy.Cancel){queue.Clear();continue;}
                    int n=drain?queue.Count:Math.Min(limits[s],queue.Count);
                    while(n-->0&&queue.Count>0)
                    {
                        var task=queue.Dequeue();
                        Profiler.BeginSample(names[s]);
                        try
                        {
                            task.Execute(s);
                            if(!disposed&&s+1<queues.Length)queues[s+1].Enqueue(task);
                        }
                        catch(Exception e){if(drain)throw;OnError?.Invoke(e);}
                        finally{Profiler.EndSample();}
                    }
                }
            }
            finally{processing=false;}
        }
        public void DrainAll()
        {
            Process(true);
            if(PendingCount>0)throw new InvalidOperationException("流水线收尾时仍有任务入队");
        }
        public void Dispose(){disposed=true;foreach(var q in queues)q.Clear();}
    }
}