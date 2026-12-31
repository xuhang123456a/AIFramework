using System;
using System.IO;
using AIFramework.Adapters.Console;
using AIFramework.Contracts.Cqe;
using AIFramework.Contracts.Meta;
using AIFramework.Contracts.Ports;
using AIFramework.Core.Cqe;
using AIFramework.Core.Save;
using AIFramework.Features.Gacha;
using AIFramework.Features.Inventory;
using Xunit;

namespace AIFramework.Adapters.Tests
{
    public sealed class GachaCheckpointTests
    {
        private const string TableName = "TbGachaPool";

        [Fact]
        public void DuplicateOperationId_SurvivesRestartWithoutRandomOrLedgerChange()
        {
            string root = Path.Combine(Path.GetTempPath(), "aiframework-tests", Guid.NewGuid().ToString("N"));
            try
            {
                var storage = new FileSystemStoragePort(root);
                var save = new SaveService(storage, "lobby");
                var checkpoint = new InventoryCheckpoint(storage, save);
                TableLoader loader = new TableLoader(ValidTable());

                CqeBus firstBus = new CqeBus();
                InventoryHandler firstInventory = Open(checkpoint, firstBus);
                ZeroRandomSource firstRandom = new ZeroRandomSource();
                GachaHandler first = new GachaHandler(firstBus, firstRandom, loader, firstInventory);
                first.Register(firstBus);

                Assert.True(first.TryDraw(1, new OperationId("gacha:restart-1")));
                Assert.Equal(900, firstInventory.GetCount(MetaItemIds.Gold));
                Assert.Equal(1, firstInventory.GetCount(20001));
                Assert.Equal(1, firstRandom.CallCount);

                CqeBus secondBus = new CqeBus();
                InventoryHandler secondInventory = Open(checkpoint, secondBus);
                EventSpy spy = new EventSpy();
                secondBus.Subscribe<ItemConsumedEvent>(spy);
                secondBus.Subscribe<ItemGrantedEvent>(spy);
                secondBus.Subscribe<GachaDrawnEvent>(spy);
                ZeroRandomSource secondRandom = new ZeroRandomSource();
                GachaHandler second = new GachaHandler(secondBus, secondRandom, loader, secondInventory);
                second.Register(secondBus);

                Assert.False(second.TryDraw(1, new OperationId("gacha:restart-1")));
                Assert.Equal(900, secondInventory.GetCount(MetaItemIds.Gold));
                Assert.Equal(1, secondInventory.GetCount(20001));
                Assert.Equal(0, secondRandom.CallCount);
                Assert.Null(second.LastResult);
                Assert.Equal(0, spy.Count);

                Assert.True(second.TryDraw(1, new OperationId("gacha:restart-2")));
                Assert.Equal(800, secondInventory.GetCount(MetaItemIds.Gold));
                Assert.Equal(2, secondInventory.GetCount(20001));
                Assert.Equal(1, secondRandom.CallCount);
                Assert.Equal(3, spy.Count);
            }
            finally
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, true);
                }
            }
        }

        private static InventoryHandler Open(InventoryCheckpoint checkpoint, CqeBus bus)
        {
            var inventory = new InventoryHandler();
            inventory.RestoreOnce(checkpoint.Load(out string[] receipts), receipts, checkpoint.Save);
            inventory.Register(bus);
            return inventory;
        }

        private static byte[] ValidTable()
        {
            byte[] payload = new byte[4 + (2 * 12)];
            WriteInt32(payload, 0, 2);
            WriteInt32(payload, 4, 20001);
            WriteInt32(payload, 8, 70);
            WriteInt32(payload, 12, 0);
            WriteInt32(payload, 16, 20004);
            WriteInt32(payload, 20, 30);
            WriteInt32(payload, 24, 1);
            return payload;
        }

        private static void WriteInt32(byte[] target, int offset, int value)
        {
            target[offset] = (byte)value;
            target[offset + 1] = (byte)(value >> 8);
            target[offset + 2] = (byte)(value >> 16);
            target[offset + 3] = (byte)(value >> 24);
        }

        private sealed class TableLoader : IBinaryTableLoader
        {
            private readonly byte[] _payload;

            internal TableLoader(byte[] payload)
            {
                _payload = payload;
            }

            public byte[]? Load(string tableName)
            {
                return tableName == TableName ? _payload : null;
            }
        }

        private sealed class ZeroRandomSource : IRandomSource
        {
            internal int CallCount { get; private set; }

            public int NextInt(int minInclusive, int maxExclusive)
            {
                CallCount++;
                return minInclusive;
            }
        }

        private sealed class EventSpy :
            IEventHandler<ItemConsumedEvent>,
            IEventHandler<ItemGrantedEvent>,
            IEventHandler<GachaDrawnEvent>
        {
            internal int Count { get; private set; }

            public void Handle(in ItemConsumedEvent evt) => Count++;

            public void Handle(in ItemGrantedEvent evt) => Count++;

            public void Handle(in GachaDrawnEvent evt) => Count++;
        }
    }
}
