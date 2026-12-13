#nullable enable
using System;
using System.Collections.Generic;

namespace AIFramework.Kernel.Turn.MineSweeper
{
    /// <summary>求解器对单个格子的判定结论。</summary>
    internal enum MineSweeperDeduction : byte
    {
        /// <summary>无法确定。</summary>
        Unknown = 0,

        /// <summary>可确定为安全格。</summary>
        Safe = 1,

        /// <summary>可确定为雷。</summary>
        Mine = 2
    }

    /// <summary>求解器结论快照：每个格子的判定与"卡住的格子"列表。</summary>
    internal sealed class MineSweeperSolverResult
    {
        public MineSweeperSolverResult(int size)
        {
            Deductions = new MineSweeperDeduction[size];
            Stuck = new List<int>();
        }

        /// <summary>逐格判定结论，长度 = 棋盘格数。</summary>
        public MineSweeperDeduction[] Deductions { get; }

        /// <summary>无法通过逻辑确定的格子（索引形式）。</summary>
        public List<int> Stuck { get; }

        /// <summary>是否整盘可解（所有安全格都能被逻辑推出）。</summary>
        public bool Solved { get; set; }

        /// <summary>已推定为安全的格子数。</summary>
        public int SafeCount { get; set; }
    }

    /// <summary>
    /// 扫雷逻辑求解器：模拟一个"完美玩家"在不猜测的前提下能推进到什么程度。
    /// <para>
    /// <b>为什么必须有它</b>：无猜解扫雷的核心不是生成随机雷位，而是验证"这盘雷位存在一条纯逻辑的
    /// 通关路径"。生成器先随机布雷，再用本求解器推演；推不动就变异雷位重来，直到推演能通关为止。
    /// 没有求解器就无法保证无猜，玩家会撞上必死的二选一。
    /// </para>
    /// <para>
    /// <b>三阶段推演</b>（与原版客户端 <c>RunAdvancedSolver</c> 语义一致）：
    /// ① 基础逻辑——已翻开数字格若"旗数=数字"则邻居全安全，"旗数+未知数=数字"则邻居全是雷；
    /// ② CSP 约束求解——对边界格做连通分量分解，枚举每个分量内的雷位组合，
    ///    若某格在所有合法组合中都是安全/雷，即可确定；
    /// ③ 收尾——剩余雷数等于剩余未知数时全部判雷，剩余雷数为 0 时全部判安全。
    /// </para>
    /// <para>
    /// <b>为什么用整数键而非字符串键</b>：原版以 <c>"r,c"</c> 字符串做字典键，一次求解会产生数千次
    /// 字符串拼接与哈希；这里统一用 <c>row * Cols + col</c> 整数索引，结果等价、无分配。
    /// </para>
    /// </summary>
    internal sealed class MineSweeperSolver
    {
        /// <summary>CSP 分量超过该格数时放弃枚举（2^n 爆炸），直接判为卡住。</summary>
        private const int MaxComponentCells = 18;

        /// <summary>求解器工作状态：未知。</summary>
        private const byte SolverUnknown = 0;

        /// <summary>求解器工作状态：已判安全。</summary>
        private const byte SolverSafe = 1;

        /// <summary>求解器工作状态：已判雷。</summary>
        private const byte SolverMine = 2;

        private readonly MineSweeperBoard _board;

        /// <summary>洪水填充待展开队列（预分配，避免每次求解重新扩容）。</summary>
        private readonly Queue<int> _expandQueue = new Queue<int>();

        /// <summary>边界格索引池：分量分解时复用。</summary>
        private readonly List<int> _frontier = new List<int>();

        /// <summary>边界格在 <see cref="_frontier"/> 中的位置查表，-1 表示不在边界上。</summary>
        private readonly int[] _frontierSlot;

        /// <summary>约束池：每个约束存 (中心格索引, 目标雷数, 邻居在 frontier 中的槽位区间)。</summary>
        private readonly List<Constraint> _constraints = new List<Constraint>();

        public MineSweeperSolver(MineSweeperBoard board)
        {
            _board = board ?? throw new ArgumentNullException(nameof(board));
            _frontierSlot = new int[board.Size];
        }

