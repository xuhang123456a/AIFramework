#nullable enable
using System;

namespace AIFramework.Kernel.Turn.Match3
{
    /// <summary>
    /// 三消网格：颜色存取、覆冰层、三连标记、清格、列内重力与顶部补格、死局洗牌。
    /// 不含分数/步数/评级等会话状态——那些属于 <see cref="Match3World"/>。
    /// <para>
    /// <b>坐标约定</b>：x 向右（<c>0..Width-1</c>），y 向上（<c>0</c> 为最底行，<c>Height-1</c> 为最顶行）。
    /// 因此「下落」= y 减小，「顶部补格」= 从空位向上填到 <c>Height-1</c>。
    /// </para>
    /// <para>
    /// <b>覆冰是格子的属性而不是宝石的属性</b>：宝石会随重力下落，冰不会。
    /// 因此冰层单独存在 <see cref="_ice"/> 里，与 <see cref="_cells"/> 一一对应但生命周期完全独立。
    /// 若把冰记在宝石上，重力一压冰就会跟着宝石跑，那是错的。
    /// </para>
    /// <para>
    /// 所有缓冲（格值 / 冰层 / 标记位 / 候选颜色）都在构造期一次分配，消解路径零分配。
    /// </para>
    /// </summary>
    internal sealed class Match3Board
    {
        /// <summary>棋盘默认宽（列数）。</summary>
        internal const int DefaultWidth = 8;

        /// <summary>棋盘默认高（行数）。</summary>
        internal const int DefaultHeight = 8;

        /// <summary>颜色 ID 数量：合法格值为 <c>1..ColorCount</c>。</summary>
        internal const int ColorCount = 7;

        /// <summary>空格（已清除、待补格）的格值。</summary>
        internal const int Empty = 0;

        /// <summary>三连的判定长度。</summary>
        private const int MatchRunLength = 3;

        /// <summary>初始棋盘「生成后若有三连则重洗」的次数上限，超限抛异常。</summary>
        private const int MaxReshuffleAttempts = 100;

        /// <summary>死局洗牌的重排次数上限：每次重排后再判是否还有可行手，超限抛异常。</summary>
        private const int MaxShuffleAttempts = 100;

        /// <summary>格值数组，下标为 <c>y * Width + x</c>；0 表示空位。</summary>
        private readonly int[] _cells;

        /// <summary>
        /// 覆冰层数，与 <see cref="_cells"/> 同长同下标；<c>0</c> 表示无冰。
        /// <b>不随重力移动</b>，也不参与洗牌重排。
        /// </summary>
        private readonly int[] _ice;

        /// <summary>三连标记位，与 <see cref="_cells"/> 同长，逐级消解时复用，不重新分配。</summary>
        private readonly bool[] _marks;

        /// <summary>候选颜色缓冲，长度 <see cref="ColorCount"/>，初始生成时按格挑选可用颜色。</summary>
        private readonly int[] _candidateColors;

        /// <summary>
        /// 洗牌用的索引缓冲（长度 = 格子总数）。洗牌时先收集「可重排的下标」，再对这批下标做 Fisher-Yates，
        /// 避免把空格/覆冰格卷进重排。
        /// </summary>
        private readonly int[] _shuffleIndices;

        internal Match3Board(int width, int height)
        {
            if (width < MatchRunLength)
            {
                throw new ArgumentOutOfRangeException(nameof(width), "列数不足以容纳一条三连。");
            }

            if (height < MatchRunLength)
            {
                throw new ArgumentOutOfRangeException(nameof(height), "行数不足以容纳一条三连。");
            }

            Width = width;
            Height = height;
            _cells = new int[width * height];
            _ice = new int[width * height];
            _marks = new bool[width * height];
            _shuffleIndices = new int[width * height];
            _candidateColors = new int[ColorCount];
        }

        /// <summary>列数。</summary>
        internal int Width { get; }

