#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;

namespace AIFramework.TableGen
{
    /// <summary>Projects table definitions to Luban and collects the binary target's output.</summary>
    internal static class LubanExport
    {
        internal static IReadOnlyList<SchemaExport> Export(string tablesDirectory, string lubanDll)
        {
            if (!File.Exists(lubanDll))
            {
                throw new FileNotFoundException("找不到 LubanRunner.dll。", lubanDll);
            }

            var tables = TableExporter.ReadDirectory(tablesDirectory);
            DirectoryInfo work = Directory.CreateTempSubdirectory("aifw-luban-");
            try
            {
                string inputs = work.CreateSubdirectory("data").FullName;
                var schema = new XElement("module", new XAttribute("name", ""));
                foreach ((_, TableData table) in tables)
                {
                    AddSchema(schema, table.Schema);
                    WriteRows(Path.Combine(inputs, table.Schema.TableName + ".json"), table);
                }

                schema.Save(Path.Combine(work.FullName, "schema.xml"));
                string config = Path.Combine(work.FullName, "luban.conf");
                File.WriteAllText(config, JsonSerializer.Serialize(new
                {
                    groups = new[] { new { names = new[] { "runtime" }, @default = true } },
                    schemaFiles = new[] { new { fileName = "schema.xml", type = "" } },
                    dataDir = "data",
                    targets = new[] { new { name = "runtime", manager = "Tables", groups = new[] { "runtime" }, topModule = "Config" } },
                }));

                string output = work.CreateSubdirectory("export").FullName;
                RunLuban(lubanDll, work.FullName, config, output);

                var exports = new List<SchemaExport>(tables.Count);
                foreach ((string source, TableData table) in tables)
                {
                    string name = table.Schema.TableName;
                    byte[] binary = File.ReadAllBytes(Path.Combine(output, name + ".bin"));
                    DecodedTable decoded = TableBinaryReader.Read(table.Schema, binary);
                    if (decoded.Rows.Count != table.Rows.Count)
                    {
                        throw new TableGenException($"Luban 表 '{name}' 行数不符，预期 {table.Rows.Count}，实际 {decoded.Rows.Count}。");
                    }

                    exports.Add(new SchemaExport(name, source, binary, decoded.Rows.Count));
                }

                return exports;
            }
            finally
            {
                work.Delete(recursive: true);
            }
        }

        private static void AddSchema(XElement root, TableSchema schema)
        {
            string table = schema.TableName;
            var module = new XElement("module", new XAttribute("name", table));
            foreach (StructType type in schema.Types.Values)
            {
                module.Add(new XElement("bean", new XAttribute("name", type.Name),
                    type.Fields.Select(field => Field(field.Name, LubanType(field.Kind)))));
            }

            module.Add(new XElement("bean", new XAttribute("name", "Row"),
                schema.Columns.Select(column => Field(column.Name, column.Struct == null
                    ? LubanType(column.Kind)
                    : "list," + column.Struct.Name))));
            module.Add(new XElement("table", new XAttribute("name", table), new XAttribute("value", "Row"),
                new XAttribute("mode", "list"), new XAttribute("input", "*@" + table + ".json"),
                new XAttribute("output", table)));
            root.Add(module);
        }

        private static XElement Field(string name, string type)
        {
            return new XElement("var", new XAttribute("name", name), new XAttribute("type", type));
        }

        private static string LubanType(ColumnKind kind)
        {
            return kind switch
            {
                ColumnKind.Int32 => "int",
                ColumnKind.Float32 => "float",
                ColumnKind.Bool => "bool",
                ColumnKind.String => "string",
                ColumnKind.Int32Array => "list,int",
                ColumnKind.StringArray => "list,string",
                _ => throw new TableGenException("无法映射到 Luban 的字段类型：" + kind),
            };
        }

        private static void WriteRows(string path, TableData table)
        {
            using FileStream output = File.Create(path);
            using var writer = new Utf8JsonWriter(output);
            writer.WriteStartArray();
            foreach (JsonElement[] row in table.Rows)
            {
                writer.WriteStartObject();
                for (int i = 0; i < row.Length; i++)
                {
                    writer.WritePropertyName(table.Schema.Columns[i].Name);
                    row[i].WriteTo(writer);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        private static void RunLuban(string lubanDll, string workingDirectory, string config, string output)
        {
            var start = new ProcessStartInfo("dotnet") { WorkingDirectory = workingDirectory, UseShellExecute = false };
            string logConfig = Path.Combine(Path.GetDirectoryName(lubanDll)!, "nlog.xml");
            foreach (string argument in new[] { lubanDll, "--conf", config, "-t", "runtime", "-d", "aifw-bin",
                "--validationFailAsError", "--logConfig", logConfig, "-x", "outputDataDir=" + output })
            {
                start.ArgumentList.Add(argument);
            }

            using Process process = Process.Start(start) ?? throw new IOException("无法启动 Luban。");
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                throw new TableGenException($"Luban 导出失败（退出码 {process.ExitCode}）。");
            }
        }
    }
}
