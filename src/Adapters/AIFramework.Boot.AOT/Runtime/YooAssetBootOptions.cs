#nullable enable
using System;
using YooAsset;

namespace AIFramework.Boot.AOT
{
    /// <summary>启动资源运行模式。</summary>
    public enum BootPlayMode
    {
        Auto = 0,
        EditorSimulate = 1,
        Offline = 2,
        Host = 3,
        Web = 4
    }

    /// <summary>YooAsset 启动与热更下载配置。</summary>
    public sealed class YooAssetBootConfig
    {
        public BootPlayMode PlayMode { get; set; } = BootPlayMode.Auto;

        public string PackageName { get; set; } = HotUpdatePackage.DefaultPackageName;

        public string HostServerUrl { get; set; } = string.Empty;

        public string FallbackHostServerUrl { get; set; } = string.Empty;

        public int DownloadingMaxNum { get; set; } = 8;

        public int FailedTryAgain { get; set; } = 3;
    }

    /// <summary>
    /// 远端资源包版本命中了启动健康账本的隔离列表：在更新资源清单与创建下载器之前中止，
    /// 不下载任何字节，调用方应直接切回内置资源。
    /// </summary>
    public sealed class QuarantinedPatchException : InvalidOperationException
    {
        public QuarantinedPatchException(string packageVersion, string? message = null)
            : base(string.IsNullOrWhiteSpace(message)
                ? "远端版本 " + packageVersion + " 已被启动健康账本隔离，跳过更新与下载。"
                : message)
        {
            PackageVersion = packageVersion ?? string.Empty;
        }

        /// <summary>被隔离的远端资源包版本号。</summary>
        public string PackageVersion { get; }
    }

    /// <summary>YooAsset 初始化与更新完成后的结果：实际使用的资源包、解析出的版本号及是否来自远端。</summary>
    public sealed class YooAssetUpdateResult
    {
        public YooAssetUpdateResult(ResourcePackage package, string packageVersion, bool isRemote)
        {
            Package = package;
            PackageVersion = packageVersion;
            IsRemote = isRemote;
        }

        /// <summary>已初始化并可读取资源的 YooAsset 资源包。</summary>
        public ResourcePackage Package { get; }

        /// <summary><c>RequestPackageVersionAsync</c> 返回（或切回内置时回退）的包版本号。</summary>
        public string PackageVersion { get; }

        /// <summary>本次更新结果是否来自远端（<see cref="EPlayMode.HostPlayMode"/>）。</summary>
        public bool IsRemote { get; }
    }

    /// <summary>静态 CDN 主备地址映射。</summary>
    internal sealed class StaticRemoteServices : IRemoteServices
    {
        private readonly string _defaultHostServer;
        private readonly string _fallbackHostServer;

        public StaticRemoteServices(string defaultHostServer, string fallbackHostServer)
        {
            _defaultHostServer = defaultHostServer.TrimEnd('/');
            _fallbackHostServer = string.IsNullOrWhiteSpace(fallbackHostServer)
                ? _defaultHostServer
                : fallbackHostServer.TrimEnd('/');
        }

        public string GetRemoteMainURL(string fileName)
        {
            return _defaultHostServer + "/" + fileName.TrimStart('/');
        }

        public string GetRemoteFallbackURL(string fileName)
        {
            return _fallbackHostServer + "/" + fileName.TrimStart('/');
        }
    }
}
