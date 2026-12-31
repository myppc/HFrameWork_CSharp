using System;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UnityToolkit.Editor
{
    public static class EventTimerChecks
    {
        private static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException("Events / Timer: " + message);
        }

        public static void Run()
        {
            var host = new GameObject("Timer checks") { hideFlags = HideFlags.HideAndDontSave };
            var owner = new GameObject("Owner checks") { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                CheckEvents();
                var manager = host.AddComponent<TimerManager>();
                manager.AutoTick = false;
                CheckTimers(manager);
                using var bus = new EventBus<string>();
                int invoked = 0;
                bus.AddEventListener("dead", () => invoked++, owner);
                var bound = manager.Register(1f, () => invoked++, owner: owner);
                bound.Pause();
                Object.DestroyImmediate(owner);
                manager.Tick(0f, 0f);
                bus.Send("dead");
                Require(invoked == 0 && bound.isCancelled && bus.PruneDestroyed() == 0, "destroyed owner");
                Require(manager.Register(1, () => invoked++, owner: owner).isCancelled, "already destroyed");
            }
            finally
            {
                if (owner) Object.DestroyImmediate(owner);
                if (host) Object.DestroyImmediate(host);
            }
            Debug.Log("UnityToolkit: EventTimerChecks PASS");
        }

        private static void CheckEvents()
        {
            using var bus = new EventBus<int>();
            var tag = new object();
            IDisposable second = null;
            int count = 0;
            bus.AddEventListener<int>(1, n =>
            {
                count += n;
                second.Dispose();
                bus.AddEventListener<int>(1, x => count += x * 10, tag);
            }, tag);
            second = bus.AddEventListener<int>(1, n => count += 1000, tag);
            bus.Send(1, 2);
            Require(count == 2, "deferred add and immediate remove");
            bus.Send(1, 1);
            Require(count == 13 && bus.ReleaseByTag(tag) == 3, "tag cleanup");
            bus.Send(1, 1);
            Require(count == 13, "stale listener");

            Action<int, string> pair = (i, s) => count += i + s.Length;
            bus.AddEventListener(2, pair);
            bus.Send(2, 5, "abc");
            bool mismatch = false;
            try { bus.Send(2, 1); }
            catch (ArgumentException) { mismatch = true; }
            bus.RemoveEventListener(2, pair);
            bus.Send(2, 1, "");
            Require(mismatch && count == 21, "typed dispatch");

            string order = "";
            bus.AddEventListener<int>(3, i => { order += i; if (i == 1) bus.Send(3, 2); });
            bus.AddEventListener<int>(3, i => order += (i + 2));
            bus.Send(3, 1);
            Require(order == "1243", "nested dispatch");

            bus.AddEventListener(4, () => { bus.Clear(); bus.AddEventListener(4, () => count++); });
            bus.AddEventListener(4, () => count += 1000);
            bus.Send(4);
            bus.Send(4);
            Require(count == 22, "clear and re-register");

            var failed = bus.AddEventListener(5, () => throw new FormatException());
            bool caught = false;
            try { bus.Send(5); }
            catch (FormatException) { caught = true; }
            failed.Dispose();
            bus.AddEventListener<int,int,int,int>(5, (a,b,c,d) => count += a+b+c+d);
            bus.Send(5, 1, 2, 3, 4);
            Require(caught && count == 32, "exception recovery");
        }

        private static void CheckTimers(TimerManager manager)
        {
            int scaled = 0, real = 0, errors = 0;
            manager.OnError = e => errors++;
            var once = manager.Register(1, () => scaled++);
            var repeating = manager.Register(1, () => real++, isLooped: true, usesRealTime: true);
            manager.Tick(0, 1.25f);
            Require(real == 1 && scaled == 0 && repeating.GetTimeRemaining() == .75f, "clock selection");
            repeating.Pause();
            manager.Tick(.25f, 5);
            Require(real == 1 && once.GetRatioComplete() == .25f, "pause");
            repeating.Resume();
            manager.Tick(.75f, 3.75f);
            Require(real == 2 && once.isCompleted && scaled == 1, "one-shot and long frame");
            repeating.Cancel();
            manager.Tick(2, 2);
            Require(real == 2 && scaled == 1 && repeating.isCancelled, "cancel");

            Timer victim = null;
            manager.Register(0, () =>
            {
                victim.Cancel();
                manager.Register(0, () => scaled++);
            });
            victim = manager.Register(0, () => scaled += 1000);
            manager.Tick(1, 1);
            Require(scaled == 1, "in-callback registration and cancellation");
            manager.Tick(1, 1);
            Require(scaled == 2, "deferred timer");

            Timer self = null;
            self = manager.Register(1, () => scaled++, _ => self.Cancel());
            manager.Register(0, () => throw new FormatException(), true);
            manager.Register(0, () => scaled++);
            manager.Tick(1, 1);
            manager.Tick(1, 1);
            Require(errors == 1 && scaled == 3 && self.isCancelled, "callback exception and self-cancel");
            manager.Register(0, manager.CancelAllTimers);
            manager.Register(0, () => scaled++);
            manager.Tick(1, 1);
            Require(scaled == 3, "cancel all during tick");
        }
    }
}
