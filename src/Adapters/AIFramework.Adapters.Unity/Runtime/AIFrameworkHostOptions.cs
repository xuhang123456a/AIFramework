#nullable enable
using AIFramework.Contracts.Ports;

namespace AIFramework.Adapters.Unity
{
    /// <summary>
    /// <see cref="AIFrameworkUnityHost"/> 的装配选项，收口全部可替换端口与运行时参数。
    /// </summary>
    public sealed class AIFrameworkHostOptions
    {
        /// <summary>子表加载端口；为 <c>null</c> 时默认走 StreamingAssets 演示目录或 YooAsset 桥接。</summary>
        public IBinaryTableLoader? TableLoader { get; set; }

        /// <summary>存档子目录；为 <c>null</c> 时直接使用 <c>persistentDataPath</c> 根。</summary>
        public string? StorageSubDirectory { get; set; } = AIFrameworkUnityHost.DefaultStorageSubDirectory;

        /// <summary>局外随机种子；固定值保证同一串随机可复现。</summary>
        public int RandomSeed { get; set; } = UnityRandomSource.DefaultSeed;

        /// <summary>空间查询命中缓冲容量（单次查询最多接收的碰撞体数量）。</summary>
        public int SpatialBufferCapacity { get; set; } = UnitySpatialQuery.DefaultBufferCapacity;

        /// <summary>空间查询层遮罩，默认全部层。</summary>
        public int SpatialLayerMask { get; set; } = UnitySpatialQuery.AllLayers;

        /// <summary>引擎侧常驻服务节点（音效/特效等）的父节点；由 <see cref="AIFrameworkApp"/> 传入其 <c>DontDestroyOnLoad</c> 根节点。</summary>
        public UnityEngine.Transform? ServiceRoot { get; set; }
    }
}
