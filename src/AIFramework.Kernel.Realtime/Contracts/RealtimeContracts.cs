#nullable enable
using System;
using System.Collections.Generic;
using AIFramework.Contracts.Numerics;

namespace AIFramework.Contracts.Gameplay
{
    /// <summary>战利品条目：纯数据，供战斗结算输出。</summary>
    public readonly struct LootItem
    {
        public LootItem(int itemId, int count)
        {
            ItemId = itemId;
            Count = count;
        }

        public int ItemId { get; }

        public int Count { get; }
    }

    /// <summary>实时战斗内核输出的通用战斗详情。</summary>
    public sealed class CombatOutcome
    {
        public CombatOutcome(
            int remainingUnits,
            IReadOnlyList<GameplayTag>? triggeredTags,
            IReadOnlyList<LootItem>? loots)
        {
            RemainingUnits = remainingUnits;
            TriggeredTags = triggeredTags ?? Array.Empty<GameplayTag>();
            Loots = loots ?? Array.Empty<LootItem>();
        }

        public int RemainingUnits { get; }

        /// <summary>本局触发过的事件标签（用于局外任务/成就判定）。</summary>
        public IReadOnlyList<GameplayTag> TriggeredTags { get; }

        /// <summary>请求发放的战利品清单。</summary>
        public IReadOnlyList<LootItem> Loots { get; }
    }

    /// <summary>
    /// 强实时沙盒的布场能力：把参战单位与飞行物放进战场（仅允许在 <see cref="IGameplaySession.Step"/> 之外调用）。
    /// </summary>
    public interface IRealtimeSandbox
    {
        /// <summary>本局累计反射次数（诊断用）。</summary>
        int ReflectedCount { get; }

        /// <summary>本局累计打断次数（诊断用）。</summary>
        int InterruptedCount { get; }

        /// <summary>放入一个单位，返回其句柄；槽位耗尽返回无效句柄。</summary>
        UnitHandle SpawnUnit(Vec2 position, float radius, int armorLevel, int hp, GameplayTagMask tags);

        /// <summary>放入一颗飞行物，返回其句柄；槽位耗尽返回无效句柄。</summary>
        ProjectileHandle SpawnProjectile(
            UnitHandle owner,
            Vec2 position,
            Vec2 velocity,
            int damage,
            GameplayTagMask tags);
    }
}
