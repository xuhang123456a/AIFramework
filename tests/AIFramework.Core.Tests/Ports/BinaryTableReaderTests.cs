using System;
using System.IO;
using System.Text;
using AIFramework.Contracts.Ports;
using Xunit;

namespace AIFramework.Core.Tests.Ports
{
    public sealed class BinaryTableReaderTests
    {
        [Fact]
        public void ReadAllPrimitivesAndArrays_RoundTripsExactValues()
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, new UTF8Encoding(false), leaveOpen: true);

            WriteInt32(writer, 1); // rowCount
            WriteInt32(writer, -42);
            WriteInt32(writer, BitConverter.SingleToInt32Bits(3.5f));
            writer.Write((byte)1);
            WriteString(writer, "你好AIFramework");
            WriteInt32(writer, 3);
            WriteInt32(writer, 10);
            WriteInt32(writer, 20);
            WriteInt32(writer, 30);
            WriteInt32(writer, 2);
            WriteString(writer, "alpha");
            WriteString(writer, "beta");
            writer.Flush();

            var reader = new BinaryTableReader(stream.ToArray(), "TbAll");
            Assert.Equal(1, reader.ReadRowCount());
            Assert.Equal(-42, reader.ReadInt32("id"));
            Assert.Equal(3.5f, reader.ReadFloat32("ratio"));
            Assert.True(reader.ReadBool("enabled"));
            Assert.Equal("你好AIFramework", reader.ReadString("title"));
            Assert.Equal(new[] { 10, 20, 30 }, reader.ReadInt32Array("nums"));
            Assert.Equal(new[] { "alpha", "beta" }, reader.ReadStringArray("tags"));
            Assert.Equal(0, reader.Remaining);
            reader.EnsureEnd();
        }

        [Fact]
        public void EmptyTable_ZeroRows_SucceedsAndReachesEnd()
        {
            byte[] payload = { 0, 0, 0, 0 };
            var reader = new BinaryTableReader(payload, "TbEmpty");

            Assert.Equal(0, reader.ReadRowCount());
            reader.EnsureEnd();
        }

        [Fact]
        public void InvalidPayloads_ThrowInvalidDataExceptionWithExpectedDiagnostics()
        {
            var shortEx = Assert.Throws<InvalidDataException>(() =>
            {
                var r = new BinaryTableReader(new byte[] { 1, 2, 3 }, "TbShort");
                r.ReadRowCount();
            });
            Assert.Contains("头部长度不足", shortEx.Message);
            Assert.Contains("长度", shortEx.Message);

            var negRowEx = Assert.Throws<InvalidDataException>(() =>
            {
                var r = new BinaryTableReader(BitConverter.GetBytes(-1), "TbNeg");
                r.ReadRowCount();
            });
            Assert.Contains("rowCount 为负", negRowEx.Message);

            var truncEx = Assert.Throws<InvalidDataException>(() =>
            {
                var r = new BinaryTableReader(new byte[] { 1, 0, 0, 0, 5, 0 }, "TbTrunc");
                r.ReadRowCount();
                r.ReadInt32("damage");
            });
            Assert.Contains("字节流被截断", truncEx.Message);
            Assert.Contains("damage", truncEx.Message);

            var negLenEx = Assert.Throws<InvalidDataException>(() =>
            {
                byte[] bytes = { 1, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF };
                var r = new BinaryTableReader(bytes, "TbNegLen");
                r.ReadRowCount();
                r.ReadString("name");
            });
            Assert.Contains("长度为负", negLenEx.Message);

            var badBoolEx = Assert.Throws<InvalidDataException>(() =>
            {
                byte[] bytes = { 1, 0, 0, 0, 2 };
                var r = new BinaryTableReader(bytes, "TbBool");
                r.ReadRowCount();
                r.ReadBool("flag");
            });
            Assert.Contains("flag", badBoolEx.Message);

            var badUtf8Ex = Assert.Throws<InvalidDataException>(() =>
            {
                byte[] bytes = { 1, 0, 0, 0, 2, 0, 0, 0, 0xFF, 0xFE };
                var r = new BinaryTableReader(bytes, "TbUtf8");
                r.ReadRowCount();
                r.ReadString("text");
            });
            Assert.Contains("UTF-8", badUtf8Ex.Message);
            Assert.Contains("text", badUtf8Ex.Message);

            var trailEx = Assert.Throws<InvalidDataException>(() =>
            {
                byte[] bytes = { 0, 0, 0, 0, 99 };
                var r = new BinaryTableReader(bytes, "TbTrail");
                r.ReadRowCount();
                r.EnsureEnd();
            });
            Assert.Contains("尾部残留", trailEx.Message);
            Assert.Contains("长度", trailEx.Message);
        }

        [Fact]
        public void RequirePayload_NullLoaderOrMissingTable_ThrowsExpectedException()
        {
            Assert.Throws<ArgumentNullException>(() =>
                BinaryTableReader.RequirePayload(null!, "TbShopItem"));

            var loader = new NullLoader();
            var ex = Assert.Throws<InvalidOperationException>(() =>
                BinaryTableReader.RequirePayload(loader, "TbShopItem", "商店子表"));
            Assert.Contains("TbShopItem", ex.Message);
        }

        private static void WriteInt32(BinaryWriter writer, int value)
        {
            writer.Write((byte)(value & 0xFF));
            writer.Write((byte)((value >> 8) & 0xFF));
            writer.Write((byte)((value >> 16) & 0xFF));
            writer.Write((byte)((value >> 24) & 0xFF));
        }

        private static void WriteString(BinaryWriter writer, string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            WriteInt32(writer, bytes.Length);
            writer.Write(bytes);
        }

        private sealed class NullLoader : IBinaryTableLoader
        {
            public byte[]? Load(string tableName) => null;
        }
    }
}
