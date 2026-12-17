#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AIFramework.Core.Presentation
{
    /// <summary>
    /// 可取消的异步演出编排器（纯 C# 无头可测）：替代表现层散落的协程、<c>_isActionBusy</c> 手动锁
    /// 与 <c>StopAllCoroutines()</c>。
    /// <para>
    /// 支持两种常用节奏模式：
    /// <list type="bullet">
    /// <item><see cref="RunExclusiveAsync"/>：独占防重入，忙时直接忽略（适合点格翻开、按钮触发等防连点场景）；</item>
    /// <item><see cref="EnqueueAsync"/>：严格串行排队，按入队顺序逐个执行（适合能量涨条 → 掉落 → 滚分结算等多段演出）。</item>
    /// </list>
    /// 调用 <see cref="CancelAll"/>（如重开或切场景）会立即递增代数令牌、取消当前进行中的演出并清空全部等待队列，
    /// 无需在各业务脚本里手动重置布尔标志。在 Unity 侧可无缝搭配原生 <c>Awaitable</c> 或 <c>UniTask</c>（<c>.AsTask()</c>）使用。
    /// </para>
    /// </summary>
    public sealed class PresentationRunner : IDisposable
    {
        private readonly Queue<QueuedEntry> _queue = new Queue<QueuedEntry>();
        private CancellationTokenSource _epochCts = new CancellationTokenSource();
        private int _epoch;
        private bool _isRunning;
        private bool _disposed;

        /// <summary>当前是否有演出正在执行或排队等待执行（可直接作为输入门控条件）。</summary>
        public bool IsBusy
        {
            get { return _isRunning || _queue.Count > 0; }
        }

        /// <summary>当前尚未开始执行、仍在队列中等待的演出数量。</summary>
        public int PendingCount
        {
            get { return _queue.Count; }
        }

        /// <summary>
        /// 独占运行一段演出：若当前已在运行或已释放则直接返回 <c>false</c>（防连点重入）；
        /// 否则执行并在正常结束后返回 <c>true</c>（若中途被取消返回 <c>false</c>）。
        /// </summary>
        /// <param name="action">接收取消令牌的异步演出委托。</param>
        /// <exception cref="ArgumentNullException"><paramref name="action"/> 为 <c>null</c>。</exception>
        public async Task<bool> RunExclusiveAsync(Func<CancellationToken, Task> action)
        {
            if (action == null)
            {
                throw new ArgumentNullException(nameof(action));
            }

            if (_disposed || IsBusy)
            {
                return false;
            }

            int runEpoch = _epoch;
            CancellationToken token = _epochCts.Token;
            _isRunning = true;
            try
            {
                await action(token).ConfigureAwait(false);
                return !token.IsCancellationRequested;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            finally
            {
                if (runEpoch == _epoch)
                {
                    _isRunning = false;
                    if (!_disposed && _queue.Count > 0)
                    {
                        _ = DrainQueueAsync();
                    }
                }
            }
        }

        /// <summary>
        /// 将一段演出加入串行队列，按入队顺序逐个执行。
        /// 若在执行前或执行中被 <see cref="CancelAll"/> / <see cref="Dispose"/> 取消，返回的 Task 正常完成且返回 <c>false</c>；
        /// 正常执行完毕返回 <c>true</c>。
        /// </summary>
        /// <param name="action">接收取消令牌的异步演出委托。</param>
        /// <exception cref="ArgumentNullException"><paramref name="action"/> 为 <c>null</c>。</exception>
        public Task<bool> EnqueueAsync(Func<CancellationToken, Task> action)
        {
            if (action == null)
            {
                throw new ArgumentNullException(nameof(action));
            }

            if (_disposed)
            {
                return Task.FromResult(false);
            }

            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _queue.Enqueue(new QueuedEntry(action, tcs));

            if (!_isRunning)
            {
                _ = DrainQueueAsync();
            }

            return tcs.Task;
        }

        /// <summary>
        /// 立即取消当前进行中的演出并清空全部等待队列（重开、切场景、强制跳过时调用）。
        /// 取消后编排器立即恢复空闲，可立刻接收新一轮演出。
        /// </summary>
        public void CancelAll()
        {
            _epoch++;
            _isRunning = false;
            CancellationTokenSource previous = _epochCts;
            if (!_disposed)
            {
                _epochCts = new CancellationTokenSource();
            }

            while (_queue.Count > 0)
            {
                QueuedEntry dropped = _queue.Dequeue();
                dropped.Completion.TrySetResult(false);
            }

            try
            {
                previous.Cancel();
            }
            finally
            {
                previous.Dispose();
            }
        }

        /// <summary>释放编排器并取消所有进行中与排队中的演出；重复调用安全。</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CancelAll();
        }

        private async Task DrainQueueAsync()
        {
            if (_isRunning || _disposed)
            {
                return;
            }

            int drainEpoch = _epoch;
            _isRunning = true;
            try
            {
                while (!_disposed && drainEpoch == _epoch && _queue.Count > 0)
                {
                    QueuedEntry entry = _queue.Dequeue();
                    CancellationToken token = _epochCts.Token;
                    if (token.IsCancellationRequested)
                    {
                        entry.Completion.TrySetResult(false);
                        continue;
                    }

                    try
                    {
                        await entry.Action(token).ConfigureAwait(false);
                        entry.Completion.TrySetResult(!token.IsCancellationRequested);
                    }
                    catch (OperationCanceledException)
                    {
                        entry.Completion.TrySetResult(false);
                    }
                    catch (Exception ex)
                    {
                        entry.Completion.TrySetException(ex);
                    }
                }
            }
            finally
            {
                if (drainEpoch == _epoch)
                {
                    _isRunning = false;
                }
            }
        }

        private readonly struct QueuedEntry
        {
            public QueuedEntry(Func<CancellationToken, Task> action, TaskCompletionSource<bool> completion)
            {
                Action = action;
                Completion = completion;
            }

            public Func<CancellationToken, Task> Action { get; }

            public TaskCompletionSource<bool> Completion { get; }
        }
    }
}
