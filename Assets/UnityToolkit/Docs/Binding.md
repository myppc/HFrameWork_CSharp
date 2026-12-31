# 组件绑定

将 `UnityToolkit.ComponentGroup` 挂到窗口或列表项根节点，使用 Inspector 的「增量收集」。默认包含隐藏节点，收集时会保留已绑定的对象和自定义键。每个嵌套组只向上一层暴露组本身，内部按钮由子组管理。收集动作仅在主动调用时运行。

## 使用

```csharp
using UnityEngine;
using UnityEngine.UI;
using UnityToolkit;

public sealed class ExampleDialog : MonoBehaviour
{
    [SerializeField] ComponentGroup group;

    void Awake()
    {
        group.GetComp<Button>("closeBtn").onClick.AddListener(Close);
        if (group.TryGetComp<Image>("iconImg", out var icon))
            icon.enabled = true;
    }

    void Close() => gameObject.SetActive(false);
}
```

| 节点 | 组件 | 默认键 |
|---|---|---|
| close | Button | closeBtn |
| panel | RectTransform | panelRect |
| icon | Image | iconImg |
| name | TextMeshProUGUI | nameTmpText |
| payType | TMP_Dropdown | payTypeTmpDrop |
| content | ComponentGroup | contentCompGroup |

自动收集按原节点名保留大小写，已有同名后缀时不再追加。相同名称的多个节点会依次增加 2、3 等尾号。推荐对关键节点使用明确名称。运行时可调用 `ComponentGroup.RegisterSuffix<MyControl>("Control")` 注册自有组件类型，需在本次收集前注册。如需在编辑器使用也要在编辑器启动时注册。

## 手动选择和快捷键

- 在层级窗口选中子节点，按 **Alt+Z** 或打开 **Tools → Unity Toolkit → 组件绑定 → 选择组件**。默认使用离当前节点最近的组。
- 可以从 Inspector 打开并固定目标组，再切换到同一场景或同一预制体编辑环境里的其他节点。用选择器指定 GameObject 或某个组件。
- 选择类型，检查或修改键，再点击「绑定并复制代码」。复制的是以 `group` 为变量名的调用表达式。已有引用也可在组的 Inspector 逐行复制。
- Inspector 支持添加、删除、引用和键修改，空键、重名、丢失引用、类型不一致会显示警告。自动收集和手动编辑均支持撤销，预制体要按项目正常流程保存。

## 运行时行为

- `Bind(key, target)` 对现有键返回 false。显式传入 `replace: true` 可替换唯一绑定。也可绑定 GameObject。
- `TryGetComp<T>(key, out value)` 在缺失、重复、失效或类型不符时安静地返回 false。`GetComp<T>` 在这些情况下输出错误并返回 null。可选节点请使用 TryGet。
- `RemoveItem` 移除匹配键，`ValidateBindings()` 返回问题列表。绑定表保留 `items_`、`key`、`type`、`value` 字段名。外部代码直接编辑表项后需调用 `Invalidate()`。
- 旧项目预制体迁移还需检查 MonoScript 引用、命名空间、GUID 和自有控件。不要覆盖已有同名组件脚本来尝试自动迁移。

检查入口在 **Tools → Unity Toolkit → Checks → Binding and Tips**。
