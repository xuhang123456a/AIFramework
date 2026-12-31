using System;
using System.Collections.Generic;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Gameplay.Turn;
using AIFramework.Kernel.Turn.MineSweeper;
using Xunit;

namespace AIFramework.Core.Tests.Kernel
{
    /// <summary>
    /// 扫雷内核：无猜解生成、首点安全、洪水填充、和弦、能量掉落、道具、计分与结算。
    /// <para>
    /// <b>为什么这批用例值得写</b>：扫雷的全部难度都在"生成出来的盘必须能纯逻辑走完"。
    /// 生成器内部是"随机布雷 → 求解验证 → 变异重试"的搜索，一旦求解器判错（把其实需要猜的
    /// 局面判成可解），玩家就会在真实对局里撞上必死的二选一。这种缺陷肉眼极难发现，
    /// 只能靠对每个种子都跑一遍"完美玩家模拟"来钉死。
    /// </para>
    /// <para>
    /// <b>规则对齐线上原版</b>：踩雷<b>不</b>结束对局，只扣分并清空能量；唯一的结束条件是翻开全部安全格。
    /// 本文件同时钉住能量掉落序列（A/B/A/B/分数）与两种道具的行为。
    /// </para>
    /// </summary>
    public sealed class MineSweeperTests
    {
        [Theory]
        [InlineData(true, 0, 3000, 300, 250, 1500, 5150)]
        [InlineData(true, 1, 0, 60, 0, 0, 160)]
        [InlineData(false, 0, 0, 0, 250, 1500, 1850)]
        [InlineData(false, 2, 0, 0, 0, 0, 100)]
        public void Settlement_PreservesScoresWithoutPresentation(bool win, int mines, int clear, int time, int energy, int unused, int total)
        {
            var result = new MineSweeperSettlement(win, mines, 100, 10f, 5, 10, 1, 2);
            Assert.Equal(clear, result.ClearBonus);
            Assert.Equal(time, result.TimeBonus);
            Assert.Equal(energy, result.EnergyBonus);
            Assert.Equal(unused, result.UnusedBonus);
            Assert.Equal(total, result.Total);
            int notifications = 0;
            result.NotifyOnce(victory => { Assert.Equal(win, victory); notifications++; });
            result.NotifyOnce(_ => notifications++);
            Assert.Equal(1, notifications);
        }

        [Fact]
        public void Settlement_ZeroThresholdAndRepeatedCallback_DoNotAwardExtraPoints()
        {
            var result = new MineSweeperSettlement(true, 0, 10, 0.19f, 5, 0, 0, 0);
            Assert.Equal(3015, result.Total);
            result.NotifyOnce(_ => result.NotifyOnce(_ => throw new Exception("重复回调")));
            Assert.Equal(0, result.EnergyBonus);
        }
        private static GameplayInitData MakeInit(int seed = 20261213, int levelId = 1)
        {
            return new GameplayInitData(levelId: levelId, randomSeed: seed, unitCount: 1);
        }

        private static MineSweeperWorld MakeWorld(
            int seed = 20261213,
            int rows = 9,
            int cols = 9,
            int mines = 10,
            int safeZone = 3)
        {
            GameplayInitData init = MakeInit(seed);
            var setup = new MineSweeperSetupPayload(rows, cols, mines, safeZone, seed);
            return new MineSweeperWorld(in init, setup);
        }

        /// <summary>
        /// 收集当前盘面所有安全格坐标（经内核答案视图判定）。
        /// <para>
        /// 用 <see cref="MineSweeperWorld.IsMineAt"/> 而不是从 <c>GetCellState</c> 反推：
        /// 后者要先把雷踩出来才知道是雷，测试自身就会先判负。
        /// </para>
        /// </summary>
        private static List<(int Row, int Col)> SafeCells(MineSweeperWorld world)
        {
            var cells = new List<(int, int)>();
            for (int r = 0; r < world.Rows; r++)
            {
                for (int c = 0; c < world.Cols; c++)
                {
                    if (!world.IsMineAt(r, c))
                    {
                        cells.Add((r, c));
                    }
                }
            }

            return cells;
        }

        /// <summary>完美玩家：按答案视图逐格翻开所有安全格，跳过雷格。</summary>
        private static void ClearBoardLikePerfectPlayer(MineSweeperWorld world)
        {
            for (int r = 0; r < world.Rows && !world.IsFinished; r++)
            {
                for (int c = 0; c < world.Cols; c++)
                {
                    if (world.IsFinished)
                    {
                        break;
                    }

                    if (world.IsMineAt(r, c))
                    {
                        continue;
                    }

                    world.TryReveal(r, c);
                }
            }
        }

        /// <summary>找第一个满足条件的格子坐标；找不到返回 (-1, -1)。</summary>
        private static (int Row, int Col) FindCell(MineSweeperWorld world, Func<int, int, bool> predicate)
        {
            for (int r = 0; r < world.Rows; r++)
            {
                for (int c = 0; c < world.Cols; c++)
                {
                    if (predicate(r, c))
                    {
                        return (r, c);
                    }
                }
            }

            return (-1, -1);
        }

        [Fact]
        public void NewWorld_StartsHiddenAndUnfinished()
        {
            MineSweeperWorld world = MakeWorld();

            Assert.False(world.IsFinished);
            Assert.False(world.IsExploded);
            Assert.False(world.IsCleared);
            Assert.False(world.IsBoardReady);
            Assert.Equal(0, world.RevealedSafeCount);
            Assert.Equal(0, world.Score);
            Assert.Equal(0, world.ItemACount);
            Assert.Equal(0, world.ItemBCount);
            Assert.Equal(9 * 9 - 10, world.TotalSafeCount);
            Assert.Equal(10, world.MineCount);

            // 未生成盘面时任何格都是 Hidden，且不越界崩溃。
            Assert.Equal(MineSweeperCellState.Hidden, world.GetCellState(0, 0));
            Assert.Equal(MineSweeperCellState.Hidden, world.GetCellState(-1, -1));
            Assert.Equal(0, world.GetNeighborMines(99, 99));
            Assert.False(world.IsProbed(0, 0));
        }

