using System;
using System.Collections.Generic;
using System.IO;
using AIFramework.Contracts.Cqe;
using AIFramework.Contracts.Meta;
using AIFramework.Core.Cqe;
using AIFramework.Features.Gacha;
using AIFramework.Features.Inventory;
using Xunit;

namespace AIFramework.Features.Tests.Gacha
{
    /// <summary>
    /// 抽卡与真实背包通过事务入口联动的验收：扣费与全部发货要么一起提交，
    /// 要么账本、事件、保底计数和最近结果都不变。
    /// </summary>
    public sealed class GachaTransactionTests
    {
        private const int CommonItemId = GachaFixture.CommonItemId;

        [Fact]
        public void SingleDraw_CommitsInventoryBeforeBroadcastingEvents()
        {
            EventLog log = new EventLog();
            int persistCalls = 0;
            InventoryEntrySnapshot[]? persisted = null;
            TransactionHarness harness = TransactionHarness.Create(
                500,
                new SequenceRandomSource(0),
                (items, receipts) =>
                {
                    persistCalls++;
                    persisted = items;
                },
                log);

            harness.Bus.Send(new DrawGachaCommand(1));

            Assert.Equal(1, persistCalls);
            Assert.NotNull(persisted);
            Assert.Equal(2, persisted!.Length);
            Assert.Equal(400, harness.Inventory.GetCount(MetaItemIds.Gold));
            Assert.Equal(1, harness.Inventory.GetCount(CommonItemId));
            Assert.Equal(1, harness.Handler.PityCounter);
            Assert.NotNull(harness.Handler.LastResult);

            Assert.Equal(3, log.Entries.Count);
            ItemConsumedEvent consumed = Assert.IsType<ItemConsumedEvent>(log.Entries[0]);
            Assert.Equal(MetaItemIds.Gold, consumed.ItemId);
            Assert.Equal(100, consumed.Count);
            ItemGrantedEvent granted = Assert.IsType<ItemGrantedEvent>(log.Entries[1]);
            Assert.Equal(CommonItemId, granted.ItemId);
            Assert.Equal(1, granted.Count);
            GachaDrawnEvent drawn = Assert.IsType<GachaDrawnEvent>(log.Entries[2]);
            Assert.Equal(CommonItemId, drawn.ItemId);
        }

        [Fact]
        public void TenDraw_PersistsOnceAndKeepsAllInventoryEventsBeforeDrawnEvents()
        {
            EventLog log = new EventLog();
            int persistCalls = 0;
            TransactionHarness harness = TransactionHarness.Create(
                900,
                new SequenceRandomSource(0, 0, 0, 99, 0, 0, 0, 0, 0, 0),
                (_, _) => persistCalls++,
                log);

            harness.Bus.Send(new DrawGachaCommand(10));

            Assert.Equal(1, persistCalls);
            Assert.Equal(0, harness.Inventory.GetCount(MetaItemIds.Gold));
            Assert.Equal(9, harness.Inventory.GetCount(GachaFixture.CommonItemId));
            Assert.Equal(1, harness.Inventory.GetCount(GachaFixture.RareItemId));

            Assert.Equal(21, log.Entries.Count);
            Assert.IsType<ItemConsumedEvent>(log.Entries[0]);
            for (int i = 0; i < 10; i++)
            {
                ItemGrantedEvent grant = Assert.IsType<ItemGrantedEvent>(log.Entries[1 + i]);
                Assert.Equal(harness.Handler.LastResult!.Items[i].ItemId, grant.ItemId);
            }

            for (int i = 0; i < 10; i++)
            {
                GachaDrawnEvent drawn = Assert.IsType<GachaDrawnEvent>(log.Entries[11 + i]);
                Assert.Equal(harness.Handler.LastResult!.Items[i].ItemId, drawn.ItemId);
            }
        }

