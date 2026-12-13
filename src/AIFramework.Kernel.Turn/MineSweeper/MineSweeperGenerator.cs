#nullable enable
using System;
using System.Collections.Generic;

namespace AIFramework.Kernel.Turn.MineSweeper
{
    /// <summary>
    /// 无猜解扫雷棋盘生成器。
    /// <para>
    /// <b>核心思路</b>：随机布雷几乎必然产生"必须猜"的局面。因此流程是
    /// ① 生成起手安全区 → ② 在安全区外布雷并硬化边界（保证起手区周围有数字，不会一开局就全空）→
    /// ③ 用 <see cref="MineSweeperSolver"/> 推演：能推完全盘则成功；推不动则 ④ 对"卡住的格子"做定向变异
    /// （把卡住处的雷与安全格互换），再回到 ③ 验证。反复直到推演通关或超过尝试上限。
    /// </para>
    /// <para>
    /// <b>为什么保留"硬化边界"这一步</b>：若不硬化，起手安全区可能周围全是空，求解器第一轮就自动展开
    /// 大半张图，看起来像"白给"；硬化后起手区边界必有数字，玩家需要真正推理。
    /// </para>
    /// <para>
    /// <b>确定性</b>：全部随机走 <see cref="DeterministicRandom"/>，同一 seed 必然产出同一张盘，
    /// 这是回放与自动化测试的前提。所有集合改用整数索引，与原版客户端的字符串键语义等价。
    /// </para>
    /// </summary>
    internal sealed class MineSweeperGenerator
    {
        /// <summary>外层最多尝试多少种随机起手。</summary>
        private const int MaxOuterAttempts = 300;

        /// <summary>单次起手内最多变异多少次。</summary>
        private const int MaxMutations = 100;

        /// <summary>定向变异的最大尝试次数。</summary>
        private const int MaxTargetedMutationTries = 25;

        /// <summary>兜底变异的最大尝试次数。</summary>
        private const int MaxFallbackMutationTries = 15;

        /// <summary>初始布雷的最大尝试次数（边界硬化可能失败）。</summary>
        private const int MaxPlacementTries = 50;

        private readonly MineSweeperBoard _board;
        private readonly DeterministicRandom _random;
        private readonly MineSweeperSolver _solver;

        /// <summary>起手安全区格子索引。</summary>
        private readonly List<int> _startZone = new List<int>();

        /// <summary>起手安全区查表，加速"是否属于安全区"的判断。</summary>
        private readonly bool[] _inStartZone;

        /// <summary>生成期的临时缓冲区，避免在循环里反复分配。</summary>
        private readonly List<int> _scratchA = new List<int>();

        private readonly List<int> _scratchB = new List<int>();

        /// <summary>玩家首点行：起手安全区必须覆盖它，保证首点必不踩雷。</summary>
        private int _anchorRow;

        /// <summary>玩家首点列。</summary>
        private int _anchorCol;

        public MineSweeperGenerator(MineSweeperBoard board, DeterministicRandom random)
        {
            _board = board ?? throw new ArgumentNullException(nameof(board));
            _random = random ?? throw new ArgumentNullException(nameof(random));
            _solver = new MineSweeperSolver(board);
            _inStartZone = new bool[board.Size];
        }

        /// <summary>最近一次成功生成的起手安全区（供内核开局自动翻开）。</summary>
        public IReadOnlyList<int> StartZone
        {
            get { return _startZone; }
        }