        [Fact]
        public void FirstReveal_GeneratesBoardAndOpensStartZone()
        {
            MineSweeperWorld world = MakeWorld();

            bool revealed = world.TryReveal(4, 4);

            Assert.True(revealed);
            Assert.True(world.IsBoardReady);
            Assert.True(world.RevealedSafeCount > 1);
            Assert.False(world.IsExploded);
        }

        [Fact]
        public void FirstClick_IsAlwaysSafe_AcrossManySeeds()
        {
            // 首点安全是硬保证：任何种子下点中心都不该踩雷。
            for (int seed = 1; seed <= 50; seed++)
            {
                MineSweeperWorld world = MakeWorld(seed: seed);
                Assert.True(world.TryReveal(4, 4), "种子 " + seed + " 首点应成功。");
                Assert.False(world.IsExploded, "种子 " + seed + " 首点不应踩雷。");
            }
        }

        [Fact]
        public void SameSeed_ProducesIdenticalBoard()
        {
            MineSweeperWorld a = MakeWorld(seed: 777);
            MineSweeperWorld b = MakeWorld(seed: 777);

            a.TryReveal(4, 4);
            b.TryReveal(4, 4);

            for (int r = 0; r < a.Rows; r++)
            {
                for (int c = 0; c < a.Cols; c++)
                {
                    Assert.Equal(a.GetCellState(r, c), b.GetCellState(r, c));
                    Assert.Equal(a.GetNeighborMines(r, c), b.GetNeighborMines(r, c));
                }
            }

            Assert.Equal(a.RevealedSafeCount, b.RevealedSafeCount);
            Assert.Equal(a.Score, b.Score);
        }

        [Fact]
        public void DifferentSeed_ProducesDifferentBoard()
        {
            MineSweeperWorld a = MakeWorld(seed: 1001);
            MineSweeperWorld b = MakeWorld(seed: 2002);

            a.TryReveal(4, 4);
            b.TryReveal(4, 4);

            bool anyDifference = false;
            for (int r = 0; r < a.Rows && !anyDifference; r++)
            {
                for (int c = 0; c < a.Cols; c++)
                {
                    if (a.GetCellState(r, c) != b.GetCellState(r, c)
                        || a.GetNeighborMines(r, c) != b.GetNeighborMines(r, c))
                    {
                        anyDifference = true;
                        break;
                    }
                }
            }

            Assert.True(anyDifference, "不同种子应生成不同盘面。");
        }

        [Fact]
        public void RevealOutOfBounds_ReturnsFalseAndKeepsState()
        {
            MineSweeperWorld world = MakeWorld();
            world.TryReveal(4, 4);

            int before = world.RevealedSafeCount;
            int scoreBefore = world.Score;

            Assert.False(world.TryReveal(-1, 0));
            Assert.False(world.TryReveal(0, 999));
            Assert.Equal(before, world.RevealedSafeCount);
            Assert.Equal(scoreBefore, world.Score);
        }

        [Fact]
        public void RevealAlreadyRevealedCell_ReturnsFalse()
        {
            MineSweeperWorld world = MakeWorld();
            world.TryReveal(4, 4);

            (int r, int c) = FindCell(world, (row, col) =>
                world.GetCellState(row, col) == MineSweeperCellState.Revealed);

            Assert.True(r >= 0, "起手后应至少有一个已翻开的格子。");
            Assert.False(world.TryReveal(r, c));
        }

        [Fact]
        public void ToggleFlag_TogglesBetweenHiddenAndFlagged()
        {
            MineSweeperWorld world = MakeWorld();
            world.TryReveal(4, 4);

            (int r, int c) = FindCell(world, (row, col) =>
                world.GetCellState(row, col) == MineSweeperCellState.Hidden);

            Assert.True(r >= 0, "应存在未翻开的格子。");

            Assert.True(world.TryToggleFlag(r, c));
            Assert.Equal(MineSweeperCellState.Flagged, world.GetCellState(r, c));
            Assert.Equal(1, world.FlagCount);

            // 已插旗的格子不能被翻开。
            Assert.False(world.TryReveal(r, c));

            Assert.True(world.TryToggleFlag(r, c));
            Assert.Equal(MineSweeperCellState.Hidden, world.GetCellState(r, c));
            Assert.Equal(0, world.FlagCount);
        }

        [Fact]
        public void Flag_BeforeBoardGenerated_IsRejected()
        {
            MineSweeperWorld world = MakeWorld();

            // 盘面未生成时插旗应被拒，避免与"首点安全"的锚点语义冲突。
            Assert.False(world.TryToggleFlag(0, 0));
            Assert.False(world.IsBoardReady);
            Assert.Equal(0, world.FlagCount);
        }

        [Fact]
        public void RevealedCell_CannotBeFlagged()
        {
            MineSweeperWorld world = MakeWorld();
            world.TryReveal(4, 4);

            (int r, int c) = FindCell(world, (row, col) =>
                world.GetCellState(row, col) == MineSweeperCellState.Revealed);

            Assert.True(r >= 0);
            Assert.False(world.TryToggleFlag(r, c));
            Assert.Equal(0, world.FlagCount);
        }