        [Fact]
        public void RejectedGrant_RollsBackConsumeAndLeavesGachaStateUntouched()
        {
            EventLog log = new EventLog();
            int persistCalls = 0;
            TransactionHarness harness = TransactionHarness.Create(
                500,
                new SequenceRandomSource(0),
                (_, _) => persistCalls++,
                log,
                extraItems: new[] { new InventoryEntrySnapshot(CommonItemId, int.MaxValue) });

            harness.Bus.Send(new DrawGachaCommand(1));

            Assert.Equal(0, persistCalls);
            Assert.Equal(500, harness.Inventory.GetCount(MetaItemIds.Gold));
            Assert.Equal(int.MaxValue, harness.Inventory.GetCount(CommonItemId));
            Assert.Null(harness.Handler.LastResult);
            Assert.Equal(0, harness.Handler.PityCounter);
            Assert.Single(log.Entries);
            ItemChangeRejectedEvent rejected = Assert.IsType<ItemChangeRejectedEvent>(log.Entries[0]);
            Assert.Equal(CommonItemId, rejected.ItemId);
        }

        [Fact]
        public void PersistenceFailure_LeavesLedgerEventsAndGachaStateUntouched()
        {
            EventLog log = new EventLog();
            TransactionHarness harness = TransactionHarness.Create(
                500,
                new SequenceRandomSource(0),
                (_, _) => throw new IOException("disk full"),
                log);

            IOException error = Assert.Throws<IOException>(() => harness.Bus.Send(new DrawGachaCommand(1)));
            Assert.Contains("disk full", error.Message);

            Assert.Equal(500, harness.Inventory.GetCount(MetaItemIds.Gold));
            Assert.Equal(0, harness.Inventory.GetCount(CommonItemId));
            Assert.Empty(log.Entries);
            Assert.Null(harness.Handler.LastResult);
            Assert.Equal(0, harness.Handler.PityCounter);
        }

        [Fact]
        public void TryDraw_WithRepeatedOperationId_IsNoOp()
        {
            EventLog log = new EventLog();
            int persistCalls = 0;
            SequenceRandomSource random = new SequenceRandomSource(0);
            TransactionHarness harness = TransactionHarness.Create(
                500, random, (_, _) => persistCalls++, log);
            OperationId operationId = new OperationId("gacha:op-1");

            Assert.True(harness.Handler.TryDraw(1, operationId));
            int eventCount = log.Entries.Count;
            int randomCalls = random.CallCount;

            Assert.False(harness.Handler.TryDraw(1, operationId));

            Assert.Equal(1, persistCalls);
            Assert.Equal(400, harness.Inventory.GetCount(MetaItemIds.Gold));
            Assert.Equal(1, harness.Inventory.GetCount(CommonItemId));
            Assert.Equal(eventCount, log.Entries.Count);
            Assert.Equal(randomCalls, random.CallCount);
            Assert.Equal(1, harness.Handler.PityCounter);
            Assert.NotNull(harness.Handler.LastResult);
        }

        [Fact]
        public void Constructor_WithNullTransaction_ThrowsArgumentNullException()
        {
            ArgumentNullException error = Assert.Throws<ArgumentNullException>(() =>
                new GachaHandler(
                    new CqeBus(),
                    new SequenceRandomSource(0),
                    GachaFixture.DefaultLoader(),
                    null!));
            Assert.Equal("transaction", error.ParamName);
        }

        [Fact]
        public void TryDraw_WithUndefinedOrBlankOperationId_Throws()
        {
            CqeBus bus = new CqeBus();
            var inventory = new InventoryHandler();
            inventory.Seed(MetaItemIds.Gold, 500);
            inventory.Register(bus);
            var handler = new GachaHandler(
                bus,
                new SequenceRandomSource(0, 0),
                GachaFixture.DefaultLoader(),
                inventory);

            Assert.Throws<ArgumentException>(() => handler.TryDraw(1, OperationId.None));
            Assert.Throws<ArgumentException>(() => new OperationId("   "));
            Assert.Throws<ArgumentException>(() => new OperationId(string.Empty));
            Assert.True(handler.TryDraw(1, new OperationId("gacha:op-1")));
            Assert.Equal(400, inventory.GetCount(MetaItemIds.Gold));
        }