        /// <summary>
        /// 从起手区开始推演整盘。
        /// </summary>
        /// <param name="startCells">起手安全区格子索引（这些格默认已翻开且必为安全）。</param>
        public MineSweeperSolverResult Solve(IReadOnlyList<int> startCells)
        {
            MineSweeperBoard board = _board;
            board.ClearSolverState();
            _expandQueue.Clear();

            int size = board.Size;
            var result = new MineSweeperSolverResult(size);

            int actualSafeCells = size - board.CountMines();

            // 阶段 0：揭开起手区，并把周围雷数为 0 的格推进洪水填充队列。
            for (int i = 0; i < startCells.Count; i++)
            {
                MarkSafe(startCells[i]);
            }

            DrainExpandQueue();

            bool globalProgress = true;
            while (globalProgress)
            {
                globalProgress = false;

                // 阶段 1：基础逻辑反复扫描，直到本轮无新结论。
                bool basicProgress = true;
                while (basicProgress)
                {
                    basicProgress = false;
                    for (int index = 0; index < size; index++)
                    {
                        if (board.GetSolverState(index) != SolverSafe)
                        {
                            continue;
                        }

                        int number = board.GetNeighborMines(index);
                        if (number <= 0)
                        {
                            continue;
                        }

                        int row = index / board.Cols;
                        int col = index % board.Cols;
                        int unknownCount = 0;
                        int flagCount = 0;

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
                                if (!board.InBounds(nr, nc))
                                {
                                    continue;
                                }

                                int nIndex = board.Index(nr, nc);
                                byte state = board.GetSolverState(nIndex);
                                if (state == SolverUnknown)
                                {
                                    unknownCount++;
                                }
                                else if (state == SolverMine)
                                {
                                    flagCount++;
                                }
                            }
                        }

                        if (unknownCount == 0)
                        {
                            continue;
                        }

                        if (flagCount == number)
                        {
                            // 旗数已够：其余邻居必安全。
                            basicProgress |= MarkAllNeighborsSafe(index);
                            DrainExpandQueue();
                            globalProgress = true;
                        }
                        else if (flagCount + unknownCount == number)
                        {
                            // 未知格全是雷。
                            basicProgress |= MarkAllNeighborsMine(index);
                            globalProgress = true;
                        }
                    }
                }

                if (globalProgress)
                {
                    continue;
                }

                // 阶段 2 + 3：基础逻辑推不动了，走 CSP 与收尾。
                if (RunConstraintPhase(result))
                {
                    globalProgress = true;
                    DrainExpandQueue();
                }
            }

            // 汇总结论。
            int safeCount = 0;
            for (int index = 0; index < size; index++)
            {
                byte state = board.GetSolverState(index);
                if (state == SolverSafe)
                {
                    result.Deductions[index] = MineSweeperDeduction.Safe;
                    safeCount++;
                }
                else if (state == SolverMine)
                {
                    result.Deductions[index] = MineSweeperDeduction.Mine;
                }
                else
                {
                    result.Deductions[index] = MineSweeperDeduction.Unknown;
                }
            }