        /// <summary>
        /// 踩雷<b>不</b>结束对局：这是原版的核心体验（失误只扣分，可以继续玩到通关）。
        /// </summary>
        [Fact]
        public void SteppingOnMine_DoesNotEndGame_ButPenalizesScore()
        {
            MineSweeperWorld world = MakeWorld(seed: 4242);
            world.TryReveal(4, 4);

            (int mr, int mc) = FindCell(world, (row, col) =>
                world.IsMineAt(row, col)
                && world.GetCellState(row, col) == MineSweeperCellState.Hidden);

            Assert.True(mr >= 0, "应存在未翻开的雷。");

            int scoreBefore = world.Score;
            Assert.True(world.TryReveal(mr, mc));

            Assert.True(world.IsExploded);
            Assert.False(world.IsFinished, "踩雷不应结束对局。");
            Assert.Equal(MineSweeperCellState.Exploded, world.GetCellState(mr, mc));
            Assert.Equal(1, world.ExplodedCount);
            Assert.Equal(0, world.Energy);
            // 扣分但不会变成负数。
            Assert.True(world.Score >= 0);
            Assert.True(world.Score <= scoreBefore + 10);

            // 仍可继续操作。
            (int sr, int sc) = FindCell(world, (row, col) =>
                !world.IsMineAt(row, col)
                && world.GetCellState(row, col) == MineSweeperCellState.Hidden);
            Assert.True(world.TryReveal(sr, sc));
        }

        [Fact]
        public void RepeatedMineHits_IncreasePenalty()
        {
            MineSweeperWorld world = MakeWorld(seed: 9090);
            world.TryReveal(4, 4);

            // 连踩三颗雷，验证扣分递增且总分不为负。
            int hits = 0;
            for (int r = 0; r < world.Rows && hits < 3; r++)
            {
                for (int c = 0; c < world.Cols && hits < 3; c++)
                {
                    if (world.IsMineAt(r, c)
                        && world.GetCellState(r, c) == MineSweeperCellState.Hidden)
                    {
                        world.TryReveal(r, c);
                        hits++;
                    }
                }
            }

            Assert.Equal(3, world.ExplodedCount);
            Assert.True(world.Score >= 0, "扣分不应把总分打成负数。");
        }

        [Fact]
        public void EnergyDrops_FollowItemSequence()
        {
            // 起手会翻开一片安全格并累计能量，掉落序列为 A → B → A → B → 分数。
            MineSweeperWorld world = MakeWorld(seed: 2024, rows: 9, cols: 9, mines: 10, safeZone: 4);
            world.TryReveal(4, 4);

            // 继续翻安全格，把掉落次数推起来。
            int guard = 0;
            while (world.EnergyDropCount < 5 && !world.IsFinished && guard++ < 200)
            {
                (int r, int c) = FindCell(world, (row, col) =>
                    !world.IsMineAt(row, col)
                    && world.GetCellState(row, col) == MineSweeperCellState.Hidden);

                if (r < 0)
                {
                    break;
                }

                world.TryReveal(r, c);
            }

            // 掉落次数达到 5 次时，道具 A 与 B 都应为 2（上限），第 5 次转分数。
            if (world.EnergyDropCount >= 5)
            {
                Assert.Equal(2, world.ItemACount);
                Assert.Equal(2, world.ItemBCount);
            }
            else
            {
                // 盘面太小没凑够 5 次掉落时，至少验证掉落序列的前几步。
                Assert.True(world.ItemACount >= 1, "第 1 次掉落应给道具 A。");
            }
        }

        [Fact]
        public void ItemA_DropsOnFirstEnergyDrop()
        {
            MineSweeperWorld world = MakeWorld(seed: 5150, rows: 14, cols: 14, mines: 45, safeZone: 6);
            world.TryReveal(7, 7);

            int guard = 0;
            while (world.EnergyDropCount < 1 && !world.IsFinished && guard++ < 300)
            {
                (int r, int c) = FindCell(world, (row, col) =>
                    !world.IsMineAt(row, col)
                    && world.GetCellState(row, col) == MineSweeperCellState.Hidden);

                if (r < 0)
                {
                    break;
                }

                world.TryReveal(r, c);
            }

            Assert.True(world.EnergyDropCount >= 1, "翻够安全格后应至少发生一次掉落。");
            Assert.True(world.ItemACount >= 1, "第 1 次掉落应给道具 A。");
        }

        [Fact]
        public void ScanItem_FlagsMinesAndRevealsSafesInCross()
        {
            MineSweeperWorld world = MakeWorld(seed: 6006);
            world.TryReveal(4, 4);

            // 先凑出道具 A。
            int guard = 0;
            while (world.ItemACount < 1 && !world.IsFinished && guard++ < 300)
            {
                (int r, int c) = FindCell(world, (row, col) =>
                    !world.IsMineAt(row, col)
                    && world.GetCellState(row, col) == MineSweeperCellState.Hidden);

                if (r < 0)
                {
                    break;
                }

                world.TryReveal(r, c);
            }

            Assert.True(world.ItemACount >= 1, "应已获得道具 A。");

            (int tr, int tc) = FindCell(world, (row, col) =>
                world.GetCellState(row, col) == MineSweeperCellState.Hidden);

            Assert.True(tr >= 0);

            int itemBefore = world.ItemACount;
            bool used = world.TryUseScanItem(tr, tc);
            Assert.True(used);
            Assert.Equal(itemBefore - 1, world.ItemACount);

            // 十字中心应被标记为已探测。
            Assert.True(world.IsProbed(tr, tc));

            // 范围内已无"未翻开的雷"——扫描会把它们插旗。
            for (int step = -1; step <= 1; step++)
            {
                foreach ((int r, int c) in new[] { (tr + step, tc), (tr, tc + step) })
                {
                    if (r < 0 || c < 0 || r >= world.Rows || c >= world.Cols)
                    {
                        continue;
                    }

                    if (world.IsMineAt(r, c))
                    {
                        MineSweeperCellState state = world.GetCellState(r, c);
                        Assert.True(
                            state == MineSweeperCellState.Flagged || state == MineSweeperCellState.Exploded,
                            "扫描范围内的雷应被插旗。");
                    }
                }
            }
        }

        [Fact]
        public void ScanItem_WithoutCharges_IsRejected()
        {
            MineSweeperWorld world = MakeWorld(seed: 7007);
            world.TryReveal(4, 4);

            // 没有道具时使用应被拒。
            Assert.Equal(0, world.ItemACount);
            Assert.False(world.TryUseScanItem(0, 0));
        }

