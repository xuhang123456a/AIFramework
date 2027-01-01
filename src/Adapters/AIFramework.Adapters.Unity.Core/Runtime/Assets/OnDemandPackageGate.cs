#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AIFramework.Adapters.Unity.Assets
{
    /// <summary>按需分包下载与挂载进度快照。</summary>
    public readonly struct OnDemandProgress
    {
        public OnDemandProgress(
            string packageKey,
            string stage,
            float progress01,
            int downloadedCount = 0,
            int totalDownloadCount = 0,
            long downloadedBytes = 0,
            long totalDownloadBytes = 0)
        {
            PackageKey = packageKey ?? string.Empty;
            Stage = stage ?? string.Empty;
            Progress01 = progress01 < 0f ? 0f : (progress01 > 1f ? 1f : progress01);
            DownloadedCount = downloadedCount;
            TotalDownloadCount = totalDownloadCount;
            DownloadedBytes = downloadedBytes;
            TotalDownloadBytes = totalDownloadBytes;
        }

        public string PackageKey { get; }
        public string Stage { get; }
        public float Progress01 { get; }
        public int DownloadedCount { get; }
        public int TotalDownloadCount { get; }
        public long DownloadedBytes { get; }
        public long TotalDownloadBytes { get; }
    }

    /// <summary>
    /// 按需分包并发门控（纯 BCL，零引擎依赖，可无头单测）：
    /// <list type="bullet">
    /// <item>多个入口并发请求同一 <c>packageKey</c> 时，底层 <c>loader</c> 仅执行一次，所有调用方共享同一结果。</item>
    /// <item>每个调用方持有独立 <see cref="CancellationToken"/>：取消调用方 A 立即中止 A，
    /// <b>不影响</b>仍在等待的调用方 B；仅当最后一个活跃等待方也取消时才取消底层下载。</item>
    /// <item>就绪后缓存结果（零重复下载）；失败或全员取消后自动清理槽位，允许下次重新拉取。</item>
    /// </list>
    /// </summary>
    public sealed class OnDemandPackageGate<TResult>
    {
        private readonly object _gate = new object();
        private readonly Dictionary<string, TResult> _ready = new Dictionary<string, TResult>(StringComparer.Ordinal);
        private readonly Dictionary<string, InFlightEntry> _inFlight = new Dictionary<string, InFlightEntry>(StringComparer.Ordinal);
        private readonly Dictionary<string, long> _generations = new Dictionary<string, long>(StringComparer.Ordinal);

        public bool IsReady(string packageKey)
        {
            if (string.IsNullOrWhiteSpace(packageKey))
            {
                return false;
            }

            lock (_gate)
            {
                return _ready.ContainsKey(packageKey.Trim());
            }
        }

        public bool TryGetReady(string packageKey, out TResult result)
        {
            if (!string.IsNullOrWhiteSpace(packageKey))
            {
                lock (_gate)
                {
                    if (_ready.TryGetValue(packageKey.Trim(), out TResult? found))
                    {
                        result = found!;
                        return true;
                    }
                }
            }

            result = default!;
            return false;
        }

        /// <summary>移除已就绪缓存并递增代际号（防止在途旧下载完成后回写过期结果）。</summary>
        public bool Invalidate(string packageKey)
        {
            if (string.IsNullOrWhiteSpace(packageKey))
            {
                return false;
            }

            string key = packageKey.Trim();
            lock (_gate)
            {
                IncrementGenerationUnlocked(key);
                return _ready.Remove(key);
            }
        }

        /// <summary>清空全部已就绪缓存并递增全部已知键的代际号（防止在途旧下载完成后回写过期结果）。</summary>
        public void ClearReady()
        {
            lock (_gate)
            {
                foreach (string key in _ready.Keys)
                {
                    IncrementGenerationUnlocked(key);
                }

                foreach (string key in _inFlight.Keys)
                {
                    IncrementGenerationUnlocked(key);
                }

                _ready.Clear();
            }
        }

        public async Task<TResult> AcquireAsync(
            string packageKey,
            Func<Action<OnDemandProgress>, CancellationToken, Task<TResult>> loader,
            Action<OnDemandProgress>? onProgress = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(packageKey))
            {
                throw new ArgumentException("Package key cannot be empty.", nameof(packageKey));
            }

            if (loader == null)
            {
                throw new ArgumentNullException(nameof(loader));
            }

            cancellationToken.ThrowIfCancellationRequested();
            string key = packageKey.Trim();

            InFlightEntry entry;
            bool startLoader = false;
            lock (_gate)
            {
                if (_ready.TryGetValue(key, out TResult? cached))
                {
                    onProgress?.Invoke(new OnDemandProgress(key, "Ready", 1f));
                    return cached!;
                }

                if (!_inFlight.TryGetValue(key, out entry!))
                {
                    entry = new InFlightEntry(key, GetGenerationUnlocked(key));
                    _inFlight.Add(key, entry);
                    startLoader = true;
                }

                entry.ActiveWaiters++;
                if (onProgress != null)
                {
                    entry.ProgressListeners.Add(onProgress);
                }
            }

            if (startLoader)
            {
                _ = RunLoaderAsync(entry, loader);
            }

            var waiterTcs = new TaskCompletionSource<TResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            using CancellationTokenRegistration cancelReg = cancellationToken.Register(() =>
            {
                if (waiterTcs.TrySetCanceled(cancellationToken))
                {
                    ReleaseWaiter(entry, onProgress);
                }
            });

            _ = entry.Completion.Task.ContinueWith(
                t =>
                {
                    if (t.IsCanceled)
                    {
                        waiterTcs.TrySetCanceled();
                    }
                    else if (t.IsFaulted)
                    {
                        waiterTcs.TrySetException(t.Exception!.InnerExceptions);
                    }
                    else
                    {
                        waiterTcs.TrySetResult(t.Result);
                    }
                },
                TaskScheduler.Default);

            try
            {
                return await waiterTcs.Task;
            }
            finally
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    RemoveProgressListener(entry, onProgress);
                }
            }
        }

        private async Task RunLoaderAsync(
            InFlightEntry entry,
            Func<Action<OnDemandProgress>, CancellationToken, Task<TResult>> loader)
        {
            Action<OnDemandProgress> report = progress =>
            {
                Action<OnDemandProgress>[] snapshot;
                lock (_gate)
                {
                    if (entry.ProgressListeners.Count == 0)
                    {
                        return;
                    }

                    snapshot = entry.ProgressListeners.ToArray();
                }

                for (int i = 0; i < snapshot.Length; i++)
                {
                    try
                    {
                        snapshot[i](progress);
                    }
                    catch (Exception)
                    {
                        // 单个订阅方回调异常不得中断共享下载。
                    }
                }
            };

            try
            {
                TResult result = await loader(report, entry.SharedCts.Token);
                lock (_gate)
                {
                    if (_inFlight.TryGetValue(entry.Key, out InFlightEntry? current) && ReferenceEquals(current, entry))
                    {
                        _inFlight.Remove(entry.Key);
                    }

                    // 仅当该键在下载期间未被 Invalidate/ClearReady 失效时才写入就绪缓存，避免旧任务覆盖新代际。
                    if (GetGenerationUnlocked(entry.Key) == entry.Generation)
                    {
                        _ready[entry.Key] = result;
                    }
                }

                report(new OnDemandProgress(entry.Key, "Ready", 1f));
                entry.Completion.TrySetResult(result);
            }
            catch (OperationCanceledException) when (entry.SharedCts.IsCancellationRequested)
            {
                RemoveInFlight(entry);
                entry.Completion.TrySetCanceled();
            }
            catch (Exception ex)
            {
                RemoveInFlight(entry);
                entry.Completion.TrySetException(ex);
            }
            finally
            {
                entry.SharedCts.Dispose();
            }
        }

        private void ReleaseWaiter(InFlightEntry entry, Action<OnDemandProgress>? onProgress)
        {
            bool cancelShared = false;
            lock (_gate)
            {
                if (onProgress != null)
                {
                    entry.ProgressListeners.Remove(onProgress);
                }

                if (entry.ActiveWaiters > 0)
                {
                    entry.ActiveWaiters--;
                }

                if (entry.ActiveWaiters == 0 && !entry.Completion.Task.IsCompleted)
                {
                    cancelShared = true;
                }
            }

            if (cancelShared)
            {
                try
                {
                    entry.SharedCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }

        private void RemoveProgressListener(InFlightEntry entry, Action<OnDemandProgress>? onProgress)
        {
            if (onProgress == null)
            {
                return;
            }

            lock (_gate)
            {
                entry.ProgressListeners.Remove(onProgress);
            }
        }

        private void RemoveInFlight(InFlightEntry entry)
        {
            lock (_gate)
            {
                if (_inFlight.TryGetValue(entry.Key, out InFlightEntry? current) && ReferenceEquals(current, entry))
                {
                    _inFlight.Remove(entry.Key);
                }
            }
        }

        private long GetGenerationUnlocked(string key)
        {
            return _generations.TryGetValue(key, out long gen) ? gen : 0L;
        }

        private void IncrementGenerationUnlocked(string key)
        {
            _generations[key] = GetGenerationUnlocked(key) + 1L;
        }

        private sealed class InFlightEntry
        {
            public InFlightEntry(string key, long generation)
            {
                Key = key;
                Generation = generation;
            }

            public string Key { get; }
            public long Generation { get; }
            public CancellationTokenSource SharedCts { get; } = new CancellationTokenSource();
            public TaskCompletionSource<TResult> Completion { get; } =
                new TaskCompletionSource<TResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            public List<Action<OnDemandProgress>> ProgressListeners { get; } = new List<Action<OnDemandProgress>>();
            public int ActiveWaiters;
        }
    }
}
