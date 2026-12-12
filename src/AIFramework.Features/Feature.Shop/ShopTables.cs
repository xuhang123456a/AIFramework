#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using AIFramework.Contracts.Ports;

namespace AIFramework.Features.Shop
{
    /// <summary>
    /// 本切片专属子表入口（<c>TbShopItem</c>）。
    /// 表缺失或校验不过一律显式抛异常，禁止静默按空表继续——空表和"表没打进包"是两件事。
    /// </summary>
    public sealed class ShopTables
    {
        private const string TableNameValue = "TbShopItem";

        private readonly ShopItemDef[] _rows;

        public ShopTables(IBinaryTableLoader loader)
        {
            if (loader == null)
            {
                throw new ArgumentNullException(nameof(loader));
            }

            byte[]? payload = loader.Load(TableNameValue);
            if (payload == null)
            {
                throw new InvalidOperationException("商店子表 '" + TableNameValue + "' 不存在，切片拒绝启用。");
            }

            _rows = Parse(payload);
        }

        /// <summary>子表行数；0 行是合法配置（空商店），不是加载失败。</summary>
        public int Count
        {
            get { return _rows.Length; }
        }

        /// <summary>按行序取第 <paramref name="index"/> 行；越界抛 <see cref="ArgumentOutOfRangeException"/>。</summary>
        public ShopItemDef Get(int index)
        {
            if (index < 0 || index >= _rows.Length)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(index),
                    index,
                    "商品行下标必须落在 0.." + (_rows.Length - 1) + " 之间。");
            }

            return _rows[index];
        }

        private static ShopItemDef[] Parse(byte[] payload)
        {
            TbShopItemRow[] rawRows = TbShopItemReader.Parse(payload);
            ShopItemDef[] rows = new ShopItemDef[rawRows.Length];
            HashSet<int> seenItemIds = new HashSet<int>();
            for (int i = 0; i < rawRows.Length; i++)
            {
                TbShopItemRow raw = rawRows[i];
                int itemId = raw.ItemId;
                int priceItemId = raw.PriceItemId;
                int priceCount = raw.PriceCount;

                if (!seenItemIds.Add(itemId))
                {
                    throw new InvalidDataException("商店子表 itemId 重复：" + itemId + "。");
                }

                rows[i] = new ShopItemDef(itemId, priceItemId, priceCount);
            }

            return rows;
        }
    }
}
