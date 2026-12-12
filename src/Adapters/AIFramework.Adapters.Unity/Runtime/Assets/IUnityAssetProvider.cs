#nullable enable
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace AIFramework.Adapters.Unity.Assets
{
    /// <summary>
    /// Unity 原生对象与预制体异步资源端口：供表现层按需接入 <c>Resources</c>、Addressables 或 YooAsset。
    /// 纯逻辑层与字节配置表继续走 <c>IAssetLoader</c> / <c>IAsyncAssetLoader</c>。
    /// </summary>
    public interface IUnityAssetProvider
    {
        /// <summary>异步加载强类型 Unity 资源；资源缺失必须显式失败，禁止返回 <c>null</c> 掩盖打包问题。</summary>
        Task<T> LoadAsync<T>(string key, CancellationToken cancellationToken = default)
            where T : UnityEngine.Object;

        /// <summary>异步加载预制体并实例化为场景 <see cref="GameObject"/>。</summary>
        Task<GameObject> InstantiateAsync(
            string key,
            Transform? parent = null,
            CancellationToken cancellationToken = default);

        /// <summary>释放通过本端口加载或实例化的 Unity 对象。</summary>
        void Release(UnityEngine.Object? asset);
    }
}
