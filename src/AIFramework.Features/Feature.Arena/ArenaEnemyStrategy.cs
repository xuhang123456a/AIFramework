#nullable enable
using System;
using AIFramework.Contracts.Ai;

namespace AIFramework.Features.Arena
{
    public static class ArenaEnemyStrategy
    {
        public const int TreeId = 9001;

        /// <summary>
        /// 竞技场敌人默认策略（纯数据，可被表驱动配置整体替换）：
        /// <list type="number">
        /// <item>HP 低于撤退门槛 → 远离；</item>
        /// <item>敌人在射程内且冷却就绪 → 攻击；</item>
        /// <item>敌人在射程内但冷却未就绪 → 等待；</item>
        /// <item>其余情况 → 追击。</item>
        /// </list>
        /// 分支顺序就是优先级：撤退 &gt; 攻击 &gt; 等待 &gt; 追击。
        /// </summary>
        public static BehaviorTreeConfig Create()
        {
            BehaviorNodeConfig[] nodes =
            {
                // 根：按 100 → 90 → 80 → 10 的创作优先级排列（实际求值只看数组顺序）。
                new BehaviorNodeConfig(0, BehaviorNodeType.Selector, 0, 0, new[] { 1, 4, 8, 11 }, 0),

                // 1) 低血撤退。
                Sequence(1, 100, 2, 3),
                Condition(BehaviorCondition.HpBelowRetreat, 2),
                Action(BehaviorAction.MoveAway, 3),

                // 2) 射程内且冷却就绪：攻击。
                Sequence(4, 90, 5, 6, 7),
                Condition(BehaviorCondition.EnemyInRange, 5),
                Condition(BehaviorCondition.CooldownReady, 6),
                Action(BehaviorAction.Attack, 7),

                // 3) 射程内但冷却未就绪：等待（避免贴脸空转）。
                Sequence(8, 80, 9, 10),
                Condition(BehaviorCondition.EnemyInRange, 9),
                Action(BehaviorAction.Wait, 10),

                // 4) 兜底：追击。
                Sequence(11, 10, 12, 13),
                Condition(BehaviorCondition.AlwaysSucceed, 12),
                Action(BehaviorAction.MoveToward, 13),
            };

            return new BehaviorTreeConfig(TreeId, nodes, 0);
        }

        private static BehaviorNodeConfig Sequence(int nodeId, int priority, params int[] children)
        {
            return new BehaviorNodeConfig(nodeId, BehaviorNodeType.Sequence, 0, 0, children, priority);
        }

        private static BehaviorNodeConfig Condition(BehaviorCondition condition, int nodeId)
        {
            return new BehaviorNodeConfig(nodeId, BehaviorNodeType.Condition, (int)condition, 0, Array.Empty<int>(), 0);
        }

        private static BehaviorNodeConfig Action(BehaviorAction action, int nodeId)
        {
            return new BehaviorNodeConfig(nodeId, BehaviorNodeType.Action, 0, (int)action, Array.Empty<int>(), 0);
        }
    }
}
