#nullable enable
using AIFramework.Contracts.Cqe;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Meta;
using AIFramework.Features.Arena;
using AIFramework.Features.Inventory;

namespace AIFramework.Adapters.Unity.Demo
{
    /// <summary>竞技场 Demo 的奖励发放与背包事务提交编排。</summary>
    public static class ArenaDemoSettlement
    {
        public static void Settle(
            AIFrameworkUnityHost host,
            int levelId,
            bool isVictory,
            ArenaReplayScript? script,
            GameSessionId sessionId,
            OperationId operationId)
        {
            if (host == null)
            {
                throw new System.ArgumentNullException(nameof(host));
            }

            using var scope = host.Correlation.Current.IsValid
                ? null
                : host.Correlation.BeginScope(host.Correlation.NextId("arena"));

            LootItem[] rewards = ArenaRules.Rewards(isVictory, script);
            if (rewards.Length == 0 && !operationId.IsDefined)
            {
                host.PublishGameFinished(sessionId, GameplayCartridgeId.Realtime, levelId, isVictory);
                return;
            }

            InventoryHandler inventory = host.Inventory;
            inventory.Execute(operationId, () =>
            {
                foreach (var reward in rewards)
                {
                    host.Bus.Send(new GrantItemCommand(reward.ItemId, reward.Count, MetaReasonTags.GameLoot));
                }
            }, () => host.PublishGameFinished(sessionId, GameplayCartridgeId.Realtime, levelId, isVictory));
        }
    }
}
