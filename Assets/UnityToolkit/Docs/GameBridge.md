# GameBridge 本机调试

GameBridge 在编辑器和 Development Build 中才编译。它不依赖框架主程序集，可以整目录移除。正常启动不会监听端口，也不会自动写发现文件。示例控制面板仅在 Play Mode 手动开启只读服务，停止时释放端口并清空内存里的令牌。

## 查看当前场景

1. 打开示例场景并按 Play。选择 **Tools → UnityToolkit → GameBridge → 控制面板**，点击「开启只读桥接」。
2. 以面板显示的端口为准。在完整源码工程根目录执行 `python Tools/gamebridge.py 17890 scene`，按提示粘贴面板复制的令牌。命令行工具只依赖 Python 3 标准库，另有 `health` 和 `capabilities` 两个选项。只导入 unitypackage 时，工具可从 [源码仓库](https://github.com/myppc/HFrameWork_CSharp/blob/main/Tools/gamebridge.py) 单独获取。
3. 保持游戏运行并读取结果。场景提供器返回当前场景名称和帧数。调试结束点击「停止并释放端口」。

## 接口

| 方法 | 路径 | 返回内容 |
|---|---|---|
| GET | `/v1/health` | 服务状态和协议版本 |
| GET | `/v1/capabilities` | 当前注册的对象与操作 |
| GET | `/v1/objects/scene/current` | 面板注册的场景示例 |

协议版本为 `game-bridge/1.1`。兼容扩展沿用 `/v1`，主版本变化时再切换前缀。请求只发往 127.0.0.1 的实际监听端口。所有请求需要 `X-Game-Bridge-Token` 请求头，令牌无效或缺失时返回 401。游戏暂停时，等待主线程处理的请求可能超时。

## 自定义接入

实现 `IGameBridgeProvider`，通过 `GameBridge.RegisterProvider` 公开必要的只读数据。提供器的查询在主线程执行，避免耗时遍历。需要在开发构建中使用时，在相同的编译条件下引用 `UnityToolkit.GameBridge` 程序集，在进入游戏后显式调用 `GameBridge.Start()`，退出前调用 `GameBridge.Stop()`。只在开发环境注册经过审查的接口。不要公开密钥、真实用户数据或完整存档。

默认随机生成会话令牌，也可以在启动编辑器前设置进程环境变量 `GAME_BRIDGE_TOKEN`。不要把令牌写入仓库、日志或 URL。设置 `GAME_BRIDGE_DISABLE=1` 可以禁止启动。需要预选端口时可设置 `GAME_BRIDGE_PORT`。若端口被占用，查看实际分配结果。

编辑模式下选择 **Tools → UnityToolkit → GameBridge → 离线协议自检** 即可验证路由和权限，无需启用监听。
