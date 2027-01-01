#nullable enable
using System;
using System.Collections.Generic;

namespace AIFramework.Features.DailySignIn
{
    /// <summary>签到面板视图接口：只负责展示与把交互抛给 Presenter。</summary>
    public interface ISignInView
    {
        /// <summary>点击当日领取按钮。</summary>
        event Action? OnClaimClicked;

        /// <summary>点击某一格的补签按钮，参数取该格 DayIndex（1..7 的格子序号）；Presenter 会换算成绝对天序号。</summary>
        event Action<int>? OnRetroactiveClicked;

        /// <summary>渲染 7 格（固定长度，顺序即 1..7）。</summary>
        void RenderSlots(IReadOnlyList<SignInSlotViewData> slots);
    }
}
