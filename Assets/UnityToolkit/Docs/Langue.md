# Langue 多语言

本模块提供中、英、俄三栏词典。运行时只依赖 Unity、uGUI 和 TextMeshPro。Excel 读取、扫描与常量生成均保留在编辑器内。示例词条为新建的测试内容，导入工具包不会自动注册。

## 最短接入步骤

1. 给场景中的一个物体挂 `LangueLoader`，在 `Tables` 添加 `Samples/Langue/Example.json`。场景启动时一次性载入所选表。一个场景只需一个加载器，重新载入会替换内存词典。
2. 给文字节点挂 `LangueSetter`，填写 `langueId = 1001`。在输入框根节点绑定 `1002` 时，仅更新占位符，保留用户输入。使用 TMP 前请在接入项目中安装 TMP Essential Resources 并自行配置覆盖中英俄字形的字体。
3. 把下拉菜单的 `OnValueChanged(int)` 接到 `LangueLoader.Select`。选项按中文、英语、俄语排列。可选填独立的 `preferenceKey` 来记住选择，留空不写入 PlayerPrefs。

也可以由业务层加载，以下代码在主线程执行。

```csharp
using UnityToolkit;

// table 是已加载的 TextAsset
Langue.LoadJson(table.text);
Langue.SetLanguage(LangueTag.English);
string welcome = 1001.ToLangue();
string count = 50001604.LangueFormat(2, 5);
string title = 639987654321012345L.ToLangue();
```

- `int` 和 `long` 使用同一编号空间。编号 0 返回空字符串。英文或俄文为空时回退中文。未知编号显示编号，每个缺失编号只警告一次。
- `Langue.LoadJson(json, false)` 增量合并，编号重复时报错并保留旧表。`Langue.Register(id, cn, en, rus)` 可显式新增或覆盖单个词条。
- 动态带参数文字由宿主在 `Langue.Changed` 订阅时重新格式化，停用时解除订阅。`LangueSetter` 会自动处理启停与刷新。
- `Langue.ExportJson()` 输出 `entries` 数组。导入也支持旧词典结构 `{"langues":{"12":{"Key":12,"Cn":"你好","En":"Hello","Rus":"Привет"}}}`。自定义文本使用 64 位整数，跨工具传输时请避免转成 JavaScript 浮点数。

## 表格和检查

在 `Tools/UnityToolkit/多语言表` 选择「导入表格或 JSON」。可从 `Samples/Langue/ExampleTable.csv` 开始。它与示例 JSON 的内容相同，不要将两者同时合并。

| 列 | 用途 |
| --- | --- |
| Key | 正整数编号，超过 15 位须将 Excel 单元格预先设为文本 |
| Cn | 中文及缺译时的回退文本 |
| En | 英文，可为空 |
| Rus | 俄文，可为空 |

支持 UTF-8 CSV、TSV、JSON 和 XLSX 首张工作表。标准表使用 A–D 列。兼容 A 列为控制列、B–E 列存放数据的 Luban 分表，跳过以 `##` 开头的控制行。Excel 使用单元格已有值，不计算公式。可写 `\n` 表示换行，参数使用 `{0}`、`{1}` 等。

「合并分表」追加无重复编号的数据。空中文、格式错误和占位符不一致可以在工作副本中修正后再导出。导出 JSON 后将它拖入加载器。常量预览会生成 `UnityToolkit.LangueID.m编号`，选择一份统一文件避免同名类型重复。已有非本工具生成的脚本不会覆盖。所有编辑都在窗口工作副本完成，关闭窗口前请保存 JSON。

选择预制体目录并点击「只读检查绑定」，会扫描含隐藏节点的 LangueSetter，缺失项可从控制台定位。扫描不会给预制体添加组件或改写原始表格。

执行 `Tools/UnityToolkit/Checks/Langue` 可在编辑模式验证格式化、长编号、JSON 兼容、输入框保护、CSV 和 XLSX 读取。

