using System;
using System.IO;
using AIFramework.Contracts.Cqe;
using AIFramework.Contracts.Meta;
using AIFramework.Features.Shop;
using AIFramework.Features.Tests.Fakes;
using Xunit;

namespace AIFramework.Features.Tests.Shop
{
    public sealed class ShopHandlerTests
    {
        [Theory]
        [InlineData(ShopItemIds.HealthPotion, ShopTestHarness.HealthPotionPrice)]
        [InlineData(ShopItemIds.ReviveToken, ShopTestHarness.ReviveTokenPrice)]
        public void Buy_ExchangesExactPriceAndPublishesAfterCommit(int itemId, int price)
        {
            ShopTestHarness harness = ShopTestHarness.CreateWithDefaultRows();
            harness.Inventory.Seed(MetaItemIds.Gold, price);

            harness.Buy(itemId, 1);

            ExchangeItemsCommand exchange = Assert.Single(harness.Bus.SentOf<ExchangeItemsCommand>());
            Assert.Equal(MetaItemIds.Gold, exchange.CostItemId);
            Assert.Equal(price, exchange.CostCount);
            Assert.Equal(itemId, exchange.GrantItemId);
            Assert.Equal(1, exchange.GrantCount);
            Assert.Equal(MetaReasonTags.ShopExchange, exchange.ReasonTagId);
            Assert.Equal(0, harness.Inventory.GetCount(MetaItemIds.Gold));
            Assert.Equal(1, harness.Inventory.GetCount(itemId));

            ShopItemPurchasedEvent purchased = Assert.Single(harness.Bus.PublishedOf<ShopItemPurchasedEvent>());
            Assert.Equal(itemId, purchased.ItemId);
            Assert.Equal(1, purchased.Count);
            Assert.Equal(MetaItemIds.Gold, purchased.PriceItemId);
            Assert.Equal(price, purchased.PriceCount);
            Assert.Collection(harness.Bus.PublishedEvents,
                evt => Assert.IsType<ItemConsumedEvent>(evt),
                evt => Assert.IsType<ItemGrantedEvent>(evt),
                evt => Assert.IsType<ItemsExchangedEvent>(evt),
                evt => Assert.IsType<ShopItemPurchasedEvent>(evt));
        }

        [Theory]
        [InlineData(ShopTestHarness.HealthPotionPrice - 1, 0)]
        [InlineData(ShopTestHarness.HealthPotionPrice, int.MaxValue)]
        public void Buy_WhenBalanceOrCapacityIsInsufficient_LeavesBothBalancesUntouched(int gold, int items)
        {
            ShopTestHarness harness = ShopTestHarness.CreateWithDefaultRows();
            harness.Inventory.Seed(MetaItemIds.Gold, gold);
            harness.Inventory.Seed(ShopItemIds.HealthPotion, items);

            harness.Buy(ShopItemIds.HealthPotion, 1);

            Assert.Equal(gold, harness.Inventory.GetCount(MetaItemIds.Gold));
            Assert.Equal(items, harness.Inventory.GetCount(ShopItemIds.HealthPotion));
            Assert.Empty(harness.Bus.PublishedEvents);
        }

        [Fact]
        public void Buy_WhenObserverThrows_BothBalancesAndThePurchaseAreAlreadyCommitted()
        {
            ShopTestHarness harness = ShopTestHarness.CreateWithDefaultRows();
            harness.Inventory.Seed(MetaItemIds.Gold, 1000);
            harness.Bus.Subscribe<ItemConsumedEvent>(new ThrowingConsumeObserver(() =>
            {
                Assert.Equal(900, harness.Inventory.GetCount(MetaItemIds.Gold));
                Assert.Equal(1, harness.Inventory.GetCount(ShopItemIds.HealthPotion));
            }));

            Assert.Throws<InvalidOperationException>(() => harness.Buy(ShopItemIds.HealthPotion, 1));

            Assert.Single(harness.Bus.PublishedOf<ItemGrantedEvent>());
            Assert.Single(harness.Bus.PublishedOf<ShopItemPurchasedEvent>());
        }

        [Fact]
        public void Exchange_WithSameItem_UsesCapacityAfterTheDebit()
        {
            ShopTestHarness harness = ShopTestHarness.CreateWithDefaultRows();
            harness.Inventory.Seed(MetaItemIds.Gold, int.MaxValue);
            harness.Bus.Send(new ExchangeItemsCommand(MetaItemIds.Gold, 2, MetaItemIds.Gold, 1, 0));

            Assert.Equal(int.MaxValue - 1, harness.Inventory.GetCount(MetaItemIds.Gold));
            Assert.Single(harness.Bus.PublishedOf<ItemsExchangedEvent>());
            Assert.Empty(harness.Bus.PublishedOf<ShopItemPurchasedEvent>());
        }

