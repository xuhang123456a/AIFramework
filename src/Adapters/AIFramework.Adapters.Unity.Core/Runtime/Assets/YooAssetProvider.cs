#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using YooAsset;

namespace AIFramework.Adapters.Unity.Assets
{
    /// <summary>
    /// 基于 YooAsset 的 <see cref="IUnityAssetProvider"/> 实现：
    /// 负责资源包内预制体/资源对象的异步加载、异步实例化与引用计数安全释放。
    /// </summary>
    public sealed class YooAssetProvider : IUnityAssetProvider
    {
        private readonly string _packageName;
        private readonly Dictionary<UnityEngine.Object, Stack<HandleLease>> _loadedHandles =
            new Dictionary<UnityEngine.Object, Stack<HandleLease>>();
        private readonly Dictionary<GameObject, HandleLease> _instanceHandles =
            new Dictionary<GameObject, HandleLease>();
        private int _activeHandleCount;

        public YooAssetProvider(string packageName = "DefaultPackage")
        {
            if (string.IsNullOrWhiteSpace(packageName))
            {
                throw new ArgumentException("YooAsset 包名不能为空。", nameof(packageName));
            }

            _packageName = packageName.Trim();
        }

        public int ActiveHandleCount
        {
            get { return _activeHandleCount; }
        }

        public T? TryLoad<T>(string key) where T : UnityEngine.Object
        {
            string location = NormalizeLocation(key);
            ResourcePackage package = RequireValidPackage();
            if (!package.CheckLocationValid(location))
                return null;
            AssetHandle handle = package.LoadAssetSync<T>(location);
            if (handle.Status == EOperationStatus.Succeed && handle.AssetObject is T asset)
                return Retain(asset, handle);
            handle.Release();
            return null;
        }

        private T Retain<T>(T asset, AssetHandle handle) where T : UnityEngine.Object
        {
            var lease = new HandleLease(handle);
            if (!_loadedHandles.TryGetValue(asset, out var handles))
                _loadedHandles.Add(asset, handles = new Stack<HandleLease>());
            handles.Push(lease);
            _activeHandleCount++;
            return asset;
        }

        /// <inheritdoc />
        public async Task<T> LoadAsync<T>(string key, CancellationToken cancellationToken = default)
            where T : UnityEngine.Object
        {
            string location = NormalizeLocation(key);
            cancellationToken.ThrowIfCancellationRequested();

            ResourcePackage package = RequireValidPackage();
            AssetHandle handle = package.LoadAssetAsync<T>(location);
            await handle.Task;

            if (cancellationToken.IsCancellationRequested)
            {
                handle.Release();
                throw new OperationCanceledException(cancellationToken);
            }

            if (handle.Status != EOperationStatus.Succeed)
            {
                string error = handle.LastError;
                handle.Release();
                throw new FileNotFoundException(
                    "YooAsset 资源加载失败 '" + location + "'：" + error,
                    location);
            }

            T? asset = handle.AssetObject as T;
            if (asset == null)
            {
                handle.Release();
                throw new FileNotFoundException(
                    "YooAsset 资源为空或类型不匹配 '" + location + "'（期望 " + typeof(T).Name + "）。",
                    location);
            }

            return Retain(asset, handle);
        }

        /// <inheritdoc />
        public async Task<GameObject> InstantiateAsync(
            string key,
            Transform? parent = null,
            CancellationToken cancellationToken = default)
        {
            string location = NormalizeLocation(key);
            cancellationToken.ThrowIfCancellationRequested();

            ResourcePackage package = RequireValidPackage();
            AssetHandle handle = package.LoadAssetAsync<GameObject>(location);
            await handle.Task;

            if (cancellationToken.IsCancellationRequested)
            {
                handle.Release();
                throw new OperationCanceledException(cancellationToken);
            }

            if (handle.Status != EOperationStatus.Succeed)
            {
                string error = handle.LastError;
                handle.Release();
                throw new FileNotFoundException(
                    "YooAsset 预制体加载失败 '" + location + "'：" + error,
                    location);
            }

            InstantiateOperation op = parent != null
                ? handle.InstantiateAsync(parent)
                : handle.InstantiateAsync();
            await op.Task;

            if (cancellationToken.IsCancellationRequested)
            {
                if (op.Result != null)
                {
                    UnityEngine.Object.Destroy(op.Result);
                }

                handle.Release();
                throw new OperationCanceledException(cancellationToken);
            }

            if (op.Status != EOperationStatus.Succeed || op.Result == null)
            {
                string error = op.Error;
                handle.Release();
                throw new InvalidOperationException(
                    "YooAsset 预制体实例化失败 '" + location + "'：" + error);
            }

            _instanceHandles[op.Result] = new HandleLease(handle);
            _activeHandleCount++;
            return op.Result;
        }

        /// <inheritdoc />
        public void Release(UnityEngine.Object? asset)
        {
            if (ReferenceEquals(asset, null))
                return;
            if (asset is GameObject go && _instanceHandles.TryGetValue(go, out var instance))
            {
                _instanceHandles.Remove(go);
                if (go != null)
                    UnityEngine.Object.Destroy(go);
                ReleaseLease(instance);
            }
            else if (_loadedHandles.TryGetValue(asset!, out var handles))
            {
                var handle = handles.Pop();
                if (handles.Count == 0)
                    _loadedHandles.Remove(asset!);
                ReleaseLease(handle);
            }
        }

        private void ReleaseLease(HandleLease lease)
        {
            if (!lease.IsActive)
            {
                return;
            }

            _activeHandleCount--;
            lease.Release();
        }

        /// <summary>回收未被引用的 YooAsset 资源包内存。</summary>
        public async Task UnloadUnusedAssetsAsync()
        {
            ResourcePackage? package = YooAssets.TryGetPackage(_packageName);
            if (package != null && package.PackageValid)
            {
                await package.UnloadUnusedAssetsAsync().Task;
            }
        }

        private ResourcePackage RequireValidPackage()
        {
            ResourcePackage? package = YooAssets.TryGetPackage(_packageName);
            if (package == null || !package.PackageValid)
            {
                throw new InvalidOperationException("YooAsset 资源包 '" + _packageName + "' 尚未初始化或无效。");
            }

            return package;
        }

        private static string NormalizeLocation(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException("资源键不能为空。", nameof(key));
            }

            string normalized = key.Replace('\\', '/').Trim();
            if (normalized.StartsWith("/", StringComparison.Ordinal)
                || Path.IsPathRooted(normalized)
                || normalized.Contains("..", StringComparison.Ordinal))
            {
                throw new ArgumentException("资源键包含非法路径段：" + key + "。", nameof(key));
            }

            return normalized;
        }

        private sealed class HandleLease
        {
            private AssetHandle? _handle;

            public HandleLease(AssetHandle handle)
            {
                _handle = handle;
            }

            public bool IsActive
            {
                get { return _handle != null; }
            }

            public void Release()
            {
                AssetHandle? handle = _handle;
                if (handle == null)
                {
                    return;
                }

                _handle = null;
                handle.Release();
            }
        }
    }
}
