#nullable enable
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace AIFramework.Adapters.Unity.Assets
{
    /// <summary>
    /// Unity 原生对象与预制体资源端口，由 YooAsset 统一提供。
    /// 纯逻辑层与字节配置表继续走 <c>IAssetLoader</c> / <c>IAsyncAssetLoader</c>。
    /// </summary>
    public interface IUnityAssetProvider
    {
        /// <summary>当前尚未释放的资源句柄数量。</summary>
        int ActiveHandleCount { get; }

        /// <summary>同步解析已下载的资源。缺失时返回空，成功后由调用方 Release。</summary>
        T? TryLoad<T>(string key) where T : UnityEngine.Object;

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
