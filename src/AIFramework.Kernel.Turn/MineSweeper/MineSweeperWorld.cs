#nullable enable
using System;
using System.Collections.Generic;
using AIFramework.Contracts.Gameplay;

namespace AIFramework.Kernel.Turn.MineSweeper
{
    public sealed class MineSweeperSettlement
    {
        private bool _notified;

        public MineSweeperSettlement(bool victory, int exploded, int score, float remaining, int energy,
            int threshold, int itemA, int itemB)
        {
            Victory = victory;
            BaseScore = score;
            bool clean = exploded == 0;
            ClearBonus = victory && clean ? 3000 : 0;
            TimeBonus = victory ? (int)(remaining / (clean ? 0.1d : 0.5d) * 3d) : 0;
            EnergyBonus = clean && threshold > 0 ? (int)(energy * (500f / threshold)) : 0;
            UnusedBonus = clean ? (itemA + itemB) * 500 : 0;
        }

        public bool Victory { get; }
        public int BaseScore { get; }
        public int ClearBonus { get; }
        public int TimeBonus { get; }
        public int EnergyBonus { get; }
        public int UnusedBonus { get; }
        public int Total => BaseScore + ClearBonus + TimeBonus + EnergyBonus + UnusedBonus;

        public void NotifyOnce(Action<bool> notify)
        {
            if (_notified) return;
            _notified = true;
            notify(Victory);
        }
    }

