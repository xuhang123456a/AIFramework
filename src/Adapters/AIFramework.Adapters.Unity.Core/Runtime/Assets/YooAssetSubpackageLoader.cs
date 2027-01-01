#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using YooAsset;

namespace AIFramework.Adapters.Unity.Assets
{
    /// <summary>独立按需子包的挂载选项（用于“大厅基础包 + 按玩法独立分包按需下载”模式）。</summary>
    public sealed class SubpackageLoadOptions
    {
        public string PackageName { get; set; } = string.Empty;

        /// <summary>主远端站点根 URL；为空时走本地内置（OfflinePlayMode）或编辑器模拟（EditorSimulateMode）。</summary>
        public string HostServerUrl { get; set; } = string.Empty;

        /// <summary>备用远端站点根 URL（可选）。</summary>
        public string FallbackHostServerUrl { get; set; } = string.Empty;

        /// <summary>显式运行模式；为 <c>null</c> 时按平台与 <see cref="HostServerUrl"/> 自动推导。</summary>
        public EPlayMode? PlayModeOverride { get; set; }

        /// <summary>母包 StreamingAssets 是否内置了该子包副本；纯按需远端下载分包设为 false（避免查找不存在的 BuildinCatalog）。</summary>
        public bool HasBuiltInCopy { get; set; } = false;

        /// <summary>远端模式失败时是否允许回退到内置离线副本（仅当 <see cref="HasBuiltInCopy"/> 为 true 时生效）。</summary>
        public bool FallbackToOfflineOnRemoteFailure { get; set; } = false;

        public int DownloadingMaxNum { get; set; } = 8;

        public int FailedTryAgain { get; set; } = 3;
    }

    /// <summary>
    /// 按需子包的预检结果：在真正发起字节下载前查询待下载文件数与字节数，
    /// 便于移动端在蜂窝网络下展示“需下载 XX MB，是否继续”确认弹窗。
    /// </summary>
    public readonly struct SubpackageUpdateInfo
    {
        public SubpackageUpdateInfo(
            string packageName,
            string activeVersion,
            string targetVersion,
            int downloadFileCount,
            long downloadBytes)
        {
            PackageName = packageName ?? string.Empty;
            ActiveVersion = activeVersion ?? string.Empty;
            TargetVersion = targetVersion ?? string.Empty;
            DownloadFileCount = downloadFileCount < 0 ? 0 : downloadFileCount;
            DownloadBytes = downloadBytes < 0 ? 0 : downloadBytes;
        }

        public string PackageName { get; }
        public string ActiveVersion { get; }
        public string TargetVersion { get; }
        public int DownloadFileCount { get; }
        public long DownloadBytes { get; }
        public bool NeedsDownload => DownloadFileCount > 0;
    }

    /// <summary>
    /// 基于 <see cref="OnDemandPackageGate{TResult}"/> 的 YooAsset 按需分包加载器：
    /// 多个 UI / 玩法入口并发请求同一子包时仅初始化与下载一次，独立取消互不干扰，就绪后提供
    /// <see cref="YooAssetProvider"/> 供玩法按需加载预制体/音频/配置。
    /// </summary>
    public sealed class YooAssetSubpackageLoader
    {
        private readonly OnDemandPackageGate<ResourcePackage> _gate = new OnDemandPackageGate<ResourcePackage>();

        public bool IsPackageReady(string packageName)
        {
            return _gate.IsReady(packageName);
        }

        /// <summary>
        /// 仅检查远端/本地清单与待下载字节数，不触发实际下载。
        /// 适合移动端在进入子玩法前向玩家提示下载体积并由玩家确认。
        /// </summary>
        public Task<SubpackageUpdateInfo> ProbeUpdateAsync(
            SubpackageLoadOptions options,
            CancellationToken cancellationToken = default)
        {
            string pkgName = ValidateOptions(options);
            return ProbeUpdateCoreAsync(pkgName, options, cancellationToken);
        }

        public Task<ResourcePackage> EnsurePackageReadyAsync(
            SubpackageLoadOptions options,
            Action<OnDemandProgress>? onProgress = null,
            CancellationToken cancellationToken = default)
        {
            string pkgName = ValidateOptions(options);
            return _gate.AcquireAsync(
                pkgName,
                (report, sharedCt) => LoadPackageCoreAsync(pkgName, options, report, sharedCt),
                onProgress,
                cancellationToken);
        }

