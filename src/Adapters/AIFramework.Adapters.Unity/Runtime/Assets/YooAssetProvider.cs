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
        private readonly Dictionary<UnityEngine.Object, AssetHandle> _loadedHandles =
            new Dictionary<UnityEngine.Object, AssetHandle>();
        private readonly Dictionary<GameObject, AssetHandle> _instanceHandles =
            new Dictionary<GameObject, AssetHandle>();

        public YooAssetProvider(string packageName = "DefaultPackage")
        {
            if (string.IsNullOrWhiteSpace(packageName))
            {
                throw new ArgumentException("YooAsset 包名不能为空。", nameof(packageName));
            }

            _packageName = packageName.Trim();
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

            if (_loadedHandles.ContainsKey(asset))
            {
                // 保持与 IUnityAssetProvider 单次 Release 对齐：重复加载同一对象只保留最近句柄或立即归还多余引用。
                handle.Release();
            }
            else
            {
                _loadedHandles.Add(asset, handle);
            }

            return asset;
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

            _instanceHandles[op.Result] = handle;
            return op.Result;
        }

        /// <inheritdoc />
        public void Release(UnityEngine.Object? asset)
        {
            if (asset == null)
            {
                return;
            }

            if (asset is GameObject go)
            {
                if (_instanceHandles.TryGetValue(go, out AssetHandle instanceHandle))
                {
                    _instanceHandles.Remove(go);
                    UnityEngine.Object.Destroy(go);
                    instanceHandle.Release();
                    return;
                }

                if (_loadedHandles.TryGetValue(go, out AssetHandle prefabHandle))
                {
                    _loadedHandles.Remove(go);
                    prefabHandle.Release();
                    return;
                }

                UnityEngine.Object.Destroy(go);
                return;
            }

            if (asset is Component)
            {
                UnityEngine.Object.Destroy(asset);
                return;
            }

            if (_loadedHandles.TryGetValue(asset, out AssetHandle handle))
            {
                _loadedHandles.Remove(asset);
                handle.Release();
            }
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
    }
}
