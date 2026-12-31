using System.Collections.Generic;
using UnityEngine;

namespace UnityToolkit
{
    public sealed class StaggerDispatcherComponent : MonoBehaviour
    {
        readonly List<IFrameQueue> queues=new();
        public bool Paused {get;set;}
        public T Register<T>(T queue) where T:class,IFrameQueue
        {
            if(queue!=null&&!queues.Contains(queue))queues.Add(queue);
            return queue;
        }
        public void Unregister(IFrameQueue queue)=>queues.Remove(queue);
        void LateUpdate()
        {
            if(Paused)return;
            for(int i=queues.Count-1;i>=0;i--)
                if(i<queues.Count)queues[i].Tick(Time.frameCount);
        }
        public void DrainAll(){foreach(var queue in queues.ToArray())queue.DrainAll();}
        void OnDestroy(){foreach(var queue in queues)queue.Dispose();queues.Clear();}
    }
}