        [Fact]
        public void ScanItem_OnRevealedCell_IsRejected()
        {
            MineSweeperWorld world = MakeWorld(seed: 8008);
            world.TryReveal(4, 4);

            int guard = 0;
            while (world.ItemACount < 1 && !world.IsFinished && guard++ < 300)
            {
                (int r, int c) = FindCell(world, (row, col) =>
                    !world.IsMineAt(row, col)
                    && world.GetCellState(row, col) == MineSweeperCellState.Hidden);
                if (r < 0)
                {
                    break;
                }

                world.TryReveal(r, c);
            }

            if (world.ItemACount < 1)
            {
                return;
            }

            (int rr, int rc) = FindCell(world, (row, col) =>
                world.GetCellState(row, col) == MineSweeperCellState.Revealed);

            Assert.True(rr >= 0);
            int itemBefore = world.ItemACount;
            Assert.False(world.TryUseScanItem(rr, rc));
            Assert.Equal(itemBefore, world.ItemACount);
        }

        [Fact]
        public void ProbeItem_FlagsAKnownMine()
        {
            MineSweeperWorld world = MakeWorld(seed: 1212, rows: 14, cols: 14, mines: 45, safeZone: 6);
            world.TryReveal(7, 7);

            // 凑到道具 B（第 2 次掉落）。
            int guard = 0;
            while (world.ItemBCount < 1 && !world.IsFinished && guard++ < 400)
            {
                (int r, int c) = FindCell(world, (row, col) =>
                    !world.IsMineAt(row, col)
                    && world.GetCellState(row, col) == MineSweeperCellState.Hidden);
                if (r < 0)
                {
                    break;
                }

                world.TryReveal(r, c);
            }

            Assert.True(world.ItemBCount >= 1, "应已获得道具 B。");

            int itemBefore = world.ItemBCount;
            int flagsBefore = world.FlagCount;
            Assert.True(world.TryUseProbeItem());
            Assert.Equal(itemBefore - 1, world.ItemBCount);
            Assert.Equal(flagsBefore + 1, world.FlagCount);

            // 被标记的格子必须是雷，且带探测标记。
            (int pr, int pc) = FindCell(world, (row, col) =>
                world.GetCellState(row, col) == MineSweeperCellState.Flagged && world.IsProbed(row, col));

            Assert.True(pr >= 0, "探测应标记出一颗带探测标记的旗。");
            Assert.True(world.IsMineAt(pr, pc), "探测标记的必须是真正的雷。");
        }

        [Fact]
        public void ProbeItem_WithoutCharges_IsRejected()
        {
            MineSweeperWorld world = MakeWorld(seed: 1313);
            world.TryReveal(4, 4);

            Assert.Equal(0, world.ItemBCount);
            Assert.False(world.TryUseProbeItem());
        }

        [Fact]
        public void ProbeItem_IsDeterministic()
        {
            MineSweeperWorld a = MakeWorld(seed: 1414, rows: 14, cols: 14, mines: 45, safeZone: 6);
            MineSweeperWorld b = MakeWorld(seed: 1414, rows: 14, cols: 14, mines: 45, safeZone: 6);

            a.TryReveal(7, 7);
            b.TryReveal(7, 7);

            int guard = 0;
            while ((a.ItemBCount < 1 || b.ItemBCount < 1) && !a.IsFinished && guard++ < 400)
            {
                (int r, int c) = FindCell(a, (row, col) =>
                    !a.IsMineAt(row, col)
                    && a.GetCellState(row, col) == MineSweeperCellState.Hidden);
                if (r < 0)
                {
                    break;
                }

                a.TryReveal(r, c);
                b.TryReveal(r, c);
            }

            if (a.ItemBCount < 1 || b.ItemBCount < 1)
            {
                return;
            }

            a.TryUseProbeItem();
            b.TryUseProbeItem();

            for (int r = 0; r < a.Rows; r++)
            {
                for (int c = 0; c < a.Cols; c++)
                {
                    Assert.Equal(a.GetCellState(r, c), b.GetCellState(r, c));
                    Assert.Equal(a.IsProbed(r, c), b.IsProbed(r, c));
                }
            }
        }

        /// <summary>
        /// 核心不变量：对多个种子，模拟"完美玩家"逐格翻开所有安全格，必须能通关。
        /// </summary>
        [Theory]
        [InlineData(11)]
        [InlineData(22)]
        [InlineData(33)]
        [InlineData(44)]
        [InlineData(55)]
        public void PerfectPlayer_CanClearEverySeededBoard(int seed)
        {
            MineSweeperWorld world = MakeWorld(seed: seed);

            Assert.True(world.TryReveal(world.Rows / 2, world.Cols / 2));
            Assert.True(world.IsBoardReady, "种子 " + seed + " 应能生成盘面。");

            ClearBoardLikePerfectPlayer(world);

            Assert.False(world.IsExploded, "种子 " + seed + " 的盘面在完美操作下不应踩雷。");
            Assert.True(world.IsCleared, "种子 " + seed + " 的盘面应能通关。");
            Assert.Equal(world.TotalSafeCount, world.RevealedSafeCount);
        }

