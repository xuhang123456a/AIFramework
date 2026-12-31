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
        /// 若预制体上缺少目标组件 <typeparamref name="TPanel"/> 或途中取消，会自动释放实例。
        /// </summary>
        public async Task<TPanel> OpenAsync<TPanel>(
            string assetKey,
            UiLayerKind layer = UiLayerKind.Popup,
            CancellationToken cancellationToken = default)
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
            ulong generation = _generation;
            GameObject instance = await _assets.InstantiateAsync(assetKey.Trim(), _root, cancellationToken);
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
                    "UI 预制体 '" + assetKey + "' 根节点缺少组件 " + typeof(TPanel).Name + "。");
            }

            ApplySortingOrder(instance, layer, _stack.Count);
            _stack.Add(new PanelEntry(assetKey.Trim(), layer, instance, panel));
            return panel;
        }

        /// <summary>关闭并释放指定窗口实例；若窗口不在栈中则静默返回 <c>false</c>。</summary>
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

        private static void ApplySortingOrder(GameObject instance, UiLayerKind layer, int stackIndex)
        {
            Canvas? canvas = instance.GetComponent<Canvas>();
            if (canvas != null)
            {
                canvas.sortingOrder = (int)layer + stackIndex;
            }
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