    /// <summary>
    /// 扫雷沙盒（卡带 <c>MineSweeper</c>）：Kernel.Turn 的又一套内容，
    /// 验证"网格 + 一次性生成 + 洪水填充 + 能量掉落"这类玩法同样能挂进回合进出门。
    /// <para>
    /// 扫雷与回合内核同在 <c>Kernel.Turn</c> 程序集，但使用独立卡带 ID 并只输出通用会话结果。
    /// </para>
    /// <para>
    /// <b>核心规则（对齐线上原版，非"一击必杀"）</b>：
    /// ① <b>踩雷不判负</b>——只翻出该雷、按 <c>min(已踩雷数 * 500, 2500)</c> 递增扣分并清空能量，
    ///    玩家可以继续玩，直到翻开全部安全格才算胜利。因此本局唯一的结束条件是"通关"。
    /// ② <b>能量掉落</b>——每翻开一个安全格累积 1 点能量，满 <see cref="EnergyThreshold"/> 点触发一次掉落，
    ///    掉落次序固定循环：第 1、3 次给道具 A，第 2、4 次给道具 B，第 5 次起转为 +500 分。
    ///    道具已满 <see cref="ItemCap"/> 时该次掉落同样转为 +500 分。
    /// ③ <b>道具 A（扫描）</b>——以目标格为中心的十字（上下左右各 1 格，共 5 格）：
    ///    范围内雷自动插旗、范围内安全格全部翻开，并标记"已探测"。
    /// ④ <b>道具 B（探测）</b>——在所有尚未翻开且未插旗的雷里确定性地挑一颗自动插旗并标记"已探测"。
    /// ⑤ <b>首点安全</b>——第一次翻开时才生成盘面，且生成器强制让首点落在起手安全区内。
    /// </para>
    /// <para>
    /// <b>确定性</b>：同一 <see cref="GameplayInitData.RandomSeed"/> + 同一操作序列 → 完全相同的盘面与分数。
    /// 随机源为内核私有的 xorshift32，不依赖宿主 <c>System.Random</c> 的实现差异。
    /// </para>
    /// </summary>
    public sealed class MineSweeperWorld
        : ITimedGameplaySession,
          IGameplayStepContract,
          IMineSweeperReadView,
          IMineSweeperInput
    {
        /// <summary>扫雷默认卡带标识。</summary>
        public static readonly GameplayCartridgeId DefaultCartridgeId = new GameplayCartridgeId("MineSweeper");

        /// <summary>手动翻开一格的得分。</summary>
        private const int ScoreRevealManual = 10;

        /// <summary>能量溢出（掉落转分数）的基准分。</summary>
        private const int ScoreEnergyOverflow = 500;

        /// <summary>每次踩雷递增的扣分基数。</summary>
        private const int MinePenaltyStep = 500;

        /// <summary>踩雷累计扣分上限。</summary>
        private const int MinePenaltyCap = 2500;

        /// <summary>单种道具的持有上限。</summary>
        private const int ItemCap = 2;

        /// <summary>道具 A 十字臂长（含中心共 5 格）。</summary>
        private const int ScanArmLength = 1;

        private readonly int _rows;
        private readonly int _cols;
        private readonly int _mineCount;
        private readonly int _safeZoneSize;
        private readonly int _seed;
        private readonly int _levelId;
        private readonly GameSessionId _sessionId;
        private readonly GameplayCartridgeId _cartridgeId;

        /// <summary>能量阈值：由开局负载指定（原版在 Bootstrap 上可调，默认 20）。</summary>
        private readonly int _energyThreshold;

        /// <summary>本局时间上限（秒）；0 表示不限时。</summary>
        private readonly float _timeLimitSeconds;

        private MineSweeperBoard? _board;
        private DeterministicRandom? _random;

        private int _flagCount;
        private int _revealedSafeCount;
        private int _score;
        private int _revealScore;
        private int _penaltyScore;
        private int _energy;
        private int _energyDrops;
        private int _explodedCount;
        private int _itemA;
        private int _itemB;
        private int _stepCount;
        private float _elapsedSeconds;
        private bool _timedOut;
        private bool _isPaused;
        private bool _cleared;
        private bool _boardReady;
        private bool _resultCollected;

        /// <summary>最近一次掉落的类型，供表现层播放对应特效。</summary>
        private MineSweeperDropKind _lastDrop;

        /// <summary>最近一次成功操作的行为反馈。</summary>
        private MineSweeperActionFeedback _lastFeedback;

        /// <summary>单次操作可能多次满槽掉落的定长缓冲（零堆分配）。</summary>
        private readonly MineSweeperDropKind[] _lastDrops = new MineSweeperDropKind[16];

        /// <summary>本次操作实际记录的掉落数量。</summary>
        private int _lastDropCount;

        /// <summary>
        /// 带开局负载的构造：棋盘尺寸、雷数、安全区、种子由 <see cref="MineSweeperSetupPayload"/> 指定。
        /// </summary>
        /// <param name="init">会话初始化数据；<c>RandomSeed</c> 在负载未给种子时作为兜底。</param>
        /// <param name="setup">开局负载；<c>null</c> 时用默认 14×14 / 45 雷 / 安全区 6。</param>
        /// <param name="sessionId">会话身份；默认由上层决定，结果为 <see cref="GameSessionId.None"/>。</param>
        /// <param name="cartridgeId">卡带标识；未提供时使用 <see cref="DefaultCartridgeId"/>。</param>
        /// <exception cref="ArgumentOutOfRangeException">棋盘参数非法（尺寸非正、雷数越界、安全区过大）。</exception>
        public MineSweeperWorld(
            in GameplayInitData init,
            MineSweeperSetupPayload? setup = null,
            GameSessionId sessionId = default,
            GameplayCartridgeId cartridgeId = default)
        {
            _levelId = init.LevelId;
            _sessionId = sessionId;
            _cartridgeId = cartridgeId.IsValid ? cartridgeId : DefaultCartridgeId;

            int rows = setup?.Rows ?? MineSweeperSetupPayload.DefaultRows;
            int cols = setup?.Cols ?? MineSweeperSetupPayload.DefaultCols;
            int mines = setup?.MineCount ?? MineSweeperSetupPayload.DefaultMines;
            int safeZone = setup?.SafeZoneSize ?? MineSweeperSetupPayload.DefaultSafeZoneSize;

            if (rows <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(setup), rows, "扫雷行数必须为正。");
            }

            if (cols <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(setup), cols, "扫雷列数必须为正。");
            }

