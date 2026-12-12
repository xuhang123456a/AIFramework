#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace AIFramework.Adapters.Unity.Assets
{
    /// <summary>
    /// 基于 Unity 内置 <see cref="Resources"/> 管线的默认 <see cref="IUnityAssetProvider"/> 实现，
    /// 遵循失败快速原则（缺资源显式抛 <see cref="FileNotFoundException"/>），正式项目可替换为 Addressables / YooAsset。
    /// </summary>
    public sealed class UnityResourcesAssetProvider : IUnityAssetProvider
    {
        /// <inheritdoc />
        public Task<T> LoadAsync<T>(string key, CancellationToken cancellationToken = default)
            where T : UnityEngine.Object
        {
            string normalized = NormalizeKey(key);
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromCanceled<T>(cancellationToken);
            }

            ResourceRequest request = Resources.LoadAsync<T>(normalized);
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationTokenRegistration registration = default;

            void Resolve()
            {
                registration.Dispose();
                if (cancellationToken.IsCancellationRequested)
                {
                    tcs.TrySetCanceled(cancellationToken);
                    return;
                }

                T? typed = request.asset as T;
                if (typed == null)
                {
                    tcs.TrySetException(new FileNotFoundException(
                        "Unity Resources 资源不存在或类型不匹配：" + normalized + "（期望 " + typeof(T).Name + "）。",
                        normalized));
                    return;
                }

                tcs.TrySetResult(typed);
            }

            if (request.isDone)
            {
                Resolve();
                return tcs.Task;
            }

            if (cancellationToken.CanBeCanceled)
            {
                registration = cancellationToken.Register(static state =>
                {
                    var pending = (TaskCompletionSource<T>)state!;
                    pending.TrySetCanceled();
                }, tcs);
            }

            request.completed += _ => Resolve();
            return tcs.Task;
        }

        /// <inheritdoc />
        public async Task<GameObject> InstantiateAsync(
            string key,
            Transform? parent = null,
            CancellationToken cancellationToken = default)
        {
            GameObject prefab = await LoadAsync<GameObject>(key, cancellationToken).ConfigureAwait(true);
            return parent != null
                ? UnityEngine.Object.Instantiate(prefab, parent)
                : UnityEngine.Object.Instantiate(prefab);
        }

        /// <inheritdoc />
        public void Release(UnityEngine.Object? asset)
        {
            if (asset == null)
            {
                return;
            }

            if (asset is GameObject || asset is Component)
            {
                UnityEngine.Object.Destroy(asset);
                return;
            }

            Resources.UnloadAsset(asset);
        }

        private static string NormalizeKey(string key)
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