        /// <summary>
        /// 生成一张保证无猜解的棋盘。
        /// </summary>
        /// <param name="mineCount">雷数。</param>
        /// <param name="safeZoneSize">起手安全区格数。</param>
        /// <param name="anchorRow">玩家首点的行；起手安全区会强制覆盖该格，保证"首点安全"。</param>
        /// <param name="anchorCol">玩家首点的列。</param>
        /// <returns>生成成功返回 true；<c>false</c> 表示参数过于苛刻（如雷数接近满盘），调用方应降级处理。</returns>
        public bool Generate(int mineCount, int safeZoneSize, int anchorRow, int anchorCol)
        {
            if (mineCount <= 0 || mineCount >= _board.Size)
            {
                return false;
            }

            // 锚点合法性兜底：越界时退化为盘中心。
            if (!_board.InBounds(anchorRow, anchorCol))
            {
                anchorRow = _board.Rows / 2;
                anchorCol = _board.Cols / 2;
            }

            _anchorRow = anchorRow;
            _anchorCol = anchorCol;

            for (int attempt = 0; attempt < MaxOuterAttempts; attempt++)
            {
                GenerateStartZone(safeZoneSize);

                if (!PlaceMinesAndHarden(mineCount))
                {
                    continue;
                }

                // 内层：求解 → 不通则变异 → 再求解。
                for (int mutation = 0; mutation < MaxMutations; mutation++)
                {
                    MineSweeperSolverResult result = _solver.Solve(_startZone);
                    if (result.Solved)
                    {
                        return true;
                    }

                    if (!Mutate(result.Stuck))
                    {
                        // 无处可换，放弃本次起手。
                        break;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// 在盘面中心附近随机生长一块连通的起手安全区。
        /// </summary>
        private void GenerateStartZone(int targetSize)
        {
            _board.ClearAll();
            _startZone.Clear();
            Array.Clear(_inStartZone, 0, _inStartZone.Length);

            if (targetSize < 1)
            {
                targetSize = 1;
            }

            // 起点必须覆盖玩家首点：否则首点可能正好落在雷上，玩家开局即判负。
            int row = _anchorRow;
            int col = _anchorCol;

            AddToStartZone(row, col);

            // 候选池：与安全区相邻、尚未加入的格子及其"邻接权重"。
            _scratchA.Clear();
            _scratchB.Clear();
            CollectNeighbors(row, col, _scratchA);

            while (_startZone.Count < targetSize && _scratchA.Count > 0)
            {
                // 计算每个候选的邻接权重：与安全区相邻越多越优先，形状更紧凑。
                int bestCount = Math.Min(3, _scratchA.Count);
                int[] weights = new int[_scratchA.Count];
                for (int i = 0; i < _scratchA.Count; i++)
                {
                    int index = _scratchA[i];
                    int wr = index / _board.Cols;
                    int wc = index % _board.Cols;
                    int adjacent = 0;
                    _scratchB.Clear();
                    CollectNeighbors(wr, wc, _scratchB);
                    for (int k = 0; k < _scratchB.Count; k++)
                    {
                        if (_inStartZone[_scratchB[k]])
                        {
                            adjacent++;
                        }
                    }

                    weights[i] = adjacent;
                }

                // 取权重最高的前 3 个候选，在其中随机挑一个（保留形状随机性）。
                int takeIndex = 0;
                for (int i = 1; i < _scratchA.Count; i++)
                {
                    if (weights[i] > weights[takeIndex])
                    {
                        takeIndex = i;
                    }
                }

                int chosen = takeIndex;
                if (bestCount > 1)
                {
                    // 在前 bestCount 名中随机选，简单起见取随机偏移后做一次局部最优回退。
                    int offset = _random.NextInt(0, bestCount);
                    int probe = (takeIndex + offset) % _scratchA.Count;
                    if (weights[probe] > 0)
                    {
                        chosen = probe;
                    }
                }

                int chosenIndex = _scratchA[chosen];
                _scratchA.RemoveAt(chosen);

                if (_inStartZone[chosenIndex])
                {
                    continue;
                }

                int cr = chosenIndex / _board.Cols;
                int cc = chosenIndex % _board.Cols;
                AddToStartZone(cr, cc);

                _scratchB.Clear();
                CollectNeighbors(cr, cc, _scratchB);
                for (int k = 0; k < _scratchB.Count; k++)
                {
                    int neighbor = _scratchB[k];
                    if (!_inStartZone[neighbor] && !_scratchA.Contains(neighbor))
                    {
                        _scratchA.Add(neighbor);
                    }
                }
            }
        }

        private void AddToStartZone(int row, int col)
        {
            int index = _board.Index(row, col);
            if (_inStartZone[index])
            {
                return;
            }

            _inStartZone[index] = true;
            _startZone.Add(index);
        }

        /// <summary>收集 (row, col) 的八邻居中未加入安全区的格子。</summary>
        private void CollectNeighbors(int row, int col, List<int> output)
        {
            output.Clear();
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
                    if (_board.InBounds(nr, nc))
                    {
                        output.Add(_board.Index(nr, nc));
                    }
                }
            }
        }

        /// <summary>
        /// 在安全区之外布雷，并优先硬化安全区边界。
        /// </summary>
        private bool PlaceMinesAndHarden(int mineCount)
        {
            // 找出起手安全区中"贴着边界"的格子：它们的邻居里有安全区外的格子。
            _scratchA.Clear();
            for (int i = 0; i < _startZone.Count; i++)
            {
                int index = _startZone[i];
                int row = index / _board.Cols;
                int col = index % _board.Cols;
                if (HasOutsideNeighbor(row, col))
                {
                    _scratchA.Add(index);
                }
            }

            for (int attempt = 0; attempt < MaxPlacementTries; attempt++)
            {
                _board.ClearAll();
                int placed = 0;

                // 硬化：给每个边界格在其外侧邻居里挑一个布雷，保证起手区周围有数字。
                for (int i = 0; i < _scratchA.Count && placed < mineCount; i++)
                {
                    int boundary = _scratchA[i];
                    int brow = boundary / _board.Cols;
                    int bcol = boundary % _board.Cols;

                    _scratchB.Clear();
                    for (int dr = -1; dr <= 1; dr++)
                    {
                        for (int dc = -1; dc <= 1; dc++)
                        {
                            if (dr == 0 && dc == 0)
                            {
                                continue;
                            }

                            int nr = brow + dr;
                            int nc = bcol + dc;
                            if (!_board.InBounds(nr, nc))
                            {
                                continue;
                            }

                            int nIndex = _board.Index(nr, nc);
                            if (!_inStartZone[nIndex] && !_board.IsMine(nIndex))
                            {
                                _scratchB.Add(nIndex);
                            }
                        }
                    }

                    if (_scratchB.Count > 0)
                    {
                        int spot = _scratchB[_random.NextInt(0, _scratchB.Count)];
                        _board.SetMine(spot, true);
                        placed++;
                    }
                }

                // 填充剩余雷：安全区外的空格洗牌后依次布雷。
                var available = new List<int>();
                for (int index = 0; index < _board.Size; index++)
                {
                    if (!_inStartZone[index] && !_board.IsMine(index))
                    {
                        available.Add(index);
                    }
                }

                // 洗牌（确定性）。
                for (int i = available.Count - 1; i > 0; i--)
                {
                    int j = _random.NextInt(0, i + 1);
                    int temp = available[i];
                    available[i] = available[j];
                    available[j] = temp;
                }

                int cursor = available.Count - 1;
                while (placed < mineCount && cursor >= 0)
                {
                    _board.SetMine(available[cursor], true);
                    cursor--;
                    placed++;
                }

                if (placed < mineCount)
                {
                    continue;
                }

                _board.RecalculateNeighbors();

                if (IsBoundaryValid())
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>(row, col) 是否有安全区外的邻居。</summary>
        private bool HasOutsideNeighbor(int row, int col)
        {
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

                    if (!_inStartZone[_board.Index(nr, nc)])
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// 边界合法性：每个贴着安全区边缘的格子都必须有雷数 &gt; 0，
        /// 否则开局会出现"边界格是 0 直接连锁展开"的观感问题。
        /// </summary>
        private bool IsBoundaryValid()
        {
            for (int i = 0; i < _startZone.Count; i++)
            {
                int index = _startZone[i];
                int row = index / _board.Cols;
                int col = index % _board.Cols;

                if (HasOutsideNeighbor(row, col) && _board.GetNeighborMines(index) == 0)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// 定向变异：把卡住处的雷与其它格互换，试图让原本推不动的地方变得可推。
        /// </summary>
        /// <returns>成功变异返回 true。</returns>
        private bool Mutate(List<int> stuck)
        {
            if (stuck.Count == 0)
            {
                return FallbackMutate();
            }

            // 收集可交换的雷池与安全池（排除安全区与卡住格自身）。
            var minePool = new List<int>();
            var safePool = new List<int>();

            for (int index = 0; index < _board.Size; index++)
            {
                if (_inStartZone[index] || stuck.Contains(index))
                {
                    continue;
                }

                if (_board.IsMine(index))
                {
                    minePool.Add(index);
                }
                else
                {
                    safePool.Add(index);
                }
            }

            for (int attempt = 0; attempt < MaxTargetedMutationTries; attempt++)
            {
                int target = stuck[_random.NextInt(0, stuck.Count)];
                if (_inStartZone[target])
                {
                    continue;
                }

                int swapWith = -1;
                if (_board.IsMine(target) && safePool.Count > 0)
                {
                    swapWith = safePool[_random.NextInt(0, safePool.Count)];
                }
                else if (!_board.IsMine(target) && minePool.Count > 0)
                {
                    swapWith = minePool[_random.NextInt(0, minePool.Count)];
                }
                else
                {
                    // 尝试与另一个卡住格互换（一雷一空才有效）。
                    int alt = stuck[_random.NextInt(0, stuck.Count)];
                    if (_board.IsMine(alt) != _board.IsMine(target))
                    {
                        swapWith = alt;
                    }
                }

                if (swapWith < 0)
                {
                    continue;
                }

                _board.SwapMines(target, swapWith);
                _board.RecalculateNeighbors();

                if (IsBoundaryValid())
                {
                    return true;
                }

                // 回滚。
                _board.SwapMines(target, swapWith);
                _board.RecalculateNeighbors();
            }

            return FallbackMutate();
        }

        /// <summary>兜底变异：在安全区外的雷池与安全池之间随机互换。</summary>
        private bool FallbackMutate()
        {
            var minePool = new List<int>();
            var safePool = new List<int>();

            for (int index = 0; index < _board.Size; index++)
            {
                if (_inStartZone[index])
                {
                    continue;
                }

                if (_board.IsMine(index))
                {
                    minePool.Add(index);
                }
                else
                {
                    safePool.Add(index);
                }
            }

            for (int attempt = 0; attempt < MaxFallbackMutationTries; attempt++)
            {
                if (minePool.Count == 0 || safePool.Count == 0)
                {
                    return false;
                }

                int a = minePool[_random.NextInt(0, minePool.Count)];
                int b = safePool[_random.NextInt(0, safePool.Count)];

                _board.SwapMines(a, b);
                _board.RecalculateNeighbors();

                if (IsBoundaryValid())
                {
                    return true;
                }

                _board.SwapMines(a, b);
                _board.RecalculateNeighbors();
            }

            return false;
        }
    }
}