        /// <summary>行数。</summary>
        internal int Height { get; }

        /// <summary>格值版本号：任何改变格值/冰层的操作都会 +1，供视图做脏检查。</summary>
        internal int Revision { get; private set; }

        /// <summary>取格值，越界返回 <see cref="Empty"/>（不抛异常）。</summary>
        internal int Get(int x, int y)
        {
            if (!InBounds(x, y))
            {
                return Empty;
            }

            return _cells[(y * Width) + x];
        }

        /// <summary>取覆冰层数，越界返回 <c>0</c>（不抛异常）。</summary>
        internal int GetIce(int x, int y)
        {
            if (!InBounds(x, y))
            {
                return 0;
            }

            return _ice[(y * Width) + x];
        }

        /// <summary>坐标是否落在棋盘内。</summary>
        internal bool InBounds(int x, int y)
        {
            return x >= 0 && x < Width && y >= 0 && y < Height;
        }

        /// <summary>两格是否四邻相接（曼哈顿距离恰为 1）。</summary>
        internal static bool AreAdjacent(int x1, int y1, int x2, int y2)
        {
            int dx = x1 > x2 ? x1 - x2 : x2 - x1;
            int dy = y1 > y2 ? y1 - y2 : y2 - y1;
            return dx + dy == 1;
        }

        /// <summary>交换两格颜色；调用方负责保证坐标已校验。冰层<b>不交换</b>（冰钉在格子上）。</summary>
        internal void Swap(int x1, int y1, int x2, int y2)
        {
            int first = (y1 * Width) + x1;
            int second = (y2 * Width) + x2;
            int value = _cells[first];
            _cells[first] = _cells[second];
            _cells[second] = value;
            Revision++;
        }

        /// <summary>
        /// 生成初始棋盘：逐格剔除会与左侧/下方两格构成三连的颜色，再校验整盘。
        /// <para>
        /// 为什么不用「整盘随机 + 有三连就重洗」的纯拒绝采样：8×8、7 色时随机整盘无三连的概率更高，
        /// 但拒绝采样在最坏情况下仍可能反复失败；构造式填充让「生成即无三连」成为常态，
        /// 100 次上限退化为兜底守卫（实测不可达）。
        /// </para>
        /// </summary>
        internal void Generate(ref Match3Random random)
        {
            for (int attempt = 0; attempt < MaxReshuffleAttempts; attempt++)
            {
                FillWithoutMatches(ref random);
                if (!HasMatch())
                {
                    Revision++;
                    return;
                }
            }

            throw new InvalidOperationException("初始棋盘重洗 100 次后仍有三连，随机源或颜色配置不可用。");
        }

        /// <summary>
        /// 按关卡模板铺覆冰：<paramref name="pattern"/> 长度必须等于 <c>Width*Height</c>，
        /// 每项为冰层数（<c>0</c> = 无冰）。越界长度不符一律抛异常——关卡数据错必须构造期炸出来，
        /// 静默截断会变成"玩家看到的冰比设计少"这种极难察觉的缺陷。
        /// </summary>
        /// <param name="pattern">行优先的冰层模板。</param>
        /// <exception cref="ArgumentNullException"><paramref name="pattern"/> 为 <c>null</c>。</exception>
        /// <exception cref="ArgumentException">长度不等于 <c>Width*Height</c>，或含负层数。</exception>
        internal void ApplyIcePattern(int[] pattern)
        {
            if (pattern == null)
            {
                throw new ArgumentNullException(nameof(pattern));
            }

            if (pattern.Length != _ice.Length)
            {
                throw new ArgumentException(
                    "覆冰模板长度必须等于 " + _ice.Length + "（宽×高），实际 " + pattern.Length + "。",
                    nameof(pattern));
            }

            for (int i = 0; i < pattern.Length; i++)
            {
                if (pattern[i] < 0)
                {
                    throw new ArgumentException("覆冰层数不能为负（下标 " + i + "）。", nameof(pattern));
                }

                _ice[i] = pattern[i];
            }

            Revision++;
        }

