#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace AIFramework.TableGen
{
    /// <summary>单个表读取器的代码生成目标描述（与 <c>table-codegen.json</c> 一一对应）。</summary>
    public sealed class TableCodeGenTarget
    {
        public TableCodeGenTarget(string table, string outputDir, string @namespace)
        {
            Table = table;
            OutputDir = outputDir;
            Namespace = @namespace;
        }

        public string Table { get; }

        public string OutputDir { get; }

        public string Namespace { get; }
    }

    /// <summary>表读取器生成结果（或一致性检查差异项）。</summary>
    public sealed class TableCodeGenFileResult
    {
        public TableCodeGenFileResult(string tableName, string filePath, bool createdMeta)
        {
            TableName = tableName;
            FilePath = filePath;
            CreatedMeta = createdMeta;
        }

        public string TableName { get; }

        public string FilePath { get; }

        public bool CreatedMeta { get; }
    }

    /// <summary>强类型二进制表读取器（<c>Tb*Reader.g.cs</c>）生成器与漂移校验器。</summary>
    public static class TableCodeGenerator
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private static readonly string[] UnityPackageRoots =
        {
            "src/AIFramework.Contracts",
            "src/AIFramework.Core",
            "src/AIFramework.Kernel.Turn",
            "src/AIFramework.Kernel.Realtime",
            "src/AIFramework.Features",
            "src/Adapters/AIFramework.Adapters.Unity"
        };

        /// <summary>读取 <c>table-codegen.json</c> 清单并校验基础字段完整性。</summary>
        public static IReadOnlyList<TableCodeGenTarget> ReadManifest(string manifestPath)
        {
            if (string.IsNullOrWhiteSpace(manifestPath))
            {
                throw new ArgumentException("代码生成清单路径不能为空。", nameof(manifestPath));
            }

            string fullPath = Path.GetFullPath(manifestPath);
            if (!File.Exists(fullPath))
            {
                throw new FileNotFoundException("找不到表代码生成清单：" + fullPath, fullPath);
            }

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(File.ReadAllText(fullPath, Utf8NoBom));
            }
            catch (JsonException ex)
            {
                throw new TableGenException("table-codegen.json 解析失败：" + ex.Message);
            }

            using (document)
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object
                    || !document.RootElement.TryGetProperty("entries", out JsonElement entriesElement)
                    || entriesElement.ValueKind != JsonValueKind.Array)
                {
                    throw new TableGenException("table-codegen.json 必须包含数组字段 'entries'。");
                }

                var targets = new List<TableCodeGenTarget>();
                var seenTables = new HashSet<string>(StringComparer.Ordinal);
                foreach (JsonElement entry in entriesElement.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.Object)
                    {
                        throw new TableGenException("table-codegen.json 的每个条目必须是对象。");
                    }

                    string table = ReadRequiredString(entry, "table");
                    string outputDir = ReadRequiredString(entry, "outputDir");
                    string @namespace = ReadRequiredString(entry, "namespace");

                    if (!seenTables.Add(table))
                    {
                        throw new TableGenException("table-codegen.json 存在重复表声明：" + table + "。");
                    }

                    targets.Add(new TableCodeGenTarget(table, outputDir, @namespace));
                }

                return targets;
            }
        }

        /// <summary>校验 <c>tables/*.json</c> 与 <c>table-codegen.json</c> 是否严格 1:1 覆盖，返回按表名映射。</summary>
        public static IReadOnlyDictionary<string, TableCodeGenTarget> ValidateCoverage(
            IReadOnlyList<(string File, TableData Data)> tables,
            IReadOnlyList<TableCodeGenTarget> manifest)
        {
            var byTable = new Dictionary<string, TableCodeGenTarget>(StringComparer.Ordinal);
            for (int i = 0; i < manifest.Count; i++)
            {
                if (!byTable.TryAdd(manifest[i].Table, manifest[i]))
                {
                    throw new TableGenException("table-codegen.json 存在重复表声明：" + manifest[i].Table + "。");
                }
            }

            var tableNames = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < tables.Count; i++)
            {
                string tableName = tables[i].Data.Schema.TableName;
                tableNames.Add(tableName);
                if (!byTable.ContainsKey(tableName))
                {
                    throw new TableGenException(
                        "表 '" + tableName + "' 未在 table-codegen.json 中声明输出目录与命名空间。");
                }
            }

            for (int i = 0; i < manifest.Count; i++)
            {
                if (!tableNames.Contains(manifest[i].Table))
                {
                    throw new TableGenException(
                        "table-codegen.json 中声明了多余表 '" + manifest[i].Table + "'，但 tables/ 中不存在对应定义。");
                }
            }

            return byTable;
        }

        /// <summary>生成单个 <c>&lt;TableName&gt;Reader.g.cs</c> 的 C# 9.0 源码。</summary>
        public static string GenerateSource(TableSchema schema, string @namespace)
        {
            if (schema == null)
            {
                throw new ArgumentNullException(nameof(schema));
            }

            if (string.IsNullOrWhiteSpace(@namespace))
            {
                throw new ArgumentException("命名空间不能为空。", nameof(@namespace));
            }

            var sb = new StringBuilder(2048);
            sb.Append("// <auto-generated>\n");
            sb.Append("// 由 tools/tablegen 根据 tables/").Append(schema.TableName).Append(".json 自动生成，禁止手改。\n");
            sb.Append("// </auto-generated>\n");
            sb.Append("#nullable enable\n");
            sb.Append("using System;\n");
            sb.Append("using System.IO;\n");
            sb.Append("using AIFramework.Contracts.Ports;\n\n");
            sb.Append("namespace ").Append(@namespace).Append('\n');
            sb.Append("{\n");

            // 1. 嵌套结构体行定义（仅当表使用 StructArray 时生成）
            var emittedStructs = new List<StructType>();
            var seenStructs = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < schema.Columns.Count; i++)
            {
                TableColumn col = schema.Columns[i];
                if (col.Kind == ColumnKind.StructArray && col.Struct != null && seenStructs.Add(col.Struct.Name))
                {
                    emittedStructs.Add(col.Struct);
                }
            }

            for (int i = 0; i < emittedStructs.Count; i++)
            {
                StructType st = emittedStructs[i];
                string structRowName = schema.TableName + st.Name + "Row";
                AppendStructRowDefinition(sb, structRowName, st.Fields);
                sb.Append('\n');
            }

            // 2. 主表行定义
            string rowTypeName = schema.TableName + "Row";
            AppendMainRowDefinition(sb, rowTypeName, schema.TableName, schema.Columns);
            sb.Append('\n');

            // 3. 强类型 Reader
            string readerName = schema.TableName + "Reader";
            sb.Append("    internal static class ").Append(readerName).Append('\n');
            sb.Append("    {\n");
            sb.Append("        public const string TableName = \"").Append(schema.TableName).Append("\";\n\n");

            sb.Append("        public static ").Append(rowTypeName).Append("[] Load(IBinaryTableLoader loader, string? displayName = null)\n");
            sb.Append("        {\n");
            sb.Append("            byte[] payload = BinaryTableReader.RequirePayload(loader, TableName, displayName);\n");
            sb.Append("            return Parse(payload);\n");
            sb.Append("        }\n\n");

            sb.Append("        public static ").Append(rowTypeName).Append("[] Parse(byte[] payload)\n");
            sb.Append("        {\n");
            sb.Append("            var reader = new BinaryTableReader(payload, TableName);\n");
            sb.Append("            int rowCount = reader.ReadRowCount();\n");
            sb.Append("            if (rowCount == 0)\n");
            sb.Append("            {\n");
            sb.Append("                reader.EnsureEnd();\n");
            sb.Append("                return Array.Empty<").Append(rowTypeName).Append(">();\n");
            sb.Append("            }\n\n");
            sb.Append("            var rows = new ").Append(rowTypeName).Append("[rowCount];\n");
            sb.Append("            for (int i = 0; i < rowCount; i++)\n");
            sb.Append("            {\n");

            var argNames = new List<string>(schema.Columns.Count);
            for (int i = 0; i < schema.Columns.Count; i++)
            {
                TableColumn col = schema.Columns[i];
                string localVar = ToLocalVarName(col.Name, i);
                argNames.Add(localVar);

                if (col.Kind == ColumnKind.StructArray && col.Struct != null)
                {
                    string elemTypeName = schema.TableName + col.Struct.Name + "Row";
                    string countVar = ToSafeIdentifier(ToRawCamel(col.Name, i) + "Count");
                    sb.Append("                int ").Append(countVar)
                        .Append(" = reader.ReadCount(\"").Append(col.Name).Append("\");\n");
                    sb.Append("                ").Append(elemTypeName).Append("[] ").Append(localVar)
                        .Append(" = ").Append(countVar).Append(" == 0 ? Array.Empty<").Append(elemTypeName)
                        .Append(">() : new ").Append(elemTypeName).Append("[").Append(countVar).Append("];\n");
                    sb.Append("                for (int j = 0; j < ").Append(countVar).Append("; j++)\n");
                    sb.Append("                {\n");

                    var fieldArgs = new List<string>(col.Struct.Fields.Count);
                    for (int f = 0; f < col.Struct.Fields.Count; f++)
                    {
                        StructField field = col.Struct.Fields[f];
                        string fieldVar = ToSafeIdentifier(ToRawCamel(col.Name, i) + "_" + ToRawCamel(field.Name, f));
                        fieldArgs.Add(fieldVar);
                        sb.Append("                    ").Append(GetCSharpTypeName(field.Kind, null, schema.TableName))
                            .Append(' ').Append(fieldVar).Append(" = ")
                            .Append(GetReadExpression("reader", field.Kind, field.Name)).Append(";\n");
                    }

                    sb.Append("                    ").Append(localVar).Append("[j] = new ").Append(elemTypeName)
                        .Append('(').Append(string.Join(", ", fieldArgs)).Append(");\n");
                    sb.Append("                }\n");
                }
                else
                {
                    sb.Append("                ").Append(GetCSharpTypeName(col.Kind, col.Struct, schema.TableName))
                        .Append(' ').Append(localVar).Append(" = ")
                        .Append(GetReadExpression("reader", col.Kind, col.Name)).Append(";\n");
                }
            }

            sb.Append("                rows[i] = new ").Append(rowTypeName)
                .Append('(').Append(string.Join(", ", argNames)).Append(");\n");
            sb.Append("            }\n\n");
            sb.Append("            reader.EnsureEnd();\n");
            sb.Append("            return rows;\n");
            sb.Append("        }\n");
            sb.Append("    }\n");
            sb.Append("}\n");

            return sb.ToString();
        }

        /// <summary>生成全部清单内的 <c>Tb*Reader.g.cs</c>（含 Unity 包目录缺失的 <c>.meta</c>）。</summary>
        public static IReadOnlyList<TableCodeGenFileResult> GenerateAll(
            string repoRoot,
            string tablesDirectory,
            string manifestPath)
        {
            IReadOnlyList<(string File, TableData Data)> tables = TableExporter.ReadDirectory(tablesDirectory);
            IReadOnlyList<TableCodeGenTarget> manifest = ReadManifest(manifestPath);
            IReadOnlyDictionary<string, TableCodeGenTarget> byTable = ValidateCoverage(tables, manifest);

            var results = new List<TableCodeGenFileResult>(tables.Count);
            for (int i = 0; i < tables.Count; i++)
            {
                TableSchema schema = tables[i].Data.Schema;
                TableCodeGenTarget target = byTable[schema.TableName];
                string outDir = Path.GetFullPath(Path.Combine(repoRoot, target.OutputDir));
                Directory.CreateDirectory(outDir);

                string filePath = Path.Combine(outDir, schema.TableName + "Reader.g.cs");
                string source = GenerateSource(schema, target.Namespace);
                WriteIfChanged(filePath, source);

                bool createdMeta = false;
                if (IsInsideUnityPackage(repoRoot, filePath))
                {
                    string metaPath = filePath + ".meta";
                    if (!File.Exists(metaPath))
                    {
                        string guid = Guid.NewGuid().ToString("N");
                        File.WriteAllText(metaPath, "fileFormatVersion: 2\nguid: " + guid, Utf8NoBom);
                        createdMeta = true;
                    }
                }

                results.Add(new TableCodeGenFileResult(schema.TableName, filePath, createdMeta));
            }

            return results;
        }

        /// <summary>检查磁盘上所有 <c>Tb*Reader.g.cs</c>（及 Unity <c>.meta</c>）是否与表定义严格一致。</summary>
        public static IReadOnlyList<string> CheckAll(
            string repoRoot,
            string tablesDirectory,
            string manifestPath)
        {
            IReadOnlyList<(string File, TableData Data)> tables = TableExporter.ReadDirectory(tablesDirectory);
            IReadOnlyList<TableCodeGenTarget> manifest = ReadManifest(manifestPath);
            IReadOnlyDictionary<string, TableCodeGenTarget> byTable = ValidateCoverage(tables, manifest);

            var drifts = new List<string>();
            for (int i = 0; i < tables.Count; i++)
            {
                TableSchema schema = tables[i].Data.Schema;
                TableCodeGenTarget target = byTable[schema.TableName];
                string outDir = Path.GetFullPath(Path.Combine(repoRoot, target.OutputDir));
                string filePath = Path.Combine(outDir, schema.TableName + "Reader.g.cs");

                if (!File.Exists(filePath))
                {
                    drifts.Add("缺失生成物：" + filePath);
                    continue;
                }

                string expected = GenerateSource(schema, target.Namespace);
                string actual = File.ReadAllText(filePath, Utf8NoBom);
                if (!string.Equals(NormalizeNewLines(expected), NormalizeNewLines(actual), StringComparison.Ordinal))
                {
                    drifts.Add("生成物内容漂移：" + filePath);
                }

                if (IsInsideUnityPackage(repoRoot, filePath) && !File.Exists(filePath + ".meta"))
                {
                    drifts.Add("缺失 Unity .meta：" + filePath + ".meta");
                }
            }

            return drifts;
        }

        private static void AppendStructRowDefinition(
            StringBuilder sb,
            string typeName,
            IReadOnlyList<StructField> fields)
        {
            sb.Append("    internal readonly struct ").Append(typeName).Append('\n');
            sb.Append("    {\n");
            sb.Append("        public ").Append(typeName).Append('(');
            for (int i = 0; i < fields.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                sb.Append(GetCSharpTypeName(fields[i].Kind, null, string.Empty))
                    .Append(' ').Append(ToLocalVarName(fields[i].Name, i));
            }

            sb.Append(")\n");
            sb.Append("        {\n");
            for (int i = 0; i < fields.Count; i++)
            {
                sb.Append("            ").Append(ToPascalCase(fields[i].Name))
                    .Append(" = ").Append(ToLocalVarName(fields[i].Name, i)).Append(";\n");
            }

            sb.Append("        }\n\n");
            for (int i = 0; i < fields.Count; i++)
            {
                sb.Append("        public ")
                    .Append(GetCSharpTypeName(fields[i].Kind, null, string.Empty))
                    .Append(' ').Append(ToPascalCase(fields[i].Name)).Append(" { get; }\n");
                if (i + 1 < fields.Count)
                {
                    sb.Append('\n');
                }
            }

            sb.Append("    }\n");
        }

        private static void AppendMainRowDefinition(
            StringBuilder sb,
            string typeName,
            string tableName,
            IReadOnlyList<TableColumn> columns)
        {
            sb.Append("    internal readonly struct ").Append(typeName).Append('\n');
            sb.Append("    {\n");
            sb.Append("        public ").Append(typeName).Append('(');
            for (int i = 0; i < columns.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                sb.Append(GetCSharpTypeName(columns[i].Kind, columns[i].Struct, tableName))
                    .Append(' ').Append(ToLocalVarName(columns[i].Name, i));
            }

            sb.Append(")\n");
            sb.Append("        {\n");
            for (int i = 0; i < columns.Count; i++)
            {
                sb.Append("            ").Append(ToPascalCase(columns[i].Name))
                    .Append(" = ").Append(ToLocalVarName(columns[i].Name, i)).Append(";\n");
            }

            sb.Append("        }\n\n");
            for (int i = 0; i < columns.Count; i++)
            {
                sb.Append("        public ")
                    .Append(GetCSharpTypeName(columns[i].Kind, columns[i].Struct, tableName))
                    .Append(' ').Append(ToPascalCase(columns[i].Name)).Append(" { get; }\n");
                if (i + 1 < columns.Count)
                {
                    sb.Append('\n');
                }
            }

            sb.Append("    }\n");
        }

        private static string GetCSharpTypeName(ColumnKind kind, StructType? structType, string tableName)
        {
            switch (kind)
            {
                case ColumnKind.Int32:
                    return "int";
                case ColumnKind.Float32:
                    return "float";
                case ColumnKind.Bool:
                    return "bool";
                case ColumnKind.String:
                    return "string";
                case ColumnKind.Int32Array:
                    return "int[]";
                case ColumnKind.StringArray:
                    return "string[]";
                case ColumnKind.StructArray:
                    if (structType == null)
                    {
                        throw new TableGenException("StructArray 缺少结构体类型声明。");
                    }

                    return tableName + structType.Name + "Row[]";
                default:
                    throw new TableGenException("未知列类型：" + kind);
            }
        }

        private static string GetReadExpression(string readerVar, ColumnKind kind, string fieldName)
        {
            switch (kind)
            {
                case ColumnKind.Int32:
                    return readerVar + ".ReadInt32(\"" + fieldName + "\")";
                case ColumnKind.Float32:
                    return readerVar + ".ReadFloat32(\"" + fieldName + "\")";
                case ColumnKind.Bool:
                    return readerVar + ".ReadBool(\"" + fieldName + "\")";
                case ColumnKind.String:
                    return readerVar + ".ReadString(\"" + fieldName + "\")";
                case ColumnKind.Int32Array:
                    return readerVar + ".ReadInt32Array(\"" + fieldName + "\")";
                case ColumnKind.StringArray:
                    return readerVar + ".ReadStringArray(\"" + fieldName + "\")";
                default:
                    throw new TableGenException("不支持直接读取的列类型：" + kind);
            }
        }

        private static string ToPascalCase(string name)
        {
            var sb = new StringBuilder(name.Length);
            bool capitalizeNext = true;
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (c == '_')
                {
                    capitalizeNext = true;
                    continue;
                }

                sb.Append(capitalizeNext ? char.ToUpperInvariant(c) : c);
                capitalizeNext = false;
            }

            return sb.ToString();
        }

        private static string ToRawCamel(string name, int index)
        {
            string pascal = ToPascalCase(name);
            if (pascal.Length == 0)
            {
                return "col" + index;
            }

            return char.ToLowerInvariant(pascal[0]) + pascal.Substring(1);
        }

        private static string ToLocalVarName(string name, int index)
        {
            return ToSafeIdentifier(ToRawCamel(name, index));
        }

        private static string ToSafeIdentifier(string identifier)
        {
            if (identifier == "reader" || identifier == "rows" || identifier == "rowCount"
                || identifier == "payload" || identifier == "i" || identifier == "j")
            {
                return identifier + "Value";
            }

            return "@" + identifier;
        }

        private static string ReadRequiredString(JsonElement obj, string propertyName)
        {
            if (!obj.TryGetProperty(propertyName, out JsonElement value)
                || value.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(value.GetString()))
            {
                throw new TableGenException("table-codegen.json 条目缺少非空字符串字段 '" + propertyName + "'。");
            }

            return value.GetString()!.Trim();
        }

        private static bool IsInsideUnityPackage(string repoRoot, string filePath)
        {
            string fullRoot = Path.GetFullPath(repoRoot).Replace('\\', '/').TrimEnd('/');
            string fullFile = Path.GetFullPath(filePath).Replace('\\', '/');
            if (!fullFile.StartsWith(fullRoot + "/", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string relative = fullFile.Substring(fullRoot.Length + 1);
            for (int i = 0; i < UnityPackageRoots.Length; i++)
            {
                if (relative.StartsWith(UnityPackageRoots[i] + "/", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static string NormalizeNewLines(string text)
        {
            return text.Replace("\r\n", "\n");
        }

        private static void WriteIfChanged(string path, string content)
        {
            if (File.Exists(path))
            {
                string existing = File.ReadAllText(path, Utf8NoBom);
                if (string.Equals(NormalizeNewLines(existing), NormalizeNewLines(content), StringComparison.Ordinal))
                {
                    return;
                }
            }

            File.WriteAllText(path, content, Utf8NoBom);
        }
    }
}
