#nullable enable
using System;
using System.Collections.Generic;
using AIFramework.Contracts.Cqe;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Meta;
using AIFramework.Contracts.Ports;
using AIFramework.Core.Gameplay;
using AIFramework.Core.Save;
using AIFramework.Features.Inventory;

namespace AIFramework.Adapters.Console.E2e
{
    /// <summary>
    /// 控制台 E2E 场景库：把仓库里真实核心能力（CQE 命令发放、背包查询、回合会话、战利品结算、AISV 存档往返）
    /// 串成一条可断言的无头场景。
    /// </summary>
    public static class ConsoleE2eScenarios
    {
        public const string MainFlowName = "console-main-flow";
        public const int BattleStepLimit = 64;
        public const int SaveSlot = 0;
        public const int GoldItemId = 1001;
        public const int SeedGoldGrantCount = 60;

        public static E2eScenario MainFlow(
            ITimeProvider time,
            ICqeBus bus,
            InventoryHandler inventory,
            GameplaySessionHost host,
            SaveService save)
        {
            if (time == null) throw new ArgumentNullException(nameof(time));
            if (bus == null) throw new ArgumentNullException(nameof(bus));
            if (inventory == null) throw new ArgumentNullException(nameof(inventory));
            if (host == null) throw new ArgumentNullException(nameof(host));
            if (save == null) throw new ArgumentNullException(nameof(save));

            int goldBeforeGrant = 0;
            int busGoldCount = 0;
            GameplayResult? battle = null;
            int goldBeforeSettlement = 0;
            int settlementDelta = 0;

            var steps = new E2eStep[]
            {
                new E2eStep(
                    "总线-命令发放金币",
                    () =>
                    {
                        goldBeforeGrant = inventory.GetCount(GoldItemId);
                        bus.Send(new GrantItemCommand(GoldItemId, SeedGoldGrantCount, MetaReasonTags.GameLoot));
                    },
                    () => inventory.GetCount(GoldItemId) == goldBeforeGrant + SeedGoldGrantCount),

                new E2eStep(
                    "背包-总线查询一致",
                    () =>
                    {
                        busGoldCount = bus.Query<InventoryQueryRequest, InventorySnapshot>(
                            new InventoryQueryRequest(GoldItemId)).Count;
                    },
                    () => busGoldCount >= SeedGoldGrantCount
                        && inventory.GetCount(GoldItemId) == busGoldCount),

                new E2eStep(
                    "战斗-回合会话",
                    () =>
                    {
                        var init = new GameplayInitData(1, 20261120, 3);
                        using var lease = host.BeginOwned(GameplayCartridgeId.Turn, in init);
                        int steps = 0;
                        while (!lease.Session.IsFinished && steps < BattleStepLimit)
                        {
                            lease.Session.Step(1f / 60f);
                            steps++;
                        }

                        battle = lease.EndAndCollect();
                    },
                    () => battle != null
                        && battle.CartridgeId == GameplayCartridgeId.Turn
                        && battle.IsVictory
                        && battle.StepCount > 0),

                new E2eStep(
                    "结算-战利品入包",
                    () =>
                    {
                        goldBeforeSettlement = inventory.GetCount(GoldItemId);
                        settlementDelta = 0;

                        if (battle == null || !battle.TryGetDetail(out CombatOutcome outcome))
                        {
                            return;
                        }

                        IReadOnlyList<LootItem> loots = outcome.Loots;
                        for (int i = 0; i < loots.Count; i++)
                        {
                            LootItem loot = loots[i];
                            if (loot.ItemId == GoldItemId)
                            {
                                settlementDelta += loot.Count;
                            }

                            bus.Send(new GrantItemCommand(loot.ItemId, loot.Count, MetaReasonTags.GameLoot));
                        }
                    },
                    () => battle != null
                        && settlementDelta > 0
                        && inventory.GetCount(GoldItemId) == goldBeforeSettlement + settlementDelta),

                new E2eStep(
                    "存档-写入读回一致",
                    () =>
                    {
                        IReadOnlyList<InventoryEntry> snapshot = inventory.Snapshot();
                        var rows = new InventoryEntrySnapshot[snapshot.Count];
                        for (int i = 0; i < snapshot.Count; i++)
                        {
                            rows[i] = new InventoryEntrySnapshot(snapshot[i].ItemId, snapshot[i].Count);
                        }

                        save.Save(SaveSlot, new SaveEnvelope(SaveService.CurrentVersion, InventorySaveCodec.Encode(rows)));
                    },
                    () => VerifySaveRoundTrip(save, inventory)),
            };

            return new E2eScenario(MainFlowName, steps);
        }

        private static bool VerifySaveRoundTrip(SaveService save, InventoryHandler inventory)
        {
            if (!save.TryLoad(SaveSlot, out SaveEnvelope envelope, out _))
            {
                return false;
            }

            if (!InventorySaveCodec.TryDecode(
                    envelope.Payload, InventorySaveCodec.FormatVersion1, out InventorySaveEntry[] decoded))
            {
                return false;
            }

            IReadOnlyList<InventoryEntry> snapshot = inventory.Snapshot();
            if (decoded.Length != snapshot.Count)
            {
                return false;
            }

            for (int i = 0; i < decoded.Length; i++)
            {
                if (decoded[i].ItemId != snapshot[i].ItemId || decoded[i].Count != snapshot[i].Count)
                {
                    return false;
                }
            }

            return true;
        }
    }
}
