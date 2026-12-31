# 事件系统和计时器

两个模块都在 UnityToolkit.Runtime 中，使用 .NET 标准库与 Unity 自带接口。请从主线程注册、调用并释放。

## 订阅及计时示例

```csharp
using System;
using UnityEngine;
using UnityToolkit;

public sealed class ScoreExample : MonoBehaviour
{
    IDisposable subscription;
    UnityToolkit.Timer timer;
    int score;

    void OnEnable()
    {
        var events = EventMgrSystem.Instance;
        subscription = events.AddEventListener<int>("Score", n => Debug.Log(n), tag: this);
        timer = UnityToolkit.Timer.Register(1f, () => events.Send("Score", ++score),
            isLooped: true, usesRealTime: false, owner: this);
    }

    void OnDisable()
    {
        timer?.Cancel();
        subscription?.Dispose();
    }
}
```

### EventBus

- 可直接使用全局字符串入口 `EventMgrSystem.Instance`，也可为每个场景或模块创建 `new EventBus<自己的枚举>()`。进入播放模式时全局实例会重置。自建实例在所有者销毁时调用 `Dispose()`。
- 支持 0 至 4 个强类型参数。同一个键在同一时间只对应一种签名。发送类型不一致会抛出参数异常，无订阅时发送为空操作。
- 每次注册独立生效。注销单个订阅用返回值的 `Dispose()`，按委托注销同键的所有匹配项用 `RemoveEventListener(key, callback)`，按标签移除用 `ReleaseByTag(tag)`。使用 Unity 对象作为标签时，销毁后再次派发会跳过并清理，也可调用 `PruneDestroyed()` 主动清理。
- 同步按注册顺序调用。派发中注销立即生效，新订阅从下一次 Send 起生效，包括嵌套派发。监听抛错时停止本轮并将异常传给调用者。用 `Clear()` 清空监听后仍可继续使用总线。

### Timer

- 使用 `Timer.Register` 首次注册时会在播放模式创建一个跨场景宿主。场景独立计时可挂载 `TimerManager` 并调用实例的 `Register`。销毁管理器会取消它所管理的计时器。
- 默认使用 `Time.deltaTime`。设 `usesRealTime: true` 改用 `Time.unscaledDeltaTime`，不随 `timeScale` 暂停。若项目另有独立世界时钟，关闭 `AutoTick` 后每帧由宿主调用一次 `Tick(游戏秒数增量, 实际秒数增量)`。
- `onUpdate` 接收本周期已过秒数。支持 `Pause()`、`Resume()`、`Cancel()`、`GetTimeRemaining()`、`GetRatioComplete()`。未指定 owner 时由调用者管理。绑定对象销毁在下一次 Tick 清理，禁用时如需停止，请在 OnDisable 中主动取消。
- 循环长帧最多触发一次并保留剩余时间，零秒计时器在下一次正时间增量时触发。回调里注册的新计时器从下次 Tick 生效。取消立即生效。回调异常时取消该项，并交由管理器的 `OnError` 报告。

## 验证

在编辑器中调用 `UnityToolkit.Editor.EventTimerChecks.Run()`。覆盖派发中增删、嵌套通知、按标签移除、参数类型错误、异常恢复、缩放与非缩放时钟、暂停继续、循环余量、取消自己、批量取消及绑定对象销毁。
