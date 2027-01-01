using System;
using AIFramework.Contracts.Gameplay;
using AIFramework.Kernel.Turn;
using AIFramework.Kernel.Turn.MineSweeper;
using Xunit;

namespace AIFramework.Core.Tests.Kernel
{
    /// <summary>
    /// 回合内核的分配基线：预热后连续推演不应产生托管堆分配。
    /// <para>
    /// 断言口径与实时内核一致：预热 200 步（让 JIT/内联/首次分配都过去），再连续 1000 步，
    /// <c>GC.GetAllocatedBytesForCurrentThread()</c> 的增量必须为 0。
    /// </para>
    /// </summary>
    public sealed class TurnKernelAllocationTests
    {
        private const int WarmupSteps = 200;
        private const int MeasuredSteps = 1000;

        [Fact]
        public void TurnWorld_Step_AfterWarmup_DoesNotAllocate()
        {
            var world = new TurnWorld(new GameplayInitData(1, 20261120), enemyCount: 2);

            for (int i = 0; i < WarmupSteps; i++)
            {
                world.Step(1f / 60f);
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < MeasuredSteps; i++)
            {
                world.Step(1f / 60f);
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(0L, allocated);
        }

        [Fact]
        public void MineSweeper_Step_AfterWarmup_DoesNotAllocate()
        {
            var world = new MineSweeperWorld(new GameplayInitData(1, 20261120));
            world.TryReveal(0, 0);

            for (int i = 0; i < WarmupSteps; i++)
            {
                world.Step(1f / 60f);
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < MeasuredSteps; i++)
            {
                world.Step(1f / 60f);
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(0L, allocated);
        }

        [Fact]
        public void MineSweeper_TryToggleFlag_AfterWarmup_DoesNotAllocate()
        {
            var world = new MineSweeperWorld(new GameplayInitData(1, 20261120));
            world.TryInitializeBoard();

            for (int i = 0; i < WarmupSteps; i++)
            {
                world.TryToggleFlag(0, 0);
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < MeasuredSteps; i++)
            {
                world.TryToggleFlag(0, 0);
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(0L, allocated);
        }
    }
}
