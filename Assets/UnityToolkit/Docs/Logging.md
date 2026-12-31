# Loger 日志

`new Loger()` 默认只把主动提交的 Info 及以上消息发往 Unity 控制台，不主动监听 Unity、抓取调用栈或另写文件。项目应使用固定的标签，避免原始凭据、玩家身份、路径和个人数据进入正文。Unity 自身的 Editor.log、Player.log 设置仍由宿主控制。

## 最小接入

```csharp
using System;
using System.IO;
using UnityEngine;
using UnityToolkit;

public sealed class ExampleLogOwner : MonoBehaviour
{
    Loger log;

    void Awake()
    {
        log = new Loger(new LogOptions
        {
            MinimumLevel = UnityToolkit.LogLevel.Info,
            AllowedTags = new[] { "UI", "Scene" },
            DirectoryPath = Path.Combine(Application.persistentDataPath, "ToolkitLogs"),
            WriteToConsole = false,
            QueueCapacity = 512,
            RepeatInterval = TimeSpan.FromSeconds(2),
            MaxFileBytes = 2 * 1024 * 1024,
            MaxFiles = 4
        });
        log.Info("Scene", "Loaded");
    }

    void OnApplicationPause(bool paused)
    {
        if (paused) log?.Flush(500);
    }

    void OnDestroy() => log?.Dispose();
}
```

## 行为与限制

- 在主线程构造并释放实例。启用文件后自动监听 `Application.quitting`，结束时排空队列并关闭文件。不要在每帧创建实例或每条日志后等待刷新。编辑器工具也要在自身关闭或程序集重载前主动释放。
- `Log` 和 `Info` 同义。另有 `Warn`、`Error`、`Write(LogLevel.Debug, tag, message)`。标签区分大小写，未指定允许列表时接受全部。选项在构造时读取。
- 文件目录由单个实例独占。最新文件为 `toolkit.log`，旧文件为 `toolkit.1.log`、`toolkit.2.log` 等。文件总数含最新一份，滚动时会移除超过保留上限的旧日志。使用独立子目录。UTF-8 单条过长时截断，换行转为空格。时间为 UTC。
- 默认后台单线程顺序写入。队列满时丢弃新记录并增加 `Dropped`，不阻塞产生日志的线程等空位。WebGL 玩家或显式设置 `BackgroundWriter = false` 时同步写盘。启用文件前需确认目标平台提供可写目录。
- `RepeatInterval` 控制同级、同标签、同正文的重复输出。设为零关闭。最多记录 512 个不同的去重键，超过上限清空历史。检查 `Suppressed`、`Written`、`Pending`、`Dropped` 和 `LastFileError` 可观察状态。
- 写入返回值仅表示通过筛选和排队，后台失败通过 `LastFileError` 读取。调用 `Flush(timeoutMs)` 等待此前已接收的记录送交文件流，超时返回 false。退出排空会等待文件系统响应，避免使用慢速网络目录。强制终止进程可能来不及刷盘。
- 需要额外记录 Unity 消息时，显式指定 `DirectoryPath` 和 `CaptureUnity = true`。如有标签过滤，加入 `Unity` 标签。仅捕获正文，跳过该组件转发的控制台消息。可使用线程安全的 `Sanitize` 回调先筛选或脱敏正文；返回 null 或抛异常时丢弃该条。建议只允许明确安全的消息。
- 编辑器校验入口为 `UnityToolkit.Editor.LoggingChecks.Run(disposableRoot)`，它在传入路径下创建独立子目录验证筛选、限流、滚动、多线程提交、退出排空和 Unity 消息转发。