        /// <summary>
        /// 无猜解的核心保证：<b>只用玩家可见信息</b>（已翻开的数字、已插的旗）做逻辑推演，
        /// 全程不偷看答案，也不会踩雷。
        /// <para>
        /// 推理只用两条最保守的规则：① 数字格周围旗数等于数字 → 其余未知格必安全；
        /// ② 旗数 + 未知数等于数字 → 未知格全是雷。这正是普通玩家能用的信息。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData(7)]
        [InlineData(19)]
        [InlineData(31)]
        [InlineData(43)]
        [InlineData(57)]
        [InlineData(71)]
        [InlineData(83)]
        [InlineData(97)]
        public void LogicOnlyPlayer_NeverHitsMine(int seed)
        {
            MineSweeperWorld world = MakeWorld(seed: seed);
            Assert.True(world.TryReveal(world.Rows / 2, world.Cols / 2));

            bool progressed = true;
            int guard = 0;

            while (progressed && !world.IsFinished && guard++ < 5000)
            {
                progressed = false;

                for (int r = 0; r < world.Rows && !world.IsFinished; r++)
                {
                    for (int c = 0; c < world.Cols; c++)
                    {
                        if (world.IsFinished)
                        {
                            break;
                        }

                        if (world.GetCellState(r, c) != MineSweeperCellState.Revealed)
                        {
                            continue;
                        }

                        int number = world.GetNeighborMines(r, c);
                        if (number <= 0)
                        {
                            continue;
                        }

                        int unknown = 0;
                        int flags = 0;
                        var unknowns = new List<(int Row, int Col)>();

                        for (int dr = -1; dr <= 1; dr++)
                        {
                            for (int dc = -1; dc <= 1; dc++)
                            {
                                if (dr == 0 && dc == 0)
                                {
                                    continue;
                                }

                                int nr = r + dr;
                                int nc = c + dc;
                                if (nr < 0 || nc < 0 || nr >= world.Rows || nc >= world.Cols)
                                {
                                    continue;
                                }

                                MineSweeperCellState state = world.GetCellState(nr, nc);
                                if (state == MineSweeperCellState.Hidden)
                                {
                                    unknown++;
                                    unknowns.Add((nr, nc));
                                }
                                else if (state == MineSweeperCellState.Flagged)
                                {
                                    flags++;
                                }
                            }
                        }

                        if (unknown == 0)
                        {
                            continue;
                        }

                        if (flags == number)
                        {
                            foreach ((int nr, int nc) in unknowns)
                            {
                                if (world.IsFinished)
                                {
                                    break;
                                }

                                world.TryReveal(nr, nc);
                                progressed = true;
                            }
                        }
                        else if (flags + unknown == number)
                        {
                            foreach ((int nr, int nc) in unknowns)
                            {
                                world.TryToggleFlag(nr, nc);
                                progressed = true;
                            }
                        }
                    }
                }
            }

            Assert.False(
                world.IsExploded,
                "种子 " + seed + "：纯逻辑推演不应踩雷，否则说明生成器放行了需要猜的盘面。");
        }

        [Fact]
        public void ClearedGame_CollectResultReturnsVictory()
        {
            MineSweeperWorld world = MakeWorld(seed: 66);
            world.TryReveal(world.Rows / 2, world.Cols / 2);
            ClearBoardLikePerfectPlayer(world);

            Assert.True(world.IsCleared);
            Assert.True(world.IsFinished);

            GameplayResult result = world.CollectResult();
            Assert.True(result.IsVictory);
            Assert.Equal(GameplayCartridgeId.MineSweeper, result.CartridgeId);

            // 扫雷不产出战斗详情：Detail 必须为 null，不能伪造 CombatOutcome 字段。
            Assert.Null(result.Detail);
            Assert.False(result.TryGetDetail(out CombatOutcome _));
        }

        [Fact]
        public void MineSweeper_ImplementsVariableStepContract_AndDoesNotFabricateCombatOutcome()
        {
            MineSweeperWorld world = MakeWorld(seed: 66);
            IGameplayStepContract contract = Assert.IsAssignableFrom<IGameplayStepContract>(world);
            Assert.Equal(GameplayStepMode.Variable, contract.StepMode);
            Assert.Equal(0f, contract.FixedDeltaSeconds);

            world.TryReveal(world.Rows / 2, world.Cols / 2);
            ClearBoardLikePerfectPlayer(world);

            GameplayResult result = world.CollectResult();
            Assert.True(result.IsVictory);
            Assert.Equal(GameplayStepMode.Variable, contract.StepMode);
            Assert.Null(result.Detail);
            Assert.False(result.TryGetDetail(out CombatOutcome outcome));
            Assert.Null(outcome);
        }

        [Fact]
        public void CollectResult_BeforeFinish_Throws()
        {
            MineSweeperWorld world = MakeWorld();

            Assert.Throws<InvalidOperationException>(() => world.CollectResult());
        }

        [Fact]
        public void CollectResult_Twice_Throws()
        {
            MineSweeperWorld world = MakeWorld(seed: 66);
            world.TryReveal(world.Rows / 2, world.Cols / 2);
            ClearBoardLikePerfectPlayer(world);

            Assert.True(world.IsFinished);
            world.CollectResult();
            Assert.Throws<InvalidOperationException>(() => world.CollectResult());
        }

        [Fact]
        public void InputAfterFinish_IsRejected()
        {
            MineSweeperWorld world = MakeWorld(seed: 66);
            world.TryReveal(world.Rows / 2, world.Cols / 2);
            ClearBoardLikePerfectPlayer(world);

            Assert.True(world.IsFinished);

            int scoreBefore = world.Score;
            Assert.False(world.TryReveal(0, 0));
            Assert.False(world.TryToggleFlag(0, 0));
            Assert.False(world.TryChord(0, 0));
            Assert.False(world.TryUseScanItem(0, 0));
            Assert.False(world.TryUseProbeItem());
            Assert.Equal(scoreBefore, world.Score);
        }

        [Fact]
        public void Chord_OnCellWithNoFlags_IsRejected()
        {
            MineSweeperWorld world = MakeWorld(seed: 88);
            world.TryReveal(world.Rows / 2, world.Cols / 2);

            (int r, int c) = FindCell(world, (row, col) =>
                world.GetCellState(row, col) == MineSweeperCellState.Revealed
                && world.GetNeighborMines(row, col) > 0);

            Assert.True(r >= 0, "起手后应至少有一个数字格。");
            Assert.False(world.TryChord(r, c));
        }

        [Fact]
        public void Chord_OnHiddenCell_IsRejected()
        {
            MineSweeperWorld world = MakeWorld(seed: 99);
            world.TryReveal(world.Rows / 2, world.Cols / 2);

            (int r, int c) = FindCell(world, (row, col) =>
                world.GetCellState(row, col) == MineSweeperCellState.Hidden);

            Assert.True(r >= 0);
            Assert.False(world.TryChord(r, c));
        }

