#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AIFramework.Adapters.Unity.Assets;
using UnityEngine;

namespace AIFramework.Adapters.Unity.Ui
{
    /// <summary>
    /// 轻量 UI 窗口栈管理器：基于 <see cref="IUnityAssetProvider"/>
    /// 异步加载预制体并按 <see cref="UiLayerKind"/> 分层排序，统一管理打开、关闭、栈顶回退与释放。
    /// <para>
    /// 设计边界：保持薄胶水定位（不做重型相机遮挡或复杂生命周期状态机），
    /// 解决各玩法手写 <c>SetActive(true/false)</c> 与静态强引用弹窗的问题。
    /// </para>
    /// </summary>
    public sealed class UIManager : IDisposable
    {
        private readonly IUnityAssetProvider _assets;
        private readonly Transform? _root;
        private readonly List<PanelEntry> _stack = new List<PanelEntry>();
        private readonly Dictionary<string, InFlightOpen> _inFlightByKey =
            new Dictionary<string, InFlightOpen>(StringComparer.Ordinal);
        private bool _disposed;
        private ulong _generation;

        /// <summary>构造窗口管理器。</summary>
        /// <param name="assets">Unity 预制体资源提供器。</param>
        /// <param name="root">窗口父节点（通常为常驻 UI Canvas 的 Transform）；可为空。</param>
        public UIManager(IUnityAssetProvider assets, Transform? root = null)
        {
            _assets = assets ?? throw new ArgumentNullException(nameof(assets));
            _root = root;
        }

        /// <summary>当前已打开的窗口数量。</summary>
        public int OpenCount
        {
            get { return _stack.Count; }
        }