        [Theory]
        [InlineData(ShopItemIds.HealthPotion, 0)]
        [InlineData(ShopItemIds.HealthPotion, 2)]
        [InlineData(ShopItemIds.HealthPotion, -1)]
        [InlineData(4242, 1)]
        public void Buy_WithUnknownItemOrInvalidCount_SkipsTheLedger(int itemId, int count)
        {
            ShopTestHarness harness = ShopTestHarness.CreateWithDefaultRows();
            harness.Buy(itemId, count);

            Assert.Single(harness.Bus.SentCommands);
            Assert.Empty(harness.Bus.Queries);
            Assert.Empty(harness.Bus.PublishedEvents);
        }

        private sealed class ThrowingConsumeObserver : IEventHandler<ItemConsumedEvent>
        {
            private readonly Action _assertBalances;

            public ThrowingConsumeObserver(Action assertBalances) => _assertBalances = assertBalances;

            public void Handle(in ItemConsumedEvent evt)
            {
                _assertBalances();
                throw new InvalidOperationException("observer");
            }
        }

        // ---------- 子表加载校验 ----------

        [Fact]
        public void MissingTable_ThrowsInvalidOperationException()
        {
            ShopLoaderStub loader = ShopLoaderStub.Missing();

            InvalidOperationException fromTables = Assert.Throws<InvalidOperationException>(
                () =>
                {
                    new ShopTables(loader);
                });
            Assert.Contains(ShopLoaderStub.TableName, fromTables.Message);

            InvalidOperationException fromHandler = Assert.Throws<InvalidOperationException>(
                () =>
                {
                    new ShopHandler(new RecordingBus(), loader);
                });
            Assert.Contains(ShopLoaderStub.TableName, fromHandler.Message);

            // 两次构造都按名字取同一张子表，没有退化成"随便找一张表"。
            Assert.Equal(2, loader.RequestedTables.Count);
            Assert.All(loader.RequestedTables, name => Assert.Equal(ShopLoaderStub.TableName, name));
        }

        [Fact]
        public void TableLengthMismatch_ThrowsInvalidDataException()
        {
            // 头部声明 1 行，实际写了 2 行：长度 28，期望 4 + 1 * 12 = 16。
            byte[] payload = ShopLoaderStub.BuildPayloadDeclaringRows(
                1,
                new ShopRowFixture(ShopItemIds.HealthPotion, MetaItemIds.Gold, ShopTestHarness.HealthPotionPrice),
                new ShopRowFixture(ShopItemIds.ManaPotion, MetaItemIds.Gold, ShopTestHarness.ManaPotionPrice));
            ShopLoaderStub loader = ShopLoaderStub.Missing().AddTable(payload);

            InvalidDataException fromTables = Assert.Throws<InvalidDataException>(
                () =>
                {
                    new ShopTables(loader);
                });
            Assert.Contains("长度", fromTables.Message);

            Assert.Throws<InvalidDataException>(
                () =>
                {
                    new ShopHandler(new RecordingBus(), loader);
                });
        }

        [Theory]
        [InlineData(0)]
        [InlineData(2)]
        [InlineData(5)]
        public void MalformedHeader_ThrowsInvalidDataException(int payloadLength)
        {
            // 0/2 字节：头部不足 4 字节；5 字节：声明 0 行却多出 1 字节。
            ShopLoaderStub loader = ShopLoaderStub.Missing().AddTable(new byte[payloadLength]);

            Assert.Throws<InvalidDataException>(
                () =>
                {
                    new ShopTables(loader);
                });
        }

        [Fact]
        public void DuplicateItemId_ThrowsInvalidDataException()
        {
            byte[] payload = ShopLoaderStub.BuildPayload(
                new ShopRowFixture(ShopItemIds.HealthPotion, MetaItemIds.Gold, ShopTestHarness.HealthPotionPrice),
                new ShopRowFixture(ShopItemIds.HealthPotion, MetaItemIds.Gold, ShopTestHarness.HealthPotionPrice + 1));
            ShopLoaderStub loader = ShopLoaderStub.Missing().AddTable(payload);

            InvalidDataException exception = Assert.Throws<InvalidDataException>(
                () =>
                {
                    new ShopTables(loader);
                });
            Assert.Contains("重复", exception.Message);
        }

        [Fact]
        public void TablesGet_OutOfRangeIndex_ThrowsArgumentOutOfRangeException()
        {
            ShopTables tables = new ShopTables(ShopLoaderStub.WithRows(ShopTestHarness.DefaultRows()));

            Assert.Equal(3, tables.Count);
            Assert.Equal(ShopItemIds.HealthPotion, tables.Get(0).ItemId);
            Assert.Equal(MetaItemIds.Gold, tables.Get(0).PriceItemId);
            Assert.Equal(ShopTestHarness.HealthPotionPrice, tables.Get(0).PriceCount);

            Assert.Throws<ArgumentOutOfRangeException>(
                () =>
                {
                    tables.Get(3);
                });
            Assert.Throws<ArgumentOutOfRangeException>(
                () =>
                {
                    tables.Get(-1);
                });
        }