            result.SafeCount = safeCount;
            // 无猜解成立的条件：所有安全格都能被逻辑推出（雷格无需推出，玩家不必点）。
            result.Solved = safeCount >= actualSafeCells;
            return result;
        }

        /// <summary>
        /// CSP 阶段：收集边界约束 → 分量分解 → 枚举组合 → 找必然安全/必然雷。
        /// </summary>
        /// <returns>本阶段是否有新结论。</returns>
        private bool RunConstraintPhase(MineSweeperSolverResult result)
        {
            MineSweeperBoard board = _board;
            int size = board.Size;

            _frontier.Clear();
            _constraints.Clear();
            Array.Clear(_frontierSlot, 0, _frontierSlot.Length);
            for (int i = 0; i < _frontierSlot.Length; i++)
            {
                _frontierSlot[i] = -1;
            }

            result.Stuck.Clear();

            // 收集约束：每个已翻开且雷数>0 的数字格，其未知邻居构成一条约束。
            for (int index = 0; index < size; index++)
            {
                if (board.GetSolverState(index) != SolverSafe)
                {
                    continue;
                }

                int number = board.GetNeighborMines(index);
                if (number <= 0)
                {
                    continue;
                }

                int row = index / board.Cols;
                int col = index % board.Cols;
                var constraint = new Constraint();
                int flagCount = 0;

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
                        if (!board.InBounds(nr, nc))
                        {
                            continue;
                        }

                        int nIndex = board.Index(nr, nc);
                        byte state = board.GetSolverState(nIndex);
                        if (state == SolverUnknown)
                        {
                            if (_frontierSlot[nIndex] < 0)
                            {
                                _frontierSlot[nIndex] = _frontier.Count;
                                _frontier.Add(nIndex);
                            }

                            constraint.Neighbors.Add(_frontierSlot[nIndex]);
                        }
                        else if (state == SolverMine)
                        {
                            flagCount++;
                        }
                    }
                }

                if (constraint.Neighbors.Count == 0)
                {
                    continue;
                }

                constraint.Center = index;
                constraint.TargetMines = number - flagCount;
                _constraints.Add(constraint);
            }

            // 无边界约束但仍有未开格：纯猜测死局，全部记为卡住。
            if (_constraints.Count == 0)
            {
                if (result.SafeCount < size - board.CountMines())
                {
                    for (int index = 0; index < size; index++)
                    {
                        if (board.GetSolverState(index) == SolverUnknown)
                        {
                            result.Stuck.Add(index);
                        }
                    }
                }

                return false;
            }

            // 分量分解：按共享边界格把约束连成连通块。
            int constraintCount = _constraints.Count;
            var visited = new bool[constraintCount];
            var queue = new Queue<int>();
            bool progressed = false;

            for (int start = 0; start < constraintCount; start++)
            {
                if (visited[start])
                {
                    continue;
                }

                // BFS 收集同一分量的约束与边界格。
                var componentConstraints = new List<Constraint>();
                var componentSlots = new List<int>();
                var slotSeen = new HashSet<int>();
                queue.Clear();
                queue.Enqueue(start);
                visited[start] = true;

                while (queue.Count > 0)
                {
                    int ci = queue.Dequeue();
                    Constraint current = _constraints[ci];
                    componentConstraints.Add(current);

                    for (int k = 0; k < current.Neighbors.Count; k++)
                    {
                        int slot = current.Neighbors[k];
                        if (slotSeen.Add(slot))
                        {
                            componentSlots.Add(slot);
                        }

                        // 找出共享该边界格的其他约束。
                        for (int other = 0; other < constraintCount; other++)
                        {
                            if (visited[other])
                            {
                                continue;
                            }

                            if (_constraints[other].Neighbors.Contains(slot))
                            {
                                visited[other] = true;
                                queue.Enqueue(other);
                            }
                        }
                    }
                }

                int cellCount = componentSlots.Count;

                // 分量过大无法枚举：整块记为卡住。
                if (cellCount > MaxComponentCells)
                {
                    for (int k = 0; k < cellCount; k++)
                    {
                        result.Stuck.Add(_frontier[componentSlots[k]]);
                    }

                    continue;
                }

                // 把分量内的槽位重映射为 0..cellCount-1，便于枚举。
                var localIndex = new Dictionary<int, int>(cellCount);
                for (int k = 0; k < cellCount; k++)
                {
                    localIndex[componentSlots[k]] = k;
                }

                // 重写分量的邻居槽位为局部下标。
                for (int c = 0; c < componentConstraints.Count; c++)
                {
                    Constraint constraint = componentConstraints[c];
                    var remapped = new List<int>(constraint.Neighbors.Count);
                    for (int k = 0; k < constraint.Neighbors.Count; k++)
                    {
                        remapped.Add(localIndex[constraint.Neighbors[k]]);
                    }

                    constraint.Neighbors.Clear();
                    constraint.Neighbors.AddRange(remapped);
                }

                // 枚举所有合法组合，统计每格"是雷"的组合数。
                var mineCounts = new int[cellCount];
                int validConfigs = EnumerateConfigurations(componentConstraints, cellCount, mineCounts);

                for (int k = 0; k < cellCount; k++)
                {
                    int boardIndex = _frontier[componentSlots[k]];
                    if (board.GetSolverState(boardIndex) != SolverUnknown)
                    {
                        continue;
                    }

                    if (validConfigs == 0)
                    {
                        // 无解说明约束自相矛盾，保守起见记为卡住。
                        result.Stuck.Add(boardIndex);
                        continue;
                    }

                    if (mineCounts[k] == 0)
                    {
                        // 所有合法组合都不是雷 → 必然安全。
                        board.SetSolverState(boardIndex, SolverSafe);
                        progressed = true;
                        if (board.GetNeighborMines(boardIndex) == 0)
                        {
                            _expandQueue.Enqueue(boardIndex);
                        }
                    }
                    else if (mineCounts[k] == validConfigs)
                    {
                        // 所有合法组合都是雷 → 必然是雷。
                        board.SetSolverState(boardIndex, SolverMine);
                        progressed = true;
                    }
                    else
                    {
                        result.Stuck.Add(boardIndex);
                    }
                }
            }

            // 阶段 3：收尾检查——剩余雷数决定剩余未知格的性质。
            if (!progressed)
            {
                int unknownCount = 0;
                int flagged = 0;
                for (int index = 0; index < size; index++)
                {
                    byte state = board.GetSolverState(index);
                    if (state == SolverUnknown)
                    {
                        unknownCount++;
                    }
                    else if (state == SolverMine)
                    {
                        flagged++;
                    }
                }

                if (unknownCount > 0)
                {
                    int remainingMines = board.CountMines() - flagged;
                    if (remainingMines == 0)
                    {
                        for (int index = 0; index < size; index++)
                        {
                            if (board.GetSolverState(index) == SolverUnknown)
                            {
                                board.SetSolverState(index, SolverSafe);
                                progressed = true;
                            }
                        }
                    }
                    else if (remainingMines == unknownCount)
                    {
                        for (int index = 0; index < size; index++)
                        {
                            if (board.GetSolverState(index) == SolverUnknown)
                            {
                                board.SetSolverState(index, SolverMine);
                                progressed = true;
                            }
                        }
                    }
                }
            }

            return progressed;
        }

        /// <summary>
        /// 枚举分量内所有满足约束的雷位组合，累加每格"是雷"的次数。
        /// </summary>
        /// <returns>合法组合总数；0 表示约束无解。</returns>
        private int EnumerateConfigurations(
            List<Constraint> constraints,
            int cellCount,
            int[] mineCounts)
        {
            var assignment = new byte[cellCount];
            int validCount = 0;
            EnumerateRecursive(0, cellCount, assignment, constraints, mineCounts, ref validCount);
            return validCount;
        }

        private void EnumerateRecursive(
            int index,
            int cellCount,
            byte[] assignment,
            List<Constraint> constraints,
            int[] mineCounts,
            ref int validCount)
        {
            if (index == cellCount)
            {
                validCount++;
                for (int k = 0; k < cellCount; k++)
                {
                    if (assignment[k] == 1)
                    {
                        mineCounts[k]++;
                    }
                }

                return;
            }

            for (byte value = 0; value <= 1; value++)
            {
                assignment[index] = value;

                if (!IsAssignmentFeasible(index, assignment, constraints))
                {
                    continue;
                }

                EnumerateRecursive(index + 1, cellCount, assignment, constraints, mineCounts, ref validCount);
            }

            assignment[index] = 0;
        }

        /// <summary>
        /// 剪枝：只检查已分配前缀，判断每条约束是否还有可能满足。
        /// <para>
        /// 已分配的雷数超过目标 → 不可能；已分配雷数 + 尚未分配的可疑邻居数 &lt; 目标 → 不可能。
        /// </para>
        /// </summary>
        private static bool IsAssignmentFeasible(int assignedIndex, byte[] assignment, List<Constraint> constraints)
        {
            for (int c = 0; c < constraints.Count; c++)
            {
                Constraint constraint = constraints[c];
                int assignedMines = 0;
                int undecided = 0;

                for (int k = 0; k < constraint.Neighbors.Count; k++)
                {
                    int slot = constraint.Neighbors[k];
                    if (slot <= assignedIndex)
                    {
                        if (assignment[slot] == 1)
                        {
                            assignedMines++;
                        }
                    }
                    else
                    {
                        undecided++;
                    }
                }

                if (assignedMines > constraint.TargetMines)
                {
                    return false;
                }

                if (assignedMines + undecided < constraint.TargetMines)
                {
                    return false;
                }
            }

            return true;
        }

        private void MarkSafe(int index)
        {
            if (_board.GetSolverState(index) != SolverUnknown)
            {
                return;
            }

            _board.SetSolverState(index, SolverSafe);
            if (_board.GetNeighborMines(index) == 0)
            {
                _expandQueue.Enqueue(index);
            }
        }

        /// <summary>把队列里所有 0 雷格周围全部标安全（洪水填充）。</summary>
        private void DrainExpandQueue()
        {
            while (_expandQueue.Count > 0)
            {
                int index = _expandQueue.Dequeue();
                int row = index / _board.Cols;
                int col = index % _board.Cols;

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
                            MarkSafe(_board.Index(nr, nc));
                        }
                    }
                }
            }
        }

        private bool MarkAllNeighborsSafe(int index)
        {
            bool changed = false;
            int row = index / _board.Cols;
            int col = index % _board.Cols;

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
                    if (_board.GetSolverState(nIndex) == SolverUnknown)
                    {
                        MarkSafe(nIndex);
                        changed = true;
                    }
                }
            }

            return changed;
        }

        private bool MarkAllNeighborsMine(int index)
        {
            bool changed = false;
            int row = index / _board.Cols;
            int col = index % _board.Cols;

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
                    if (_board.GetSolverState(nIndex) == SolverUnknown)
                    {
                        _board.SetSolverState(nIndex, SolverMine);
                        changed = true;
                    }
                }
            }

            return changed;
        }

        /// <summary>一条 CSP 约束：中心数字格 + 其未知邻居 + 需要埋的雷数。</summary>
        private sealed class Constraint
        {
            public int Center;
            public int TargetMines;
            public List<int> Neighbors = new List<int>();
        }
    }
}
