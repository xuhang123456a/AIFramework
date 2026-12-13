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
    /// 决定 <see cref="AIFrameworkUnityHost"/> 与场景切换器的资源来源（YooAsset 优先，本地回退）。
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

        /// <summary>恢复到本地默认管线（<c>Resources</c> + <c>StreamingAssets</c> + <c>SceneManager</c>）。</summary>
        public static void ResetToLocalFallback()
        {
            PackageName = "DefaultPackage";
            UseYooAsset = false;
        }

        /// <summary>创建 Unity 原生对象与预制体提供器。</summary>
        public static IUnityAssetProvider CreateUnityAssetProvider()
        {
            if (UseYooAsset)
            {
                ResourcePackage? package = YooAssets.TryGetPackage(PackageName);
                if (package != null && package.PackageValid)
                {
                    return new YooAssetProvider(PackageName);
                }
            }

            return new UnityResourcesAssetProvider();
        }

        /// <summary>创建异步字节资源加载器。</summary>
        public static IAsyncAssetLoader CreateAsyncAssetLoader(IAsyncAssetLoader fallback)
        {
            if (fallback == null)
            {
                throw new ArgumentNullException(nameof(fallback));
            }

            if (UseYooAsset)
            {
                ResourcePackage? package = YooAssets.TryGetPackage(PackageName);
                if (package != null && package.PackageValid)
                {
                    return new FallbackAsyncAssetLoader(new YooAssetRawFileLoader(PackageName), fallback);
                }
            }

            return fallback;
        }

        /// <summary>创建二进制配置表加载器（YooAsset 原生文件优先，缺失回退随包 <c>StreamingAssets</c>）。</summary>
        public static IBinaryTableLoader CreateTableLoader(IBinaryTableLoader fallback)
        {
            if (fallback == null)
            {
                throw new ArgumentNullException(nameof(fallback));
            }

            if (UseYooAsset)
            {
                ResourcePackage? package = YooAssets.TryGetPackage(PackageName);
                if (package != null && package.PackageValid)
                {
                    return new FallbackBinaryTableLoader(new YooAssetRawFileLoader(PackageName), fallback);
                }
            }

            return fallback;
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
