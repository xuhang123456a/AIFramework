#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using YooAsset;

namespace AIFramework.Boot.AOT
{
    /// <summary>
    /// YooAsset 启动期初始化与热更补丁流水线（全 <c>async Task</c>，零协程）：
    /// Initialize → RequestPackageVersion → UpdatePackageManifest → Download。
    /// </summary>
    public static class YooAssetPatchPipeline
    {
        public static EPlayMode ResolvePlayMode(YooAssetBootConfig config)
        {
            switch (config.PlayMode)
            {
                case BootPlayMode.EditorSimulate:
                    return EPlayMode.EditorSimulateMode;
                case BootPlayMode.Offline:
                    return EPlayMode.OfflinePlayMode;
                case BootPlayMode.Host:
                    return EPlayMode.HostPlayMode;
                case BootPlayMode.Web:
                    return EPlayMode.WebPlayMode;
                default:
#if UNITY_EDITOR
                    return EPlayMode.EditorSimulateMode;
#elif UNITY_WEBGL
                    return EPlayMode.WebPlayMode;
#else
                    return string.IsNullOrWhiteSpace(config.HostServerUrl)
                        ? EPlayMode.OfflinePlayMode
                        : EPlayMode.HostPlayMode;
#endif
            }
        }

        public static async Task<ResourcePackage> InitializeAndUpdateAsync(
            YooAssetBootConfig config,
            Action<string>? onStage = null,
            Action<int, int, long, long>? onDownloadProgress = null,
            CancellationToken cancellationToken = default)
        {
            if (config == null)
            {
                throw new ArgumentNullException(nameof(config));
            }

            cancellationToken.ThrowIfCancellationRequested();

            string packageName = string.IsNullOrWhiteSpace(config.PackageName)
                ? HotUpdatePackage.DefaultPackageName
                : config.PackageName.Trim();

            if (!YooAssets.Initialized)
            {
                YooAssets.Initialize();
            }

            ResourcePackage? package = YooAssets.TryGetPackage(packageName);
            if (package == null)
            {
                package = YooAssets.CreatePackage(packageName);
            }

            YooAssets.SetDefaultPackage(package);

            EPlayMode mode = ResolvePlayMode(config);
            onStage?.Invoke("Initializing YooAsset (" + mode + ")");

            if (package.InitializeStatus != EOperationStatus.Succeed)
            {
                InitializeParameters initParameters = CreateInitializeParameters(mode, packageName, config);
                InitializationOperation initOp = package.InitializeAsync(initParameters);
                await initOp.Task;
                if (initOp.Status != EOperationStatus.Succeed)
                {
                    throw new InvalidOperationException("YooAsset 初始化失败：" + initOp.Error);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            onStage?.Invoke("Requesting package version");
            RequestPackageVersionOperation versionOp = package.RequestPackageVersionAsync();
            await versionOp.Task;
            if (versionOp.Status != EOperationStatus.Succeed)
            {
                throw new InvalidOperationException("请求资源包版本失败：" + versionOp.Error);
            }

            cancellationToken.ThrowIfCancellationRequested();
            onStage?.Invoke("Updating package manifest (" + versionOp.PackageVersion + ")");
            UpdatePackageManifestOperation manifestOp = package.UpdatePackageManifestAsync(versionOp.PackageVersion);
            await manifestOp.Task;
            if (manifestOp.Status != EOperationStatus.Succeed)
            {
                throw new InvalidOperationException("更新资源清单失败：" + manifestOp.Error);
            }

            cancellationToken.ThrowIfCancellationRequested();
            ResourceDownloaderOperation downloader = package.CreateResourceDownloader(
                config.DownloadingMaxNum > 0 ? config.DownloadingMaxNum : 8,
                config.FailedTryAgain >= 0 ? config.FailedTryAgain : 3);

            if (downloader.TotalDownloadCount > 0)
            {
                onStage?.Invoke("Downloading " + downloader.TotalDownloadCount + " files");
                if (onDownloadProgress != null)
                {
                    downloader.DownloadUpdateCallback = data =>
                    {
                        onDownloadProgress(
                            data.CurrentDownloadCount,
                            data.TotalDownloadCount,
                            data.CurrentDownloadBytes,
                            data.TotalDownloadBytes);
                    };
                }

                downloader.BeginDownload();
                await downloader.Task;
                if (downloader.Status != EOperationStatus.Succeed)
                {
                    throw new InvalidOperationException("资源下载失败：" + downloader.Error);
                }
            }

            return package;
        }

        internal static async Task<ResourcePackage> RestartAsync(
            string packageName, Action<string> onStage, CancellationToken cancellationToken, string? backupHost = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ResourcePackage? existing = YooAssets.TryGetPackage(packageName.Trim());
            if (existing != null)
            {
                var destroy = existing.DestroyAsync();
                await destroy.Task;
                if (destroy.Status != EOperationStatus.Succeed)
                {
                    throw new InvalidOperationException("无法释放远端资源包：" + destroy.Error);
                }
            }

            return await InitializeAndUpdateAsync(
                new YooAssetBootConfig
                {
                    PlayMode = backupHost == null ? BootPlayMode.Offline : BootPlayMode.Host,
                    PackageName = packageName,
                    HostServerUrl = backupHost ?? string.Empty
                },
                onStage, cancellationToken: cancellationToken);
        }

        private static InitializeParameters CreateInitializeParameters(
            EPlayMode mode,
            string packageName,
            YooAssetBootConfig config)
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
                    if (string.IsNullOrWhiteSpace(config.HostServerUrl))
                    {
                        throw new InvalidOperationException("HostPlayMode 需要配置 HostServerUrl。");
                    }

                    var remoteServices = new StaticRemoteServices(
                        config.HostServerUrl,
                        config.FallbackHostServerUrl);
                    return new HostPlayModeParameters
                    {
                        BuildinFileSystemParameters =
                            FileSystemParameters.CreateDefaultBuildinFileSystemParameters(),
                        CacheFileSystemParameters =
                            FileSystemParameters.CreateDefaultCacheFileSystemParameters(remoteServices)
                    };
                }

                case EPlayMode.WebPlayMode:
                {
                    FileSystemParameters? remoteFs = string.IsNullOrWhiteSpace(config.HostServerUrl)
                        ? null
                        : FileSystemParameters.CreateDefaultWebRemoteFileSystemParameters(
                            new StaticRemoteServices(config.HostServerUrl, config.FallbackHostServerUrl));
                    return new WebPlayModeParameters
                    {
                        WebServerFileSystemParameters =
                            FileSystemParameters.CreateDefaultWebServerFileSystemParameters(),
                        WebRemoteFileSystemParameters = remoteFs
                    };
                }

                default:
                    throw new NotSupportedException("不支持的 YooAsset 运行模式：" + mode);
            }
        }
    }
}
