using System;
using System.Collections.Generic;
using UnityEngine;

namespace UnityToolkit
{
    /// <summary>主线程同步派发。每个键只允许一种有效的 Action 签名。</summary>
    public sealed class EventBus<TKey> : IDisposable
    {
        private sealed class Channel
        {
            internal Type Signature;
            internal int Depth;
            internal readonly List<Subscription> Items = new List<Subscription>();
        }

        private sealed class Subscription : IDisposable
        {
            internal EventBus<TKey> Bus;
            internal TKey Key;
            internal Delegate Callback;
            internal object Tag;
            internal bool Expired => Tag is UnityEngine.Object target && !target;

            internal void Disconnect()
            {
                Bus = null;
                Key = default;
                Tag = null;
                Callback = null;
            }

            public void Dispose()
            {
                if (Bus == null) return;
                var bus = Bus;
                var key = Key;
                Disconnect();
                if (bus.channels.TryGetValue(key, out var channel)) bus.Compact(key, channel);
            }
        }

        private readonly Dictionary<TKey, Channel> channels = new Dictionary<TKey, Channel>();
        private bool disposed;

        private void CheckOpen()
        {
            if (disposed) throw new ObjectDisposedException(nameof(EventBus<TKey>));
        }

        private static void CheckSignature<TAction>(TKey key, Channel c)
        {
            if (c.Signature != typeof(TAction))
                throw new ArgumentException($"Event '{key}' expects {c.Signature}, got {typeof(TAction)}.");
        }

        private IDisposable Subscribe<TAction>(TKey key, TAction action, object tag) where TAction : Delegate
        {
            CheckOpen();
            if (action == null) throw new ArgumentNullException(nameof(action));
            if (tag is UnityEngine.Object target && !target)
                throw new ArgumentException("Subscription target was destroyed.", nameof(tag));
            if (!channels.TryGetValue(key, out var c))
            {
                c = new Channel { Signature = typeof(TAction) };
                channels.Add(key, c);
            }
            CheckSignature<TAction>(key, c);
            var item = new Subscription { Bus = this, Key = key, Callback = action, Tag = tag };
            c.Items.Add(item);
            return item;
        }

        private void Unsubscribe(TKey key, Delegate action)
        {
            if (action == null || !channels.TryGetValue(key, out var c)) return;
            foreach (var item in c.Items)
                if (item.Callback == action) item.Disconnect();
            Compact(key, c);
        }

        // 仅最外层派发结束后压缩列表。回调中注销立即生效，新增不会混入当前轮。
        private void Compact(TKey key, Channel c)
        {
            if (c.Depth != 0) return;
            c.Items.RemoveAll(s => s.Callback == null);
            if (c.Items.Count == 0 && channels.TryGetValue(key, out var current) && current == c)
                channels.Remove(key);
        }

        private void Dispatch<TAction, TData>(TKey key, TData args, Action<TAction,TData> call)
            where TAction : Delegate
        {
            CheckOpen();
            if (!channels.TryGetValue(key, out var c)) return;
            CheckSignature<TAction>(key, c);
            int count = c.Items.Count;
            c.Depth++;
            try
            {
                for (int i = 0; i < count; i++)
                {
                    var item = c.Items[i];
                    if (item.Expired) item.Disconnect();
                    if (item.Callback != null) call((TAction)item.Callback, args);
                }
            }
            finally
            {
                c.Depth--;
                Compact(key, c);
            }
        }

        public int ReleaseByTag(object tag)
        {
            if (tag == null) throw new ArgumentNullException(nameof(tag));
            return RemoveWhere(s => Equals(s.Tag, tag));
        }

        public int PruneDestroyed() => RemoveWhere(s => s.Expired);

        private int RemoveWhere(Predicate<Subscription> matches)
        {
            int count = 0;
            List<TKey> empty = null;
            foreach (var pair in channels)
            {
                var c = pair.Value;
                foreach (var item in c.Items)
                {
                    if (item.Callback == null || !matches(item)) continue;
                    item.Disconnect();
                    count++;
                }
                if (c.Depth != 0) continue;
                c.Items.RemoveAll(s => s.Callback == null);
                if (c.Items.Count == 0) (empty ??= new List<TKey>()).Add(pair.Key);
            }
            if (empty != null) foreach (var key in empty) channels.Remove(key);
            return count;
        }

        public void Clear()
        {
            foreach (var c in channels.Values)
                foreach (var item in c.Items) item.Disconnect();
            channels.Clear();
        }

        public void Dispose()
        {
            disposed = true;
            Clear();
        }

        public IDisposable AddEventListener(TKey key, Action action, object tag = null) => Subscribe(key, action, tag);
        public IDisposable AddEventListener<T>(TKey key, Action<T> action, object tag = null) => Subscribe(key, action, tag);
        public IDisposable AddEventListener<T,U>(TKey key, Action<T,U> action, object tag = null) => Subscribe(key, action, tag);
        public IDisposable AddEventListener<T,U,V>(TKey key, Action<T,U,V> action, object tag = null) => Subscribe(key, action, tag);
        public IDisposable AddEventListener<T,U,V,W>(TKey key, Action<T,U,V,W> action, object tag = null) => Subscribe(key, action, tag);

        public void RemoveEventListener(TKey key, Action action) => Unsubscribe(key, action);
        public void RemoveEventListener<T>(TKey key, Action<T> action) => Unsubscribe(key, action);
        public void RemoveEventListener<T,U>(TKey key, Action<T,U> action) => Unsubscribe(key, action);
        public void RemoveEventListener<T,U,V>(TKey key, Action<T,U,V> action) => Unsubscribe(key, action);
        public void RemoveEventListener<T,U,V,W>(TKey key, Action<T,U,V,W> action) => Unsubscribe(key, action);

        public void Send(TKey key) => Dispatch<Action,byte>(key, 0, (fn, _) => fn());
        public void Send<T>(TKey key, T a) => Dispatch<Action<T>,T>(key, a, (fn, x) => fn(x));
        public void Send<T,U>(TKey key, T a, U b) =>
            Dispatch<Action<T,U>,(T,U)>(key, (a,b), (fn, x) => fn(x.Item1,x.Item2));
        public void Send<T,U,V>(TKey key, T a, U b, V c) =>
            Dispatch<Action<T,U,V>,(T,U,V)>(key, (a,b,c), (fn, x) => fn(x.Item1,x.Item2,x.Item3));
        public void Send<T,U,V,W>(TKey key, T a, U b, V c, W d) =>
            Dispatch<Action<T,U,V,W>,(T,U,V,W)>(key, (a,b,c,d), (fn, x) => fn(x.Item1,x.Item2,x.Item3,x.Item4));
    }

    /// <summary>可选的字符串事件总线。关闭域重载时，进入播放模式仍清除上一局的监听。</summary>
    public static class EventMgrSystem
    {
        public static EventBus<string> Instance { get; private set; } = new EventBus<string>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            Instance.Dispose();
            Instance = new EventBus<string>();
        }
    }
}
