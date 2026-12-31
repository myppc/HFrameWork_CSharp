# 游戏对象池与虚拟列表

两者均在 Unity 主线程使用。对象池可独立使用，虚拟列表依赖 uGUI 和对象池。无外部插件、固定资源目录或业务数据依赖。

## GameObjectPool

为每个模板创建一个实例。传入的 `parent` 是默认租用父节点和隐藏回收区的父节点，应比池存活得更久。模板由调用方持有，不能在池使用期间销毁。

```csharp
using System.Collections;
using UnityEngine;
using UnityToolkit;

public sealed class PoolExample : MonoBehaviour
{
    [SerializeField] GameObject template;
    GameObjectPool pool;

    IEnumerator Start()
    {
        pool = new GameObjectPool(template, transform, maxRetained: 30);
        pool.Prewarm(4);
        yield return pool.PrewarmFrames(20, perFrame: 4, cancellation: destroyCancellationToken);

        GameObject item = pool.Rent(transform, activate: false);
        item.transform.localPosition = Vector3.zero;
        item.SetActive(true);
        yield return null;
        pool.Return(item);
    }

    void OnDestroy() => pool?.Dispose();
}
```

- `Prewarm` 补足指定数量的空闲对象。`PrewarmFrames` 以启动时的缺口为上限，按帧补足，取消后保留已创建的对象。并发租用可能使完成时的空闲数低于目标。
- `Rent` 取出并恢复模板的本地变换。默认立即激活，可用 `activate: false` 在启用前写入数据。自定义的粒子、动画、订阅、材质和业务状态由调用方重置。
- `Return` 返回是否成功。重复归还、其他池的对象、已销毁对象均返回 false。`Owns` 和 `IsLeased` 可检查归属和租用状态。
- `maxRetained` 仅限制回收时可保留的闲置数量。需要时可以租用更多。超限归还会销毁多余实例。
- `AvailableCount`、`LeasedCount` 查询时顺便清理已被外部销毁的引用。`ReturnAll` 归还当前全部租用对象，`Clear` 仅清空闲置对象，`Dispose` 销毁包括租用对象在内的所有实例和隐藏回收区。运行时销毁遵循 Unity 帧末销毁时机。

## InfiniteScroll

给现有 ScrollRect 添加 `InfiniteScroll`。Viewport 应带 RectMask2D，Content 必须是 Viewport 的直接子节点。由脚本控制 Content 和单元根节点的锚点、尺寸与位置，请移除这些节点上的 LayoutGroup 和 ContentSizeFitter。单元内部仍可使用布局组件。

给等高模板的根节点挂 `InfiniteScrollCell`。模板既可为预制体，也可为场景对象。场景模板初始化时会隐藏。以下示例在单元上显示序号，列表设为一万行。可见行前后各保留一条缓冲。

```csharp
using UnityEngine;
using UnityEngine.UI;
using UnityToolkit;

public sealed class ScrollExample : MonoBehaviour
{
    [SerializeField] ScrollRect scroll;
    [SerializeField] InfiniteScroll list;
    [SerializeField] InfiniteScrollCell template;

    void Start()
    {
        list.Initialize(scroll, template, 42f, overscan: 1);
        list.ShowScroll(10000, (cell, index) =>
        {
            cell.GetComponentInChildren<Text>(true).text = $"Row {index + 1}";
        }, cell =>
        {
            cell.GetComponentInChildren<Text>(true).text = string.Empty;
        });
        list.FocusAt(80, .5f);
    }
}
```

- 支持有限数据集的垂直等高行或 `horizontal: true` 的横向等宽列。尺寸用画布单位。外边距可在模板内部制作。列表复用窗口里的实例，不一次创建全部行。
- `ShowScroll` 换数据源，从第一项开始。绑定时单元尚未激活；解绑回调可读取原索引，适合移除该项注册的按钮事件和取消异步请求。回调内不要重入修改列表。
- 异步取图先记录 `int token = cell.BindingVersion;`，完成后在主线程检查 `cell && cell.IsCurrent(index, token)` 再写回。相同索引被刷新后旧 token 也会失效。
- `Refresh()` 重新绑定当前窗口，`Refresh(newCount)` 同步数量并限制滚动位置。`FocusAt(index, alignment)` 跳转，0、0.5、1 分别表示起始边、居中和结束边。无效索引返回 false。
- `GetVisibleRange(out first, out end)` 返回左闭右开区间，含部分可见项，排除缓冲项。`GetVisibleIndices()` 返回对应的数组。`CheckIdxIsFullVisible` 判断完整可见。`TryGetCell` 查询已绑定单元，包含缓冲区。
- `Clear` 清空数据和回调，保留对象池供再次调用 `ShowScroll`。`Dispose` 解除监听、清空实例，之后可重新初始化。销毁列表时也会释放资源。

在编辑器中选择 **Tools → Unity Toolkit → Checks → Pool and Scroll**，或在批处理调用 `UnityToolkit.Editor.PoolScrollChecks.Run`。测试创建并关闭独立预览场景，覆盖预热预算、取消、池归属、重复归还、两种滚动方向、索引查询、末页、缩短列表、窗口尺寸变化和解绑。
