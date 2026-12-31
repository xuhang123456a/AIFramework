#nullable enable
using AIFramework.Contracts.Ports;

namespace AIFramework.Adapters.Unity.Assets
{
    /// <summary>不可变资源运行上下文：统一提供后端、包名与各资源端口的创建入口。</summary>
    public interface IUnityAssetRuntimeContext
    {
        UnityAssetBackend Backend { get; }

        string PackageName { get; }

        IUnityAssetProvider CreateUnityAssetProvider();

        IAssetLoader CreateAssetLoader();

        IAsyncAssetLoader CreateAsyncAssetLoader();

        IUnitySceneLoader CreateSceneLoader();
    }
}
