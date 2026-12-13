#nullable enable
using AIFramework.Contracts.Ports;

namespace AIFramework.Kernel.Turn.MineSweeper
{
    /// <summary>
    /// 基于 xorshift32 的确定性随机源：同一 seed + 同一调用序列 → 同一输出。
    /// <para>
    /// <b>为什么内核自建而不直接吃 <see cref="IRandomSource"/></b>：扫雷的棋盘生成要在
    /// "变异—重解" 的内层循环里反复抽签，抽签次数本身依赖求解结果，属数据相关流。
    /// 若复用外部注入的共享随机源，同一局的重放/回滚会因外部其它系统抽签而漂移。
    /// 这里用种子在构造期开一条私有流，保证 <c>seed</c> 唯一决定整盘。
    /// </para>
    /// <para>
    /// <b>为什么不用 <c>System.Random</c></b>：<c>System.Random</c> 的算法在 .NET Framework 与
    /// .NET Core 之间不同，跨宿主（Unity Mono / IL2CPP / 命令行 .NET）同 seed 结果不一致，
    /// 无法作为回放基准。xorshift32 是纯整数运算，任何平台结果相同。
    /// </para>
    /// </summary>
    internal sealed class DeterministicRandom : IRandomSource
    {
        /// <summary>种子为 0 时 xorshift 会退化成恒 0，故用固定非零常量兜底。</summary>
        private const uint FallbackSeed = 0x9E3779B9u;

        private uint _state;

        public DeterministicRandom(int seed)
        {
            // 允许 seed=0，但内部状态必须非零。
            _state = seed == 0 ? FallbackSeed : unchecked((uint)seed);
        }

        /// <summary>当前内部状态（诊断/快照用）。</summary>
        public uint State
        {
            get { return _state; }
        }

        /// <summary>取 <c>[0, int.MaxValue)</c> 的非负整数。</summary>
        public int NextNonNegative()
        {
            _state ^= _state << 13;
            _state ^= _state >> 17;
            _state ^= _state << 5;

            // 取高 31 位，保证非负。
            return (int)(_state & 0x7FFFFFFFu);
        }

        /// <inheritdoc />
        public int NextInt(int minInclusive, int maxExclusive)
        {
            if (maxExclusive <= minInclusive)
            {
                return minInclusive;
            }

            long span = (long)maxExclusive - minInclusive;
            return minInclusive + (int)(NextNonNegative() % span);
        }

        /// <summary>原地 Fisher-Yates 洗牌（确定性）。</summary>
        public void Shuffle(int[] items, int count)
        {
            for (int i = count - 1; i > 0; i--)
            {
                int j = NextInt(0, i + 1);
                int temp = items[i];
                items[i] = items[j];
                items[j] = temp;
            }
        }
    }
}
