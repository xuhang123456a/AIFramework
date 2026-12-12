#nullable enable
using System;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Gameplay.Turn;
using AIFramework.Contracts.Ports;
using AIFramework.Core.Gameplay;

namespace AIFramework.Adapters.Console
{
    /// <summary>
    /// "卡带巡礼"：通过开放式 <see cref="GameplaySessionHost"/> 与 <see cref="GameplayCartridgeId"/>
    /// 无头跑一遍回合制卡带，验证统一会话契约与开放注册工厂。
    /// </summary>
    internal static class CartridgeShowcase
    {
        /// <summary>依次跑一遍回合制卡带并打印结论。</summary>
        public static void Run(IIOWriter writer, GameplaySessionHost? host = null)
        {
            GameplaySessionHost activeHost = host ?? new GameplaySessionHost(
                new DemoKernelFactory(new MockSpatialWorld(), DemoKernelFactory.DefaultPhases()));

            RunPuzzle(writer, activeHost);
            RunTetris(writer, activeHost);
            RunAutoChess(writer, activeHost);
            RunRhythm(writer, activeHost);
            RunRunner(writer, activeHost);
        }

        private static void RunPuzzle(IIOWriter writer, GameplaySessionHost host)
        {
            if (host.HasActiveSession)
            {
                host.Release();
            }

            IGameplaySession session = host.Begin(
                new GameplayCartridgeId("Puzzle"),
                new GameplayInitData(levelId: 1, randomSeed: 20261120, unitCount: 1));
            var view = (IPuzzleReadView)session;
            var input = (IPuzzleInput)session;

            // 第 1 关内置解法：右 右 右（3 步）。
            input.TryMove(1);
            input.TryMove(1);
            input.TryMove(1);
            session.Step(1f / 60f);

            GameplayResult result = host.EndAndCollect();
            writer.WriteLine("[Puzzle] 关卡=1 步数=" + view.Moves
                + " 解出=" + view.IsSolved + " 归位=" + view.BoxesOnGoal + "/" + view.BoxCount
                + " 胜负=" + result.IsVictory + " 战利品=" + DescribeLoots(result));
        }

        private static void RunTetris(IIOWriter writer, GameplaySessionHost host)
        {
            if (host.HasActiveSession)
            {
                host.Release();
            }

            IGameplaySession session = host.Begin(
                new GameplayCartridgeId("Tetris"),
                new GameplayInitData(levelId: 1, randomSeed: 20261120, unitCount: 0));
            var view = (ITetrisReadView)session;
            var input = (ITetrisInput)session;

            // 硬降 3 块，再跑 2 秒重力；只要能消行/落地不异常就说明状态机稳定。
            for (int i = 0; i < 3; i++)
            {
                input.HardDrop();
                session.Step(0.5f);
            }

            writer.WriteLine("[Tetris] 格数=" + view.FilledCellCount + " 分数=" + view.Score
                + " 消行=" + view.ClearedLines + " 等级=" + view.Level
                + " 当前块=" + view.CurrentKind);
            host.Release();
        }

        private static void RunAutoChess(IIOWriter writer, GameplaySessionHost host)
        {
            if (host.HasActiveSession)
            {
                host.Release();
            }

            IGameplaySession session = host.Begin(
                new GameplayCartridgeId("AutoChess"),
                new GameplayInitData(levelId: 1, randomSeed: 20261120, unitCount: 3));
            var view = (IAutoChessReadView)session;
            var input = (IAutoChessInput)session;

            input.TryPlace(1);
            input.TryPlace(2);
            input.TryPlace(3);
            input.TryMoveUnit(1, 0, 0);
            input.StartBattle();
            session.Step(1f / 60f);

            writer.WriteLine("[AutoChess] 回合=" + view.RoundIndex + " 玩家HP=" + view.PlayerHp
                + " 敌方HP=" + view.EnemyHp + " 战斗已结算=" + view.IsBattleResolved
                + " 玩家单位=" + view.PlayerUnitCount + " 敌方单位=" + view.EnemyUnitCount);
            host.Release();
        }

        private static void RunRhythm(IIOWriter writer, GameplaySessionHost host)
        {
            if (host.HasActiveSession)
            {
                host.Release();
            }

            IGameplaySession session = host.Begin(
                new GameplayCartridgeId("Rhythm"),
                new GameplayInitData(levelId: 1, randomSeed: 20261120, unitCount: 0),
                new RhythmLaunchOptions(autoPlay: true));
            var view = (IRhythmReadView)session;
            var input = (IRhythmInput)session;

            // 自动完美演奏：推进到曲尾。步长必须小于 Perfect 窗口（45ms），
            // 否则自动打点会跨过窗口，变成"漏打判 Miss"。
            for (int i = 0; i < 2000 && !session.IsFinished; i++)
            {
                input.Tick(0.02d);
            }

            writer.WriteLine("[Rhythm] 曲长=" + view.SongLengthSeconds.ToString("F1") + "s 音符=" + view.NoteCount
                + " Perfect=" + view.PerfectCount + " Miss=" + view.MissCount
                + " 最大连击=" + view.MaxCombo + " 准确率=" + view.Accuracy.ToString("P1")
                + " 结束=" + view.IsFinished);
            host.Release();
        }

        private static void RunRunner(IIOWriter writer, GameplaySessionHost host)
        {
            if (host.HasActiveSession)
            {
                host.Release();
            }

            IGameplaySession session = host.Begin(
                new GameplayCartridgeId("Runner"),
                new GameplayInitData(levelId: 1, randomSeed: 20261120, unitCount: 0));
            var view = (IRunnerReadView)session;
            var input = (IRunnerInput)session;

            // 跑 10 秒，途中跳一次、蹲一次；全程 < 500 分说明没赢，只做状态机稳定性演示。
            input.TryJump();
            for (int i = 0; i < 100; i++)
            {
                input.Tick(0.1d);
            }

            writer.WriteLine("[Runner] 距离=" + view.Distance.ToString("F1") + "m 分数=" + view.Score
                + " 速度=" + view.Speed.ToString("F1") + "m/s 障碍=" + view.ObstacleCount
                + " 结束=" + view.IsGameOver);
            host.Release();
        }

        private static string DescribeLoots(GameplayResult result)
        {
            if (result.Loots == null || result.Loots.Count == 0)
            {
                return "无";
            }

            var builder = new System.Text.StringBuilder();
            for (int i = 0; i < result.Loots.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append(',');
                }

                LootItem loot = result.Loots[i];
                builder.Append(loot.ItemId);
                builder.Append('x');
                builder.Append(loot.Count);
            }

            return builder.ToString();
        }
    }
}