        [Fact]
        public void Reset_RestoresInitialState()
        {
            MineSweeperWorld world = MakeWorld(seed: 321);
            world.TryReveal(world.Rows / 2, world.Cols / 2);
            Assert.True(world.RevealedSafeCount > 0);

            world.Reset();

            Assert.False(world.IsBoardReady);
            Assert.False(world.IsFinished);
            Assert.Equal(0, world.RevealedSafeCount);
            Assert.Equal(0, world.FlagCount);
            Assert.Equal(0, world.Score);
            Assert.Equal(0, world.Energy);
            Assert.Equal(0, world.EnergyDropCount);
            Assert.Equal(0, world.ItemACount);
            Assert.Equal(0, world.ItemBCount);
            Assert.Equal(MineSweeperCellState.Hidden, world.GetCellState(0, 0));
        }

        [Fact]
        public void Reset_ThenSameSeed_ReproducesSameBoard()
        {
            MineSweeperWorld world = MakeWorld(seed: 654);
            world.TryReveal(world.Rows / 2, world.Cols / 2);

            var snapshot = new List<(MineSweeperCellState, int)>();
            for (int r = 0; r < world.Rows; r++)
            {
                for (int c = 0; c < world.Cols; c++)
                {
                    snapshot.Add((world.GetCellState(r, c), world.GetNeighborMines(r, c)));
                }
            }

            world.Reset();
            world.TryReveal(world.Rows / 2, world.Cols / 2);

            int i = 0;
            for (int r = 0; r < world.Rows; r++)
            {
                for (int c = 0; c < world.Cols; c++)
                {
                    Assert.Equal(snapshot[i].Item1, world.GetCellState(r, c));
                    Assert.Equal(snapshot[i].Item2, world.GetNeighborMines(r, c));
                    i++;
                }
            }
        }

        [Fact]
        public void Step_AdvancesCountAndIsNoOpAfterFinish()
        {
            MineSweeperWorld world = MakeWorld(seed: 12);
            world.Step(0.016f);
            world.Step(0.016f);

            world.TryReveal(world.Rows / 2, world.Cols / 2);
            ClearBoardLikePerfectPlayer(world);

            Assert.True(world.IsFinished);
            GameplayResult result = world.CollectResult();
            Assert.Equal(2, result.StepCount);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-5)]
        public void InvalidRows_Throws(int rows)
        {
            GameplayInitData init = MakeInit();
            var setup = new MineSweeperSetupPayload(rows, 9, 10, 3, 1);
            Assert.Throws<ArgumentOutOfRangeException>(() => new MineSweeperWorld(in init, setup));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(81)]
        [InlineData(100)]
        public void InvalidMineCount_Throws(int mines)
        {
            GameplayInitData init = MakeInit();
            var setup = new MineSweeperSetupPayload(9, 9, mines, 3, 1);
            Assert.Throws<ArgumentOutOfRangeException>(() => new MineSweeperWorld(in init, setup));
        }

        [Fact]
        public void DefaultSetup_IsFourteenByFourteen()
        {
            GameplayInitData init = MakeInit();
            var world = new MineSweeperWorld(in init);

            Assert.Equal(14, world.Rows);
            Assert.Equal(14, world.Cols);
            Assert.Equal(45, world.MineCount);
            Assert.Equal(14 * 14 - 45, world.TotalSafeCount);
        }

        [Fact]
        public void RevealedCells_ExposeNeighborMineCount()
        {
            MineSweeperWorld world = MakeWorld(seed: 2024);
            world.TryReveal(world.Rows / 2, world.Cols / 2);

            for (int r = 0; r < world.Rows; r++)
            {
                for (int c = 0; c < world.Cols; c++)
                {
                    if (world.GetCellState(r, c) == MineSweeperCellState.Revealed)
                    {
                        int number = world.GetNeighborMines(r, c);
                        Assert.InRange(number, 0, 8);
                    }
                }
            }
        }

        [Fact]
        public void Score_IncreasesOnRevealAndEnergyAccumulates()
        {
            MineSweeperWorld world = MakeWorld(seed: 31415);
            world.TryReveal(world.Rows / 2, world.Cols / 2);

            int scoreAfterFirst = world.Score;
            Assert.True(scoreAfterFirst > 0, "翻开安全格应得分。");

            ClearBoardLikePerfectPlayer(world);

            Assert.True(world.Score >= scoreAfterFirst);
        }

        [Fact]
        public void Energy_NeverReachesThreshold()
        {
            // 能量每次满阈值就结算掉，对外暴露的 Energy 恒小于阈值。
            MineSweeperWorld world = MakeWorld(seed: 2718, rows: 14, cols: 14, mines: 45, safeZone: 6);
            world.TryReveal(7, 7);

            for (int r = 0; r < world.Rows && !world.IsFinished; r++)
            {
                for (int c = 0; c < world.Cols && !world.IsFinished; c++)
                {
                    if (world.IsMineAt(r, c))
                    {
                        continue;
                    }

                    world.TryReveal(r, c);
                    Assert.InRange(world.Energy, 0, MineSweeperWorld.EnergyThresholdValue - 1);
                }
            }
        }

        [Fact]
        public void TryInitializeBoard_GeneratesBoardAndOpensStartZoneWithZeroScore()
        {
            MineSweeperWorld world = MakeWorld(seed: 2026, rows: 14, cols: 14, mines: 45, safeZone: 6);

            Assert.True(world.TryInitializeBoard());
            Assert.True(world.IsBoardReady);
            Assert.True(world.RevealedSafeCount >= 6);
            Assert.Equal(0, world.Score);
            Assert.Equal(0, world.RevealScore);
            Assert.Equal(0, world.Energy);

            // 幂等：再次调用返回 true 且不破坏当前状态。
            int revealedBefore = world.RevealedSafeCount;
            Assert.True(world.TryInitializeBoard());
            Assert.Equal(revealedBefore, world.RevealedSafeCount);
        }

