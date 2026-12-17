#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AIFramework.Core.Presentation;
using Xunit;

namespace AIFramework.Core.Tests.Presentation
{
    public sealed class PresentationRunnerTests
    {
        [Fact]
        public async Task RunExclusiveAsync_RejectsReentryWhileBusy_AndResetsAfterCompletion()
        {
            using var runner = new PresentationRunner();
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int executedCount = 0;

            Task<bool> first = runner.RunExclusiveAsync(async ct =>
            {
                Interlocked.Increment(ref executedCount);
                await gate.Task;
            });

            Assert.True(runner.IsBusy);

            bool secondAccepted = await runner.RunExclusiveAsync(_ =>
            {
                Interlocked.Increment(ref executedCount);
                return Task.CompletedTask;
            });

            Assert.False(secondAccepted);
            Assert.Equal(1, executedCount);

            gate.SetResult(true);
            Assert.True(await first);
            Assert.False(runner.IsBusy);
        }

        [Fact]
        public async Task EnqueueAsync_ExecutesInStrictSerialOrder()
        {
            using var runner = new PresentationRunner();
            var order = new List<int>();
            var firstGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            Task<bool> t1 = runner.EnqueueAsync(async ct =>
            {
                order.Add(1);
                await firstGate.Task;
                order.Add(2);
            });

            Task<bool> t2 = runner.EnqueueAsync(_ =>
            {
                order.Add(3);
                return Task.CompletedTask;
            });

            Assert.True(runner.IsBusy);
            Assert.Equal(1, runner.PendingCount);

            firstGate.SetResult(true);
            Assert.True(await t1);
            Assert.True(await t2);

            Assert.Equal(new[] { 1, 2, 3 }, order);
            Assert.False(runner.IsBusy);
            Assert.Equal(0, runner.PendingCount);
        }

        [Fact]
        public async Task CancelAll_CancelsRunningAndDropsPending_ThenAllowsNewRun()
        {
            using var runner = new PresentationRunner();
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool droppedExecuted = false;

            Task<bool> running = runner.EnqueueAsync(async ct =>
            {
                started.SetResult(true);
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
            });

            Task<bool> pending = runner.EnqueueAsync(_ =>
            {
                droppedExecuted = true;
                return Task.CompletedTask;
            });

            await started.Task;
            runner.CancelAll();

            Assert.False(await running);
            Assert.False(await pending);
            Assert.False(droppedExecuted);
            Assert.False(runner.IsBusy);

            bool nextRun = await runner.RunExclusiveAsync(_ => Task.CompletedTask);
            Assert.True(nextRun);
        }

        [Fact]
        public async Task RunExclusiveAsync_ExceptionRestoresNotBusy()
        {
            using var runner = new PresentationRunner();

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                runner.RunExclusiveAsync(_ => throw new InvalidOperationException("boom")));

            Assert.False(runner.IsBusy);
        }

        [Fact]
        public async Task DisposedRunner_RejectsNewWork_AndNullActionThrows()
        {
            var runner = new PresentationRunner();
            await Assert.ThrowsAsync<ArgumentNullException>(() => runner.EnqueueAsync(null!));
            await Assert.ThrowsAsync<ArgumentNullException>(() => runner.RunExclusiveAsync(null!));

            runner.Dispose();
            Assert.False(await runner.RunExclusiveAsync(_ => Task.CompletedTask));
            Assert.False(await runner.EnqueueAsync(_ => Task.CompletedTask));
        }
    }
}
