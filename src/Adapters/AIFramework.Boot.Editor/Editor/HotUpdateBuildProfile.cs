#nullable enable
using System;
using System.Collections.Generic;
using AIFramework.Boot.AOT;
using YooAsset.Editor;

namespace AIFramework.Boot.Editor
{
    /// <summary>独立按需子包的构建规格（例如单个玩法独立分包）。</summary>
    public sealed class SubpackageBuildSpec
    {
        public SubpackageBuildSpec(
            string packageName,
            bool copyToStreamingAssets = false,
            EBuildinFileCopyOption? copyOptionOverride = null,
            string copyParams = "")
        {
            if (string.IsNullOrWhiteSpace(packageName))
            {
                throw new ArgumentException("Subpackage name cannot be empty.", nameof(packageName));
            }

            PackageName = packageName.Trim();
            CopyToStreamingAssets = copyToStreamingAssets;
            CopyOptionOverride = copyOptionOverride;
            CopyParams = copyParams ?? string.Empty;
        }

        public string PackageName { get; }

        /// <summary>是否随母包拷入 StreamingAssets/yoo/&lt;PackageName&gt;；纯按需下载分包设为 false。</summary>
        public bool CopyToStreamingAssets { get; }

        public EBuildinFileCopyOption? CopyOptionOverride { get; }

        public string CopyParams { get; }
    }

    /// <summary>
    /// 外部产品向 <see cref="HotUpdateBuildEngine"/> 提供的构建配置：
    /// 收口热更程序集拓扑、主资源包名、纯 AOT 启动场景路径、母包档案目录与补丁目录。
    /// </summary>
    public sealed class HotUpdateBuildProfile
    {
        public string[] HotUpdateAssemblies { get; set; } = HotUpdatePackage.HotUpdateAssemblies;

        public string MainPackageName { get; set; } = HotUpdatePackage.DefaultPackageName;

        public string BootScenePath { get; set; } = "Assets/Boot/BootScene.unity";

        public string HotUpdateBytesAssetFolder { get; set; } = "Assets/HotUpdateBytes";

        public string CollectorSettingPath { get; set; } = "Assets/Editor/AssetBundleCollectorSetting.asset";

        public string BuildDirectoryName { get; set; } = "Build";

        public bool AllowCleartextHttp { get; set; }
    }

    /// <summary>母包构建档案（JSON 持久化，用于后续补丁构建绑定 motherId 与 aotDigest）。</summary>
    [Serializable]
    public sealed class MotherBuildProfile
    {
        public string target = string.Empty;
        public string motherId = string.Empty;
        public string aotDigest = string.Empty;
        public string version = string.Empty;
    }

    /// <summary>母包构建完成摘要。</summary>
    public sealed class MotherPlayerBuildResult
    {
        public MotherPlayerBuildResult(
            HotUpdateBundleManifest manifest,
            string playerOutputPath,
            string motherProfilePath,
            ulong totalSizeBytes)
        {
            Manifest = manifest;
            PlayerOutputPath = playerOutputPath;
            MotherProfilePath = motherProfilePath;
            TotalSizeBytes = totalSizeBytes;
        }

        public HotUpdateBundleManifest Manifest { get; }
        public string PlayerOutputPath { get; }
        public string MotherProfilePath { get; }
        public ulong TotalSizeBytes { get; }
    }
}
