using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UnityToolkit
{
    /// <summary>可挂在场景对象上，也可由 Timer.Register 首次使用时创建跨场景实例。</summary>
    public sealed class TimerManager : MonoBehaviour
    {
        private static TimerManager shared;
        private static bool quitting;
        private readonly List<Timer> timers = new List<Timer>();
        private bool ticking;
        private bool destroyed;

        [Tooltip("手动调用 Tick 时关闭自动更新，避免同帧重复计时。")]
        public bool AutoTick = true;
        public Action<Exception> OnError { get; set; } = Debug.LogException;

        public static TimerManager Instance
        {
            get
            {
                if (!Application.isPlaying || quitting)
                    throw new InvalidOperationException("The shared timer host is only available during play.");
                if (!shared)
                {
                    var host = new GameObject("UnityToolkit Timers");
                    DontDestroyOnLoad(host);
                    shared = host.AddComponent<TimerManager>();
                }
                return shared;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            if (shared) shared.CancelAllTimers();
            shared = null;
            quitting = false;
        }

        public Timer Register(float duration, Action onComplete, Action<float> onUpdate = null,
            bool isLooped = false, bool usesRealTime = false, Object owner = null)
        {
            if (destroyed || !this) throw new ObjectDisposedException(nameof(TimerManager));
            var timer = new Timer(duration, onComplete, onUpdate, isLooped, usesRealTime, owner);
            if (!timer.isDone) timers.Add(timer);
            return timer;
        }

        public Timer Register(float duration, Action onComplete, bool loop, bool usesRealTime = false,
            Object owner = null) => Register(duration, onComplete, null, loop, usesRealTime, owner);

        public void CancelAllTimers()
        {
            foreach (var timer in timers) timer.Cancel();
            if (!ticking) timers.Clear();
        }

        private void Update()
        {
            if (AutoTick) Tick(Time.deltaTime, Time.unscaledDeltaTime);
        }

        public void Tick(float scaledDelta, float unscaledDelta)
        {
            if (destroyed || !this) throw new ObjectDisposedException(nameof(TimerManager));
            if (ticking) throw new InvalidOperationException("Nested TimerManager.Tick is not supported.");
            CheckDelta(scaledDelta, nameof(scaledDelta));
            CheckDelta(unscaledDelta, nameof(unscaledDelta));
            ticking = true;
            try
            {
                // 固定本轮上界。回调中新注册的计时器下一轮运行，取消则即时生效。
                int count = timers.Count;
                for (int i = 0; i < count; i++)
                {
                    var timer = timers[i];
                    try { timer.Advance(timer.usesRealTime ? unscaledDelta : scaledDelta); }
                    catch (Exception error)
                    {
                        timer.Cancel();
                        OnError?.Invoke(error);
                    }
                }
            }
            finally
            {
                ticking = false;
                timers.RemoveAll(item => item.isDone);
            }
        }

        private static void CheckDelta(float value, string name)
        {
            if (value < 0 || float.IsNaN(value) || float.IsInfinity(value))
                throw new ArgumentOutOfRangeException(name);
        }

        private void OnApplicationQuit() => quitting = true;

        private void OnDestroy()
        {
            destroyed = true;
            CancelAllTimers();
            if (ReferenceEquals(shared, this)) shared = null;
        }
    }
}