        /// <summary>棋盘上是否存在任意横/纵三连（只判存在，早退，不写标记位）。</summary>
        internal bool HasMatch()
        {
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x + MatchRunLength <= Width; x++)
                {
                    int color = _cells[(y * Width) + x];
                    if (color == Empty)
                    {
                        continue;
                    }

                    if (_cells[(y * Width) + x + 1] == color && _cells[(y * Width) + x + 2] == color)
                    {
                        return true;
                    }
                }
            }

            for (int x = 0; x < Width; x++)
            {
                for (int y = 0; y + MatchRunLength <= Height; y++)
                {
                    int color = _cells[(y * Width) + x];
                    if (color == Empty)
                    {
                        continue;
                    }

                    if (_cells[((y + 1) * Width) + x] == color && _cells[((y + 2) * Width) + x] == color)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// 标记所有横向/纵向 <c>&gt;= 3</c> 连的格子（交叉处只计一次），返回<b>被标记的格数</b>。
        /// 标记结果留在 <see cref="_marks"/>，供 <see cref="ClearMarked"/> 消费。
        /// <para>
        /// 注意这里标记的是「被匹配到的格子」，其中可能包含带冰的格子；
        /// 真正清除哪些由 <see cref="ClearMarked"/> 按冰层决定。
        /// </para>
        /// </summary>
        internal int MarkMatches()
        {
            for (int i = 0; i < _marks.Length; i++)
            {
                _marks[i] = false;
            }

            int marked = 0;

            for (int y = 0; y < Height; y++)
            {
                int runStart = 0;
                while (runStart < Width)
                {
                    int color = _cells[(y * Width) + runStart];
                    int runEnd = runStart + 1;
                    while (color != Empty && runEnd < Width && _cells[(y * Width) + runEnd] == color)
                    {
                        runEnd++;
                    }

                    if (color != Empty && runEnd - runStart >= MatchRunLength)
                    {
                        for (int x = runStart; x < runEnd; x++)
                        {
                            marked += MarkCell(x, y);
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
                    int color = _cells[(runStart * Width) + x];
                    int runEnd = runStart + 1;
                    while (color != Empty && runEnd < Height && _cells[(runEnd * Width) + x] == color)
                    {
                        runEnd++;
                    }

                    if (color != Empty && runEnd - runStart >= MatchRunLength)
                    {
                        for (int y = runStart; y < runEnd; y++)
                        {
                            marked += MarkCell(x, y);
                        }
                    }

                    runStart = runEnd;
                }
            }

            return marked;
        }

        /// <summary>
        /// 把 <see cref="MarkMatches"/> 标记过的格子结算掉，返回<b>真正被清掉的宝石数</b>。
        /// <para>
        /// <b>覆冰规则</b>：带冰的格子被匹配到时只破一层冰，宝石本身<b>保留</b>（不清除）。
        /// 这样冰就是"必须先剥掉才能吃到"的门槛，而不是一碰就碎的装饰；
        /// 冰层归零后该格在后续级联里才按普通格参与清除。
        /// </para>
        /// <para>
        /// 返回值只计真正被清除的宝石，破冰不计入——分数口径与"消掉多少宝石"严格一致。
        /// </para>
        /// </summary>
        internal int ClearMarked()
        {
            int cleared = 0;
            bool changed = false;

            for (int i = 0; i < _cells.Length; i++)
            {
                if (!_marks[i])
                {
                    continue;
                }

                _marks[i] = false;
                changed = true;

                if (_ice[i] > 0)
                {
                    // 破一层冰，宝石留在原地：这一格本轮不算被清除。
                    _ice[i]--;
                    continue;
                }

                _cells[i] = Empty;
                cleared++;
            }

            if (changed)
            {
                Revision++;
            }

            return cleared;
        }

        /// <summary>
        /// 列内重力 + 顶部补格：每列把非空格按原相对顺序压到底部，空位集中在顶部后用随机颜色填满。
        /// 幸存宝石的上下顺序不变，只整体下移。
        /// <para>
        /// 冰层<b>不移动</b>：它钉在格子上，不跟随宝石下落。
        /// </para>
        /// </summary>
        internal void CollapseAndRefill(ref Match3Random random)
        {
            bool changed = false;

            for (int x = 0; x < Width; x++)
            {
                int write = 0;
                for (int read = 0; read < Height; read++)
                {
                    int index = (read * Width) + x;
                    int value = _cells[index];
                    if (value == Empty)
                    {
                        continue;
                    }

                    if (write != read)
                    {
                        _cells[(write * Width) + x] = value;
                        _cells[index] = Empty;
                        changed = true;
                    }

                    write++;
                }

                for (int y = write; y < Height; y++)
                {
                    _cells[(y * Width) + x] = random.NextColor(ColorCount);
                    changed = true;
                }
            }

            if (changed)
            {
                Revision++;
            }
        }

        /// <summary>
        /// 统计可形成三连的相邻交换数。<b>不修改棋盘</b>（成对交换后立即换回）。
        /// <para>
        /// <b>为什么内核要自己算而不是复用 <c>Match3DifficultyEvaluator</c></b>：评估器吃的是 <c>int[]</c> 网格，
        /// 每次调用都要先快照再分配数组；而这是每级消解后都要问一次的热路径，必须零分配。
        /// 两者的判定口径必须一致（都在交换后判"交换点是否成三连"），由测试对账。
        /// </para>
        /// </summary>
        internal int CountAvailableMoves()
        {
            int moves = 0;

            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    if (x + 1 < Width && FormsMatchWhenSwapped(x, y, x + 1, y))
                    {
                        moves++;
                    }

                    if (y + 1 < Height && FormsMatchWhenSwapped(x, y, x, y + 1))
                    {
                        moves++;
                    }
                }
            }

            return moves;
        }

        /// <summary>
        /// 死局洗牌：把所有「非空且无冰」的宝石做 Fisher-Yates 重排，直到重排后既无现成三连、又有可行手。
        /// <para>
        /// <b>为什么不洗冰格</b>：冰是关卡结构（钉子），洗掉等于把设计抹了；空位也不参与，补格逻辑会处理。
        /// </para>
        /// <para>
        /// <b>为什么要求重排后无三连</b>：若洗出立刻三连，下一步就会白送一次消除，
        /// 玩家会认为"洗牌送分"，这与洗牌的定位（解开死局）不符。
        /// </para>
        /// </summary>
        /// <returns>是否成功洗牌（失败即抛异常，正常流程不会返回 false）。</returns>
        /// <exception cref="InvalidOperationException">重排 100 次仍无法得到"无三连且有解"的局面。</exception>
        internal bool Shuffle(ref Match3Random random)
        {
            int count = 0;
            for (int i = 0; i < _cells.Length; i++)
            {
                if (_cells[i] != Empty && _ice[i] == 0)
                {
                    _shuffleIndices[count] = i;
                    count++;
                }
            }

            if (count < MatchRunLength)
            {
                throw new InvalidOperationException("可重排的宝石不足 3 个，无法洗牌。");
            }

            for (int attempt = 0; attempt < MaxShuffleAttempts; attempt++)
            {
                // 收集当前这批位置上的颜色，再做 Fisher-Yates 后写回。
                for (int i = count - 1; i > 0; i--)
                {
                    int pick = random.NextIndex(i + 1);
                    int firstIndex = _shuffleIndices[i];
                    int secondIndex = _shuffleIndices[pick];
                    int value = _cells[firstIndex];
                    _cells[firstIndex] = _cells[secondIndex];
                    _cells[secondIndex] = value;
                }

                if (!HasMatch() && CountAvailableMoves() > 0)
                {
                    Revision++;
                    return true;
                }
            }

            throw new InvalidOperationException("洗牌 100 次后仍无法得到「无三连且有可行手」的局面。");
        }

        /// <summary>整盘按「不与左两格 / 下两格同色」的约束填充，结果必然无三连。</summary>
        private void FillWithoutMatches(ref Match3Random random)
        {
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    int candidateCount = CollectAllowedColors(x, y);
                    int pick = random.NextIndex(candidateCount);
                    _cells[(y * Width) + x] = _candidateColors[pick];
                }
            }
        }