        /// <summary>
        /// 强制重新检查子包版本并下载增量更新；可选在更新完成后自动清理旧版本未使用的缓存 bundle 与清单，
        /// 避免子玩法多次更新后移动端本地缓存持续膨胀。
        /// </summary>
        public Task<ResourcePackage> RefreshPackageAsync(
            SubpackageLoadOptions options,
            Action<OnDemandProgress>? onProgress = null,
            bool clearUnusedCache = true,
            CancellationToken cancellationToken = default)
        {
            string pkgName = ValidateOptions(options);
            return RefreshPackageCoreAsync(pkgName, options, onProgress, clearUnusedCache, cancellationToken);
        }

        public Task<IUnityAssetProvider> AcquireAssetProviderAsync(
            SubpackageLoadOptions options,
            Action<OnDemandProgress>? onProgress = null,
            CancellationToken cancellationToken = default)
        {
            ValidateOptions(options);
            return AcquireAssetProviderCoreAsync(options, onProgress, cancellationToken);
        }

        /// <summary>
        /// 强制刷新子包（并可选清理旧版本未用缓存）后返回 <see cref="IUnityAssetProvider"/>，
        /// 供不直接引用 <c>YooAsset</c> 程序集的业务表现层或测试层调用。
        /// </summary>
        public Task<IUnityAssetProvider> RefreshAssetProviderAsync(
            SubpackageLoadOptions options,
            Action<OnDemandProgress>? onProgress = null,
            bool clearUnusedCache = true,
            CancellationToken cancellationToken = default)
        {
            string pkgName = ValidateOptions(options);
            return RefreshAssetProviderCoreAsync(pkgName, options, onProgress, clearUnusedCache, cancellationToken);
        }

        /// <summary>
        /// 清理指定已初始化子包的过期未用 bundle 与旧清单缓存。
        /// 若子包尚未初始化则返回 <c>false</c>。
        /// </summary>
        public Task<bool> ClearUnusedCacheAsync(
            string packageName,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(packageName))
            {
                throw new ArgumentException("Subpackage name cannot be empty.", nameof(packageName));
            }

            return ClearUnusedCacheCoreAsync(packageName.Trim(), cancellationToken);
        }

        /// <summary>
        /// 尽力清理指定已初始化资源包（主包或子包）的过期未用缓存，绝不阻断业务启动流程。
        /// <b>约束</b>：主包（如 <c>DefaultPackage</c>）必须严格在 <c>commitHealthy</c> 成功后调用，
        /// 严禁在热更激活前清理缓存。
        /// </summary>
        public static async Task<bool> TryClearUnusedPackageCacheAsync(
            string packageName,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(packageName))
            {
                return false;
            }

            try
            {
                return await ClearUnusedCacheCoreAsync(packageName.Trim(), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning("[AIFramework/Assets] 清理过期缓存失败（不影响正常启动）："
                    + packageName + " -> " + ex.GetType().Name + ": " + ex.Message);
                return false;
            }
        }

        private static string ValidateOptions(SubpackageLoadOptions options)
        {
            if (options == null)
            {
                throw new ArgumentNullException(nameof(options));
            }

            if (string.IsNullOrWhiteSpace(options.PackageName))
            {
                throw new ArgumentException("Subpackage name cannot be empty.", nameof(options));
            }

            return options.PackageName.Trim();
        }

        private async Task<IUnityAssetProvider> AcquireAssetProviderCoreAsync(
            SubpackageLoadOptions options,
            Action<OnDemandProgress>? onProgress,
            CancellationToken cancellationToken)
        {
            ResourcePackage package = await EnsurePackageReadyAsync(options, onProgress, cancellationToken).ConfigureAwait(false);
            return new YooAssetProvider(package.PackageName);
        }