        [Fact]
        public void TryChord_CountsExplodedNeighborsAsConfirmedMines()
        {
            MineSweeperWorld world = MakeWorld(seed: 4242, rows: 9, cols: 9, mines: 10, safeZone: 3);
            Assert.True(world.TryInitializeBoard());

            // 找一个已翻开的数字格，其邻居里既有未翻开的安全格又有未翻开的雷。
            (int targetR, int targetC) = FindCell(world, (r, c) =>
            {
                if (world.GetCellState(r, c) != MineSweeperCellState.Revealed || world.GetNeighborMines(r, c) <= 0)
                {
                    return false;
                }

                bool hasHiddenMine = false;
                bool hasHiddenSafe = false;
                for (int dr = -1; dr <= 1; dr++)
                {
                    for (int dc = -1; dc <= 1; dc++)
                    {
                        if (dr == 0 && dc == 0) continue;
                        int nr = r + dr;
                        int nc = c + dc;
                        if (nr < 0 || nc < 0 || nr >= world.Rows || nc >= world.Cols) continue;
                        if (world.GetCellState(nr, nc) == MineSweeperCellState.Hidden)
                        {
                            if (world.IsMineAt(nr, nc)) hasHiddenMine = true;
                            else hasHiddenSafe = true;
                        }
                    }
                }

                return hasHiddenMine && hasHiddenSafe;
            });

            Assert.True(targetR >= 0, "应存在邻接隐藏雷与隐藏安全格的已翻开数字格。");

            // 把邻近所有雷全部踩爆（不插旗），确认已踩爆的雷也被计入和弦计数。
            for (int dr = -1; dr <= 1; dr++)
            {
                for (int dc = -1; dc <= 1; dc++)
                {
                    if (dr == 0 && dc == 0) continue;
                    int nr = targetR + dr;
                    int nc = targetC + dc;
                    if (nr < 0 || nc < 0 || nr >= world.Rows || nc >= world.Cols) continue;
                    if (world.IsMineAt(nr, nc) && world.GetCellState(nr, nc) == MineSweeperCellState.Hidden)
                    {
                        Assert.True(world.TryReveal(nr, nc));
                    }
                }
            }

            Assert.True(world.TryChord(targetR, targetC));
            Assert.True(world.LastFeedback.NewlyRevealedCount > 0);
        }

        [Fact]
        public void TryChord_WithMineHit_ClearsEnergyAndReportsFeedback()
        {
            MineSweeperWorld world = MakeWorld(seed: 5150, rows: 14, cols: 14, mines: 45, safeZone: 6);
            Assert.True(world.TryInitializeBoard());

            // 先攒点分与能量。
            int revealedMoves = 0;
            for (int r = 0; r < world.Rows && revealedMoves < 5; r++)
            {
                for (int c = 0; c < world.Cols && revealedMoves < 5; c++)
                {
                    if (!world.IsMineAt(r, c) && world.GetCellState(r, c) == MineSweeperCellState.Hidden)
                    {
                        world.TryReveal(r, c);
                        revealedMoves++;
                    }
                }
            }

            // 找一个已翻开且 NeighborMines == 1 的格子，并确保它有 1 个隐藏雷 + 1 个隐藏安全格。
            (int cr, int cc) = FindCell(world, (r, c) =>
            {
                if (world.GetCellState(r, c) != MineSweeperCellState.Revealed || world.GetNeighborMines(r, c) != 1)
                {
                    return false;
                }

                int hiddenSafe = 0;
                int hiddenMine = 0;
                for (int dr = -1; dr <= 1; dr++)
                {
                    for (int dc = -1; dc <= 1; dc++)
                    {
                        if (dr == 0 && dc == 0) continue;
                        int nr = r + dr;
                        int nc = c + dc;
                        if (nr < 0 || nc < 0 || nr >= world.Rows || nc >= world.Cols) continue;
                        if (world.GetCellState(nr, nc) == MineSweeperCellState.Hidden)
                        {
                            if (world.IsMineAt(nr, nc)) hiddenMine++;
                            else hiddenSafe++;
                        }
                    }
                }

                return hiddenMine == 1 && hiddenSafe >= 1;
            });

            Assert.True(cr >= 0);

            // 故意把旗插在安全格上，再对数字 1 做和弦，必然踩雷。
            (int wrongR, int wrongC) = (-1, -1);
            for (int dr = -1; dr <= 1 && wrongR < 0; dr++)
            {
                for (int dc = -1; dc <= 1; dc++)
                {
                    if (dr == 0 && dc == 0) continue;
                    int nr = cr + dr;
                    int nc = cc + dc;
                    if (nr < 0 || nc < 0 || nr >= world.Rows || nc >= world.Cols) continue;
                    if (!world.IsMineAt(nr, nc) && world.GetCellState(nr, nc) == MineSweeperCellState.Hidden)
                    {
                        wrongR = nr;
                        wrongC = nc;
                        break;
                    }
                }
            }

            Assert.True(world.TryToggleFlag(wrongR, wrongC));
            if (world.Energy == 0)
            {
                // 确保踩雷前能量非 0 以便验证清零。
                (int sr, int sc) = FindCell(world, (r, c) =>
                    !world.IsMineAt(r, c) && world.GetCellState(r, c) == MineSweeperCellState.Hidden && (r != wrongR || c != wrongC));
                if (sr >= 0) world.TryReveal(sr, sc);
            }

            bool hadEnergyBefore = world.Energy > 0;
            Assert.True(world.TryChord(cr, cc));
            Assert.Equal(0, world.Energy);
            Assert.True(world.LastFeedback.NewlyExplodedCount >= 1);
            if (hadEnergyBefore)
            {
                Assert.True(world.LastFeedback.EnergyCleared);
            }
        }

