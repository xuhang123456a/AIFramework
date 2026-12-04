#nullable enable
using System;
using System.Collections.Generic;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Gameplay.Turn;

namespace AIFramework.Kernel.Turn.Match3
{
    /// <summary>
    /// 三消棋盘沙盒（<see cref="GameplayKernelType.Match3"/>）：Kernel.Turn 的第三套内容。
    /// <para>
    /// <b>推演模型</b>：<see cref="TrySwap"/> 是玩家意图，只在「交换后能形成三连」时才真正消耗 1 步并进入待消解状态；
    /// 消解本身由 <see cref="Step(float)"/> 逐级推进 —— <b>一次 Step 只结算一级</b>（标记 → 清格计分 → 重力 → 顶部补格），
    /// 这样 UI 可以按级播动画。级联期间输入被拒绝，避免在未稳定的棋盘上再交换。
    /// </para>
    /// <para>
    /// <b>零分配</b>：棋盘、标记位、候选颜色缓冲与随机源都在构造期一次性建好，
    /// <see cref="Step(float)"/> / <see cref="TrySwap"/> 不申请托管堆内存；堆数组只在 <see cref="CollectResult"/> 里按结果分配。
    /// </para>
    /// <para>
    /// <b>覆冰与洗牌</b>：冰层按关卡模板在构造期铺好（<see cref="GameplayInitData.UnitCount"/> 用来选难度档），
    /// 死局时玩家可调 <see cref="TryShuffle"/> 花 1 步换局面。两条规则的细节都在
    /// <see cref="Match3Board"/> 里，本类只负责会话层口径（步数、分数、评级、结束判定）。
    /// </para>
    /// </summary>
    public sealed class Match3World : IGameplaySession, IMatch3Input, IMatch3ReadView
    {
        /// <summary>棋盘列数。</summary>
        private const int BoardWidth = 8;

        /// <summary>棋盘行数。</summary>
        private const int BoardHeight = 8;

        /// <summary>初始步数。</summary>
        private const int InitialMoves = 20;

        /// <summary>胜利所需分数。</summary>
        private const int VictoryScore = 1000;

        /// <summary>每清除一格的得分。</summary>
        private const int ScorePerClearedGem = 10;

        /// <summary>
        /// 连击加成上限：第 n 级连消的每格得分 = <c>ScorePerClearedGem * n</c>，
        /// 但 n 最高按本值计。<b>为什么要封顶</b>：级联理论无上限，不封顶时一次运气好的连锁
        /// 就能把整局目标分打穿，关卡数值会失去意义。
        /// </summary>
        private const int MaxComboMultiplier = 6;

        /// <summary>胜利战利品模板 ID。</summary>
        private const int VictoryLootItemId = 1002;

        /// <summary>进度千分比的分母。</summary>
        private const int PermilleScale = 1000;

        /// <summary>覆冰难度档数：<see cref="GameplayInitData.UnitCount"/> 会被夹到 <c>0..IceTierCount-1</c>。</summary>
        private const int IceTierCount = 3;

        private readonly Match3Board _board;

        /// <summary>随机源，构造期按 <see cref="GameplayInitData.RandomSeed"/> 播种；补格/洗牌时消费。</summary>
        private Match3Random _random;

        private int _movesLeft;

        private int _score;

        private int _clearedCount;

        private int _processedSteps;

        private int _cascadeDepth;

        /// <summary>最近一手有效交换的评级（每次有效交换归零，随连消级别提升）。</summary>
        private Match3Rating _lastRating;

        /// <summary>当前棋盘可行手数量：每级消解后重算一次，供视图做死局提示。</summary>
        private int _availableMoves;

        /// <summary>是否有尚未结算完的级联：为真时 <see cref="Step(float)"/> 继续消解，<see cref="TrySwap"/> 一律拒绝。</summary>
        private bool _resolving;

        private bool _finished;

        private bool _resultCollected;

        public Match3World(in GameplayInitData init)
        {
            _board = new Match3Board(BoardWidth, BoardHeight);
            _random = new Match3Random(init.RandomSeed);
            _board.Generate(ref _random);

            // 覆冰按关卡难度档铺：UnitCount 在演示里复用为"难度档"，0 = 无冰（保持老行为）。
            _board.ApplyIcePattern(Match3IcePatterns.Build(ResolveIceTier(init.UnitCount)));

            _movesLeft = InitialMoves;
            _score = 0;
            _clearedCount = 0;
            _processedSteps = 0;
            _cascadeDepth = 0;
            _lastRating = Match3Rating.None;
            _resolving = false;
            _finished = false;
            _resultCollected = false;

            _availableMoves = _board.CountAvailableMoves();
        }

        /// <summary>棋盘列数。</summary>
        public int Width
        {
            get { return _board.Width; }
        }

