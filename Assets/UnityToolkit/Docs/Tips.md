# 通用悬停提示

提示由数据、触发器和展示器组成。显示逻辑不读取任何角色、城市、背包或存档数据。当前版本使用 uGUI Text 和 Sprite，默认读取内置 `LegacyRuntime.ttf`。显示中文等字符时请指定覆盖相应字形的 Font。

## 试用与接入

在普通场景下打开 **Tools → Unity Toolkit → Tips → 创建悬停示例**，进入播放模式并悬停在演示按钮上。适配现有画布时，可先选中目标画布或子节点。示例使用场景已有的 EventSystem。只启用新版输入系统时需配置相应的 UI 输入模块。

```csharp
using UnityEngine;
using UnityToolkit;

public sealed class ExampleTip : MonoBehaviour
{
    [SerializeField] Canvas canvas;
    [SerializeField] TipTrigger trigger;
    [SerializeField] Font uiFont;
    [SerializeField] Sprite preview;

    void Start()
    {
        var presenter = TipPresenter.Create(canvas);
        presenter.font = uiFont;
        var content = new TipContent { width = 310 }
            .Title("材料包").IconText(preview, "常用材料")
            .Divider().KeyValue("数量", "12")
            .Text("按 Alt 查看详情", TipVisibility.Simple)
            .Column().Title("更多信息", TipVisibility.Detail)
            .Text("材料由调用方提供。", TipVisibility.Detail);
        trigger.Bind(presenter, content);
    }
}
```

推荐同一画布的各个触发器共用一个展示器。也可以把 TipPresenter 挂在铺满画布的空 RectTransform 上。该节点不应带挡住其他界面的可交互 Graphic。将 TipTrigger 挂在具有可射线命中的 Graphic 的目标节点上，并保证 Canvas 有 GraphicRaycaster。

## 组合和交互

- `Title`、`Text`、`IconText`、`KeyValue`、`Picture`、`Divider` 和 `Space` 依次追加模块。`Column()` 表示下一项从新栏开始，`Add(TipBlock)` 可直接接收数据。
- `TipVisibility.All` 是两种模式都显示，`Simple` 和 `Detail` 可分别指定。默认宽度为 370，按需将 `width` 设为 600、850 或其他画布单位。
- 短暂停留后显示。默认等待 0.35 秒，等待中移动超过 10 屏幕像素会重新计时。退出、按下、禁用和重绑时会取消当前触发器的提示。提示本身不参与射线检测。
- 按可用空间翻转位置并限制在画布内。每栏默认高度上限 960，超高自动分栏。水平空间不足时，余下内容进入最后一栏并允许纵向滚动。使用滚轮查看隐藏区域。
- 启用旧输入 API 时支持左右 Alt 和滚轮。自行处理按键时关闭 `useLegacyShortcuts`，由宿主调用 `SetDetail(bool)`、`ScrollBy(float)`。正滚动量查看下方内容。
- 也可以绕开悬停组件，直接调用 `Show(content, screenPoint)` 显示，通过 `Follow(screenPoint)` 更新屏幕坐标。自定义射线、右键菜单或场景交互在失去目标时应调用 `Hide()`。改动数据后调用 `Rebuild()`，避免每帧重建。
- 新版输入系统的滚轮可通过触发器的 IScrollHandler 传递。若已有独立滚轮处理器，请避免向同一提示重复发送滚动量。

检查入口在 **Tools → Unity Toolkit → Checks → Binding and Tips**。
