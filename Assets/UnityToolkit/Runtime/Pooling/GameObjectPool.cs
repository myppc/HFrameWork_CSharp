using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UnityToolkit
{
    /// <summary>Single-template pool. Create, use and dispose on the Unity main thread.</summary>
    public sealed class GameObjectPool : IDisposable
    {
        readonly GameObject template;
        readonly Transform defaultParent;
        readonly int capacity;
        readonly List<GameObject> idle = new List<GameObject>();
        readonly HashSet<GameObject> rented = new HashSet<GameObject>();
        readonly GameObject storage;
        bool disposed;

        public GameObjectPool(GameObject template, Transform parent = null, int maxRetained = 64)
        {
            if (!template) throw new ArgumentNullException(nameof(template));
            if (maxRetained < 0) throw new ArgumentOutOfRangeException(nameof(maxRetained));
            this.template = template;
            defaultParent = parent;
            capacity = maxRetained;
            storage = new GameObject(template.name + " (pool)");
            // Instantiate under an inactive parent so prewarming never sends OnEnable.
            storage.SetActive(false);
            storage.transform.SetParent(parent, false);
        }

        public int AvailableCount { get { idle.RemoveAll(IsGone); return idle.Count; } }
        public int LeasedCount { get { rented.RemoveWhere(IsGone); return rented.Count; } }
        public bool IsDisposed => disposed || !storage;
        public bool IsLeased(GameObject item) => item && rented.Contains(item);
        public bool Owns(GameObject item) => item && (rented.Contains(item) || idle.Contains(item));
        static bool IsGone(GameObject item) => !item;

        void RequireLive()
        {
            if (IsDisposed) throw new ObjectDisposedException(nameof(GameObjectPool));
            if (!template) throw new InvalidOperationException("Pool template was destroyed.");
        }

        GameObject Create()
        {
            var instance = Object.Instantiate(template, storage.transform, false);
            instance.SetActive(false);
            return instance;
        }

        /// <summary>Ensure at least count inactive objects, capped at maxRetained.</summary>
        public void Prewarm(int count)
        {
            RequireLive();
            if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
            int missing = Math.Min(count, capacity) - AvailableCount;
            for (int i = 0; i < missing; i++) idle.Add(Create());
        }

        /// <summary>Start as a coroutine. Cancellation keeps already prepared objects available.</summary>
        public IEnumerator PrewarmFrames(int count, int perFrame = 4, CancellationToken cancellation = default)
        {
            if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
            if (perFrame < 1) throw new ArgumentOutOfRangeException(nameof(perFrame));
            int target = Math.Min(count, capacity);
            // A concurrent consumer cannot turn this one-shot warmup into an endless producer.
            int remaining = target - AvailableCount;
            while (remaining > 0 && !IsDisposed && !cancellation.IsCancellationRequested)
            {
                int batch = Math.Min(perFrame, Math.Min(remaining, target - AvailableCount));
                if (batch <= 0) yield break;
                RequireLive();
                for (int i = 0; i < batch; ++i) idle.Add(Create());
                remaining -= batch;
                if (remaining == 0 || idle.Count >= target) yield break;
                yield return null;
            }
        }

        public GameObject Rent(Transform parent = null, bool activate = true)
        {
            RequireLive();
            GameObject item = null;
            while (!item && idle.Count > 0)
            {
                int last = idle.Count - 1;
                item = idle[last];
                idle.RemoveAt(last);
            }
            if (!item) item = Create();
            rented.Add(item);
            var t = item.transform;
            t.SetParent(parent ? parent : defaultParent, false);
            t.localScale = template.transform.localScale;
            t.localRotation = template.transform.localRotation;
            t.localPosition = template.transform.localPosition;
            item.SetActive(activate);
            return item;
        }

        /// <summary>Foreign, destroyed or already returned objects are rejected.</summary>
        public bool Return(GameObject item)
        {
            if (disposed || ReferenceEquals(item, null) || !rented.Remove(item) || !item) return false;
            item.SetActive(false);
            if (!item) return true;
            if (IsDisposed || (idle.Count >= capacity && AvailableCount >= capacity))
                DestroyObject(item);
            else
            {
                item.transform.SetParent(storage.transform, false);
                idle.Add(item);
            }
            return true;
        }

        /// <summary>Returns the leases active at the time of the call.</summary>
        public void ReturnAll()
        {
            if (rented.Count == 0) return;
            var leases = new GameObject[rented.Count];
            rented.CopyTo(leases);
            foreach (var item in leases) Return(item);
        }

        /// <summary>Destroy only the retained objects, keeping current leases alive.</summary>
        public void Clear()
        {
            foreach (var item in idle) DestroyObject(item);
            idle.Clear();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            foreach (var item in rented) DestroyObject(item);
            rented.Clear();
            Clear();
            DestroyObject(storage);
        }

        static void DestroyObject(GameObject item)
        {
            if (!item) return;
            if (Application.isPlaying) Object.Destroy(item);
            else Object.DestroyImmediate(item);
        }
    }
}
