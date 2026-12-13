#nullable enable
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
