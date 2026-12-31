using System;
using Object = UnityEngine.Object;

namespace UnityToolkit
{
    /// <summary>主线程计时句柄，支持暂停、继续、取消和销毁绑定。</summary>
    public sealed class Timer : IDisposable
    {
        private Action complete;
        private Action<float> update;
        private Object owner;
        private double elapsed;

        public float duration { get; }
        public bool isLooped { get; }
        public bool usesRealTime { get; }
        public bool isPaused { get; private set; }
        public bool isCancelled { get; private set; }
        public bool isCompleted { get; private set; }
        public bool isDone => isCompleted || isCancelled;

        internal Timer(float seconds, Action onComplete, Action<float> onUpdate, bool loop, bool realTime, Object target)
        {
            Validate(seconds, onComplete);
            duration = seconds;
            isLooped = loop;
            usesRealTime = realTime;
            complete = onComplete;
            update = onUpdate;
            owner = target;
            CheckOwner();
        }

        private static void Validate(float seconds, Action callback)
        {
            if (seconds < 0 || float.IsInfinity(seconds) || float.IsNaN(seconds))
                throw new ArgumentOutOfRangeException(nameof(seconds));
            if (callback == null) throw new ArgumentNullException(nameof(callback));
        }

        public static Timer Register(float duration, Action onComplete, Action<float> onUpdate = null,
            bool isLooped = false, bool usesRealTime = false, Object owner = null)
        {
            Validate(duration, onComplete);
            return TimerManager.Instance.Register(duration, onComplete, onUpdate, isLooped, usesRealTime, owner);
        }

        public static Timer Register(float duration, Action onComplete, bool loop, bool usesRealTime = false,
            Object owner = null) => Register(duration, onComplete, null, loop, usesRealTime, owner);

        public static void Cancel(Timer timer) => timer?.Cancel();
        public static void Pause(Timer timer) => timer?.Pause();
        public static void Resume(Timer timer) => timer?.Resume();

        public void Pause() { if (!isDone) isPaused = true; }
        public void Resume() { if (!isDone) isPaused = false; }
        public void Dispose() => Cancel();

        public void Cancel()
        {
            if (isDone) return;
            isCancelled = true;
            Release();
        }

        private void Release()
        {
            isPaused = false;
            complete = null;
            update = null;
            owner = null;
        }

        public float GetTimeElapsed() => (float)Math.Min(duration, elapsed);
        public float GetTimeRemaining() => duration - GetTimeElapsed();
        public float GetRatioComplete() => duration > 0f ? GetTimeElapsed() / duration : (isCompleted ? 1f : 0f);
        public float GetRatioRemaining() => 1f - GetRatioComplete();

        private void CheckOwner()
        {
            if (!ReferenceEquals(owner, null) && !owner) Cancel();
        }

        internal void Advance(float delta)
        {
            CheckOwner();
            if (isDone || isPaused || delta <= 0f) return;
            elapsed += delta;
            update?.Invoke(GetTimeElapsed());
            CheckOwner();
            if (isDone || isPaused || elapsed < duration) return;

            var callback = complete;
            if (isLooped)
            {
                // 长帧最多触发一次，跳过已错过的周期，保留不足一个周期的余量。
                elapsed = duration > 0f ? elapsed % duration : 0;
            }
            else
            {
                isCompleted = true;
                Release();
            }
            callback();
            CheckOwner();
        }
    }
}