        private async Task<ResourcePackage> RefreshPackageCoreAsync(
            string pkgName,
            SubpackageLoadOptions options,
            Action<OnDemandProgress>? onProgress,
            bool clearUnusedCache,
            CancellationToken cancellationToken)
        {
            _gate.Invalidate(pkgName);
            ResourcePackage package = await EnsurePackageReadyAsync(options, onProgress, cancellationToken).ConfigureAwait(false);
            if (clearUnusedCache)
            {
                await ClearUnusedCacheCoreAsync(pkgName, cancellationToken).ConfigureAwait(false);
            }

            return package;
        }

        private async Task<IUnityAssetProvider> RefreshAssetProviderCoreAsync(
            string pkgName,
            SubpackageLoadOptions options,
            Action<OnDemandProgress>? onProgress,
            bool clearUnusedCache,
            CancellationToken cancellationToken)
        {
            ResourcePackage package = await RefreshPackageCoreAsync(
                pkgName, options, onProgress, clearUnusedCache, cancellationToken).ConfigureAwait(false);
            return new YooAssetProvider(package.PackageName);
        }

        private static async Task<SubpackageUpdateInfo> ProbeUpdateCoreAsync(
            string packageName,
            SubpackageLoadOptions options,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!YooAssets.Initialized)
            {
                YooAssets.Initialize();
            }

            EPlayMode mode = ResolveMode(options);
            ResourcePackage package = await EnsureInitializedAsync(packageName, mode, options, cancellationToken).ConfigureAwait(false);
            string activeVersion = package.PackageValid ? (package.GetPackageVersion() ?? string.Empty) : string.Empty;

            RequestPackageVersionOperation versionOp = package.RequestPackageVersionAsync();
            await versionOp.Task;
            cancellationToken.ThrowIfCancellationRequested();
            if (versionOp.Status != EOperationStatus.Succeed)
            {
                throw new InvalidOperationException(
                    "Failed to probe version for subpackage '" + packageName + "': " + versionOp.Error);
            }

            UpdatePackageManifestOperation manifestOp = package.UpdatePackageManifestAsync(versionOp.PackageVersion);
            await manifestOp.Task;
            cancellationToken.ThrowIfCancellationRequested();
            if (manifestOp.Status != EOperationStatus.Succeed)
            {
                throw new InvalidOperationException(
                    "Failed to probe manifest for subpackage '" + packageName + "': " + manifestOp.Error);
            }

            ResourceDownloaderOperation downloader = package.CreateResourceDownloader(
                options.DownloadingMaxNum > 0 ? options.DownloadingMaxNum : 8,
                options.FailedTryAgain >= 0 ? options.FailedTryAgain : 3);

