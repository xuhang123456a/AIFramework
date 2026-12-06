#nullable enable
using System;
using AIFramework.Contracts.Cqe;
using AIFramework.Contracts.Meta;
using AIFramework.Contracts.Ports;

namespace AIFramework.Features.Shop
{
    /// <summary>
    /// 商店校验商品及购买数量，背包按一次交换提交库存变更。
    /// 消息收发一律经注入的 <see cref="ICqeBus"/>，禁止直接改背包或货币数量。
    /// </summary>
    public sealed class ShopHandler : ICommandHandler<BuyShopItemCommand>,
                                      IQueryHandler<ShopCatalogQueryRequest, ShopCatalogSnapshot>,
                                      IEventHandler<ItemsExchangedEvent>
    {
        /// <summary>Phase 1 只支持单价购买，数量不为此值一律静默拒绝。</summary>
        private const int SupportedBuyCount = 1;

        private readonly ICqeBus _bus;
        private readonly ShopTables _tables;
        private readonly ShopCatalogSnapshot _catalog;

        public ShopHandler(ICqeBus bus, IBinaryTableLoader loader)
        {
            if (bus == null)
            {
                throw new ArgumentNullException(nameof(bus));
            }

            if (loader == null)
            {
                throw new ArgumentNullException(nameof(loader));
            }

            _bus = bus;
            _tables = new ShopTables(loader);
            _catalog = BuildCatalog(_tables);
        }

        /// <summary>注册命令与目录查询处理器（构造里不自动注册，装配层负责调用）。</summary>
        public void Register(ICqeBus bus)
        {
            if (bus == null)
            {
                throw new ArgumentNullException(nameof(bus));
            }

            bus.RegisterCommandHandler<BuyShopItemCommand>(this);
            bus.RegisterQueryHandler<ShopCatalogQueryRequest, ShopCatalogSnapshot>(this);
            bus.Subscribe<ItemsExchangedEvent>(this);
        }

        /// <summary>校验商店参数后，发出扣款和发货的交换意图。</summary>
        public void Handle(in BuyShopItemCommand command)
        {
            if (command.Count != SupportedBuyCount)
            {
                // Phase 1 没有部分成交，也没有"买 N 件"的价格换算：直接拒绝，不查背包。
                return;
            }

            ShopItemDef def;
            if (!TryFindItem(command.ItemId, out def))
            {
                // 未知商品：静默拒绝，不发指令、不发事件。
                return;
            }

            _bus.Send(new ExchangeItemsCommand(
                def.PriceItemId, def.PriceCount, def.ItemId, SupportedBuyCount, MetaReasonTags.ShopExchange));
        }

        /// <summary>背包提交交换后，广播商店成交事实。</summary>
        public void Handle(in ItemsExchangedEvent evt)
        {
            ExchangeItemsCommand exchange = evt.Exchange;
            if (exchange.ReasonTagId == MetaReasonTags.ShopExchange)
            {
                _bus.Publish(new ShopItemPurchasedEvent(
                    exchange.GrantItemId, exchange.GrantCount, exchange.CostItemId, exchange.CostCount));
            }
        }

        /// <summary>目录查询：返回构造期冻结的快照，顺序等于子表行序。</summary>
        public ShopCatalogSnapshot Handle(in ShopCatalogQueryRequest query)
        {
            return _catalog;
        }

        /// <summary>按 itemId 线性查找商品行；子表已保证 itemId 唯一，找不到返回 <c>false</c>。</summary>
        private bool TryFindItem(int itemId, out ShopItemDef def)
        {
            int count = _tables.Count;
            for (int i = 0; i < count; i++)
            {
                ShopItemDef candidate = _tables.Get(i);
                if (candidate.ItemId == itemId)
                {
                    def = candidate;
                    return true;
                }
            }

            def = default;
            return false;
        }

        /// <summary>构造期把子表整个复制成目录快照；之后每次查询复用同一份（表不可变）。</summary>
        private static ShopCatalogSnapshot BuildCatalog(ShopTables tables)
        {
            ShopItemDef[] items = new ShopItemDef[tables.Count];
            for (int i = 0; i < tables.Count; i++)
            {
                items[i] = tables.Get(i);
            }

            return new ShopCatalogSnapshot(items);
        }
    }
}
