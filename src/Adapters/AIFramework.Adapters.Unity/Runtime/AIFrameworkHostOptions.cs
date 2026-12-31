#nullable enable
using AIFramework.Adapters.Unity.Assets;
using AIFramework.Contracts.Ports;
using AIFramework.Contracts.Services;
using AIFramework.Core.Services;

namespace AIFramework.Adapters.Unity
{
    /// <summary>
    /// <see cref="AIFrameworkUnityHost"/> 的装配选项，收口全部可替换端口与运行时参数。
    /// </summary>
    public sealed class AIFrameworkHostOptions
    {
        /// <summary>子表加载端口；为 <c>null</c> 时默认走 YooAsset 当前版本的配置表。</summary>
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

        /// <summary>资源运行上下文；为 <c>null</c> 时使用编辑器预览上下文。</summary>
        public IUnityAssetRuntimeContext? AssetRuntimeContext { get; set; }

        /// <summary>可选的 IAP 服务；为 <c>null</c> 时不装配。</summary>
        public UnityIapService? Iap { get; set; }

        /// <summary>可选的广告服务；为 <c>null</c> 时不装配。</summary>
        public UnityAdService? Ads { get; set; }

        /// <summary>可选账号会话；为 <c>null</c> 时不装配。</summary>
        public AccountSessionManager? Account { get; set; }

        /// <summary>可选社交服务；为 <c>null</c> 时不装配。</summary>
        public UnitySocialService? Social { get; set; }

        /// <summary>可选好友服务；为 <c>null</c> 时不装配。</summary>
        public FriendService? Friends { get; set; }

        /// <summary>可选推送服务；为 <c>null</c> 时不装配。</summary>
        public UnityPushService? Push { get; set; }

        /// <summary>可选推送排期器；为 <c>null</c> 时不装配。</summary>
        public PushScheduler? PushScheduler { get; set; }

        /// <summary>可选错误上报器；为 <c>null</c> 时不装配。</summary>
        public ErrorReportAggregator? ErrorReporter { get; set; }

        /// <summary>可选排行榜服务；为 <c>null</c> 时不装配。</summary>
        public UnityLeaderboardService? Leaderboard { get; set; }

        /// <summary>可选云存档服务；为 <c>null</c> 时不装配。</summary>
        public UnityCloudSaveService? CloudSave { get; set; }

        /// <summary>可选关联上下文；为 <c>null</c> 时宿主创建默认确定性 <see cref="CorrelationContext"/>。</summary>
        public ICorrelationContext? Correlation { get; set; }

        /// <summary>可选结构化诊断日志；为 <c>null</c> 时宿主创建默认定长环形缓冲 <see cref="StructuredDiagnosticLogger"/>。</summary>
        public IDiagnosticLogger? Diagnostics { get; set; }

        /// <summary>可选最小通用 HTTP 传输端口；未配置时为 <c>null</c>，由项目或测试显式装配。</summary>
        public IHttpTransport? Http { get; set; }

    }
}
