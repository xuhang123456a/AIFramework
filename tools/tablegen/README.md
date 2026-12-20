# 配置表与读取器

以 [tables](../../tables/) 内的 JSON 为编辑入口，表名与文件名一致。通过 [table-codegen.json](table-codegen.json) 声明读取器的输出目录与命名空间。生产用的二进制由 [Luban 自定义目标](../luban/FrameworkBinaryTarget.cs) 写出。运行时地址与分包规则见 [资源与热更新规范](../../Doc/05_资源与热更新规范.md)。

```powershell
# 在仓库根目录导出二进制和强类型读取器
pwsh tools/export-tables.ps1
# 临时导出并复核已提交产物
pwsh tools/export-tables.ps1 -Check
# 单独校验读取器
dotnet run --project tools/tablegen -- --check-code
```

可向导出脚本传 `-LubanDll` 指定本地 Luban。`tools/fixtures` 中的历史夹具用于对照测试，不作为业务数据源。

## 表结构与兼容性

`table` 指定表名，`columns` 按字节顺序列出名称与类型，`rows` 的字段必须与列定义一致。结构体字段放在本表的 `types` 中。调整列顺序、字段类型或嵌套结构时必须评估已有读取器兼容性。

| 项目 | 小端编码 |
| --- | --- |
| 表头 | `int32` 行数，空表与文件缺失分别处理 |
| `int32`、`float32` | 各 4 字节 |
| `bool` | 1 字节，值为 0 或 1 |
| `string` | `int32` UTF-8 字节数，接原始字节 |
| `int32[]`、`string[]` | `int32` 元素数，接按顺序编码的元素 |
| 结构体数组 | `int32` 元素数，接每个元素按声明顺序编码的字段 |

例如 [TbLocalization](../../tables/TbLocalization.json) 的语言与文本需要逐项交错编码。拆成两个平行数组会改变布局。`BinaryWriter.Write(string)` 的变长前缀也不符合上述字符串约定。

读取端使用生成的 `Tb*Reader.g.cs` 和 `BinaryTableReader`。增加或更改一张表后，除生成一致性外还应验证损坏数据、字段边界和至少一种依赖该字段的实际行为。
