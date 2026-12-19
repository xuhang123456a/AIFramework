#nullable enable
using System;
using System.Threading.Tasks;
using AIFramework.Contracts.Ports;
using UnityEngine.SceneManagement;
using YooAsset;

// UnityEngine.SceneManagement 与 YooAsset 都定义了 SceneHandle：
// 真 Unity 编译时 CS0104 二义性（形状桩只有单侧定义，离线闸门查不出来）。
// 本文件里既要用 SceneManager 的 LoadSceneMode，又要用 YooAsset 的场景句柄，
// 所以给 YooAsset 那个起别名，而不是把某个 using 删掉。
using YooSceneHandle = YooAsset.SceneHandle;

namespace AIFramework.Adapters.Unity.Assets
{
    /// <summary>
    /// 热更层全局资源运行时桥接：由 <see cref="HotUpdateEntry"/> 在启动时配置是否启用 YooAsset，
    /// 决定 <see cref="AIFrameworkUnityHost"/> 与场景切换器的资源来源。
    /// </summary>
    public static class UnityAssetRuntime
    {
        public static bool UseYooAsset { get; private set; }

        public static string PackageName { get; private set; } = "DefaultPackage";

        /// <summary>启用 YooAsset 资源管线。</summary>
        public static void ConfigureYooAsset(string packageName)
        {
            PackageName = string.IsNullOrWhiteSpace(packageName) ? "DefaultPackage" : packageName.Trim();
            UseYooAsset = true;
        }

        /// <summary>仅允许未走启动场景的编辑器预览使用本地源。</summary>
        public static void ResetToLocalFallback()
        {
            PackageName = "DefaultPackage";
            UseYooAsset = false;
        }

        /// <summary>创建 Unity 原生对象与预制体提供器。</summary>
        public static IUnityAssetProvider CreateUnityAssetProvider()
        {
#if UNITY_EDITOR
            if (!UseYooAsset)
                return new EditorPreviewAssetProvider();
#endif
            if (!UseYooAsset || YooAssets.TryGetPackage(PackageName)?.PackageValid != true)
                throw new InvalidOperationException("业务资源包未就绪 " + PackageName);
            return new YooAssetProvider(PackageName);
        }

        internal static IAssetLoader CreateAssetLoader()
        {
#if UNITY_EDITOR
            if (!UseYooAsset)
                return new UnityAssetLoader();
#endif
            return new YooAssetRawFileLoader(PackageName);
        }

        internal static bool LoadSceneSync(string sceneName)
        {
            ResourcePackage? package = YooAssets.TryGetPackage(PackageName);
            return package != null && package.PackageValid && package.CheckLocationValid(sceneName)
                && package.LoadSceneSync(sceneName, LoadSceneMode.Single).Status == EOperationStatus.Succeed;
        }

        /// <summary>尝试通过 YooAsset 异步加载热更场景；包未就绪或场景未打进 YooAsset 返回 <c>false</c>。</summary>
        public static async Task<bool> TryLoadSceneViaYooAssetAsync(string sceneName, LoadSceneMode mode = LoadSceneMode.Single)
        {
            if (!UseYooAsset || string.IsNullOrWhiteSpace(sceneName))
            {
                return false;
            }

            ResourcePackage? package = YooAssets.TryGetPackage(PackageName);
            if (package == null || !package.PackageValid || !package.CheckLocationValid(sceneName))
            {
                return false;
            }

            YooSceneHandle handle = package.LoadSceneAsync(sceneName, mode);
            await handle.Task;
            return handle.Status == EOperationStatus.Succeed;
        }
    }
}
