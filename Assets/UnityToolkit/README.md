# UnityToolkit · 1.0

面向 Unity 6000.0.26f1 的 15 模块工具包。运行时与编辑器分开编译。示例只在打开示例场景后运行，不会在宿主游戏里自动创建管理器。

## 五分钟上手

1. 在项目的 Package Manager 确认已安装 **Unity UI 2.0.0**（含 TextMeshPro）。运行时使用 .NET Standard 2.1，示例支持传统输入或 Both。目标项目若只启用新版输入，需安装 Input System 并检查事件模块，详情见下文。
2. 在 Unity 里通过 Assets → Import Package → Custom Package 导入 UnityToolkit.unitypackage。首次导入保留完整目录 Assets/UnityToolkit。不要将原游戏脚本、插件 DLL 与旧配置总表一同导入。
3. 运行 **Tools → UnityToolkit → Checks → 全套自检**。在编辑模式执行。存档回归写入 Library/UnityToolkit/Checks 的临时子目录。
4. 如需试用场景切换，执行 **Tools → UnityToolkit → 将两个示例场景加入构建列表**。该命令会在末尾加入或启用两个样例，不移除其他场景。直接打开随附的新工程时，两个场景已配好。
5. 选择 **Tools → UnityToolkit → 打开演示场景**，按 Play。点击测试弹窗、语言、任务队列、异步加载、切场和存档。按钮停留片刻显示 Tips，按左 Alt 展开详情。主面板右上角显示当前场景和语言。
6. 可用 **Tools → UnityToolkit → Profiler → 导出窗口** 录制分帧任务并导出。录制前保留有用数据，开始新录制会清理原采样。

## 模块与文档

| 能力 | 位置 | 主入口 |
|---|---|---|
| 窗口与层级 | Runtime/UI | UIMgr、BaseUI、UIConfig |
| 场景流程 | Runtime/Scene | SceneMgr、SceneComponentBase |
| 多语言 | Runtime/Langue、Editor/Langue | Langue、LangueSetter、编辑器词表与导入导出 |
| 组件绑定 | Runtime/Binding、Editor/Binding | ComponentGroup、Inspector、Alt+Z |
| 性能工具 | Runtime/Diagnostics、Editor/Profiler | ProfilerHelper、PerfSampler、ProfilerExportWindow |
| 分帧 | Runtime/Scheduling | StaggerDispatcher、StaggerPipeline、StaggerDispatcherComponent |
| 资源 | Runtime/ResourcesAPI | ResLoader、ResourceMapping、IResourceProvider |
| 提示框 | Runtime/Tips、Editor/Tips | TipPresenter、TipContent、TipTrigger |
| 保存 | Runtime/Save、Editor/Save | SaveStore<T>、ISaveCodec<T>、SaveChecks |
| 事件总线 | Runtime/Events | EventBus&lt;TKey&gt;、[使用说明](Docs/Events-Timer.md) |
| 计时器 | Runtime/Timing | TimerManager、Timer、[使用说明](Docs/Events-Timer.md) |
| 对象池 | Runtime/Pooling | GameObjectPool、[预热与回收](Docs/Pool-Scroll.md) |
| 循环列表 | Runtime/Scrolling | InfiniteScroll、InfiniteScrollCell、[滚动与跳转](Docs/Pool-Scroll.md) |
| 日志 | Runtime/Logging | Loger、LogOptions、[接入说明](Docs/Logging.md) |
| 本地调试 | GameBridge | GameBridge、[控制面板和协议](Docs/GameBridge.md) |

先看 Docs/Runtime.md、Docs/Langue.md、Docs/Binding.md、Docs/Tips.md 和 Docs/Save.md。样例配置位于 Samples/DemoWindows.asset 和 Samples/DemoResources.asset，演示入口为 Samples/ToolkitDemo.cs。用 asmdef 的宿主需要引用 UnityToolkit.Runtime，使用 UGUI 或 TMP 类型时还要引用 UnityEngine.UI 或 Unity.TextMeshPro。编辑器功能放在 UnityToolkit.Editor。样例独立在 UnityToolkit.Samples。

## 接入范围

本包从原工程的通用机制重新整理而来。保留常用调用习惯，去除了首轮世界初始化、城池和角色数据、固定业务枚举、原美术和原工程的管理器引用。原有控制器、序列化类型与存档协议需要由业务项目接入。默认加载使用 Resources，提供自定义资源与场景接口。异步入口使用 Task 或 Unity 原生异步操作，存档使用可替换的 JSON 编码器。没有内置 YooAsset、Luban、UniTask、Odin、DOTween、protobuf-net、旧游戏资产和存档。

不包含 UI 代码生成器、专用生成模板或 UIStateController。GameBridge 仅在编辑器和开发构建中编译，默认关闭。语言编辑器中的文本编号常量生成仅处理语言 ID。

示例可在完成接入后整体移出 Samples。此时示例菜单和示例文档不再适用，Runtime 与 Editor 不依赖 Samples。SceneMgr 使用叠加方式准备目标场景，峰值内存需要同时容纳两个场景。默认存档文件适合有常规文件系统和后台线程的平台。其他平台、IL2CPP 与仅新版输入系统请在目标环境重新验证。
