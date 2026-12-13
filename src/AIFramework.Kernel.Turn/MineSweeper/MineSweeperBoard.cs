#nullable enable
using System;
using AIFramework.Contracts.Gameplay.Turn;

namespace AIFramework.Kernel.Turn.MineSweeper
{
    /// <summary>
    /// 扫雷棋盘：雷位 + 周围雷数 + 玩家可见状态三张平铺数组。
    /// <para>
    /// <b>为什么平铺成一维数组而不是 <c>Cell[,]</c></b>：二维数组每格是一个对象引用，
    /// 14×14 就有 196 次间接寻址；求解器要对整盘反复扫描，平铺 <c>byte[]</c> / <c>bool[]</c>
    /// 能整段命中缓存，且天然零额外分配。
    /// </para>
    /// <para>
    /// <b>索引约定</b>：<c>index = row * Cols + col</c>。原版客户端用 <c>"r,c"</c> 字符串做哈希键，
    /// 在生成期会产生上万次字符串分配；这里统一换成整数键，语义等价、开销归零。
    /// </para>
    /// </summary>
    internal sealed class MineSweeperBoard
    {
        /// <summary>雷位标记：<c>true</c> 表示该格是雷。</summary>
        private readonly bool[] _mines;

        /// <summary>周围雷数，<c>0..8</c>；雷格自身为 0（不参与显示）。</summary>
        private readonly byte[] _neighborMines;

        /// <summary>玩家可见状态，取值见 <see cref="MineSweeperCellState"/>。</summary>
        private readonly byte[] _revealed;

        /// <summary>求解器工作区：<c>0=未知 1=已判安全 2=已判雷</c>。不参与对外可见状态。</summary>
        private readonly byte[] _solverState;

        /// <summary>道具探测标记：<c>true</c> 表示该格被扫描/探测道具处理过（原版 <c>IsCheck</c>）。</summary>
        private readonly bool[] _probed;

        public MineSweeperBoard(int rows, int cols)
        {
            if (rows <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(rows), rows, "扫雷行数必须为正。");
            }

            if (cols <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(cols), cols, "扫雷列数必须为正。");
            }

            Rows = rows;
            Cols = cols;
            int size = rows * cols;
            _mines = new bool[size];
            _neighborMines = new byte[size];
            _revealed = new byte[size];
            _solverState = new byte[size];
            _probed = new bool[size];
        }

        /// <summary>行数。</summary>
        public int Rows { get; }

        /// <summary>列数。</summary>
        public int Cols { get; }

        /// <summary>格子总数。</summary>
        public int Size
        {
            get { return Rows * Cols; }
        }

        /// <summary>把 (row, col) 折成一维索引；调用方必须先判界。</summary>
        public int Index(int row, int col)
        {
            return row * Cols + col;
        }

        /// <summary>行列是否在盘内。</summary>
        public bool InBounds(int row, int col)
        {
            return row >= 0 && col >= 0 && row < Rows && col < Cols;
        }

        /// <summary>该格是否埋雷。</summary>
        public bool IsMine(int index)
        {
            return _mines[index];
        }

        /// <summary>该格是否埋雷（行列形式，越界返回 false）。</summary>
        public bool IsMine(int row, int col)
        {
            return InBounds(row, col) && _mines[Index(row, col)];
        }

        /// <summary>设置雷位（不自动重算邻居，调用方在整批布完后统一调用 <see cref="RecalculateNeighbors"/>）。</summary>
        public void SetMine(int index, bool isMine)
        {
            _mines[index] = isMine;
        }

        /// <summary>周围雷数。</summary>
        public int GetNeighborMines(int index)
        {
            return _neighborMines[index];
        }

        /// <summary>周围雷数（行列形式，越界返回 0）。</summary>
        public int GetNeighborMines(int row, int col)
        {
            return InBounds(row, col) ? _neighborMines[Index(row, col)] : 0;
        }

        /// <summary>玩家可见状态。</summary>
        public MineSweeperCellState GetState(int index)
        {
            return (MineSweeperCellState)_revealed[index];
        }

        /// <summary>设置玩家可见状态。</summary>
        public void SetState(int index, MineSweeperCellState state)
        {
            _revealed[index] = (byte)state;
        }

        /// <summary>求解器工作状态（0 未知 / 1 安全 / 2 雷）。</summary>
        public byte GetSolverState(int index)
        {
            return _solverState[index];
        }

        /// <summary>该格是否被道具探测过。</summary>
        public bool IsProbed(int index)
        {
            return _probed[index];
        }

        /// <summary>写探测标记。</summary>
        public void SetProbed(int index, bool probed)
        {
            _probed[index] = probed;
        }

        /// <summary>写求解器工作状态。</summary>
        public void SetSolverState(int index, byte value)
        {
            _solverState[index] = value;
        }

        /// <summary>清空求解器工作区。</summary>
        public void ClearSolverState()
        {
            Array.Clear(_solverState, 0, _solverState.Length);
        }

        /// <summary>清空全部雷位与玩家可见状态（保留尺寸），用于重排。</summary>
        public void ClearAll()
        {
            Array.Clear(_mines, 0, _mines.Length);
            Array.Clear(_neighborMines, 0, _neighborMines.Length);
            Array.Clear(_revealed, 0, _revealed.Length);
            Array.Clear(_solverState, 0, _solverState.Length);
            Array.Clear(_probed, 0, _probed.Length);
        }

        /// <summary>清空玩家可见状态，但保留雷位与周围雷数（用于"重开同一盘"）。</summary>
        public void ClearRevealed()
        {
            Array.Clear(_revealed, 0, _revealed.Length);
            Array.Clear(_solverState, 0, _solverState.Length);
            Array.Clear(_probed, 0, _probed.Length);
        }

        /// <summary>整盘重算周围雷数。</summary>
        public void RecalculateNeighbors()
        {
            for (int row = 0; row < Rows; row++)
            {
                for (int col = 0; col < Cols; col++)
                {
                    int index = Index(row, col);
                    if (_mines[index])
                    {
                        _neighborMines[index] = 0;
                        continue;
                    }

                    int count = 0;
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
                            if (InBounds(nr, nc) && _mines[Index(nr, nc)])
                            {
                                count++;
                            }
                        }
                    }

                    _neighborMines[index] = (byte)count;
                }
            }
        }

        /// <summary>统计雷数。</summary>
        public int CountMines()
        {
            int count = 0;
            for (int i = 0; i < _mines.Length; i++)
            {
                if (_mines[i])
                {
                    count++;
                }
            }

            return count;
        }

        /// <summary>交换两格的雷位（变异器用）。</summary>
        public void SwapMines(int indexA, int indexB)
        {
            bool temp = _mines[indexA];
            _mines[indexA] = _mines[indexB];
            _mines[indexB] = temp;
        }
    }
}
