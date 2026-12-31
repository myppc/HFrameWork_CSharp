# HFrameWork_CSharp

一套可以整包导入或按模块接入的 Unity C# 工具集，包含 15 个模块、两个演示场景、编辑器工具和自检用例。工程使用 Unity **6000.0.26f1** 和 **Unity UI 2.0.0**（含 TextMeshPro）。

[下载 UnityToolkit.unitypackage](https://github.com/myppc/HFrameWork_CSharp/raw/refs/heads/main/Releases/UnityToolkit.unitypackage) · [接入说明](Assets/UnityToolkit/README.md) · [脚本与中文功能对照](Documentation/文件对照.tsv)

![UnityToolkit 演示主页](Documentation/Home.png)

## 开始使用

- **体验完整示例**　克隆仓库，用 Unity Hub 打开仓库根目录，选择 **Tools → UnityToolkit → 打开演示场景**，按 Play。
- **导入现有项目**　确认已安装 Unity UI，通过 **Assets → Import Package → Custom Package** 选择下载的包。需要演示切场时，再执行 **Tools → UnityToolkit → 将两个示例场景加入构建列表**。
- **检查安装**　退出 Play Mode，执行 **Tools → UnityToolkit → Checks → 全套自检**。首次接入建议保留整个 `Assets/UnityToolkit` 目录。示例默认适用传统输入或 Both。

## 模块索引

| 模块 | 主要入口 | 文档 |
|---|---|---|
| 窗口管理 | UIMgr、BaseUI、UIConfig | [窗口与层级](Assets/UnityToolkit/Docs/Runtime.md) |
| 场景管理 | SceneMgr、SceneComponentBase | [异步切场](Assets/UnityToolkit/Docs/Runtime.md) |
| 多语言和配表工具 | Langue、LangueSetter、LangueWindow | [文本与词表](Assets/UnityToolkit/Docs/Langue.md) |
| 组件绑定 | ComponentGroup、ComponentGroupEditor | [绑定工具](Assets/UnityToolkit/Docs/Binding.md) |
| 性能采样和导出 | PerfSampler、ProfilerExportWindow | [采样与导出](Assets/UnityToolkit/Docs/Runtime.md) |
| 分帧队列和流水线 | StaggerDispatcher、StaggerPipeline | [分帧任务](Assets/UnityToolkit/Docs/Runtime.md) |
| 资源加载 | ResLoader、ResourceMapping | [资源接口](Assets/UnityToolkit/Docs/Runtime.md) |
| 通用提示框 | TipPresenter、TipContent、TipTrigger | [提示框](Assets/UnityToolkit/Docs/Tips.md) |
| 数据保存 | SaveStore&lt;T&gt;、ISaveCodec&lt;T&gt; | [快照、校验和恢复](Assets/UnityToolkit/Docs/Save.md) |
| 事件分发 | EventBus&lt;TKey&gt;、EventMgrSystem | [事件](Assets/UnityToolkit/Docs/Events-Timer.md) |
| 计时器 | TimerManager、Timer | [调度](Assets/UnityToolkit/Docs/Events-Timer.md) |
| 对象池 | GameObjectPool | [预热与回收](Assets/UnityToolkit/Docs/Pool-Scroll.md) |
| 循环列表 | InfiniteScroll、InfiniteScrollCell | [列表复用](Assets/UnityToolkit/Docs/Pool-Scroll.md) |
| 日志 | Loger、LogOptions | [日志选项](Assets/UnityToolkit/Docs/Logging.md) |
| 本机调试 | GameBridge、GameBridgeWindow | [只读调试](Assets/UnityToolkit/Docs/GameBridge.md) |

## 使用边界

运行时、编辑器、示例与 GameBridge 分程序集编译。默认资源后端使用 Resources，存档默认使用 JSON。可按项目需求替换资源提供器和存档编码器。示例只在打开对应场景后启动。

GameBridge 默认关闭，只在编辑器或开发构建中编译。控制面板手动开启的示例只允许带令牌的本机只读访问。仓库中的 [Python 查询工具](Tools/gamebridge.py) 可选，导入 Unity 包不需要安装 Python。

![多存档槽示例](Documentation/Save.png)