        [Fact]
        public void EmptyTable_IsValidButEveryPurchaseIsRejected()
        {
            ShopTestHarness harness = ShopTestHarness.Create(ShopLoaderStub.WithRows());
            harness.Inventory.Seed(MetaItemIds.Gold, 9999);

            Assert.Empty(harness.QueryCatalog().Items);

            harness.Buy(ShopItemIds.HealthPotion, 1);

            Assert.Single(harness.Bus.SentCommands);
            Assert.Empty(harness.Bus.SentOf<ExchangeItemsCommand>());
            Assert.Empty(harness.Bus.PublishedOf<ShopItemPurchasedEvent>());
        }

        // ---------- 目录查询 ----------

        [Fact]
        public void CatalogQuery_ReturnsEveryRowWithItsOwnPrice()
        {
            ShopTestHarness harness = ShopTestHarness.CreateWithDefaultRows();

            ShopCatalogSnapshot snapshot = harness.QueryCatalog();

            Assert.Equal(3, snapshot.Items.Count);
            Assert.Equal(
                new[] { ShopItemIds.HealthPotion, ShopItemIds.ManaPotion, ShopItemIds.ReviveToken },
                ItemIds(snapshot));
            Assert.Equal(
                new[] { MetaItemIds.Gold, MetaItemIds.Gold, MetaItemIds.Gold },
                PriceItemIds(snapshot));
            Assert.Equal(
                new[]
                {
                    ShopTestHarness.HealthPotionPrice,
                    ShopTestHarness.ManaPotionPrice,
                    ShopTestHarness.ReviveTokenPrice,
                },
                PriceCounts(snapshot));

            // 目录查询是只读的：不得顺手发任何指令或事件。
            Assert.Empty(harness.Bus.SentCommands);
            Assert.Empty(harness.Bus.PublishedEvents);
        }

        [Fact]
        public void CatalogQuery_IsStableAcrossCallsAndKeepsPhysicalRowOrder()
        {
            // 行序故意与 itemId 升序相反：若实现"顺手按 itemId 排序"，这里会立刻变红。
            ShopRowFixture[] rows =
            {
                new ShopRowFixture(ShopItemIds.ReviveToken, MetaItemIds.Gold, ShopTestHarness.ReviveTokenPrice),
                new ShopRowFixture(ShopItemIds.HealthPotion, MetaItemIds.Gold, ShopTestHarness.HealthPotionPrice),
            };
            ShopTestHarness harness = ShopTestHarness.Create(ShopLoaderStub.WithRows(rows));

            int[] firstCall = ItemIds(harness.QueryCatalog());
            int[] secondCall = ItemIds(harness.QueryCatalog());

            Assert.Equal(new[] { ShopItemIds.ReviveToken, ShopItemIds.HealthPotion }, firstCall);
            Assert.Equal(firstCall, secondCall);
        }

        // ---------- 构造参数守卫 ----------

        [Fact]
        public void NullBusOrLoader_ThrowsArgumentNullException()
        {
            ShopLoaderStub loader = ShopLoaderStub.WithRows(ShopTestHarness.DefaultRows());

            Assert.Throws<ArgumentNullException>(
                () =>
                {
                    new ShopHandler(null!, loader);
                });
            Assert.Throws<ArgumentNullException>(
                () =>
                {
                    new ShopHandler(new RecordingBus(), null!);
                });

            ShopHandler handler = new ShopHandler(new RecordingBus(), loader);
            Assert.Throws<ArgumentNullException>(
                () =>
                {
                    handler.Register(null!);
                });
        }

        private static int[] ItemIds(ShopCatalogSnapshot snapshot)
        {
            int[] ids = new int[snapshot.Items.Count];
            for (int i = 0; i < ids.Length; i++)
            {
                ids[i] = snapshot.Items[i].ItemId;
            }

            return ids;
        }

        private static int[] PriceItemIds(ShopCatalogSnapshot snapshot)
        {
            int[] ids = new int[snapshot.Items.Count];
            for (int i = 0; i < ids.Length; i++)
            {
                ids[i] = snapshot.Items[i].PriceItemId;
            }

            return ids;
        }

        private static int[] PriceCounts(ShopCatalogSnapshot snapshot)
        {
            int[] prices = new int[snapshot.Items.Count];
            for (int i = 0; i < prices.Length; i++)
            {
                prices[i] = snapshot.Items[i].PriceCount;
            }

            return prices;
        }
    }
}
