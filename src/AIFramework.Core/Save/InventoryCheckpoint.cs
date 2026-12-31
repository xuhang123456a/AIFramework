#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using AIFramework.Contracts.Meta;
using AIFramework.Contracts.Ports;

namespace AIFramework.Core.Save
{
    public sealed class InventoryCheckpoint
    {
        private const int EnvelopeMagic = -1;
        /// <summary>单条交易编号的 UTF-8 字节上限。</summary>
        public const int MaxReceiptBytes = 256;
        /// <summary>检查点最多保存的交易编号数量。</summary>
        public const int MaxReceipts = 4096;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly IStoragePort _storage;
        private readonly SaveService _save;

        public InventoryCheckpoint(IStoragePort storage, SaveService save)
        {
            _storage = storage;
            _save = save;
        }

        public InventoryEntrySnapshot[] Load(out string[] receipts)
        {
            receipts = Array.Empty<string>();
            if (!_storage.Exists(_save.Key(0)))
                return new[] { new InventoryEntrySnapshot(MetaItemIds.Gold, 1000) };
            if (!_save.TryLoad(0, out SaveEnvelope envelope, out string reason))
                throw new InvalidDataException("大厅存档：" + reason);
            byte[] payload = envelope.Payload;
            if (payload.Length >= 4 && BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(0, 4)) == EnvelopeMagic)
            {
                if (payload.Length < 12) throw new InvalidDataException("背包存档包络长度错误。");
                int snapshotLength = BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(4, 4));
                if (snapshotLength < 4 || snapshotLength > payload.Length - 12)
                    throw new InvalidDataException("背包快照长度错误。");
                byte[] snapshot = payload.AsSpan(8, snapshotLength).ToArray();
                int offset = 8 + snapshotLength;
                int count = BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(offset, 4));
                offset += 4;
                if (count < 0 || count > MaxReceipts) throw new InvalidDataException("交易记录数错误。");
                var ids = new string[count];
                var unique = new HashSet<string>(StringComparer.Ordinal);
                for (int index = 0; index < count; index++)
                {
                    if (offset > payload.Length - 2) throw new InvalidDataException("交易记录长度错误。");
                    int size = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(offset, 2));
                    offset += 2;
                    if (size == 0 || size > MaxReceiptBytes || size > payload.Length - offset)
                        throw new InvalidDataException("交易编号长度错误。");
                    string id;
                    try
                    {
                        id = Utf8.GetString(payload, offset, size);
                    }
                    catch (ArgumentException)
                    {
                        throw new InvalidDataException("交易编号不是合法 UTF-8。");
                    }
                    offset += size;
                    if (string.IsNullOrWhiteSpace(id) || !unique.Add(id))
                        throw new InvalidDataException("非法或重复交易编号。");
                    ids[index] = id;
                }
                if (offset != payload.Length) throw new InvalidDataException("交易记录尾部存在多余数据。");
                receipts = ids;
                payload = snapshot;
            }
            if (!InventorySaveCodec.TryDecode(payload, out InventoryEntrySnapshot[] items))
                throw new InvalidDataException("大厅背包快照损坏，拒绝覆盖原档。");
            return items;
        }

        public void Save(InventoryEntrySnapshot[] items, string[] receipts)
        {
            if (items == null) throw new ArgumentNullException(nameof(items));
            if (receipts == null) throw new ArgumentNullException(nameof(receipts));
            byte[] snapshot = InventorySaveCodec.EncodeV2(BuildEntries(items));
            byte[][] encodedReceipts = EncodeReceipts(receipts);
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Utf8);
            writer.Write(EnvelopeMagic);
            writer.Write(snapshot.Length);
            writer.Write(snapshot);
            writer.Write(receipts.Length);
            for (int index = 0; index < encodedReceipts.Length; index++)
            {
                byte[] bytes = encodedReceipts[index];
                writer.Write((ushort)bytes.Length);
                writer.Write(bytes);
            }
            _save.Save(0, new SaveEnvelope(SaveService.CurrentVersion, stream.ToArray()));
        }

        private static InventorySaveEntry[] BuildEntries(InventoryEntrySnapshot[] items)
        {
            if (items.Length > InventorySaveCodec.MaxEntries)
                throw new InvalidDataException("背包条目数超过上限。");
            var entries = new InventorySaveEntry[items.Length];
            var unique = new HashSet<int>();
            for (int index = 0; index < items.Length; index++)
            {
                InventoryEntrySnapshot item = items[index];
                if (item.ItemId <= 0 || item.Count <= 0 || !unique.Add(item.ItemId))
                    throw new InvalidDataException("非法或重复背包条目：" + item.ItemId);
                entries[index] = new InventorySaveEntry(item.ItemId, item.Count, 0L);
            }
            return entries;
        }

        private static byte[][] EncodeReceipts(string[] receipts)
        {
            if (receipts.Length > MaxReceipts) throw new InvalidDataException("交易记录数超过上限。");
            var encoded = new byte[receipts.Length][];
            var unique = new HashSet<string>(StringComparer.Ordinal);
            for (int index = 0; index < receipts.Length; index++)
            {
                string id = receipts[index];
                if (id == null || string.IsNullOrWhiteSpace(id) || !unique.Add(id))
                    throw new InvalidDataException("非法或重复交易编号。");
                byte[] bytes;
                try
                {
                    bytes = Utf8.GetBytes(id);
                }
                catch (ArgumentException)
                {
                    throw new InvalidDataException("交易编号不是合法 UTF-8。");
                }
                if (bytes.Length == 0 || bytes.Length > MaxReceiptBytes)
                    throw new InvalidDataException("交易编号长度错误。");
                encoded[index] = bytes;
            }
            return encoded;
        }
    }
}
