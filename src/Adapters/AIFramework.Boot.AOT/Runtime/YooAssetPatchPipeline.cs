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

        /// <summary>
        /// Initialize → RequestPackageVersion →（隔离检查）→ UpdatePackageManifest → Download。
        /// <paramref name="isVersionAllowed"/> 仅在 <see cref="EPlayMode.HostPlayMode"/> 下、版本解析成功后、
        /// 更新清单与下载之前调用一次；返回 false 时抛 <see cref="QuarantinedPatchException"/>，不下载任何字节。
        /// </summary>
        public static async Task<YooAssetUpdateResult> InitializeAndUpdateAsync(
            YooAssetBootConfig config,
            Action<string>? onStage = null,
            Action<int, int, long, long>? onDownloadProgress = null,
            Func<string, bool>? isVersionAllowed = null,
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

            string? packageVersion = versionOp.PackageVersion;
            if (mode == EPlayMode.HostPlayMode && isVersionAllowed != null && !isVersionAllowed(packageVersion))
            {
                // 必须发生在 UpdatePackageManifestAsync 与 CreateResourceDownloader 之前：
                // 被隔离的版本连清单都不得更新，更不得下载任何字节。
                throw new QuarantinedPatchException(packageVersion);
            }

            cancellationToken.ThrowIfCancellationRequested();
            onStage?.Invoke("Updating package manifest (" + versionOp.PackageVersion + ")");
            UpdatePackageManifestOperation manifestOp = package.UpdatePackageManifestAsync(packageVersion);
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

            return new YooAssetUpdateResult(package, packageVersion, mode == EPlayMode.HostPlayMode);
        }

        /// <summary>
        /// 销毁现有资源包并按指定站点（<paramref name="backupHost"/> 为 null 时切回内置离线包）重新初始化与更新。
        /// 与 <see cref="InitializeAndUpdateAsync"/> 一样支持版本隔离检查。
        /// </summary>
        internal static async Task<YooAssetUpdateResult> RestartAsync(
            string packageName,
            Action<string>? onStage,
            CancellationToken cancellationToken,
            string? backupHost = null,
            Func<string, bool>? isVersionAllowed = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string normalizedPackageName = packageName.Trim();
            ResourcePackage? existing = YooAssets.TryGetPackage(normalizedPackageName);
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
                    PackageName = normalizedPackageName,
                    HostServerUrl = backupHost ?? string.Empty
                },
                onStage, isVersionAllowed: isVersionAllowed, cancellationToken: cancellationToken);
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
