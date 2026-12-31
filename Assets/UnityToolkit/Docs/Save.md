# 数据保存系统

`UnityToolkit.SaveStore<T>` 将一份业务数据写为一个独立槽位。支持手动覆盖、另存为、快速保存、自动保存、读取、列举和删除。运行时依赖 Unity 的 JSON 模块和 .NET Standard 2.1，未绑定游戏实体或第三方 DLL。

## 最小示例

```csharp
using System;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityToolkit;

[Serializable]
public class Progress
{
    public int score;
    public string scene;
}

public class ProgressExample : MonoBehaviour
{
    private SaveStore<Progress> saves;

    void Awake()
    {
        var root = Path.Combine(Application.persistentDataPath, "ProgressDemo");
        saves = new SaveStore<Progress>(root,
            validate: p => p.score >= 0 && !string.IsNullOrEmpty(p.scene));
    }

    public async Task<Progress> SaveAndReadAsync()
    {
        var current = new Progress { score = 125, scene = "Town" };
        await saves.SaveAsync("slot1", current);
        return await saves.LoadAsync("slot1");
    }
}
```

示例只调用公开 API。实际界面应等待操作结束，在成功后刷新列表或切换场景。捕获异常后保留当前内存状态并提供重试，读取失败时不要将默认值写回原槽。

## 操作约定

| 调用 | 行为 |
| --- | --- |
| `SaveAsync(id, data)` | 新建或覆盖该槽位。 |
| `SaveAsAsync(id, data)` | 只新建。已存在时抛出 `IOException`。 |
| `QuickSaveAsync(data)` / `QuickLoadAsync()` | 使用固定槽 `quick`。 |
| `AutoSaveAsync(data)` / `LoadAutoAsync()` | 使用固定槽 `auto`，触发时机交给游戏决定。 |
| `LoadAsync(id)` | 返回独立数据。调用者在校验成功后再替换当前状态。 |
| `ListSlotsAsync()` | 从正式目录重建槽位列表。损坏的槽仍列出，便于手动处理。 |
| `DeleteAsync(id)` | 删除本槽的所有代，返回是否存在正式存档。 |
| `LastLoadUsedBackup` | 上次读档是否回退到较早的有效快照。 |
| `LastMaintenanceWarning` | 最近一次索引刷新或旧代清理失败的提示。 |
| `DirectoryPath` | 当前实际读写的绝对路径。 |

每个根目录共用一个实例，在 Unity 主线程创建和调用。槽位 ID 支持 1 至 32 个字母、汉字、数字、下划线或连字符，区分大小写。保留 `auto` 与 `quick`，不要把相同 ID 再分配给手动槽。

- 将同一时刻需要保存的数据聚合到 `T`，在游戏结算完成后调用一次保存。序列化在方法返回 Task 前同步完成，后续写入、校验和索引维护只操作快照字节和文件元数据。为避免积压多个大快照，建议等待上一轮保存完成后再开始下一轮。
- 读档等待已提交的操作，期间同实例再发起保存、另一次读档或删除会被拒绝。不要在 Unity 主线程调用 `.Wait()` 或 `.Result`。退出前等待保存返回。没有同步上下文的测试宿主会同步等待读取，以保证解码和迁移仍在调用者线程。
- 默认使用 `JsonUtility`，对象需符合 Unity 序列化规则。使用包含字段的可序列化类，字典或多态模型可自定义编解码器。空对象、空字节和未通过业务检查的数据被拒绝。
- 如需 protobuf-net，在接入项目中实现 `ISaveCodec<T>` 并传给构造函数的 `codec` 参数。为该数据格式设置持久且稳定的 `Id`。每次 `Encode` 交付独占且之后不会再改写的字节数组，`Decode` 还原独立对象。切换编码格式前应显式转换已有文件。

## 数据版本升级

数据版本从 1 开始，与应用版本分离。下面将旧版字符串字段 A 转换为整数 B。

```csharp
[Serializable] public class OldProfile { public string A; }
[Serializable] public class NewProfile { public int B; }

public static class ProfileUpgrade
{
    public static byte[] Next(int version, byte[] bytes)
    {
        if (version != 1) throw new InvalidDataException("Unknown version");
        var old = JsonUtility.FromJson<OldProfile>(System.Text.Encoding.UTF8.GetString(bytes));
        if (old == null || !int.TryParse(old.A, out var value))
            throw new InvalidDataException("Invalid A");
        var upgraded = new NewProfile { B = value };
        return System.Text.Encoding.UTF8.GetBytes(JsonUtility.ToJson(upgraded));
    }
}

// 在 Awake 内初始化，root 与旧档相同
// var saves = new SaveStore<NewProfile>(root, dataVersion: 2, migrate: ProfileUpgrade.Next);
```

读取旧档时按版本逐步调用迁移函数，每次返回下一版的编码字节。版本相同跳过。迁移失败时保留原文件，较新的存档或编码不匹配时拒绝读取和覆盖。确认升级后的数据正确再显式保存。

## 故障恢复与边界

- 在指定根目录的 `UnityToolkitSave` 下，为每个槽创建独立目录。每一代包含槽位、编码、数据版本、代号、长度和 SHA-256 校验。用临时文件写入、刷盘与回读复核，再在同一目录改名发布。正常保存后保留最新代及上一个可用代。
- 发生中断时跳过未改名的临时文件。正式文件校验失败时尝试上一代。两代均损坏时拒绝覆盖，保留原始文件；格式不兼容或业务校验失败时抛出异常，避免静默读回错误进度。
- `slots.index` 是可重建的缓存，存档目录为准。列举时自动补全索引。删除时先将整槽移出可见目录，再清理本系统生成的文件。若进程中断，残留的 `deleted-*` 目录不会被当成有效槽。
- 适用于支持普通文件系统、线程、独占句柄及同目录改名的环境。没有实现云同步、加密或跨设备冲突合并。文件校验用于检测损坏。游戏的存档时机、人物完整性、读档后的对象重建由宿主负责。

## 回归检查

在编辑器代码中调用 `UnityToolkit.Editor.SaveChecks.Run(disposableRoot)`。传入可写的临时测试目录。入口会创建新的随机子目录，并在测试成功后清理该子目录。测试覆盖快照隔离、快速与自动槽、切档互斥、失败覆盖、写入中断、损坏回退、索引重建、删除、防路径越界、版本迁移及自定义编码。
