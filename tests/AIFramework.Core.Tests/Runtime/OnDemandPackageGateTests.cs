#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AIFramework.Adapters.Unity.Assets;
using Xunit;

namespace AIFramework.Core.Tests.Assets
{
    public sealed class OnDemandPackageGateTests
    {
        [Fact]
        public async Task ConcurrentCallers_ShareSingleDownloadAndBothSucceed()
        {
            var gate = new OnDemandPackageGate<string>();
            int invokeCount = 0;
            var release = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var progressA = new List<float>();
            var progressB = new List<float>();

            Func<Action<OnDemandProgress>, CancellationToken, Task<string>> loader = async (report, ct) =>
            {
                Interlocked.Increment(ref invokeCount);
                report(new OnDemandProgress("MahjongPackage", "Downloading", 0.5f, 1, 2, 500, 1000));
                return await release.Task;
            };

            Task<string> taskA = gate.AcquireAsync("MahjongPackage", loader, p => progressA.Add(p.Progress01));
            Task<string> taskB = gate.AcquireAsync("MahjongPackage", loader, p => progressB.Add(p.Progress01));

            release.SetResult("MahjongPackage:ready");
            string[] results = await Task.WhenAll(taskA, taskB);

            Assert.Equal(1, invokeCount);
            Assert.Equal("MahjongPackage:ready", results[0]);
            Assert.Equal("MahjongPackage:ready", results[1]);
            Assert.True(gate.IsReady("MahjongPackage"));
            Assert.Contains(1f, progressA);
            Assert.Contains(1f, progressB);

            // Subsequent acquire returns cached result without calling loader again.
            string cached = await gate.AcquireAsync("MahjongPackage", loader);
            Assert.Equal(1, invokeCount);
            Assert.Equal("MahjongPackage:ready", cached);
        }

        [Fact]
        public async Task CancellingOneWaiter_DoesNotCancelOtherWaiterOrSharedDownload()
        {
            var gate = new OnDemandPackageGate<string>();
            int invokeCount = 0;
            bool sharedCancelled = false;
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var finish = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

            Func<Action<OnDemandProgress>, CancellationToken, Task<string>> loader = async (_, sharedCt) =>
            {
                Interlocked.Increment(ref invokeCount);
                using CancellationTokenRegistration reg = sharedCt.Register(() => sharedCancelled = true);
                started.TrySetResult(true);
                return await finish.Task;
            };

            using var ctsA = new CancellationTokenSource();
            using var ctsB = new CancellationTokenSource();

            Task<string> waiterA = gate.AcquireAsync("MineSweeperPackage", loader, cancellationToken: ctsA.Token);
            Task<string> waiterB = gate.AcquireAsync("MineSweeperPackage", loader, cancellationToken: ctsB.Token);
            await started.Task;

            // Cancel A while B is still waiting -> A cancels, shared download continues for B.
            ctsA.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiterA);
            Assert.False(sharedCancelled);

            finish.SetResult("MineSweeperPackage:ok");
            string resultB = await waiterB;
            Assert.Equal("MineSweeperPackage:ok", resultB);
            Assert.Equal(1, invokeCount);
            Assert.True(gate.IsReady("MineSweeperPackage"));
        }

        [Fact]
        public async Task CancellingAllWaiters_CancelsSharedLoaderAndAllowsRetry()
        {
            var gate = new OnDemandPackageGate<string>();
            int invokeCount = 0;
            var firstCancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            Func<Action<OnDemandProgress>, CancellationToken, Task<string>> loader = async (_, sharedCt) =>
            {
                int call = Interlocked.Increment(ref invokeCount);
                if (call == 1)
                {
                    var never = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                    using CancellationTokenRegistration reg = sharedCt.Register(() =>
                    {
                        firstCancelled.TrySetResult(true);
                        never.TrySetCanceled(sharedCt);
                    });
                    return await never.Task;
                }

                return "retry-ok";
            };

            using var cts = new CancellationTokenSource();
            Task<string> first = gate.AcquireAsync("SubA", loader, cancellationToken: cts.Token);
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            Assert.True(await firstCancelled.Task);
            Assert.False(gate.IsReady("SubA"));

            string second = await gate.AcquireAsync("SubA", loader);
            Assert.Equal("retry-ok", second);
            Assert.Equal(2, invokeCount);
        }

        [Fact]
        public async Task FailureAndInvalidate_EvictSlotSoNextCallerRetriesCleanly()
        {
            var gate = new OnDemandPackageGate<int>();
            int attempts = 0;

            Func<Action<OnDemandProgress>, CancellationToken, Task<int>> loader = (_, _) =>
            {
                int attempt = Interlocked.Increment(ref attempts);
                if (attempt == 1)
                {
                    return Task.FromException<int>(new InvalidOperationException("network-503"));
                }

                return Task.FromResult(attempt * 10);
            };

            await Assert.ThrowsAsync<InvalidOperationException>(() => gate.AcquireAsync("SubB", loader));
            Assert.False(gate.IsReady("SubB"));

            int v2 = await gate.AcquireAsync("SubB", loader);
            Assert.Equal(20, v2);
            Assert.True(gate.IsReady("SubB"));

            Assert.True(gate.Invalidate("SubB"));
            Assert.False(gate.IsReady("SubB"));

            int v3 = await gate.AcquireAsync("SubB", loader);
            Assert.Equal(30, v3);
        }

        [Fact]
        public async Task ProgressCallbackException_DoesNotBreakSharedDownload()
        {
            var gate = new OnDemandPackageGate<string>();
            var goodProgress = new List<float>();

            Func<Action<OnDemandProgress>, CancellationToken, Task<string>> loader = async (report, _) =>
            {
                await Task.Yield();
                report(new OnDemandProgress("SubC", "Downloading", 0.6f));
                return "done";
            };

            Task<string> badListener = gate.AcquireAsync("SubC", loader, _ => throw new InvalidOperationException("ui disposed"));
            Task<string> goodListener = gate.AcquireAsync("SubC", loader, p => goodProgress.Add(p.Progress01));

            string[] results = await Task.WhenAll(badListener, goodListener);
            Assert.Equal(new[] { "done", "done" }, results);
            Assert.Contains(1f, goodProgress);
        }

        [Fact]
        public async Task InvalidateDuringInFlightDownload_PreventsStaleResultFromPopulatingReadyCache()
        {
            var gate = new OnDemandPackageGate<string>();
            var releaseFirst = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            int loadCount = 0;

            Task<string> first = gate.AcquireAsync("SubRace", (_, _) =>
            {
                loadCount++;
                return releaseFirst.Task;
            });

            // 下载仍在进行时发生卸载/失效
            gate.Invalidate("SubRace");
            releaseFirst.TrySetResult("stale-v1");
            Assert.Equal("stale-v1", await first);

            // 旧任务完成后不得把过期结果写进 _ready，下一次 Acquire 必须触发新下载
            Assert.False(gate.IsReady("SubRace"));
            string second = await gate.AcquireAsync("SubRace", (_, _) =>
            {
                loadCount++;
                return Task.FromResult("fresh-v2");
            });
            Assert.Equal("fresh-v2", second);
            Assert.Equal(2, loadCount);
            Assert.True(gate.IsReady("SubRace"));
        }
    }
}
