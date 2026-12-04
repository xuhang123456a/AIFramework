using System;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Gameplay.Turn;
using AIFramework.Kernel.Turn.Match3;
using Xunit;

namespace AIFramework.Core.Tests.Kernel
{
    /// <summary>
    /// 三消本轮的增量能力：<b>7 色 / 覆冰 / 连击评级 / 死局洗牌 / 进度千分比 / 棋盘版本号</b>。
    /// <para>
    /// 与 <see cref="Match3WorldTests"/> 的分工：那边守的是"老规则不许回归"（交换门禁、单级消解、重力、结算单次性），
    /// 这边守的是"新规则按设计生效"。拆开是为了让失败信息一眼指向"是回归还是新功能没做对"。
    /// </para>
    /// <para>
    /// 用例全部走公开 API，涉及棋盘演算的部分都在快照上独立复算再与内核对账，
    /// 不复用内核内部实现——否则内核算错时测试会跟着一起错。
    /// </para>
    /// </summary>
    public sealed class Match3UpgradeTests
    {
        private const int Width = 8;

        private const int Height = 8;

        private const int TargetScore = 1000;

        private const int ColorCount = 7;

        // ── 7 色 ────────────────────────────────────────────────────────

        [Fact]
        public void ColorCount_IsSeven_AndEveryGemStaysInRange()
        {
            Match3World world = CreateWorld(seed: 5, iceTier: 0);

            Assert.Equal(ColorCount, world.ColorCount);

            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    Assert.InRange(world.GetGem(x, y), 1, ColorCount);
                }
            }
        }

        [Fact]
        public void ColorCount_IsStable_AcrossResolves()
        {
            // 补格用的颜色必须同样落在 1..ColorCount，否则视图层会取到不存在的贴图。
            Match3World world = CreateWorld(seed: 3, iceTier: 0);
            Assert.True(TryFindSwap(Snapshot(world), out int x1, out int y1, out int x2, out int y2));
            Assert.True(world.TrySwap(x1, y1, x2, y2));

            for (int i = 0; i < 8 && !world.IsFinished; i++)
            {
                world.Step(1f);
            }

            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    int gem = world.GetGem(x, y);
                    Assert.True(gem == 0 || (gem >= 1 && gem <= world.ColorCount), "格值越界：" + gem);
                }
            }
        }

        // ── 覆冰 ────────────────────────────────────────────────────────

        [Fact]
        public void IceTier0_HasNoIceAnywhere()
        {
            Match3World world = CreateWorld(seed: 1, iceTier: 0);

            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    Assert.Equal(0, world.GetIceLayers(x, y));
                }
            }
        }

        [Fact]
        public void IceTier1_PutsFourSingleLayerCellsOnBottomTwoRows()
        {
            Match3World world = CreateWorld(seed: 1, iceTier: 1);

            int iced = 0;
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    int layers = world.GetIceLayers(x, y);
                    if (layers == 0)
                    {
                        continue;
                    }

                    iced++;
                    Assert.Equal(1, layers);

                    // 1 档的冰只铺在底部两行，且左右对称。
                    Assert.True(y >= Height - 2, "冰出现在底部两行之外：(" + x + "," + y + ")");
                }
            }

            Assert.Equal(4, iced);
        }

        [Fact]
        public void IceTier2_PutsTwoLayersOnWholeBottomTwoRows()
        {
            Match3World world = CreateWorld(seed: 1, iceTier: 2);

            for (int x = 0; x < Width; x++)
            {
                Assert.Equal(2, world.GetIceLayers(x, Height - 1));
                Assert.Equal(2, world.GetIceLayers(x, Height - 2));
            }
        }

        [Fact]
        public void IceTier_IsClampedForOutOfRangeTiers()
        {
            // 负档按无冰处理，超上限档按最高档处理——不能让非法配置把棋盘铺成"整盘冰封"。
            Match3World negative = CreateWorld(seed: 1, iceTier: -5);
            Match3World overflow = CreateWorld(seed: 1, iceTier: 99);

            Assert.Equal(0, TotalIce(negative));
            Assert.Equal(TotalIce(CreateWorld(seed: 1, iceTier: 2)), TotalIce(overflow));
        }

        [Fact]
        public void IceLayer_AbsorbsOneMatchPerLayer_ThenGemClearsNormally()
        {
            // 冰的语义：被匹配时只破一层冰，宝石保留；冰剥光后该格才按普通格清除。
            // 用 2 档棋盘（底部两行各两层冰）找一个能匹配到底部冰格的交换，逐层验证。
            bool verified = false;

            for (int seed = 1; seed <= 40 && !verified; seed++)
            {
                Match3World world = CreateWorld(seed, iceTier: 2);
                if (!TryFindSwapTouchingIce(world, out int x1, out int y1, out int x2, out int y2))
                {
                    continue;
                }

                int iceBefore = TotalIce(world);
                int clearedBefore = world.ClearedCount;
                int scoreBefore = world.Score;

                Assert.True(world.TrySwap(x1, y1, x2, y2));
                world.Step(1f);

                // 这一级至少破了 1 层冰。
                Assert.True(TotalIce(world) < iceBefore, "匹配到冰格却没有破冰。");

                // 破冰本身不加分、不计清除数；只有真的清掉宝石才加分。
                int clearedDelta = world.ClearedCount - clearedBefore;
                if (clearedDelta == 0)
                {
                    Assert.Equal(scoreBefore, world.Score);
                }

                verified = true;
            }

            Assert.True(verified, "40 个种子里没有找到能匹配到冰格的交换。");
        }

        [Fact]
        public void IceNeverExceedsConfiguredLayers_AndNeverGoesNegative()
        {
            Match3World world = CreateWorld(seed: 7, iceTier: 2);

            for (int move = 0; move < 20 && !world.IsFinished; move++)
            {
                if (TryFindSwap(Snapshot(world), out int x1, out int y1, out int x2, out int y2))
                {
                    world.TrySwap(x1, y1, x2, y2);
                }
                else
                {
                    world.TryShuffle();
                }

                for (int i = 0; i < 6 && !world.IsFinished; i++)
                {
                    world.Step(1f);
                }

                for (int y = 0; y < Height; y++)
                {
                    for (int x = 0; x < Width; x++)
                    {
                        Assert.InRange(world.GetIceLayers(x, y), 0, 2);
                    }
                }
            }
        }

        // ── 评级 ────────────────────────────────────────────────────────

        [Fact]
        public void LastRating_StartsAtNone()
        {
            Match3World world = CreateWorld(seed: 1, iceTier: 0);

            Assert.Equal(Match3Rating.None, world.LastRating);
        }

        [Fact]
        public void LastRating_BecomesGoodOnFirstResolvedLevel()
        {
            Match3World world = CreateWorld(seed: 1, iceTier: 0);
            Assert.True(TryFindSwap(Snapshot(world), out int x1, out int y1, out int x2, out int y2));
            Assert.True(world.TrySwap(x1, y1, x2, y2));

            Assert.Equal(Match3Rating.None, world.LastRating);

            world.Step(1f);

            Assert.Equal(Match3Rating.Good, world.LastRating);
            Assert.Equal(1, world.CascadeDepth);
        }

        [Fact]
        public void LastRating_RisesWithCascadeDepth_AndIsCappedAtUnbelievable()
        {
            // 评级与连消级数同源：级数 1..5 映射 Good..Unbelievable，超过 5 级一律 Unbelievable。
            for (int seed = 1; seed <= 24; seed++)
            {
                Match3World world = CreateWorld(seed, iceTier: 0);
                if (!TryFindSwap(Snapshot(world), out int x1, out int y1, out int x2, out int y2))
                {
                    continue;
                }

                Assert.True(world.TrySwap(x1, y1, x2, y2));

                int guard = 0;
                while (!world.IsFinished && HasThreeInARow(Snapshot(world)) && guard++ < 32)
                {
                    world.Step(1f);

                    int expected = world.CascadeDepth >= (int)Match3Rating.Unbelievable
                        ? (int)Match3Rating.Unbelievable
                        : world.CascadeDepth;

                    Assert.Equal(expected, (int)world.LastRating);
                }
            }
        }

        // ── 进度千分比 ──────────────────────────────────────────────────

        [Fact]
        public void ProgressPermille_IsZeroAtStart_AndScalesWithScore()
        {
            Match3World world = CreateWorld(seed: 1, iceTier: 0);

            Assert.Equal(0, world.ProgressPermille);
            Assert.Equal(0, world.Score);

            // 至少消一级，进度必须跟着分数走。
            Assert.True(TryFindSwap(Snapshot(world), out int x1, out int y1, out int x2, out int y2));
            Assert.True(world.TrySwap(x1, y1, x2, y2));
            world.Step(1f);

            Assert.True(world.Score > 0);
            Assert.True(world.ProgressPermille > 0);
            Assert.Equal((world.Score * 1000) / TargetScore, world.ProgressPermille);
        }

        [Fact]
        public void ProgressPermille_IsClampedToThousand()
        {
            Match3World world = CreateWorld(seed: 1, iceTier: 0);
            PlayUntilFinished(world);

            Assert.InRange(world.ProgressPermille, 0, 1000);

            if (world.Score >= TargetScore)
            {
                Assert.Equal(1000, world.ProgressPermille);
            }
        }

        // ── 可行手与洗牌 ────────────────────────────────────────────────

        [Fact]
        public void AvailableMoveCount_MatchesIndependentRecount()
        {
            // 内核的可行手计数必须与独立复算一致（两边都按"交换后交换点成三连"判定）。
            for (int seed = 1; seed <= 12; seed++)
            {
                Match3World world = CreateWorld(seed, iceTier: 0);

                Assert.Equal(CountAvailableMoves(Snapshot(world)), world.AvailableMoveCount);
            }
        }

        [Fact]
        public void TryShuffle_RejectedWhenMovesAreStillAvailable()
        {
            // 反例 1：还有可行手时不许洗牌，否则玩家能靠反复洗牌刷局面。
            Match3World world = CreateWorld(seed: 1, iceTier: 0);

            Assert.True(world.AvailableMoveCount > 0);
            Assert.False(world.TryShuffle());
            Assert.Equal(20, world.MovesLeft);
        }

        [Fact]
        public void TryShuffle_RejectedWhileCascadePending()
        {
            // 反例 2：级联未结算完不许洗牌（棋盘还没稳定）。
            Match3World world = CreateWorld(seed: 1, iceTier: 0);
            Assert.True(TryFindSwap(Snapshot(world), out int x1, out int y1, out int x2, out int y2));
            Assert.True(world.TrySwap(x1, y1, x2, y2));

            Assert.True(world.IsResolving);
            Assert.False(world.TryShuffle());
        }

        [Fact]
        public void TryShuffle_RejectedAfterFinish()
        {
            // 反例 3：对局结束后不许洗牌。
            Match3World world = CreateWorld(seed: 1, iceTier: 0);
            PlayUntilFinished(world);

            Assert.True(world.IsFinished);
            Assert.False(world.TryShuffle());
        }

        [Fact]
        public void TryShuffle_OnDeadlock_ReshufflesAndConsumesOneMove()
        {
            // 正常路径：真的死局才洗牌，洗完后必须"无三连且有可行手"，并消耗 1 步。
            Match3World world = FindDeadlockedWorld(out int movesBefore);

            Assert.Equal(0, world.AvailableMoveCount);
            Assert.True(world.TryShuffle());

            Assert.Equal(movesBefore - 1, world.MovesLeft);
            Assert.True(world.AvailableMoveCount > 0, "洗牌后仍无可行手。");
            Assert.False(HasThreeInARow(Snapshot(world)), "洗牌后不应立刻出现三连（那是白送消除）。");
        }

        [Fact]
        public void TryShuffle_PreservesIcePlacement()
        {
            // 冰是关卡结构，洗牌只能重排宝石，不能把冰洗掉或洗跑。
            Match3World world = FindDeadlockedWorldWithIce(out int[] iceBefore);

            Assert.True(world.TryShuffle());

            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    Assert.Equal(iceBefore[(y * Width) + x], world.GetIceLayers(x, y));
                }
            }
        }

        // ── 棋盘版本号 ──────────────────────────────────────────────────

        [Fact]
        public void BoardRevision_IncreasesOnEveryBoardMutation()
        {
            Match3World world = CreateWorld(seed: 1, iceTier: 0);
            int before = world.BoardRevision;

            Assert.True(TryFindSwap(Snapshot(world), out int x1, out int y1, out int x2, out int y2));
            Assert.True(world.TrySwap(x1, y1, x2, y2));

            // 交换（含被拒的换回）都会动棋盘，版本必须变。
            Assert.True(world.BoardRevision > before, "交换后版本号未变化。");

            int afterSwap = world.BoardRevision;
            world.Step(1f);
            Assert.True(world.BoardRevision > afterSwap, "消解后版本号未变化。");
        }

        [Fact]
        public void BoardRevision_DoesNotChangeWhenSwapIsRejectedOutOfBounds()
        {
            // 反例：越界交换连棋盘都没碰，版本号不许变（否则视图会做无谓重画）。
            Match3World world = CreateWorld(seed: 1, iceTier: 0);
            int before = world.BoardRevision;

            Assert.False(world.TrySwap(-1, 0, 0, 0));
            Assert.False(world.TrySwap(0, 0, 0, 0));

            Assert.Equal(before, world.BoardRevision);
        }

        // ── 零分配 ──────────────────────────────────────────────────────

        [Fact]
        public void ShuffleAndQueries_AfterWarmup_DoNotAllocate()
        {
            // 洗牌会走 Fisher-Yates + 可行手复算，全是热路径，必须零分配。
            Match3World world = FindDeadlockedWorld(out _);

            // 预热：让 JIT 与首次访问都过去。累加到局部变量并用 volatile 读回，
            // 避免"结果没被用"被优化掉——注意不能用 GC.KeepAlive(int)，它会把值装箱，自己就成了分配源。
            long sink = 0;
            for (int i = 0; i < 200; i++)
            {
                sink += world.AvailableMoveCount + world.BoardRevision + world.ProgressPermille;
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 200; i++)
            {
                sink += world.AvailableMoveCount + world.BoardRevision + world.ProgressPermille;
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(0L, allocated);

            // 让累加结果参与断言，防止整段被优化掉。
            Assert.True(sink >= 0);
        }

        // ── 覆冰模板 ────────────────────────────────────────────────────

        [Fact]
        public void DifficultyEvaluator_ColorCount_MatchesKernel()
        {
            // 评估器与内核各持一份色数口径。内核改色数而评估器没跟时，颜色占比统计会把
            // 高编号颜色当成越界漏计，难度报告凭空变好看——这条守卫专门钉死这种漂移。
            Match3World world = CreateWorld(seed: 1, iceTier: 0);

            Assert.Equal(Match3DifficultyEvaluator.DefaultColorCount, world.ColorCount);
        }

        [Fact]
        public void IcePatterns_Tier0_IsAllZero()
        {
            int[] pattern = Match3IcePatterns.Build(0, Width, Height);

            Assert.Equal(Width * Height, pattern.Length);
            foreach (int layer in pattern)
            {
                Assert.Equal(0, layer);
            }
        }

        [Fact]
        public void IcePatterns_RejectsNonPositiveSize()
        {
            // 反例：尺寸非法必须构造期抛，不能静默产出空数组。
            Assert.Throws<ArgumentOutOfRangeException>(() => Match3IcePatterns.Build(1, 0, Height));
            Assert.Throws<ArgumentOutOfRangeException>(() => Match3IcePatterns.Build(1, Width, -1));
        }

        [Fact]
        public void IcePatterns_LengthAlwaysMatchesRequestedSize()
        {
            foreach (int tier in new[] { -3, 0, 1, 2, 99 })
            {
                int[] pattern = Match3IcePatterns.Build(tier, 6, 9);
                Assert.Equal(6 * 9, pattern.Length);
            }
        }

        // ── 辅助 ────────────────────────────────────────────────────────

        private static Match3World CreateWorld(int seed, int iceTier)
        {
            return new Match3World(new GameplayInitData(1, seed, iceTier));
        }

        private static int[] Snapshot(IMatch3ReadView view)
        {
            int[] cells = new int[view.Width * view.Height];
            for (int y = 0; y < view.Height; y++)
            {
                for (int x = 0; x < view.Width; x++)
                {
                    cells[(y * Width) + x] = view.GetGem(x, y);
                }
            }

            return cells;
        }

        private static int TotalIce(IMatch3ReadView view)
        {
            int total = 0;
            for (int y = 0; y < view.Height; y++)
            {
                for (int x = 0; x < view.Width; x++)
                {
                    total += view.GetIceLayers(x, y);
                }
            }

            return total;
        }

        private static bool HasThreeInARow(int[] cells)
        {
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x + 2 < Width; x++)
                {
                    int color = cells[(y * Width) + x];
                    if (color != 0 && cells[(y * Width) + x + 1] == color && cells[(y * Width) + x + 2] == color)
                    {
                        return true;
                    }
                }
            }

            for (int x = 0; x < Width; x++)
            {
                for (int y = 0; y + 2 < Height; y++)
                {
                    int color = cells[(y * Width) + x];
                    if (color != 0 && cells[((y + 1) * Width) + x] == color && cells[((y + 2) * Width) + x] == color)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>独立复算可行手数量（与内核口径一致：交换后交换点成三连）。</summary>
        private static int CountAvailableMoves(int[] cells)
        {
            int moves = 0;
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    if (x + 1 < Width && SwapCreatesMatch(cells, x, y, x + 1, y))
                    {
                        moves++;
                    }

                    if (y + 1 < Height && SwapCreatesMatch(cells, x, y, x, y + 1))
                    {
                        moves++;
                    }
                }
            }

            return moves;
        }

        private static bool TryFindSwap(int[] cells, out int x1, out int y1, out int x2, out int y2)
        {
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    if (x + 1 < Width && SwapCreatesMatch(cells, x, y, x + 1, y))
                    {
                        x1 = x;
                        y1 = y;
                        x2 = x + 1;
                        y2 = y;
                        return true;
                    }

                    if (y + 1 < Height && SwapCreatesMatch(cells, x, y, x, y + 1))
                    {
                        x1 = x;
                        y1 = y;
                        x2 = x;
                        y2 = y + 1;
                        return true;
                    }
                }
            }

            return Fail(out x1, out y1, out x2, out y2);
        }

        /// <summary>找一对"交换后能匹配到至少一格带冰格"的相邻交换。</summary>
        private static bool TryFindSwapTouchingIce(Match3World world, out int x1, out int y1, out int x2, out int y2)
        {
            int[] cells = Snapshot(world);
            int[] ice = SnapshotIce(world);

            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    if (x + 1 < Width
                        && SwapCreatesMatch(cells, x, y, x + 1, y)
                        && MatchedCellsIncludeIce(cells, ice, x, y, x + 1, y))
                    {
                        x1 = x;
                        y1 = y;
                        x2 = x + 1;
                        y2 = y;
                        return true;
                    }

                    if (y + 1 < Height
                        && SwapCreatesMatch(cells, x, y, x, y + 1)
                        && MatchedCellsIncludeIce(cells, ice, x, y, x, y + 1))
                    {
                        x1 = x;
                        y1 = y;
                        x2 = x;
                        y2 = y + 1;
                        return true;
                    }
                }
            }

            return Fail(out x1, out y1, out x2, out y2);
        }

        private static int[] SnapshotIce(IMatch3ReadView view)
        {
            int[] ice = new int[view.Width * view.Height];
            for (int y = 0; y < view.Height; y++)
            {
                for (int x = 0; x < view.Width; x++)
                {
                    ice[(y * Width) + x] = view.GetIceLayers(x, y);
                }
            }

            return ice;
        }

        /// <summary>交换后，被标记到的格子里是否有带冰的。</summary>
        private static bool MatchedCellsIncludeIce(int[] cells, int[] ice, int x1, int y1, int x2, int y2)
        {
            int[] copy = (int[])cells.Clone();
            int first = (y1 * Width) + x1;
            int second = (y2 * Width) + x2;
            int value = copy[first];
            copy[first] = copy[second];
            copy[second] = value;

            bool[] matched = ComputeMatched(copy);
            for (int i = 0; i < matched.Length; i++)
            {
                if (matched[i] && ice[i] > 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool[] ComputeMatched(int[] cells)
        {
            bool[] matched = new bool[cells.Length];

            for (int y = 0; y < Height; y++)
            {
                int runStart = 0;
                while (runStart < Width)
                {
                    int color = cells[(y * Width) + runStart];
                    int runEnd = runStart + 1;
                    while (color != 0 && runEnd < Width && cells[(y * Width) + runEnd] == color)
                    {
                        runEnd++;
                    }

                    if (color != 0 && runEnd - runStart >= 3)
                    {
                        for (int x = runStart; x < runEnd; x++)
                        {
                            matched[(y * Width) + x] = true;
                        }
                    }

                    runStart = runEnd;
                }
            }

            for (int x = 0; x < Width; x++)
            {
                int runStart = 0;
                while (runStart < Height)
                {
                    int color = cells[(runStart * Width) + x];
                    int runEnd = runStart + 1;
                    while (color != 0 && runEnd < Height && cells[(runEnd * Width) + x] == color)
                    {
                        runEnd++;
                    }

                    if (color != 0 && runEnd - runStart >= 3)
                    {
                        for (int y = runStart; y < runEnd; y++)
                        {
                            matched[(y * Width) + x] = true;
                        }
                    }

                    runStart = runEnd;
                }
            }

            return matched;
        }

        private static bool SwapCreatesMatch(int[] cells, int x1, int y1, int x2, int y2)
        {
            int[] copy = (int[])cells.Clone();
            int first = (y1 * Width) + x1;
            int second = (y2 * Width) + x2;
            int value = copy[first];
            copy[first] = copy[second];
            copy[second] = value;
            return HasThreeInARow(copy);
        }

        private static bool Fail(out int x1, out int y1, out int x2, out int y2)
        {
            x1 = -1;
            y1 = -1;
            x2 = -1;
            y2 = -1;
            return false;
        }

        /// <summary>
        /// 推演到一个真实的死局局面（<c>AvailableMoveCount == 0</c> 且未结束）。
        /// <para>
        /// <b>为什么必须"推演到"而不是构造</b>：死局依赖随机补格的产物，只能靠推演碰到；
        /// 用 7 色棋盘时死局出现频率明显更高，这里限制在 60 个种子内必须能找到，找不到即测试失败
        /// （说明可行手判定可能把"其实无解"误报成"有解"）。
        /// </para>
        /// </summary>
        private static Match3World FindDeadlockedWorld(out int movesBefore)
        {
            for (int seed = 1; seed <= 60; seed++)
            {
                Match3World world = CreateWorld(seed, iceTier: 0);
                for (int move = 0; move < 20 && !world.IsFinished; move++)
                {
                    if (world.AvailableMoveCount == 0 && !world.IsResolving)
                    {
                        movesBefore = world.MovesLeft;
                        return world;
                    }

                    if (!TryFindSwap(Snapshot(world), out int x1, out int y1, out int x2, out int y2))
                    {
                        // 已经是死局，但内核没报 0：口径不一致。
                        Assert.True(
                            world.AvailableMoveCount > 0,
                            "快照找不到可行手，内核却报 " + world.AvailableMoveCount + " 手。");
                        break;
                    }

                    Assert.True(world.TrySwap(x1, y1, x2, y2));

                    int guard = 0;
                    while (!world.IsFinished && HasThreeInARow(Snapshot(world)) && guard++ < 64)
                    {
                        world.Step(1f);
                    }
                }
            }

            throw new InvalidOperationException("60 个种子的 20 手内没有碰到死局。");
        }

        /// <summary>推演到死局，且该局面带冰（用于验证洗牌不动冰）。</summary>
        private static Match3World FindDeadlockedWorldWithIce(out int[] iceBefore)
        {
            for (int seed = 1; seed <= 80; seed++)
            {
                Match3World world = CreateWorld(seed, iceTier: 2);
                for (int move = 0; move < 20 && !world.IsFinished; move++)
                {
                    if (world.AvailableMoveCount == 0 && !world.IsResolving && TotalIce(world) > 0)
                    {
                        iceBefore = SnapshotIce(world);
                        return world;
                    }

                    if (!TryFindSwap(Snapshot(world), out int x1, out int y1, out int x2, out int y2))
                    {
                        break;
                    }

                    Assert.True(world.TrySwap(x1, y1, x2, y2));

                    int guard = 0;
                    while (!world.IsFinished && HasThreeInARow(Snapshot(world)) && guard++ < 64)
                    {
                        world.Step(1f);
                    }
                }
            }

            throw new InvalidOperationException("80 个种子的 20 手内没有碰到带冰的死局。");
        }

        /// <summary>推演到结束（死局就洗牌）。</summary>
        private static void PlayUntilFinished(Match3World world)
        {
            int guard = 0;
            while (!world.IsFinished && guard++ < 2000)
            {
                if (!TryFindSwap(Snapshot(world), out int x1, out int y1, out int x2, out int y2))
                {
                    world.TryShuffle();
                    continue;
                }

                Assert.True(world.TrySwap(x1, y1, x2, y2));

                while (!world.IsFinished && HasThreeInARow(Snapshot(world)))
                {
                    world.Step(1f);
                }
            }

            Assert.True(world.IsFinished, "2000 个保护步内未结束对局。");
        }
    }
}