        /// <summary>
        /// 收集 (x, y) 处不会立刻构成三连的候选颜色，返回数量。
        /// 最多被排除 2 种（横向 1 种 + 纵向 1 种），7 色时至少剩 5 种，缓冲不会越界。
        /// </summary>
        private int CollectAllowedColors(int x, int y)
        {
            int count = 0;
            for (int color = 1; color <= ColorCount; color++)
            {
                if (CompletesRun(x, y, color))
                {
                    continue;
                }

                _candidateColors[count] = color;
                count++;
            }

            return count;
        }

        /// <summary>在 (x, y) 放 <paramref name="color"/> 是否会与左边两格或下边两格连成三连。</summary>
        private bool CompletesRun(int x, int y, int color)
        {
            if (x >= MatchRunLength - 1
                && _cells[(y * Width) + x - 1] == color
                && _cells[(y * Width) + x - 2] == color)
            {
                return true;
            }

            if (y >= MatchRunLength - 1
                && _cells[((y - 1) * Width) + x] == color
                && _cells[((y - 2) * Width) + x] == color)
            {
                return true;
            }

            return false;
        }

        /// <summary>
        /// 交换 (x1,y1) 与 (x2,y2) 后，是否<b>在交换点</b>形成三连；判完立刻换回，棋盘状态不变。
        /// <para>
        /// 只判交换点而不判全盘是刻意的：一次相邻交换最多影响这两个位置所在的行与列，
        /// 全盘扫描会把「原本就存在的三连」误算成这一手的功劳（虽然正常流程里不会有现成三连）。
        /// </para>
        /// </summary>
        private bool FormsMatchWhenSwapped(int x1, int y1, int x2, int y2)
        {
            int first = (y1 * Width) + x1;
            int second = (y2 * Width) + x2;
            int value = _cells[first];
            _cells[first] = _cells[second];
            _cells[second] = value;

            bool match = HasRunAt(x1, y1) || HasRunAt(x2, y2);

            value = _cells[first];
            _cells[first] = _cells[second];
            _cells[second] = value;
            return match;
        }

        /// <summary>是否存在经过 (x,y) 的横或纵三连（<c>&gt;= 3</c> 连）。</summary>
        private bool HasRunAt(int x, int y)
        {
            int color = _cells[(y * Width) + x];
            if (color == Empty)
            {
                return false;
            }

            int horizontal = 1;
            for (int i = x - 1; i >= 0 && _cells[(y * Width) + i] == color; i--)
            {
                horizontal++;
            }

            for (int i = x + 1; i < Width && _cells[(y * Width) + i] == color; i++)
            {
                horizontal++;
            }

            if (horizontal >= MatchRunLength)
            {
                return true;
            }

            int vertical = 1;
            for (int i = y - 1; i >= 0 && _cells[(i * Width) + x] == color; i--)
            {
                vertical++;
            }

            for (int i = y + 1; i < Height && _cells[(i * Width) + x] == color; i++)
            {
                vertical++;
            }

            return vertical >= MatchRunLength;
        }

        /// <summary>标记单格；已标记过则不重复计数（三连交叉点只算一格）。</summary>
        private int MarkCell(int x, int y)
        {
            int index = (y * Width) + x;
            if (_marks[index])
            {
                return 0;
            }

            _marks[index] = true;
            return 1;
        }
    }
}
