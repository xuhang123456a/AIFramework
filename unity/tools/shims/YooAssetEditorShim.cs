#nullable disable
// YooAsset.Editor 形状桩：只为离线形状级编译（check-adapter-compile.ps1）提供类型签名，
// 让 unity/Assets/**/Editor 下的构建脚本可以在没有真 Unity、没有真 YooAsset 包的机器上过编译。
//
// 纪律：
// 1. 只写签名，不写实现——桩里出现真实业务逻辑就是把"形状校验"变成"假运行"。
// 2. 只覆盖仓库实际用到的成员；真包新增 API 时这里不会自动跟上，
//    因此桩通过 ≠ 真 Unity 通过（Doc/08 已收录这条已知边界）。
// 3. 成员名/参数类型必须与 YooAsset 2.3.19 一致，否则纯逻辑闸门会给出假阳性。
using UnityEditor;
using UnityEngine;

namespace YooAsset.Editor
{
    /// <summary>收集规则资产（ScriptableObject）。</summary>
    public class AssetBundleCollectorSetting : ScriptableObject
    {
        public bool ShowPackageView = false;
        public bool ShowEditorAlias = false;
        public bool UniqueBundleName = false;
        public System.Collections.Generic.List<AssetBundleCollectorPackage> Packages =
            new System.Collections.Generic.List<AssetBundleCollectorPackage>();

        public void ClearAll()
        {
        }

        public void CheckAllPackageConfigError()
        {
        }
    }

    /// <summary>资源包配置。</summary>
    public class AssetBundleCollectorPackage
    {
        public string PackageName = string.Empty;
        public string PackageDesc = string.Empty;
        public bool EnableAddressable = false;
        public bool SupportExtensionless = true;
        public bool LocationToLower = false;
        public bool IncludeAssetGUID = false;
        public bool AutoCollectShaders = true;
        public string IgnoreRuleName = nameof(NormalIgnoreRule);
        public System.Collections.Generic.List<AssetBundleCollectorGroup> Groups =
            new System.Collections.Generic.List<AssetBundleCollectorGroup>();
    }

    /// <summary>收集组。</summary>
    public class AssetBundleCollectorGroup
    {
        public string GroupName = string.Empty;
        public string GroupDesc = string.Empty;
        public string AssetTags = string.Empty;
        public string ActiveRuleName = nameof(EnableGroup);
        public System.Collections.Generic.List<AssetBundleCollector> Collectors =
            new System.Collections.Generic.List<AssetBundleCollector>();
    }

    /// <summary>单条收集规则。</summary>
    public class AssetBundleCollector
    {
        public string CollectPath = string.Empty;
        public string CollectorGUID = string.Empty;
        public string AddressRuleName = nameof(AddressByFileName);
        public string PackRuleName = nameof(PackDirectory);
        public string FilterRuleName = nameof(CollectAll);
        public string AssetTags = string.Empty;
        public string UserData = string.Empty;
    }

    /// <summary>寻址规则：文件名。</summary>
    public class AddressByFileName
    {
    }

    /// <summary>寻址规则：禁用。</summary>
    public class AddressDisable
    {
    }

    /// <summary>打包规则：按目录。</summary>
    public class PackDirectory
    {
    }

    /// <summary>打包规则：每个资源单独一包。</summary>
    public class PackSeparately
    {
    }

    /// <summary>过滤规则：全部资源。</summary>
    public class CollectAll
    {
    }

    /// <summary>过滤规则：只收预制体。</summary>
    public class CollectPrefab
    {
    }

    /// <summary>激活规则：启用组。</summary>
    public class EnableGroup
    {
    }

    /// <summary>忽略规则：常规。</summary>
    public class NormalIgnoreRule
    {
    }

    /// <summary>构建流水线名。</summary>
    public enum EBuildPipeline
    {
        BuiltinBuildPipeline = 0,
        ScriptableBuildPipeline = 1,
        EditorSimulateBuildPipeline = 2,
        RawFileBuildPipeline = 3,
        SBPIgnoreRuleBuildPipeline = 4
    }

    /// <summary>构建产物类型。</summary>
    public enum EBuildBundleType
    {
        AssetBundle = 0,
        VirtualBundle = 1,
        RawBundle = 2
    }

    /// <summary>首包文件拷贝方式。</summary>
    public enum EBuildinFileCopyOption
    {
        None = 0,
        ClearAndCopyAll = 1,
        ClearAndCopyByTags = 2,
        OnlyCopyAll = 3,
        OnlyCopyByTags = 4
    }

    /// <summary>资源包内文件名风格。</summary>
    public enum EFileNameStyle
    {
        HashName = 0,
        BundleName_HashName = 1
    }

    /// <summary>压缩方式。</summary>
    public enum ECompressOption
    {
        Uncompressed = 0,
        LZ4 = 1,
        LZMA = 2
    }

    /// <summary>构建参数基类。</summary>
    public class BuildParameters
    {
        public string BuildOutputRoot;
        public string BuildinFileRoot;
        public string BuildPipeline;
        public int BuildBundleType;
        public BuildTarget BuildTarget;
        public string PackageName;
        public string PackageVersion;
        public string PackageNote;
        public bool ClearBuildCacheFiles = false;
        public bool UseAssetDependencyDB = false;
        public bool EnableSharePackRule = false;
        public bool SingleReferencedPackAlone = true;
        public bool VerifyBuildingResult = false;
        public EFileNameStyle FileNameStyle = EFileNameStyle.HashName;
        public EBuildinFileCopyOption BuildinFileCopyOption = EBuildinFileCopyOption.None;
        public string BuildinFileCopyParams;
        public ECompressOption CompressOption = ECompressOption.LZ4;
        public string BuiltinShadersBundleName;
    }

    /// <summary>可编程构建管线参数。</summary>
    public class ScriptableBuildParameters : BuildParameters
    {
    }

    /// <summary>构建结果。</summary>
    public class BuildResult
    {
        public bool Success;
        public string ErrorInfo;
        public string OutputPackageDirectory;
        public string OutputPackageVersion;
    }

    /// <summary>可编程构建管线。</summary>
    public class ScriptableBuildPipeline
    {
        public BuildResult Run(BuildParameters buildParameters, bool enableLog)
        {
            return null;
        }
    }

    /// <summary>构建辅助方法。</summary>
    public static class AssetBundleBuilderHelper
    {
        public static string GetDefaultBuildOutputRoot()
        {
            return string.Empty;
        }

        public static string GetStreamingAssetsRoot()
        {
            return string.Empty;
        }
    }
}
