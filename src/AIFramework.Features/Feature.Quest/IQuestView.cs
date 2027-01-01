#nullable enable
using System;
using System.Collections.Generic;

namespace AIFramework.Features.Quest
{
    /// <summary>任务面板视图接口：只负责展示与把领取点击抛给 Presenter。</summary>
    public interface IQuestView
    {
        /// <summary>点击领取（参数为任务 ID）。</summary>
        event Action<int>? OnClaimClicked;

        /// <summary>任务列表。</summary>
        void RenderQuests(IReadOnlyList<QuestItemViewData> quests);
    }
}
