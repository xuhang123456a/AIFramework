#nullable enable
using System;

namespace AIFramework.Contracts.Gameplay.Turn
{
    /// <summary>三消只读视图。</summary>
    public interface IMatch3ReadView
    {
        /// <summary>棋盘宽（列数）。</summary>
        int Width { get; }

        /// <summary>棋盘高（行数）。</summary>
        int Height { get; }

        /// <summary>剩余步数。</summary>
        int MovesLeft { get; }

        /// <summary>当前分数。</summary>
        int Score { get; }

        /// <summary>目标分数。</summary>
        int TargetScore { get; }

        /// <summary>取 (x, y) 的宝石颜色 ID；越界返回 0。</summary>
        int GetGem(int x, int y);
    }

    /// <summary>三消输入端口。</summary>
    public interface IMatch3Input
    {
        /// <summary>交换相邻两格；非相邻/越界/无效交换返回 false（无效交换不消耗步数）。</summary>
        bool TrySwap(int x1, int y1, int x2, int y2);
    }
}