        /// <summary>棋盘行数。</summary>
        public int Height
        {
            get { return _board.Height; }
        }

        /// <summary>剩余步数。</summary>
        public int MovesLeft
        {
            get { return _movesLeft; }
        }

        /// <summary>当前分数。</summary>
        public int Score
        {
            get { return _score; }
        }

        /// <summary>目标分数。</summary>
        public int TargetScore
        {
            get { return VictoryScore; }
        }

        /// <summary>宝石颜色种类数。</summary>
        public int ColorCount
        {
            get { return Match3Board.ColorCount; }
        }

        /// <summary>最近一次有效交换触发了几级消除（每次有效交换归零，每结算一级 +1）。</summary>
        public int CascadeDepth
        {
            get { return _cascadeDepth; }
        }

        /// <summary>已推演步数（<see cref="Step(float)"/> 的有效调用次数，结束后不再增长）。</summary>
        public int ProcessedSteps
        {
            get { return _processedSteps; }
        }

        /// <summary>本局累计清除格数（破冰不计入）。</summary>
        public int ClearedCount
        {
            get { return _clearedCount; }
        }

        /// <summary>当前随机状态（可复现性断言用）。</summary>
        public int RandomState
        {
            get { return _random.State; }
        }

        /// <summary>当前棋盘可行手数量；<c>0</c> 表示死局。</summary>
        public int AvailableMoveCount
        {
            get { return _availableMoves; }
        }

        /// <summary>是否还有未结算完的级联。</summary>
        public bool IsResolving
        {
            get { return _resolving; }
        }

        /// <summary>棋盘版本号（格值/冰层每次变化都 +1）。</summary>
        public int BoardRevision
        {
            get { return _board.Revision; }
        }

        /// <summary>最近一手有效交换的评级。</summary>
        public Match3Rating LastRating
        {
            get { return _lastRating; }
        }

        /// <summary>分数进度千分比（<c>0..1000</c>，达标恒为 <c>1000</c>）。</summary>
        public int ProgressPermille
        {
            get
            {
                if (_score >= VictoryScore)
                {
                    return PermilleScale;
                }

                if (_score <= 0)
                {
                    return 0;
                }

                // 先乘后除避免整数除法把小分数压成 0；分数上限 1000 时乘积不超过 1e6，不会溢出。
                return (_score * PermilleScale) / VictoryScore;
            }
        }

        /// <summary>
        /// 取 (x, y) 的宝石颜色 ID（<c>1..ColorCount</c>）；越界或空位返回 0，不抛异常。
        /// </summary>
        public int GetGem(int x, int y)
        {
            return _board.Get(x, y);
        }

        /// <summary>取 (x, y) 的剩余覆冰层数；越界或无冰返回 0。</summary>
        public int GetIceLayers(int x, int y)
        {
            return _board.GetIce(x, y);
        }

        /// <summary>
        /// 交换相邻两格。越界 / 曼哈顿距离不为 1 / 级联未结算完 / 对局已结束 一律返回 false；
        /// 交换后构不成三连则<b>换回原样并返回 false（不消耗步数）</b>；构成三连则消耗 1 步并返回 true，
        /// 真正的清除要等到下一次 <see cref="Step(float)"/>。
        /// </summary>
        public bool TrySwap(int x1, int y1, int x2, int y2)
        {
            if (_finished || _resolving)
            {
                return false;
            }

            if (!_board.InBounds(x1, y1) || !_board.InBounds(x2, y2))
            {
                return false;
            }

            if (!Match3Board.AreAdjacent(x1, y1, x2, y2))
            {
                return false;
            }

            if (_board.Get(x1, y1) == Match3Board.Empty || _board.Get(x2, y2) == Match3Board.Empty)
            {
                return false;
            }

            _board.Swap(x1, y1, x2, y2);
            if (!_board.HasMatch())
            {
                _board.Swap(x1, y1, x2, y2);
                return false;
            }

            _movesLeft--;
            _cascadeDepth = 0;
            _lastRating = Match3Rating.None;
            _resolving = true;
            return true;
        }

        /// <summary>
        /// 洗牌解开死局，<b>成功即消耗 1 步</b>。
        /// <para>
        /// 拒绝条件：对局已结束 / 级联未结算完 / 当前并非死局。
        /// 只允许死局时洗牌是刻意的——否则玩家可以靠反复洗牌刷出"连消送分"的局面，
        /// 关卡难度就形同虚设。
        /// </para>
        /// </summary>
        public bool TryShuffle()
        {
            if (_finished || _resolving)
            {
                return false;
            }

            if (_availableMoves > 0)
            {
                return false;
            }

            _board.Shuffle(ref _random);
            _movesLeft--;
            _availableMoves = _board.CountAvailableMoves();
            RefreshFinishedState();
            return true;
        }

