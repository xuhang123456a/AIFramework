#nullable enable
using System;
using AIFramework.Contracts.Ai;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Numerics;

namespace AIFramework.Features.Arena
{
    public delegate BehaviorAction ArenaEnemyDecision(in Blackboard blackboard);

    /// <summary>从竞技场战场视图构造黑板，并将移动决策提交到下一逻辑帧。</summary>
    public static class ArenaEnemyMotion
    {
        private const float ChaseSpeed = 0.6f;
        private const float ChaseStopRadius = 2f;
        private const float RetreatMaxRadius = 5.5f;
        private const int RetreatHpPercent = 30;

        public static int SubmitMoves(
            ArenaEnemyDecision decide,
            IUnitWorldReadView units,
            IProjectileWorldReadView? projectiles,
            IIntentWriter? intents,
            UnitHandle protagonistHandle,
            int aliveEnemies,
            int wave,
            float stepSeconds, int maxHp = ArenaRules.EnemyHp, int speedPermille = 1000)
        {
            if (!protagonistHandle.IsValid || aliveEnemies <= 0
                || !units.TryGetUnit(protagonistHandle, out UnitReadView protagonist))
            {
                return 0;
            }

            int movedCount = 0;
            int count = units.Count;
            for (int i = 0; i < count; i++)
            {
                UnitReadView enemy = units[i];
                if (enemy.Handle == protagonistHandle || enemy.Hp <= 0)
                {
                    continue;
                }

                int hpPercent = enemy.Hp >= maxHp ? 100 : enemy.Hp * 100 / maxHp;
                float distance = Vec2.Distance(enemy.Position, protagonist.Position);
                var blackboard = new Blackboard(
                    hpPercent, (int)(distance + 0.5f), aliveEnemies,
                    !HasProjectileOwnedBy(projectiles, enemy.Handle), wave, RetreatHpPercent);
                BehaviorAction action = decide(in blackboard);
                if (intents != null)
                {
                    movedCount += SubmitMove(intents, in enemy, in protagonist, action, stepSeconds * (speedPermille / 1000f));
                }
            }

            return movedCount;
        }

        private static int SubmitMove(
            IIntentWriter intents, in UnitReadView enemy, in UnitReadView protagonist, BehaviorAction action, float stepSeconds)
        {
            if (action != BehaviorAction.MoveToward && action != BehaviorAction.MoveAway)
            {
                return 0;
            }

            Vec2 toTarget = protagonist.Position - enemy.Position;
            float distance = toTarget.Length;
            if (distance <= 0.0001f)
            {
                return 0;
            }

            // 沿射线移动，保证敌人留在反射弹路径上。
            Vec2 direction = toTarget / distance;
            float remaining = distance - ChaseStopRadius;
            if (action == BehaviorAction.MoveAway)
            {
                direction = -direction;
                remaining = RetreatMaxRadius - distance;
            }

            float travel = Math.Min(remaining, ChaseSpeed * stepSeconds);
            if (travel <= 0f)
            {
                return 0;
            }

            intents.Submit(new MoveIntent(enemy.Handle, direction * travel));
            return 1;
        }

        private static bool HasProjectileOwnedBy(IProjectileWorldReadView? projectiles, UnitHandle owner)
        {
            if (projectiles == null)
            {
                return false;
            }

            int count = projectiles.Count;
            for (int i = 0; i < count; i++)
            {
                if (projectiles[i].Owner == owner)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
