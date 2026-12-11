#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using Luban;
using Luban.Datas;
using Luban.DataTarget;
using Luban.Defs;

[assembly: RegisterBehaviour]

namespace AIFramework.LubanTool
{
    internal static class Program
    {
        private static void Main(string[] arguments)
        {
            var cli = Assembly.Load("Luban");
            cli.EntryPoint!.Invoke(null, new object[] { arguments });
        }
    }

    [DataTarget("aifw-bin")]
    public sealed class FrameworkBinaryTarget : DataTargetBase
    {
        protected override string DefaultOutputFileExt => "bin";

        public override OutputFile ExportTable(DefTable table, List<Record> records)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(records.Count);
            foreach (Record record in records)
            {
                WriteValue(writer, record.Data);
            }

            writer.Flush();
            return CreateOutputFile(table.OutputDataFile + "." + OutputFileExt, stream.ToArray());
        }

        private static void WriteValue(BinaryWriter writer, DType value)
        {
            switch (value)
            {
                case DInt integer:
                    writer.Write(integer.Value);
                    break;
                case DFloat number:
                    writer.Write(number.Value);
                    break;
                case DBool boolean:
                    writer.Write(boolean.Value);
                    break;
                case DString text:
                    byte[] utf8 = Encoding.UTF8.GetBytes(text.Value);
                    writer.Write(utf8.Length);
                    writer.Write(utf8);
                    break;
                case DBean bean:
                    foreach (DType field in bean.Fields)
                    {
                        WriteValue(writer, field);
                    }
                    break;
                case DList list:
                    writer.Write(list.Datas.Count);
                    foreach (DType element in list.Datas)
                    {
                        WriteValue(writer, element);
                    }
                    break;
                default:
                    throw new InvalidDataException("不支持的配置表字段类型 " + value.GetType().Name);
            }
        }
    }
}
