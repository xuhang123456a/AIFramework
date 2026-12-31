#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;

namespace AIFramework.Adapters.Unity.Assets
{
    /// <summary>统一封装同步、异步与 YooAsset 场景加载及卸载入口。</summary>
    public interface IUnitySceneLoader
    {
        UnityAssetBackend Backend { get; }

        bool LoadSync(string sceneName);

        Task<bool> LoadAsync(
            string sceneName,
            Action<float>? onProgress = null,
            CancellationToken cancellationToken = default);

        Task<bool> UnloadAsync(string sceneName, CancellationToken cancellationToken = default);
    }
}