            if (mines <= 0 || mines >= rows * cols)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(setup), mines, "扫雷雷数必须大于 0 且小于格子总数。");
            }

            if (safeZone <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(setup), safeZone, "起手安全区大小必须为正。");
            }

            _rows = rows;
            _cols = cols;
            _mineCount = mines;
            _safeZoneSize = safeZone;

            // 能量阈值必须为正：0 或负数会让 while 循环永远成立（死循环）。
            int threshold = setup?.EnergyThreshold ?? MineSweeperSetupPayload.DefaultEnergyThreshold;
            _energyThreshold = threshold > 0 ? threshold : MineSweeperSetupPayload.DefaultEnergyThreshold;
            _timeLimitSeconds = setup != null && setup.TimeLimitSeconds > 0f ? setup.TimeLimitSeconds : 0f;

            // 种子优先级：负载显式给的非 0 种子 > 会话种子 > 关卡号兜底。
            int seed = setup != null && setup.Seed != 0 ? setup.Seed : init.RandomSeed;
            if (seed == 0)
            {
                seed = _levelId != 0 ? _levelId : 1;
            }

            _seed = seed;

            ResetState();
        }

        /// <summary>本局使用的随机种子（回放/诊断用）。</summary>
        public int Seed
        {
            get { return _seed; }
        }

        /// <summary>棋盘是否已生成（首次翻开前为 <c>false</c>）。</summary>
        public bool IsBoardReady
        {
            get { return _boardReady; }
        }

        /// <summary>剩余道具 A（扫描）次数。</summary>
        public int ItemACount
        {
            get { return _itemA; }
        }

        /// <summary>剩余道具 B（探测）次数。</summary>
        public int ItemBCount
        {
            get { return _itemB; }
        }

        /// <summary>能量阈值（表现层画进度条用）。</summary>
        public int EnergyThreshold
        {
            get { return _energyThreshold; }
        }

        /// <summary>
        /// 能量阈值默认值（保留常量供测试与外部引用；实际生效值见 <see cref="EnergyThreshold"/>）。
        /// </summary>
        public const int EnergyThresholdValue = MineSweeperSetupPayload.DefaultEnergyThreshold;

        /// <summary>已累计的掉落次数。</summary>
        public int EnergyDropCount
        {
            get { return _energyDrops; }
        }

        /// <inheritdoc />
        public int ExplodedCount
        {
            get { return _explodedCount; }
        }

        /// <inheritdoc />
        public int RevealScore
        {
            get { return _revealScore; }
        }

        /// <inheritdoc />
        public int PenaltyScore
        {
            get { return _penaltyScore; }
        }

        /// <inheritdoc />
        public MineSweeperActionFeedback LastFeedback
        {
            get { return _lastFeedback; }
        }

        /// <inheritdoc />
        public int LastDropCount
        {
            get { return _lastDropCount; }
        }

        /// <inheritdoc />
        public MineSweeperDropKind GetLastDrop(int index)
        {
            if (index < 0 || index >= _lastDropCount)
            {
                return MineSweeperDropKind.None;
            }

            return _lastDrops[index];
        }

        /// <summary>最近一次掉落类型。</summary>
        public MineSweeperDropKind LastDrop
        {
            get { return _lastDrop; }
        }

        /// <inheritdoc />
        public int Rows
        {
            get { return _rows; }
        }

        /// <inheritdoc />
        public int Cols
        {
            get { return _cols; }
        }

        /// <inheritdoc />
        public int MineCount
        {
            get { return _mineCount; }
        }

        /// <inheritdoc />
        public int FlagCount
        {
            get { return _flagCount; }
        }

        /// <inheritdoc />
        public int RevealedSafeCount
        {
            get { return _revealedSafeCount; }
        }

        /// <inheritdoc />
        public int TotalSafeCount
        {
            get { return _rows * _cols - _mineCount; }
        }

        /// <inheritdoc />
        public int Score
        {
            get { return _score; }
        }

        /// <inheritdoc />
        public int Energy
        {
            get { return _energy; }
        }

        /// <inheritdoc />
        public bool IsExploded
        {
            get { return _explodedCount > 0; }
        }

        /// <inheritdoc />
        public bool IsCleared
        {
            get { return _cleared; }
        }

        /// <summary>
        /// 答案视图：<c>(row, col)</c> 是否为雷。<b>仅供测试与调试</b>，表现层严禁调用。
        /// <para>
        /// <b>为什么要有它</b>：无猜解的核心断言是"完美玩家按正确答案操作能通关且不踩雷"。
        /// 若测试只能靠 <see cref="GetCellState"/> 反推安全格，它就必须先踩一次雷才知道哪格是雷，
        /// 断言随即自相矛盾。这里提供只读答案，测试才能模拟"全知玩家"。
        /// </para>
        /// <para>盘面未生成时恒返回 <c>false</c>（此时尚未布雷）。</para>
        /// </summary>
        public bool IsMineAt(int row, int col)
        {
            if (!_boardReady || _board == null || !_board.InBounds(row, col))
            {
                return false;
            }

            return _board.IsMine(_board.Index(row, col));
        }

        /// <summary>答案视图：盘面是否已生成。</summary>
        public bool HasBoard
        {
            get { return _boardReady; }
        }

        /// <inheritdoc />
        public MineSweeperCellState GetCellState(int row, int col)
        {
            if (!_boardReady || _board == null || !_board.InBounds(row, col))
            {
                return MineSweeperCellState.Hidden;
            }

            return _board.GetState(_board.Index(row, col));
        }

        /// <inheritdoc />
        public bool IsProbed(int row, int col)
        {
            if (!_boardReady || _board == null || !_board.InBounds(row, col))
            {
                return false;
            }

            return _board.IsProbed(_board.Index(row, col));
        }

        /// <inheritdoc />
        public int GetNeighborMines(int row, int col)
        {
            if (_board == null || !_board.InBounds(row, col))
            {
                return 0;
            }

            return _board.GetNeighborMines(row, col);
        }

        /// <inheritdoc />
        public bool TryInitializeBoard()
        {
            if (IsFinished || _board == null)
            {
                return false;
            }

            if (_boardReady)
            {
                return true;
            }

            ClearFeedback();
            return EnsureBoardReady(_rows / 2, _cols / 2);
        }

        /// <inheritdoc />
        public bool TryReveal(int row, int col)
        {
            if (IsFinished || _board == null || !_board.InBounds(row, col))
            {
                return false;
            }

            bool firstClick = false;
            if (!_boardReady)
            {
                // 首点安全：等到玩家真的点了第一下才生成盘面，且生成器会强制让首点落在安全区内。
                if (!EnsureBoardReady(row, col))
                {
                    return false;
                }

                firstClick = true;
            }

            int index = _board.Index(row, col);
            MineSweeperCellState state = _board.GetState(index);

            // 首点已被起手安全区自动翻开：这次点击本身就是成功的，不能按"已翻开"拒绝，
            // 否则玩家点下去没反应，会以为点歪了。计分照常，否则"首点无收益"与其它点击不一致。
            if (firstClick && state == MineSweeperCellState.Revealed)
            {
                ClearFeedback();
                int scoreBefore = _score;
                _revealScore += ScoreRevealManual;
                AddScore(ScoreRevealManual);
                _lastFeedback = new MineSweeperActionFeedback(
                    _score - scoreBefore, 0, false, 1, 0, false, row, col);
                return true;
            }

            if (state != MineSweeperCellState.Hidden)
            {
                return false;
            }

            ClearFeedback();

            if (_board.IsMine(index))
            {
                // 踩雷不判负：只翻出这一颗并扣分、清空能量，玩家可以继续。
                int scoreBefore = _score;
                bool energyCleared = _energy > 0;
                ExplodeCell(index);
                int actualDelta = _score - scoreBefore;
                _penaltyScore += -actualDelta;
                _lastFeedback = new MineSweeperActionFeedback(
                    actualDelta, 0, energyCleared, 0, 1, false, row, col);
                return true;
            }

            int safeScoreBefore = _score;
            int revealed = FloodReveal(row, col);
            int revealPts = ScoreRevealManual * Math.Max(1, revealed);
            _revealScore += revealPts;
            AddScore(revealPts);
            int safeScoreDelta = _score - safeScoreBefore;
            AddEnergy(revealed);
            _lastFeedback = new MineSweeperActionFeedback(
                safeScoreDelta, revealed, false, revealed, 0, false, row, col);
            CheckCleared();
            return true;
        }

        /// <inheritdoc />
        public bool TryToggleFlag(int row, int col)
        {
            if (IsFinished || _board == null || !_board.InBounds(row, col))
            {
                return false;
            }

            if (!_boardReady)
            {
                // 插旗不触发盘面生成：盘面尚未生成时无从判断，直接拒绝。
                // 这样"首点安全"的锚点始终由第一次真正翻开决定，语义不会分叉。
                return false;
            }

            int index = _board.Index(row, col);
            MineSweeperCellState state = _board.GetState(index);
            if (state == MineSweeperCellState.Hidden)
            {
                ClearFeedback();
                _board.SetState(index, MineSweeperCellState.Flagged);
                _flagCount++;
                _lastFeedback = new MineSweeperActionFeedback(0, 0, false, 0, 0, true, row, col);
                return true;
            }

            if (state == MineSweeperCellState.Flagged)
            {
                // 被道具 A/B 探测锁定的雷不允许手动拔旗（对齐原版）。
                if (_board.IsProbed(index))
                {
                    return false;
                }

                ClearFeedback();
                _board.SetState(index, MineSweeperCellState.Hidden);
                _board.SetProbed(index, false);
                _flagCount--;
                _lastFeedback = new MineSweeperActionFeedback(0, 0, false, 0, 0, false, row, col);
                return true;
            }

            return false;
        }

        /// <inheritdoc />
        public bool TryChord(int row, int col)
        {
            if (IsFinished || !_boardReady || _board == null || !_board.InBounds(row, col))
            {
                return false;
            }

            int index = _board.Index(row, col);
            if (_board.GetState(index) != MineSweeperCellState.Revealed)
            {
                return false;
            }

            int number = _board.GetNeighborMines(index);
            if (number <= 0)
            {
                return false;
            }

            int flags = CountNeighborFlags(row, col);
            if (flags != number)
            {
                return false;
            }

            int revealed = 0;
            int explodedDelta = 0;
            int penaltyAccum = 0;
            bool energyCleared = false;
            bool any = false;

            for (int dr = -1; dr <= 1; dr++)
            {
                for (int dc = -1; dc <= 1; dc++)
                {
                    if (dr == 0 && dc == 0)
                    {
                        continue;
                    }

                    int nr = row + dr;
                    int nc = col + dc;
                    if (!_board.InBounds(nr, nc))
                    {
                        continue;
                    }

                    int nIndex = _board.Index(nr, nc);
                    if (_board.GetState(nIndex) != MineSweeperCellState.Hidden)
                    {
                        continue;
                    }

                    if (!any)
                    {
                        ClearFeedback();
                        any = true;
                    }

                    if (_board.IsMine(nIndex))
                    {
                        // 插错旗导致和弦踩雷：翻出该雷并递进扣分、清空能量，但不终止本局。
                        _board.SetState(nIndex, MineSweeperCellState.Exploded);
                        _explodedCount++;
                        explodedDelta++;
                        penaltyAccum += Math.Min(_explodedCount * MinePenaltyStep, MinePenaltyCap);
                        if (_energy > 0)
                        {
                            energyCleared = true;
                        }

                        _energy = 0;
                        continue;
                    }

                    revealed += FloodReveal(nr, nc);
                }
            }

            if (!any)
            {
                return false;
            }

            int revealPts = ScoreRevealManual * revealed;
            _revealScore += revealPts;
            int scoreBefore = _score;
            int rawNetDelta = revealPts - penaltyAccum;
            _score = Math.Max(0, _score + rawNetDelta);
            int actualDelta = _score - scoreBefore;

            if (penaltyAccum > 0)
            {
                int actualPenalty = Math.Max(0, revealPts - actualDelta);
                _penaltyScore += actualPenalty;
            }

            int energyDelta = 0;
            if (explodedDelta == 0 && revealed > 0)
            {
                energyDelta = revealed;
                AddEnergy(revealed);
            }

            _lastFeedback = new MineSweeperActionFeedback(
                actualDelta, energyDelta, energyCleared, revealed, explodedDelta, false, row, col);
            CheckCleared();
            return true;
        }

        /// <inheritdoc />
        public bool TryUseScanItem(int row, int col)
        {
            if (IsFinished || _itemA <= 0 || !_boardReady || _board == null)
            {
                return false;
            }

            if (!_board.InBounds(row, col))
            {
                return false;
            }

            int centerIndex = _board.Index(row, col);
            // 已翻开的格子扫描没有意义（原版同样直接返回）。
            if (_board.GetState(centerIndex) == MineSweeperCellState.Revealed)
            {
                return false;
            }

            ClearFeedback();

            // 十字范围：中心 + 上下左右各 ScanArmLength 格。
            int revealed = 0;
            for (int step = -ScanArmLength; step <= ScanArmLength; step++)
            {
                ApplyScanAt(row + step, col, ref revealed);
                if (step != 0)
                {
                    ApplyScanAt(row, col + step, ref revealed);
                }
            }

            _itemA--;
            _lastDrop = MineSweeperDropKind.ScanUsed;

            int scoreDelta = 0;
            if (revealed > 0)
            {
                int revealPts = ScoreRevealManual * revealed;
                _revealScore += revealPts;
                int scoreBefore = _score;
                AddScore(revealPts);
                scoreDelta = _score - scoreBefore;
                AddEnergy(revealed);
            }

            _lastFeedback = new MineSweeperActionFeedback(
                scoreDelta, revealed, false, revealed, 0, false, row, col);
            CheckCleared();
            return true;
        }

        /// <inheritdoc />
        public bool TryUseProbeItem()
        {
            if (IsFinished || _itemB <= 0 || !_boardReady || _board == null)
            {
                return false;
            }

            // 在所有"未翻开且未插旗"的雷里按原版 DJB2 哈希确定性地挑一颗（零分配）。
            int candidates = 0;
            int hash = 5381;
            for (int index = 0; index < _board.Size; index++)
            {
                if (!IsProbeCandidate(index))
                {
                    continue;
                }

                if (candidates > 0)
                {
                    hash = Djb2Step(hash, '|');
                }

                int r = index / _board.Cols;
                int c = index % _board.Cols;
                hash = Djb2Int(hash, r);
                hash = Djb2Step(hash, ',');
                hash = Djb2Int(hash, c);
                candidates++;
            }

            if (candidates == 0)
            {
                return false;
            }

            int safeHash = hash == int.MinValue ? 0 : Math.Abs(hash);
            int target = safeHash % candidates;
            int cursor = 0;
            int chosen = -1;
            for (int index = 0; index < _board.Size; index++)
            {
                if (!IsProbeCandidate(index))
                {
                    continue;
                }

                if (cursor == target)
                {
                    chosen = index;
                    break;
                }

                cursor++;
            }

            if (chosen < 0)
            {
                return false;
            }

            ClearFeedback();
            _board.SetState(chosen, MineSweeperCellState.Flagged);
            _board.SetProbed(chosen, true);
            _flagCount++;
            _itemB--;
            _lastDrop = MineSweeperDropKind.ProbeUsed;
            _lastFeedback = new MineSweeperActionFeedback(
                0, 0, false, 0, 0, true, chosen / _board.Cols, chosen % _board.Cols);
            CheckCleared();
            return true;
        }

        /// <inheritdoc />
        public void Reset()
        {
            ResetState();
        }

        /// <inheritdoc />
        public float ElapsedSeconds
        {
            get { return _elapsedSeconds; }
        }

        /// <inheritdoc />
        public float TimeLimitSeconds
        {
            get { return _timeLimitSeconds; }
        }

        /// <inheritdoc />
        public float RemainingSeconds
        {
            get
            {
                if (_timeLimitSeconds <= 0f)
                {
                    return 0f;
                }

                float remaining = _timeLimitSeconds - _elapsedSeconds;
                return remaining > 0f ? remaining : 0f;
            }
        }

        /// <inheritdoc />
        public bool IsTimedOut
        {
            get { return _timedOut; }
        }

        /// <inheritdoc />
        public bool IsPaused
        {
            get { return _isPaused; }
            set { _isPaused = value; }
        }

        public GameplayStepMode StepMode
        {
            get { return GameplayStepMode.Variable; }
        }

        public float FixedDeltaSeconds
        {
            get { return 0f; }
        }

        public GameSessionId SessionId
        {
            get { return _sessionId; }
        }

        public GameplayCartridgeId CartridgeId
        {
            get { return _cartridgeId; }
        }

        /// <inheritdoc />
        public void Step(float deltaSeconds)
        {
            if (IsFinished)
            {
                return;
            }

            _stepCount++;

            if (!_isPaused && deltaSeconds > 0f)
            {
                _elapsedSeconds += deltaSeconds;
                if (_timeLimitSeconds > 0f && _elapsedSeconds >= _timeLimitSeconds)
                {
                    _elapsedSeconds = _timeLimitSeconds;
                    _timedOut = true;
                }
            }
        }

        /// <inheritdoc />
        public bool IsFinished
        {
            get { return _cleared || _timedOut; }
        }

        /// <inheritdoc />
        public GameplayResult CollectResult()
        {
            if (!IsFinished)
            {
                throw new InvalidOperationException("对局尚未结束，不能取回结算报告。");
            }

            if (_resultCollected)
            {
                throw new InvalidOperationException("结算报告已取回，不能重复取回。");
            }

            _resultCollected = true;

            return new GameplayResult(_sessionId, _cartridgeId, _cleared, _stepCount);
        }

        private void ResetState()
        {
            _board = new MineSweeperBoard(_rows, _cols);
            _random = new DeterministicRandom(_seed);
            _flagCount = 0;
            _revealedSafeCount = 0;
            _score = 0;
            _revealScore = 0;
            _penaltyScore = 0;
            _energy = 0;
            _energyDrops = 0;
            _explodedCount = 0;
            _itemA = 0;
            _itemB = 0;
            _stepCount = 0;
            _elapsedSeconds = 0f;
            _timedOut = false;
            _isPaused = false;
            _cleared = false;
            _boardReady = false;
            _resultCollected = false;
            _lastDrop = MineSweeperDropKind.None;
            ClearFeedback();
        }

        private void ClearFeedback()
        {
            _lastFeedback = MineSweeperActionFeedback.Empty;
            _lastDropCount = 0;
            Array.Clear(_lastDrops, 0, _lastDrops.Length);
        }

        private static int Djb2Step(int hash, char ch)
        {
            unchecked
            {
                return (hash << 5) + hash + ch;
            }
        }

        private static int Djb2Int(int hash, int value)
        {
            if (value == 0)
            {
                return Djb2Step(hash, '0');
            }

            Span<char> digits = stackalloc char[12];
            int len = 0;
            int v = value;
            while (v > 0)
            {
                digits[len++] = (char)('0' + (v % 10));
                v /= 10;
            }

            for (int i = len - 1; i >= 0; i--)
            {
                hash = Djb2Step(hash, digits[i]);
            }

            return hash;
        }

        /// <summary>该索引是否是道具 B 的合法目标：未翻开、未插旗、且确实是雷。</summary>
        private bool IsProbeCandidate(int index)
        {
            if (_board == null || !_board.IsMine(index))
            {
                return false;
            }

            return _board.GetState(index) == MineSweeperCellState.Hidden;
        }

        /// <summary>
        /// 扫描落在 (row, col) 上的一格：雷自动插旗，安全格翻开。返回新翻开的安全格数量累加到
        /// <paramref name="revealed"/>。
        /// </summary>
        private void ApplyScanAt(int row, int col, ref int revealed)
        {
            if (_board == null || !_board.InBounds(row, col))
            {
                return;
            }

            int index = _board.Index(row, col);
            _board.SetProbed(index, true);

            MineSweeperCellState state = _board.GetState(index);

            if (_board.IsMine(index))
            {
                // 扫描会把范围内的雷直接插旗（原版行为），已翻开的雷不再处理。
                if (state == MineSweeperCellState.Hidden)
                {
                    _board.SetState(index, MineSweeperCellState.Flagged);
                    _flagCount++;
                }

                return;
            }

            if (state == MineSweeperCellState.Flagged)
            {
                // 安全格上插错了旗：扫描时清掉这面旗，然后正常翻开。
                _board.SetState(index, MineSweeperCellState.Hidden);
                _flagCount--;
                state = MineSweeperCellState.Hidden;
            }

            if (state != MineSweeperCellState.Hidden)
            {
                return;
            }

            revealed += FloodReveal(row, col);
        }

        /// <summary>
        /// 翻出一颗雷：标记为已踩中、递增扣分、清空能量。不结束本局。
        /// </summary>
        private void ExplodeCell(int index)
        {
            if (_board == null)
            {
                return;
            }

            _board.SetState(index, MineSweeperCellState.Exploded);
            _explodedCount++;

            // 扣分随已踩雷数递增，但封顶；总分不会被扣成负数。
            int penalty = Math.Min(_explodedCount * MinePenaltyStep, MinePenaltyCap);
            _score = Math.Max(0, _score - penalty);

            // 踩雷清空能量（原版行为：惩罚一次失误，避免玩家靠踩雷刷能量）。
            _energy = 0;
        }

        /// <summary>
        /// 生成盘面并自动展开起手安全区。<paramref name="anchorRow"/>/<paramref name="anchorCol"/>
        /// 是玩家第一次点的位置，生成器会强制让安全区覆盖它。
        /// </summary>
        private bool EnsureBoardReady(int anchorRow, int anchorCol)
        {
            if (_boardReady || _board == null || _random == null)
            {
                return _boardReady;
            }

            var generator = new MineSweeperGenerator(_board, _random);
            if (!generator.Generate(_mineCount, _safeZoneSize, anchorRow, anchorCol))
            {
                // 参数过于苛刻（雷数接近满盘）时生成失败：本次输入视为无效，保持未生成状态。
                return false;
            }

            _boardReady = true;

            // 自动展开起手安全区，玩家一进来就能看到一片已开的区域。
            IReadOnlyList<int> startZone = generator.StartZone;
            for (int i = 0; i < startZone.Count; i++)
            {
                int index = startZone[i];
                if (_board.GetState(index) == MineSweeperCellState.Hidden)
                {
                    _board.SetState(index, MineSweeperCellState.Revealed);
                    _revealedSafeCount++;
                }
            }

            // 安全区外围若还有 0 雷格，按洪水填充继续展开。
            ExpandZeroRegionsAround(startZone);

            CheckCleared();
            return true;
        }

        /// <summary>对起手安全区外围的 0 雷格做一次洪水填充。</summary>
        private void ExpandZeroRegionsAround(IReadOnlyList<int> startZone)
        {
            if (_board == null)
            {
                return;
            }

            for (int i = 0; i < startZone.Count; i++)
            {
                int index = startZone[i];
                if (_board.GetNeighborMines(index) != 0)
                {
                    continue;
                }

                int row = index / _board.Cols;
                int col = index % _board.Cols;
                FloodReveal(row, col);
            }
        }

        /// <summary>
        /// 从 (row, col) 起做洪水填充：翻开该格，若周围雷数为 0 则继续展开邻居。
        /// </summary>
        /// <returns>本次新翻开的安全格数量。</returns>
        private int FloodReveal(int row, int col)
        {
            if (_board == null)
            {
                return 0;
            }

            int opened = 0;
            var stack = new Stack<int>();
            stack.Push(_board.Index(row, col));

            while (stack.Count > 0)
            {
                int index = stack.Pop();
                if (_board.GetState(index) != MineSweeperCellState.Hidden)
                {
                    continue;
                }

                if (_board.IsMine(index))
                {
                    // 洪水填充绝不翻开雷格（只有显式点击才会踩雷）。
                    continue;
                }

                _board.SetState(index, MineSweeperCellState.Revealed);
                _revealedSafeCount++;
                opened++;

                if (_board.GetNeighborMines(index) != 0)
                {
                    continue;
                }

                int r = index / _board.Cols;
                int c = index % _board.Cols;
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
                        if (_board.InBounds(nr, nc))
                        {
                            int nIndex = _board.Index(nr, nc);
                            if (_board.GetState(nIndex) == MineSweeperCellState.Hidden)
                            {
                                stack.Push(nIndex);
                            }
                        }
                    }
                }
            }

            return opened;
        }

        private int CountNeighborFlags(int row, int col)
        {
            if (_board == null)
            {
                return 0;
            }

            int flags = 0;
            for (int dr = -1; dr <= 1; dr++)
            {
                for (int dc = -1; dc <= 1; dc++)
                {
                    if (dr == 0 && dc == 0)
                    {
                        continue;
                    }

                    int nr = row + dr;
                    int nc = col + dc;
                    if (!_board.InBounds(nr, nc))
                    {
                        continue;
                    }

                    MineSweeperCellState neighborState = _board.GetState(_board.Index(nr, nc));
                    if (neighborState == MineSweeperCellState.Flagged || neighborState == MineSweeperCellState.Exploded)
                    {
                        flags++;
                    }
                }
            }

            return flags;
        }

        private void AddScore(int amount)
        {
            if (amount == 0)
            {
                return;
            }

            _score = Math.Max(0, _score + amount);
        }

        /// <summary>
        /// 累加能量并按阈值结算掉落。掉落次序：第 1、3 次给道具 A，第 2、4 次给道具 B，
        /// 第 5 次起转分数；对应道具已满时同样转分数。
        /// </summary>
        private void AddEnergy(int amount)
        {
            if (amount <= 0)
            {
                return;
            }

            _energy += amount;
            while (_energy >= _energyThreshold)
            {
                _energy -= _energyThreshold;
                _energyDrops++;
                DistributeDrop();
            }
        }

        private void DistributeDrop()
        {
            bool giveA = _energyDrops == 1 || _energyDrops == 3;
            bool giveB = _energyDrops == 2 || _energyDrops == 4;

            if (giveA && _itemA < ItemCap)
            {
                _itemA++;
                _lastDrop = MineSweeperDropKind.ItemA;
                RecordDrop(MineSweeperDropKind.ItemA);
                return;
            }

            if (giveB && _itemB < ItemCap)
            {
                _itemB++;
                _lastDrop = MineSweeperDropKind.ItemB;
                RecordDrop(MineSweeperDropKind.ItemB);
                return;
            }

            // 其余情况（含道具已满）一律转为分数。
            _score += ScoreEnergyOverflow;
            _lastDrop = MineSweeperDropKind.Score;
            RecordDrop(MineSweeperDropKind.Score);
        }

        private void RecordDrop(MineSweeperDropKind drop)
        {
            if (_lastDropCount < _lastDrops.Length)
            {
                _lastDrops[_lastDropCount++] = drop;
            }
        }

        private void CheckCleared()
        {
            if (_cleared)
            {
                return;
            }

            if (_revealedSafeCount >= TotalSafeCount)
            {
                _cleared = true;
            }
        }
    }
}