        /// <summary>
        /// 推进一个逻辑步：有待消解的级联时只结算<b>一级</b>（标记 → 清格计分 → 重力 → 顶部补格），
        /// 否则仅累计步数。对局结束后调用为空操作，不改变任何状态。
        /// </summary>
        public void Step(float deltaSeconds)
        {
            if (_finished)
            {
                return;
            }

            _processedSteps++;

            if (_resolving)
            {
                ResolveOneLevel();
            }

            RefreshFinishedState();
        }

        /// <summary>
        /// 对局是否结束：分数达标立即结束（无需等步数用尽）；否则步数用尽且无待消解级联时结束。
        /// </summary>
        public bool IsFinished
        {
            get { return _finished; }
        }

        /// <summary>
        /// 取回结算报告。未结束或第二次调用一律抛 <see cref="InvalidOperationException"/>。
        /// 战利品数组只在这里按胜负分配一次。
        /// </summary>
        public GameplayResult CollectResult()
        {
            if (_resultCollected)
            {
                throw new InvalidOperationException("GameplayResult 已取回，会话所有权已交还，禁止二次结算。");
            }

            if (!_finished)
            {
                throw new InvalidOperationException("对局尚未结束，禁止取回 GameplayResult。");
            }

            _resultCollected = true;

            bool isVictory = _score >= VictoryScore;

            IReadOnlyList<LootItem> loots = isVictory
                ? new LootItem[] { new LootItem(VictoryLootItemId, 1) }
                : Array.Empty<LootItem>();

            return new GameplayResult(
                GameplayKernelType.Match3,
                isVictory,
                _processedSteps,
                _movesLeft,
                Array.Empty<GameplayTag>(),
                loots);
        }

        /// <summary>
        /// 结算一级：标记 → 清格 → 计分 → 重力补格 → 判断是否还有下一级。
        /// <para>
        /// <b>计分口径</b>：每格基础 10 分，第 n 级连消按 n 倍计（封顶 <see cref="MaxComboMultiplier"/> 倍）。
        /// 这样"连锁"才是真正的收益来源，而不是单纯多消几格。
        /// </para>
        /// <para>
        /// <b>破冰只算标记、不算清除</b>：<see cref="Match3Board.ClearMarked"/> 返回的才是真正被清掉的宝石数，
        /// 破冰的那一轮可能返回 0 —— 此时<b>不推进连消级数、不加分</b>，但依然要做重力补格，
        /// 因为被破冰的格子并没有空出来，重力实际不会移动任何东西，这里仍走一遍是保持路径统一。
        /// </para>
        /// </summary>
        private void ResolveOneLevel()
        {
            int marked = _board.MarkMatches();
            if (marked == 0)
            {
                // 防御分支：进入待消解状态时必然已有三连，正常流程不会走到这里。
                _resolving = false;
                return;
            }

            int cleared = _board.ClearMarked();
            if (cleared > 0)
            {
                _cascadeDepth++;
                int multiplier = _cascadeDepth < MaxComboMultiplier ? _cascadeDepth : MaxComboMultiplier;
                _score += ScorePerClearedGem * multiplier * cleared;
                _clearedCount += cleared;
                _lastRating = ToRating(_cascadeDepth);
            }

            _board.CollapseAndRefill(ref _random);
            _availableMoves = _board.CountAvailableMoves();
            _resolving = _board.HasMatch();
        }

        /// <summary>
        /// 刷新结束标志：分数达标立即胜利结束（丢弃剩余级联）；步数用尽且无待消解级联时结束。
        /// </summary>
        private void RefreshFinishedState()
        {
            if (_finished)
            {
                return;
            }

            if (_score >= VictoryScore)
            {
                _finished = true;
                _resolving = false;
                return;
            }

            if (_movesLeft <= 0 && !_resolving)
            {
                _finished = true;
            }
        }

        /// <summary>连消级数 → 评级；超过 5 级一律 <see cref="Match3Rating.Unbelievable"/>。</summary>
        private static Match3Rating ToRating(int cascadeDepth)
        {
            if (cascadeDepth <= 0)
            {
                return Match3Rating.None;
            }

            if (cascadeDepth >= (int)Match3Rating.Unbelievable)
            {
                return Match3Rating.Unbelievable;
            }

            return (Match3Rating)cascadeDepth;
        }

        /// <summary>把 <see cref="GameplayInitData.UnitCount"/> 夹成合法的覆冰难度档。</summary>
        private static int ResolveIceTier(int rawTier)
        {
            if (rawTier <= 0)
            {
                return 0;
            }

            return rawTier >= IceTierCount ? IceTierCount - 1 : rawTier;
        }
    }
}