        [Fact]
        public void DrawCommand_WithRepeatedOperationId_PersistsOnceAndDifferentIdExecutes()
        {
            EventLog log = new EventLog();
            int persistCalls = 0;
            SequenceRandomSource random = new SequenceRandomSource(0, 0);
            TransactionHarness harness = TransactionHarness.Create(
                500, random, (_, _) => persistCalls++, log);
            OperationId operationId = new OperationId("gacha:cmd-1");

            harness.Bus.Send(new DrawGachaCommand(1, operationId));
            int eventCount = log.Entries.Count;
            int randomCalls = random.CallCount;

            harness.Bus.Send(new DrawGachaCommand(1, operationId));

            Assert.Equal(1, persistCalls);
            Assert.Equal(400, harness.Inventory.GetCount(MetaItemIds.Gold));
            Assert.Equal(1, harness.Inventory.GetCount(CommonItemId));
            Assert.Equal(eventCount, log.Entries.Count);
            Assert.Equal(randomCalls, random.CallCount);
            Assert.Equal(1, harness.Handler.PityCounter);

            harness.Bus.Send(new DrawGachaCommand(1, new OperationId("gacha:cmd-2")));

            Assert.Equal(2, persistCalls);
            Assert.Equal(300, harness.Inventory.GetCount(MetaItemIds.Gold));
            Assert.Equal(2, harness.Inventory.GetCount(CommonItemId));
            Assert.Equal(6, log.Entries.Count);
            Assert.Equal(2, random.CallCount);
            Assert.Equal(2, harness.Handler.PityCounter);
        }

        private sealed class EventLog :
            IEventHandler<ItemConsumedEvent>,
            IEventHandler<ItemGrantedEvent>,
            IEventHandler<ItemChangeRejectedEvent>,
            IEventHandler<GachaDrawnEvent>
        {
            internal List<object> Entries { get; } = new List<object>();

            public void Handle(in ItemConsumedEvent evt) => Entries.Add(evt);

            public void Handle(in ItemGrantedEvent evt) => Entries.Add(evt);

            public void Handle(in ItemChangeRejectedEvent evt) => Entries.Add(evt);

            public void Handle(in GachaDrawnEvent evt) => Entries.Add(evt);
        }

        private sealed class TransactionHarness
        {
            private TransactionHarness(CqeBus bus, InventoryHandler inventory, GachaHandler handler)
            {
                Bus = bus;
                Inventory = inventory;
                Handler = handler;
            }

            internal CqeBus Bus { get; }

            internal InventoryHandler Inventory { get; }

            internal GachaHandler Handler { get; }

            internal static TransactionHarness Create(
                int gold,
                SequenceRandomSource random,
                Action<InventoryEntrySnapshot[], string[]> persist,
                EventLog log,
                InventoryEntrySnapshot[]? extraItems = null)
            {
                CqeBus bus = new CqeBus();
                var inventory = new InventoryHandler();
                var items = new List<InventoryEntrySnapshot> { new InventoryEntrySnapshot(MetaItemIds.Gold, gold) };
                if (extraItems != null)
                {
                    items.AddRange(extraItems);
                }

                inventory.RestoreOnce(items.ToArray(), Array.Empty<string>(), persist);
                inventory.Register(bus);
                bus.Subscribe<ItemConsumedEvent>(log);
                bus.Subscribe<ItemGrantedEvent>(log);
                bus.Subscribe<ItemChangeRejectedEvent>(log);
                bus.Subscribe<GachaDrawnEvent>(log);

                var handler = new GachaHandler(bus, random, GachaFixture.DefaultLoader(), inventory);
                handler.Register(bus);
                return new TransactionHarness(bus, inventory, handler);
            }
        }
    }
}
