#nullable enable
using System;

namespace AIFramework.Features.Gacha
{
    /// <summary>抽卡面板视图接口：只负责展示金币与最近结果，并把单抽/十连点击抛给 Presenter。</summary>
    public interface IGachaView
    {
        /// <summary>点击单抽按钮。</summary>
        event Action? OnDrawOnceClicked;

        /// <summary>点击十连按钮。</summary>
        event Action? OnDrawTenClicked;

        /// <summary>金币数量。</summary>
        void RenderGold(int value);

        /// <summary>最近一次抽卡结果文本（由 Presenter 拼好）。</summary>
        void RenderLastResult(string text);
    }
}