            return new SubpackageUpdateInfo(
                packageName,
                activeVersion,
                versionOp.PackageVersion ?? string.Empty,
                downloader.TotalDownloadCount,
                downloader.TotalDownloadBytes);
        }

        private static async Task<bool> ClearUnusedCacheCoreAsync(
            string packageName,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!YooAssets.Initialized)
            {
                return false;
            }

            ResourcePackage? package = YooAssets.TryGetPackage(packageName);
            if (package == null || package.InitializeStatus != EOperationStatus.Succeed)
            {
                return false;
            }

            ClearCacheFilesOperation clearBundles = package.ClearCacheFilesAsync(EFileClearMode.ClearUnusedBundleFiles);
            await clearBundles.Task;
            cancellationToken.ThrowIfCancellationRequested();
            if (clearBundles.Status != EOperationStatus.Succeed)
            {
                throw new InvalidOperationException(
                    "Failed to clear unused bundle cache for subpackage '" + packageName + "': " + clearBundles.Error);
            }

            ClearCacheFilesOperation clearManifests = package.ClearCacheFilesAsync(EFileClearMode.ClearUnusedManifestFiles);
            await clearManifests.Task;
            cancellationToken.ThrowIfCancellationRequested();
            if (clearManifests.Status != EOperationStatus.Succeed)
            {
                throw new InvalidOperationException(
                    "Failed to clear unused manifest cache for subpackage '" + packageName + "': " + clearManifests.Error);
            }

            return true;
        }

        private static async Task<ResourcePackage> EnsureInitializedAsync(
            string packageName,
            EPlayMode mode,
            SubpackageLoadOptions options,
            CancellationToken cancellationToken)
        {
            ResourcePackage package = YooAssets.TryGetPackage(packageName) ?? YooAssets.CreatePackage(packageName);
            if (package.InitializeStatus != EOperationStatus.Succeed)
            {
                InitializeParameters initParams = CreateInitParameters(mode, packageName, options);
                InitializationOperation initOp = package.InitializeAsync(initParams);
                await initOp.Task;
                cancellationToken.ThrowIfCancellationRequested();
                if (initOp.Status != EOperationStatus.Succeed)
                {
                    throw new InvalidOperationException(
                        "Failed to initialize subpackage '" + packageName + "' (" + mode + "): " + initOp.Error);
                }
            }

            return package;
        }

        public async Task UnloadPackageAsync(string packageName)
        {
            if (string.IsNullOrWhiteSpace(packageName))
            {
                return;
            }

            string key = packageName.Trim();
            _gate.Invalidate(key);
            if (!YooAssets.Initialized)
            {
                return;
            }

            ResourcePackage? pkg = YooAssets.TryGetPackage(key);
            if (pkg != null)
            {
                DestroyOperation destroy = pkg.DestroyAsync();
                await destroy.Task;
            }
        }

        private static async Task<ResourcePackage> LoadPackageCoreAsync(
            string packageName,
            SubpackageLoadOptions options,
            Action<OnDemandProgress> report,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!YooAssets.Initialized)
            {
                YooAssets.Initialize();
            }

            EPlayMode mode = ResolveMode(options);
            try
            {
                return await InitializeAndDownloadAsync(packageName, mode, options, report, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception) when (mode == EPlayMode.HostPlayMode
                && options.HasBuiltInCopy
                && options.FallbackToOfflineOnRemoteFailure
                && !cancellationToken.IsCancellationRequested)
            {
                ResourcePackage? existing = YooAssets.TryGetPackage(packageName);
                if (existing != null)
                {
                    await existing.DestroyAsync().Task;
                }

                report(new OnDemandProgress(packageName, "Falling back to built-in subpackage", 0.25f));
                return await InitializeAndDownloadAsync(
                    packageName, EPlayMode.OfflinePlayMode, options, report, cancellationToken).ConfigureAwait(false);
            }
        }

        private static async Task<ResourcePackage> InitializeAndDownloadAsync(
            string packageName,
            EPlayMode mode,
            SubpackageLoadOptions options,
            Action<OnDemandProgress> report,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            report(new OnDemandProgress(packageName, "Initializing " + packageName, 0.1f));

            ResourcePackage package = await EnsureInitializedAsync(packageName, mode, options, cancellationToken).ConfigureAwait(false);

            report(new OnDemandProgress(packageName, "Requesting version for " + packageName, 0.25f));
            RequestPackageVersionOperation versionOp = package.RequestPackageVersionAsync();
            await versionOp.Task;
            cancellationToken.ThrowIfCancellationRequested();
            if (versionOp.Status != EOperationStatus.Succeed)
            {
                throw new InvalidOperationException(
                    "Failed to request version for subpackage '" + packageName + "': " + versionOp.Error);
            }

            report(new OnDemandProgress(packageName, "Updating manifest for " + packageName, 0.4f));
            UpdatePackageManifestOperation manifestOp = package.UpdatePackageManifestAsync(versionOp.PackageVersion);
            await manifestOp.Task;
            cancellationToken.ThrowIfCancellationRequested();
            if (manifestOp.Status != EOperationStatus.Succeed)
            {
                throw new InvalidOperationException(
                    "Failed to update manifest for subpackage '" + packageName + "': " + manifestOp.Error);
            }

            ResourceDownloaderOperation downloader = package.CreateResourceDownloader(
                options.DownloadingMaxNum > 0 ? options.DownloadingMaxNum : 8,
                options.FailedTryAgain >= 0 ? options.FailedTryAgain : 3);
            if (downloader.TotalDownloadCount > 0)
            {
                downloader.DownloadUpdateCallback = data =>
                {
                    float ratio = data.TotalDownloadBytes > 0
                        ? (float)((double)data.CurrentDownloadBytes / data.TotalDownloadBytes)
                        : (data.TotalDownloadCount > 0 ? (float)data.CurrentDownloadCount / data.TotalDownloadCount : 0f);
                    report(new OnDemandProgress(
                        packageName,
                        "Downloading " + packageName,
                        0.4f + 0.55f * ratio,
                        data.CurrentDownloadCount,
                        data.TotalDownloadCount,
                        data.CurrentDownloadBytes,
                        data.TotalDownloadBytes));
                };

                using CancellationTokenRegistration cancelReg = cancellationToken.Register(() => downloader.CancelDownload());
                downloader.BeginDownload();
                await downloader.Task;
                cancellationToken.ThrowIfCancellationRequested();
                if (downloader.Status != EOperationStatus.Succeed)
                {
                    throw new InvalidOperationException(
                        "Failed to download subpackage '" + packageName + "': " + downloader.Error);
                }
            }

            report(new OnDemandProgress(packageName, "Ready", 1f));
            return package;
        }

        private static EPlayMode ResolveMode(SubpackageLoadOptions options)
        {
            if (options.PlayModeOverride.HasValue)
            {
                return options.PlayModeOverride.Value;
            }

#if UNITY_EDITOR
            return EPlayMode.EditorSimulateMode;
#elif UNITY_WEBGL
            return EPlayMode.WebPlayMode;
#else
            return string.IsNullOrWhiteSpace(options.HostServerUrl)
                ? EPlayMode.OfflinePlayMode
                : EPlayMode.HostPlayMode;
#endif
        }

        private static InitializeParameters CreateInitParameters(
            EPlayMode mode,
            string packageName,
            SubpackageLoadOptions options)
        {
            switch (mode)
            {
                case EPlayMode.EditorSimulateMode:
                {
                    PackageInvokeBuildResult result = EditorSimulateModeHelper.SimulateBuild(packageName);
                    return new EditorSimulateModeParameters
                    {
                        EditorFileSystemParameters =
                            FileSystemParameters.CreateDefaultEditorFileSystemParameters(result.PackageRootDirectory)
                    };
                }

                case EPlayMode.OfflinePlayMode:
                    return new OfflinePlayModeParameters
                    {
                        BuildinFileSystemParameters =
                            FileSystemParameters.CreateDefaultBuildinFileSystemParameters()
                    };

                case EPlayMode.HostPlayMode:
                {
                    if (string.IsNullOrWhiteSpace(options.HostServerUrl))
                    {
                        throw new InvalidOperationException("HostPlayMode requires HostServerUrl for subpackage '" + packageName + "'.");
                    }

                    var remote = new SubpackageRemoteServices(options.HostServerUrl, options.FallbackHostServerUrl);
                    return new HostPlayModeParameters
                    {
                        BuildinFileSystemParameters = options.HasBuiltInCopy
                            ? FileSystemParameters.CreateDefaultBuildinFileSystemParameters()
                            : null,
                        CacheFileSystemParameters =
                            FileSystemParameters.CreateDefaultCacheFileSystemParameters(remote)
                    };
                }

                case EPlayMode.WebPlayMode:
                {
                    FileSystemParameters? remoteFs = string.IsNullOrWhiteSpace(options.HostServerUrl)
                        ? null
                        : FileSystemParameters.CreateDefaultWebRemoteFileSystemParameters(
                            new SubpackageRemoteServices(options.HostServerUrl, options.FallbackHostServerUrl));
                    return new WebPlayModeParameters
                    {
                        WebServerFileSystemParameters =
                            FileSystemParameters.CreateDefaultWebServerFileSystemParameters(),
                        WebRemoteFileSystemParameters = remoteFs
                    };
                }

                default:
                    throw new NotSupportedException("Unsupported YooAsset EPlayMode: " + mode);
            }
        }

        private sealed class SubpackageRemoteServices : IRemoteServices
        {
            private readonly string _main;
            private readonly string _fallback;

            public SubpackageRemoteServices(string main, string fallback)
            {
                _main = main.TrimEnd('/');
                _fallback = string.IsNullOrWhiteSpace(fallback) ? _main : fallback.TrimEnd('/');
            }

            public string GetRemoteMainURL(string fileName) => _main + "/" + fileName.TrimStart('/');
            public string GetRemoteFallbackURL(string fileName) => _fallback + "/" + fileName.TrimStart('/');
        }
    }
}
