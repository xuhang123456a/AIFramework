#nullable enable
using System;
using System.Collections.Generic;

namespace AIFramework.Features.Shop
{
    /// <summary>商店面板视图接口：只负责展示与把点击抛给 Presenter。</summary>
    public interface IShopView
    {
        /// <summary>点击购买（按钮上带商品 ID 参数）。</summary>
        event Action<int>? OnBuyClicked;

        /// <summary>金币数量。</summary>
        void RenderGold(int value);

        /// <summary>商品列表。</summary>
        void RenderItems(IReadOnlyList<ShopItemViewData> items);
    }
}
