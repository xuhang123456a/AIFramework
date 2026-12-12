#nullable enable
using System;
using System.IO;
using System.Text;

namespace AIFramework.Contracts.Ports
{
    /// <summary>
    /// 二进制配置表统一只读解码游标（小端字节序）。
    /// <para>
    /// 与 <c>tools/tablegen</c> 编码布局严格对称：<c>[int32 rowCount]</c> + 行序列；
    /// 字符串为 <c>[int32 utf8ByteCount]</c> + UTF-8 字节；数组为 <c>[int32 elementCount]</c> + 元素序列；
    /// 遇头部不足、负长度、字节流截断、非法布尔/UTF-8 或尾部残留一律显式抛 <see cref="InvalidDataException"/>。
    /// </para>
    /// </summary>
    public struct BinaryTableReader
    {
        private static readonly UTF8Encoding Utf8Strict = new UTF8Encoding(false, throwOnInvalidBytes: true);

        private readonly byte[] _payload;
        private readonly string _tableName;
        private int _offset;

        public BinaryTableReader(byte[] payload, string tableName)
        {
            if (payload == null)
            {
                throw new ArgumentNullException(nameof(payload));
            }

            if (string.IsNullOrWhiteSpace(tableName))
            {
                throw new ArgumentException("配置表名称不能为空。", nameof(tableName));
            }

            _payload = payload;
            _tableName = tableName;
            _offset = 0;
        }

        /// <summary>当前读取偏移（字节）。</summary>
        public int Offset
        {
            get { return _offset; }
        }

        /// <summary>配置表总字节长度。</summary>
        public int Length
        {
            get { return _payload.Length; }
        }

        /// <summary>尚未消费的剩余字节数。</summary>
        public int Remaining
        {
            get { return _payload.Length - _offset; }
        }

        /// <summary>加载必须存在的配置表；缺失时抛包含表名的 <see cref="InvalidOperationException"/>。</summary>
        public static byte[] RequirePayload(IBinaryTableLoader loader, string tableName, string? displayName = null)
        {
            if (loader == null)
            {
                throw new ArgumentNullException(nameof(loader));
            }

            if (string.IsNullOrWhiteSpace(tableName))
            {
                throw new ArgumentException("配置表名称不能为空。", nameof(tableName));
            }

            byte[]? payload = loader.Load(tableName);
            if (payload == null)
            {
                string prefix = string.IsNullOrWhiteSpace(displayName)
                    ? "配置表 '" + tableName + "'"
                    : displayName + " '" + tableName + "'";
                throw new InvalidOperationException(prefix + " 不存在，切片拒绝启用。");
            }

            return payload;
        }

        /// <summary>读取表头 4 字节行数；长度不足 4 字节或为负值一律抛 <see cref="InvalidDataException"/>。</summary>
        public int ReadRowCount()
        {
            if (Remaining < 4)
            {
                throw new InvalidDataException(
                    "配置表 '" + _tableName + "' 头部长度不足 4 字节，实际剩余长度 " + Remaining + "。");
            }

            int rowCount = ReadInt32LittleEndianUnchecked(_offset);
            _offset += 4;

            if (rowCount < 0)
            {
                throw new InvalidDataException(
                    "配置表 '" + _tableName + "' 的 rowCount 为负：" + rowCount + "。");
            }

            return rowCount;
        }

        /// <summary>读取一个 32 位小端整数。</summary>
        public int ReadInt32(string fieldName)
        {
            EnsureRemaining(4, fieldName);
            int value = ReadInt32LittleEndianUnchecked(_offset);
            _offset += 4;
            return value;
        }

        /// <summary>读取一个 32 位小端 IEEE754 单精度浮点数。</summary>
        public float ReadFloat32(string fieldName)
        {
            EnsureRemaining(4, fieldName);
            float value;
            if (BitConverter.IsLittleEndian)
            {
                value = BitConverter.ToSingle(_payload, _offset);
            }
            else
            {
                byte[] reversed = new byte[4];
                reversed[0] = _payload[_offset + 3];
                reversed[1] = _payload[_offset + 2];
                reversed[2] = _payload[_offset + 1];
                reversed[3] = _payload[_offset];
                value = BitConverter.ToSingle(reversed, 0);
            }

            _offset += 4;
            return value;
        }