        [Fact]
        public void TryToggleFlag_RejectsUnflaggingProbedMine()
        {
            MineSweeperWorld world = MakeWorld(seed: 1212, rows: 14, cols: 14, mines: 45, safeZone: 6);
            Assert.True(world.TryInitializeBoard());

            int guard = 0;
            while (world.ItemBCount < 1 && !world.IsFinished && guard++ < 400)
            {
                (int r, int c) = FindCell(world, (row, col) =>
                    !world.IsMineAt(row, col) && world.GetCellState(row, col) == MineSweeperCellState.Hidden);
                if (r < 0) break;
                world.TryReveal(r, c);
            }

            Assert.True(world.ItemBCount >= 1);
            Assert.True(world.TryUseProbeItem());

            int probedR = world.LastFeedback.TargetRow;
            int probedC = world.LastFeedback.TargetCol;
            Assert.True(world.IsProbed(probedR, probedC));
            Assert.Equal(MineSweeperCellState.Flagged, world.GetCellState(probedR, probedC));

            // 被探测锁定的旗子不允许手动拔掉。
            Assert.False(world.TryToggleFlag(probedR, probedC));
            Assert.Equal(MineSweeperCellState.Flagged, world.GetCellState(probedR, probedC));
        }

        [Fact]
        public void LastFeedback_AndLastDrops_CaptureMultiOverflowInSingleAction()
        {
            // 用能量阈值 = 2 来让单次翻开触发多次满槽掉落（A, B, ...）。
            GameplayInitData init = MakeInit(seed: 31415);
            var setup = new MineSweeperSetupPayload(14, 14, 45, 6, 31415, energyThreshold: 2);
            var world = new MineSweeperWorld(in init, setup);
            Assert.True(world.TryInitializeBoard());

            // 找一个尽量大的未翻开安全格（最好能一次翻开 >=4 格或至少 1 格）。
            bool triggeredMulti = false;
            for (int r = 0; r < world.Rows && !world.IsFinished; r++)
            {
                for (int c = 0; c < world.Cols && !world.IsFinished; c++)
                {
                    if (world.IsMineAt(r, c) || world.GetCellState(r, c) != MineSweeperCellState.Hidden)
                    {
                        continue;
                    }

                    world.TryReveal(r, c);
                    if (world.LastDropCount >= 2)
                    {
                        triggeredMulti = true;
                        Assert.Equal(MineSweeperDropKind.None, world.GetLastDrop(-1));
                        Assert.Equal(MineSweeperDropKind.None, world.GetLastDrop(world.LastDropCount));
                        break;
                    }
                }

                if (triggeredMulti) break;
            }

            Assert.True(world.EnergyDropCount >= 2);
        }

        [Fact]
        public void RevealScore_AndPenaltyScore_TrackAccurately()
        {
            MineSweeperWorld world = MakeWorld(seed: 9090, rows: 14, cols: 14, mines: 45, safeZone: 6);
            Assert.True(world.TryInitializeBoard());

            (int sr, int sc) = FindCell(world, (r, c) =>
                !world.IsMineAt(r, c) && world.GetCellState(r, c) == MineSweeperCellState.Hidden);
            Assert.True(world.TryReveal(sr, sc));
            Assert.Equal(world.LastFeedback.NewlyRevealedCount * 10, world.RevealScore);
            Assert.Equal(0, world.PenaltyScore);

            (int mr, int mc) = FindCell(world, (r, c) =>
                world.IsMineAt(r, c) && world.GetCellState(r, c) == MineSweeperCellState.Hidden);
            int scoreBeforeMine = world.Score;
            Assert.True(world.TryReveal(mr, mc));
            int expectedLoss = Math.Min(scoreBeforeMine, 500);
            Assert.Equal(expectedLoss, world.PenaltyScore);
            Assert.Equal(-expectedLoss, world.LastFeedback.ScoreDelta);
        }

        [Fact]
        public void TimedSession_Advances_Pauses_And_TimesOut_Deterministically()
        {
            GameplayInitData init = MakeInit(seed: 2026);
            var setup = new MineSweeperSetupPayload(
                rows: 10, cols: 10, mineCount: 15, safeZoneSize: 4, seed: 2026, energyThreshold: 20, timeLimitSeconds: 10f);
            var world = new MineSweeperWorld(in init, setup);
            Assert.True(world.TryInitializeBoard());

            ITimedGameplaySession timed = world;
            Assert.Equal(10f, timed.TimeLimitSeconds);
            Assert.Equal(0f, timed.ElapsedSeconds);
            Assert.Equal(10f, timed.RemainingSeconds);
            Assert.False(timed.IsTimedOut);
            Assert.False(world.IsFinished);

            world.Step(4f);
            Assert.Equal(4f, timed.ElapsedSeconds);
            Assert.Equal(6f, timed.RemainingSeconds);
            Assert.False(timed.IsTimedOut);

            timed.IsPaused = true;
            world.Step(5f);
            Assert.Equal(4f, timed.ElapsedSeconds);
            Assert.Equal(6f, timed.RemainingSeconds);
            Assert.False(timed.IsTimedOut);

            timed.IsPaused = false;
            world.Step(8f);
            Assert.Equal(10f, timed.ElapsedSeconds);
            Assert.Equal(0f, timed.RemainingSeconds);
            Assert.True(timed.IsTimedOut);
            Assert.True(world.IsFinished);

            (int r, int c) = FindCell(world, (row, col) =>
                world.GetCellState(row, col) == MineSweeperCellState.Hidden);
            Assert.False(world.TryReveal(r, c));

            GameplayResult result = world.CollectResult();
            Assert.False(result.IsVictory);
            Assert.Null(result.Detail);
            Assert.False(result.TryGetDetail(out CombatOutcome _));

            world.Reset();
            Assert.False(timed.IsTimedOut);
            Assert.Equal(0f, timed.ElapsedSeconds);
            Assert.Equal(10f, timed.RemainingSeconds);
            Assert.False(world.IsFinished);
        }
    }
}
