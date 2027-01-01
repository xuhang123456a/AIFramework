# 配置表与读取器

`tools/tablegen` 为外部产品提供二进制配置表导出与强类型 `Tb*Reader.g.cs` 代码生成能力。产品在各自仓库维护表源（JSON）与清单文件（参考 [table-codegen.json](table-codegen.json)），运行时地址与分包规则见 [资源与热更新规范](../../Doc/05_资源与热更新规范.md)。

```powershell
# 导出二进制表并生成强类型读取器
dotnet run --project tools/tablegen -- --tables <tablesDir> --out <binOutDir>
dotnet run --project tools/tablegen -- --gen-code --tables <tablesDir> --code-manifest <manifestJson>
# 校验已生成读取器是否与表定义一致
dotnet run --project tools/tablegen -- --check-code --tables <tablesDir> --code-manifest <manifestJson>
```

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

`BinaryWriter.Write(string)` 的变长前缀不符合上述字符串约定。读取端使用生成的 `Tb*Reader.g.cs` 和 `BinaryTableReader`。增加或更改一张表后，除生成一致性外还应验证损坏数据、字段边界和至少一种依赖该字段的实际行为。