        /// <summary>读取一个 1 字节布尔值（仅允许 0 或 1）。</summary>
        public bool ReadBool(string fieldName)
        {
            EnsureRemaining(1, fieldName);
            byte raw = _payload[_offset++];
            if (raw == 0)
            {
                return false;
            }

            if (raw == 1)
            {
                return true;
            }

            throw new InvalidDataException(
                "配置表 '" + _tableName + "' 字段 '" + fieldName + "' 的布尔字节非法：" + raw + "（仅允许 0 或 1）。");
        }

        /// <summary>读取长度前缀 UTF-8 字符串（严格校验负长度、截断与非法编码）。</summary>
        public string ReadString(string fieldName)
        {
            int byteLength = ReadCount(fieldName);
            if (byteLength > Remaining)
            {
                throw new InvalidDataException(
                    "配置表 '" + _tableName + "' 字段 '" + fieldName + "' 字节流被截断：声明长度 "
                    + byteLength + "，剩余长度 " + Remaining + "。");
            }

            if (byteLength == 0)
            {
                return string.Empty;
            }

            string text;
            try
            {
                text = Utf8Strict.GetString(_payload, _offset, byteLength);
            }
            catch (DecoderFallbackException ex)
            {
                throw new InvalidDataException(
                    "配置表 '" + _tableName + "' 字段 '" + fieldName + "' 包含非法 UTF-8 字节序列。",
                    ex);
            }

            _offset += byteLength;
            return text;
        }

        /// <summary>读取非负数组或结构体元素数量。</summary>
        public int ReadCount(string fieldName)
        {
            int count = ReadInt32(fieldName);
            if (count < 0)
            {
                throw new InvalidDataException(
                    "配置表 '" + _tableName + "' 字段 " + fieldName + " 长度为负：" + count + "。");
            }

            return count;
        }

        /// <summary>读取 <c>int32[]</c> 列。</summary>
        public int[] ReadInt32Array(string fieldName)
        {
            int count = ReadCount(fieldName);
            if (count == 0)
            {
                return Array.Empty<int>();
            }

            long requiredBytes = (long)count * 4;
            if (requiredBytes > Remaining)
            {
                throw new InvalidDataException(
                    "配置表 '" + _tableName + "' 字段 '" + fieldName + "' 字节流被截断：声明长度 "
                    + requiredBytes + " 字节（" + count + " 项），剩余长度 " + Remaining + "。");
            }

            int[] result = new int[count];
            for (int i = 0; i < count; i++)
            {
                result[i] = ReadInt32LittleEndianUnchecked(_offset);
                _offset += 4;
            }

            return result;
        }

        /// <summary>读取 <c>string[]</c> 列。</summary>
        public string[] ReadStringArray(string fieldName)
        {
            int count = ReadCount(fieldName);
            if (count == 0)
            {
                return Array.Empty<string>();
            }

            long minBytes = (long)count * 4;
            if (minBytes > Remaining)
            {
                throw new InvalidDataException(
                    "配置表 '" + _tableName + "' 字段 '" + fieldName + "' 字节流被截断：声明最少长度 "
                    + minBytes + " 字节（" + count + " 项），剩余长度 " + Remaining + "。");
            }

            string[] result = new string[count];
            for (int i = 0; i < count; i++)
            {
                result[i] = ReadString(fieldName + "[" + i + "]");
            }

            return result;
        }

        /// <summary>断言已完整消费全部字节，不允许尾部残留多余字节。</summary>
        public void EnsureEnd()
        {
            if (Remaining != 0)
            {
                throw new InvalidDataException(
                    "配置表 '" + _tableName + "' 存在尾部残留字节：总长度 " + _payload.Length
                    + "，已消费 " + _offset + "，剩余长度 " + Remaining + "。");
            }
        }

        private void EnsureRemaining(int requiredBytes, string fieldName)
        {
            if (Remaining < requiredBytes)
            {
                throw new InvalidDataException(
                    "配置表 '" + _tableName + "' 字段 '" + fieldName + "' 字节流被截断：需要长度 "
                    + requiredBytes + "，剩余长度 " + Remaining + "。");
            }
        }

        private int ReadInt32LittleEndianUnchecked(int start)
        {
            return _payload[start]
                | (_payload[start + 1] << 8)
                | (_payload[start + 2] << 16)
                | (_payload[start + 3] << 24);
        }
    }
}
