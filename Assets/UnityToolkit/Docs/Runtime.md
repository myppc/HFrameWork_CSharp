# 运行时接入

以下片段使用 `using UnityToolkit;`。示例中的窗口定义、加载记录和演示数据可单独替换。

## 1  窗口

在常驻对象上添加 UIMgr，调用一次 Initialize。提供 Canvas、GraphicRaycaster 和唯一 EventSystem。使用 UnityToolkit 下的 UI Config 资产列出窗口键、控制器完整类名与 prefab 或资源路径，逻辑键不要求与预制体同名。通过菜单检查 UI 与资源配置。也可以由宿主代码显式注册类型，避免发布版反射裁剪。

```csharp
var ui = host.AddComponent<UIMgr>();
ui.Initialize(canvas, config, loader);
ui.PauseChanged += pause => clock.SetPaused(pause);
var view = ui.OpenUI("Demo.Dialog", "Hello");
object result = await view.AwaitCloseWithResult();
```

控制器继承 BaseUI。在 OnCreate 获取引用；在 OnDisplay 绑定本次参数；OnShow / OnHide 处理显示；OnActive / OnDeActive 处理焦点；OnDestroy 释放订阅和资源。需要每帧刷新的界面实现 IUIUpdate。关闭时 SetCloseResult 后调用 CloseUIForms。一次打开只创建一个等待任务，缓存窗口关闭同样结束等待。使用 UIMgr.ReleasePreloadedUI 释放已关闭的预热实例。

- 按 layer 和本次打开的先后排序。relativeTo 以另一个已注册窗口的层级为基准，relativeOffset 为偏移量。hideBelow 控制遮挡下层，focus 控制焦点，pause 仅发通知，宿主决定怎样暂停。
- blockBelow 生成阻挡遮罩，closeOnOutside 支持点击外部关闭。canEsc 和 IUIEscHandler 处理返回。只启用 Input System 时由宿主把返回动作接到 CloseEscTop。
- 注册示例为 `ui.Register<MyDialog>(new WindowRule { id = "Settings", prefab = prefab, autoDestroy = false });`。反射控制器需公开无参构造；IL2CPP 使用 Preserve、link.xml 或显式工厂。禁止循环打开自身。
- 不要在不同窗口层上额外使用覆盖排序的 Canvas，除非宿主自行同步排序。动画与按键栈可接入生命周期回调。

## 2  资源

```csharp
using var loader = new ResLoader();
loader.Register(101, new UnityToolkit.ResourceRequest("UnityToolkit/Note", ResType.Text));
var text = await loader.LoadAssetAsync<UnityEngine.TextAsset>(101, ResType.Text);
```

用 Resource Mapping 资产或 Register 配置 id、类型、DirectAssetPath，图集填写 AtlasPath 和 AssetName。资源键相对于 Resources 且不含扩展名。可提供自定义 IResourceProvider，对接现有资源系统。按 id 或直接按请求都走同一套缓存与解析。名称 ResourceRequest 在 UnityEngine 也存在，建议写全限定名。

主线程调用。缓存以加载器实例为边界；加载器负责其持有的资源，后端负责句柄。相同路径与类型的并发异步请求合并。已有同键异步请求时同步调用会拒绝。取消令牌阻止结果交付，不中断其它等待者。SetSpriteAsync 自动检查请求次序，回收 Image 时调用 CancelSprite。用完视图后 Dispose 加载器，再在合适的时机调用 ReleaseUnused。内置卸载操作影响全局未使用资源，不要每帧调用。

## 3  场景

```csharp
var scene = new SceneMgr();
scene.BeforeSwitch = scheduler.DrainAll;
scene.Loading = visible => loadingPanel.SetActive(visible);
scene.Progress = p => progressBar.fillAmount = p;
await scene.EnterScene<MyScene>("Town", beforeClose: PrepareTownAsync);
```

MyScene 继承 SceneComponentBase。场景切换使用统一实例并由常驻对象持有。先通知切换、加载、激活并执行 OnLoad，等待 beforeClose 完成后卸载旧场景并关闭加载层。初始化失败时回退旧场景。已提交后的异常不能恢复已卸载的场景。生命周期事件通过 Changed 提供。事件通知应避免抛异常。场景脚本的 Awake 可能早于 OnLoad，避免在 Awake 写不可回滚数据。切换前检查 IsReplacing；自定义 ISceneProvider 需返回已加载的独立 Scene 并负责卸载。

## 4  分帧

```csharp
var queue = scheduler.Register(new StaggerDispatcher(
    batchLimit: 8, name: "VisibleItems", timeBudgetMs: 1.2f,
    frameStride: 1, drainPolicy: StaggerDrainPolicy.DrainAll));
queue.Enqueue(() => RefreshOneItem());
```

scheduler 是 StaggerDispatcherComponent。也可自行每帧 Tick(Time.frameCount)，同一帧只运行一次。单任务不可抢占，耗时超标要拆成多个步骤。IStaggerSequenceTask 用于同一任务分步执行且后续任务不能抢跑；Execute 需支持同步完整执行。FinishPendingSteps 只补齐已开始的步骤。多个阶段的独立队列可用 StaggerPipeline，SeparateFrames=true 时下一阶段至少等待一帧。可以通过 Paused 或 CanRun 控制暂停。切档前先停止生产新任务，调用 DrainAll 执行收尾或按 Cancel 丢弃。收尾中追加新工作会报错，调用者应处理后重试。

## 5  性能导出

在 Tools → UnityToolkit → Profiler → 导出窗口 选择输出目录与关键词，录制、停止并导出。文件包含主线程方法聚合、关键词摘要、线程信息、回读时间及可选逐帧统计和分配栈。主线程按同名合并，工作线程与主线程不可直接相加。回读统计为 CPU 时间。分配调用栈须在采样前开启。录制与导出大型样本会占用编辑器。

代码使用 `using var sample = ProfilerHelper.Sample("Inventory.Refresh");`，作用域不得跨线程或跨帧。StopWatchHelper.Measure 和 PerfSampler 统计调用次数、总和、最大值；默认只在编辑器、开发构建或 TOOLKIT_PROFILING 宏下统计。使用稳定名称，避免把每个对象 ID 拼进采样名。离线导出入口为 `-executeMethod UnityToolkit.Editor.ProfilerExportTool.ExportCmd -profileData Capture.data -profileOut Report.tsv`。