        /// <summary>
        /// 异步实例化预制体并作为窗口压入栈顶。
        /// 默认具备单实例防连点保护（<paramref name="allowDuplicate"/> 为 <c>false</c>）：
        /// 同键窗口已在栈中时置顶并返回原实例；同键加载在途时复用在途任务，不重复实例化预制体。
        /// 若预制体上缺少目标组件 <typeparamref name="TPanel"/> 或途中取消，会自动释放实例。
        /// </summary>
        public async Task<TPanel> OpenAsync<TPanel>(
            string assetKey,
            UiLayerKind layer = UiLayerKind.Popup,
            CancellationToken cancellationToken = default,
            bool allowDuplicate = false)
            where TPanel : MonoBehaviour
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(UIManager));
            }

            if (string.IsNullOrWhiteSpace(assetKey))
            {
                throw new ArgumentException("UI asset key cannot be empty.", nameof(assetKey));
            }

            cancellationToken.ThrowIfCancellationRequested();
            string trimmedKey = assetKey.Trim();

            if (!allowDuplicate)
            {
                int existingIndex = FindStackIndexByKey(trimmedKey);
                if (existingIndex >= 0)
                {
                    PanelEntry existing = _stack[existingIndex];
                    if (!(existing.Panel is TPanel existingTyped))
                    {
                        throw new InvalidOperationException(
                            "UI 窗口 '" + trimmedKey + "' 已打开，但类型为 " + existing.Panel.GetType().Name
                            + "，与请求的 " + typeof(TPanel).Name + " 不匹配。");
                    }

                    if (existingIndex != _stack.Count - 1 || existing.Layer != layer)
                    {
                        _stack.RemoveAt(existingIndex);
                        _stack.Add(new PanelEntry(existing.AssetKey, layer, existing.Instance, existing.Panel));
                        ReapplyAllSortingOrders();
                    }

                    return existingTyped;
                }

                if (_inFlightByKey.TryGetValue(trimmedKey, out InFlightOpen inFlight)
                    && inFlight.Generation == _generation)
                {
                    if (inFlight.PanelType != typeof(TPanel))
                    {
                        throw new InvalidOperationException(
                            "UI 窗口 '" + trimmedKey + "' 正在以类型 " + inFlight.PanelType.Name
                            + " 加载，无法同时以 " + typeof(TPanel).Name + " 打开。");
                    }

                    MonoBehaviour joined = await AwaitWithCancellationAsync(inFlight.Task, cancellationToken);
                    return (TPanel)joined;
                }
            }

            ulong generation = _generation;
            Task<MonoBehaviour> openTask = OpenCoreAsync<TPanel>(trimmedKey, layer, generation, cancellationToken);
            InFlightOpen? tracked = null;
            if (!allowDuplicate)
            {
                tracked = new InFlightOpen(generation, typeof(TPanel), openTask);
                _inFlightByKey[trimmedKey] = tracked;
            }

            try
            {
                MonoBehaviour created = await openTask;
                return (TPanel)created;
            }
            finally
            {
                if (tracked != null
                    && _inFlightByKey.TryGetValue(trimmedKey, out InFlightOpen current)
                    && ReferenceEquals(current, tracked))
                {
                    _inFlightByKey.Remove(trimmedKey);
                }
            }
        }

        private async Task<MonoBehaviour> OpenCoreAsync<TPanel>(
            string trimmedKey,
            UiLayerKind layer,
            ulong generation,
            CancellationToken cancellationToken)
            where TPanel : MonoBehaviour
        {
            GameObject instance = await _assets.InstantiateAsync(trimmedKey, _root, cancellationToken);
            if (_disposed || cancellationToken.IsCancellationRequested || generation != _generation ||
                (!ReferenceEquals(_root, null) && _root == null))
            {
                _assets.Release(instance);
                cancellationToken.ThrowIfCancellationRequested();
                if (_disposed) throw new ObjectDisposedException(nameof(UIManager));
                throw new OperationCanceledException("窗口加载期间已关闭所有窗口或父节点已销毁。");
            }

            TPanel? panel = instance.GetComponent<TPanel>();
            if (panel == null)
            {
                _assets.Release(instance);
                throw new InvalidOperationException(
                    "UI 预制体 '" + trimmedKey + "' 根节点缺少组件 " + typeof(TPanel).Name + "。");
            }

            _stack.Add(new PanelEntry(trimmedKey, layer, instance, panel));
            ReapplyAllSortingOrders();
            return panel;
        }

        private static async Task<MonoBehaviour> AwaitWithCancellationAsync(
            Task<MonoBehaviour> task,
            CancellationToken cancellationToken)
        {
            if (!cancellationToken.CanBeCanceled || task.IsCompleted)
            {
                return await task;
            }

            var cancelTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (cancellationToken.Register(() => cancelTcs.TrySetResult(true)))
            {
                Task completed = await Task.WhenAny(task, cancelTcs.Task);
                if (completed == cancelTcs.Task)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }

            return await task;
        }

        /// <summary>关闭并释放指定窗口实例，并重排剩余窗口层级避免排序空洞；若窗口不在栈中则静默返回 <c>false</c>。</summary>
        public bool Close(MonoBehaviour? panel)
        {
            if (_disposed || panel == null)
            {
                return false;
            }

            for (int i = _stack.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(_stack[i].Panel, panel))
                {
                    PanelEntry entry = _stack[i];
                    _stack.RemoveAt(i);
                    ReapplyAllSortingOrders();
                    _assets.Release(entry.Instance);
                    return true;
                }
            }

            return false;
        }

        /// <summary>关闭栈顶窗口（适合返回键 / ESC 语义）；栈空返回 <c>false</c>。</summary>
        public bool CloseTop()
        {
            if (_disposed || _stack.Count == 0)
            {
                return false;
            }

            int lastIndex = _stack.Count - 1;
            PanelEntry entry = _stack[lastIndex];
            _stack.RemoveAt(lastIndex);
            _assets.Release(entry.Instance);
            return true;
        }

        /// <summary>使在途打开请求失效，按后进先出释放调用时已打开的窗口。</summary>
        public void CloseAll()
        {
            _generation++;
            _inFlightByKey.Clear();
            if (_stack.Count == 0) return;
            // 释放回调可能再次关闭或打开窗口。先移交旧栈，避免误操作下一批窗口。
            PanelEntry[] closing = _stack.ToArray();
            _stack.Clear();
            List<Exception>? errors = null;
            for (int i = closing.Length - 1; i >= 0; i--)
            {
                try
                {
                    _assets.Release(closing[i].Instance);
                }
                catch (Exception error)
                {
                    (errors ??= new List<Exception>()).Add(error);
                }
            }

            if (errors == null) return;
            if (errors.Count == 1)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
            throw new AggregateException(errors);
        }

        /// <summary>释放管理器并关闭所有窗口；重复调用安全。</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CloseAll();
        }

        private int FindStackIndexByKey(string trimmedKey)
        {
            for (int i = _stack.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_stack[i].AssetKey, trimmedKey, StringComparison.Ordinal))
                {
                    return i;
                }
            }

            return -1;
        }

        private void ReapplyAllSortingOrders()
        {
            for (int i = 0; i < _stack.Count; i++)
            {
                ApplySortingOrder(_stack[i].Instance, _stack[i].Layer, i);
            }
        }

        private static void ApplySortingOrder(GameObject instance, UiLayerKind layer, int stackIndex)
        {
            Canvas? canvas = instance.GetComponent<Canvas>();
            if (canvas != null)
            {
                canvas.sortingOrder = (int)layer + stackIndex;
            }
        }

        private sealed class InFlightOpen
        {
            public InFlightOpen(ulong generation, Type panelType, Task<MonoBehaviour> task)
            {
                Generation = generation;
                PanelType = panelType;
                Task = task;
            }

            public ulong Generation { get; }

            public Type PanelType { get; }

            public Task<MonoBehaviour> Task { get; }
        }

        private readonly struct PanelEntry
        {
            public PanelEntry(string assetKey, UiLayerKind layer, GameObject instance, MonoBehaviour panel)
            {
                AssetKey = assetKey;
                Layer = layer;
                Instance = instance;
                Panel = panel;
            }

            public string AssetKey { get; }

            public UiLayerKind Layer { get; }

            public GameObject Instance { get; }

            public MonoBehaviour Panel { get; }
        }
    }
}
