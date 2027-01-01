#nullable enable
using System;
using System.Collections.Generic;
using AIFramework.Adapters.Unity.Assets;
using AIFramework.Adapters.Unity.Ui;
using AIFramework.Contracts.Cqe;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Meta;
using AIFramework.Contracts.Modules;
using AIFramework.Contracts.Ports;
using AIFramework.Contracts.Services;
using AIFramework.Core.Cqe;
using AIFramework.Core.Gameplay;
using AIFramework.Core.Meta;
using AIFramework.Core.Modules;
using AIFramework.Core.Save;
using AIFramework.Core.Services;
using AIFramework.Core.Ui;
using AIFramework.Features.Inventory;

namespace AIFramework.Adapters.Unity
{
    /// <summary>
    /// Unity 侧唯一装配入口（对应 Console 侧的 <c>ConsoleAppBootstrap</c>）：
    /// 负责装配总线、因果日志、引擎端口实现、会话宿主、基础服务与模块宿主，
    /// 由跨场景常驻容器 <see cref="AIFrameworkApp"/> 统一持有并在退出时释放。
    /// <para>
    /// <b>调用顺序</b>：构造（只建对象，不注册）→ <see cref="Initialize"/>（注册处理器与模块）→ 使用 → <see cref="Dispose"/>。
    /// 局外业务切片与模块注册见分部文件 <c>AIFrameworkUnityHost.Modules.cs</c>。
    /// </para>
    /// </summary>
    public sealed partial class AIFrameworkUnityHost : IDisposable
    {
        /// <summary>存档默认子目录名：不直接写 <c>persistentDataPath</c> 根，避免和工程其它文件混在一起。</summary>
        public const string DefaultStorageSubDirectory = "AIFramework";

        private const int CausalLogCapacity = 256;
        private const string TableRelativeDirectory = "AIFrameworkDemo";
        private const string AdapterTagName = "adapter.unity";
        private const string InitTagName = "adapter.unity.host.init";

        private readonly CqeBus _bus;
        private readonly RingCausalLog _causalLog;
        private readonly CausalTagRegistry _tagRegistry;
        private readonly int _sourceTagId;
        private readonly UnityTimeProvider _time;
        private readonly UnityRandomSource _random;
        private readonly UnityLogger _logger;
        private readonly ICorrelationContext _correlation;
        private readonly IDiagnosticLogger _diagnostics;
        private readonly UnityStoragePort _storage;
        private readonly IAssetLoader _assets;
        private readonly IAsyncAssetLoader _asyncAssets;
        private readonly UnitySpatialQuery _spatial;
        private readonly UnityVfxService _vfx;
        private readonly UnityIapService? _iap;
        private readonly UnityAudioService _audio;
        private readonly UnityAdService? _ads;
        private readonly UnityToastPresenter _toastPresenter;
        private readonly ErrorToastRouter _toastRouter;
        private readonly AccountSessionManager? _accountSession;
        private readonly UnitySocialService? _social;
        private readonly FriendService? _friends;
        private readonly UnityPushService? _push;
        private readonly PushScheduler? _pushScheduler;
        private readonly ErrorReportAggregator? _errorReporter;
        private readonly SaveMigrationService _saveMigration;
        private readonly IBinaryTableLoader _tableLoader;
        private readonly UnityKernelFactory _factory;
        private readonly GameplaySessionHost _sessions;
        private readonly FrameworkModuleHost _modules;
        private readonly FrameworkModuleContext _moduleContext;
        private readonly UIManager _ui;

        private readonly IUnityAssetRuntimeContext _assetRuntimeContext;
        private readonly IUnitySceneLoader _sceneLoader;
        private readonly AssetScope _assetsScope;
        private readonly IUnityAssetProvider _unityAssets;
        private readonly UnityLeaderboardService? _leaderboard;
        private readonly UnityCloudSaveService? _cloudSave;
        private readonly IHttpTransport? _http;
        private bool _initialized;
        private bool _disposed;

        /// <summary>使用结构化选项装配宿主（推荐入口）。</summary>
        /// <param name="options">宿主装配选项（非 <c>null</c>）。</param>
        public AIFrameworkUnityHost(AIFrameworkHostOptions options)
        {
            if (options == null)
            {
                throw new ArgumentNullException(nameof(options));
            }

            _tagRegistry = new CausalTagRegistry();
            _sourceTagId = _tagRegistry.Register(AdapterTagName);
            _causalLog = new RingCausalLog(CausalLogCapacity);
            _logger = new UnityLogger();
            _time = new UnityTimeProvider();
            _correlation = options.Correlation ?? new CorrelationContext();
            _diagnostics = options.Diagnostics ?? new StructuredDiagnosticLogger(_time, _correlation, _logger);
            _random = new UnityRandomSource(options.RandomSeed);
            _storage = new UnityStoragePort(options.StorageSubDirectory);
            _assetRuntimeContext = options.AssetRuntimeContext ?? UnityAssetRuntimeContext.ForEditorPreview();
            _assetsScope = new AssetScope();
            _sceneLoader = _assetRuntimeContext.CreateSceneLoader();
            _assets = _assetRuntimeContext.CreateAssetLoader();
            _asyncAssets = _assetRuntimeContext.CreateAsyncAssetLoader();
            _unityAssets = new ScopedUnityAssetProvider(
                _assetRuntimeContext.CreateUnityAssetProvider(),
                _assetsScope);
            _spatial = new UnitySpatialQuery(options.SpatialBufferCapacity, options.SpatialLayerMask);
            _vfx = new UnityVfxService(_logger, _unityAssets, options.ServiceRoot);
            _iap = options.Iap;
            _audio = new UnityAudioService(_assets, _logger, _unityAssets, options.ServiceRoot);
            _ads = options.Ads;
            _tableLoader = options.TableLoader ?? _assets as IBinaryTableLoader
                ?? new UnityStreamingAssetsTableLoader(_assets, TableRelativeDirectory);

            _factory = new UnityKernelFactory(_spatial, UnityKernelFactory.CreateDefaultPhases(), _tableLoader);
            _sessions = new GameplaySessionHost(_factory, diagnostics: _diagnostics);
            _bus = new CqeBus(_diagnostics);
            _modules = new FrameworkModuleHost();
            _moduleContext = new FrameworkModuleContext(
                _bus,
                _time,
                _random,
                _logger,
                _tableLoader,
                _storage,
                _assets,
                _asyncAssets,
                _factory);
            _ui = new UIManager(_unityAssets);
            _toastPresenter = new UnityToastPresenter(_logger);
            _toastRouter = new ErrorToastRouter(_bus, _toastPresenter);
            _accountSession = options.Account;
            _social = options.Social;
            _friends = options.Friends ?? (_social != null ? new FriendService(_social, _time) : null);
            _push = options.Push;
            _pushScheduler = options.PushScheduler ?? (_push != null ? new PushScheduler(_push, _time, maxScheduled: 8) : null);
            _errorReporter = options.ErrorReporter;
            _saveMigration = new SaveMigrationService(_storage, _time);
            _leaderboard = options.Leaderboard;
            _cloudSave = options.CloudSave;
            _http = options.Http;
            _inventory = new InventoryHandler(_diagnostics);
            _redDots = new RedDotTree();
            _popups = new PopupQueue();
            _signInView = new NullSignInView(_logger);
        }

        /// <summary>
        /// 便捷构造函数（兼容旧参数列表）：所有参数均可省略，等价于传入默认 <see cref="AIFrameworkHostOptions"/>。
        /// </summary>
        public AIFrameworkUnityHost(
            IBinaryTableLoader? tableLoader = null,
            string? storageSubDirectory = DefaultStorageSubDirectory,
            int randomSeed = UnityRandomSource.DefaultSeed,
            int spatialBufferCapacity = UnitySpatialQuery.DefaultBufferCapacity,
            int spatialLayerMask = UnitySpatialQuery.AllLayers,
            UnityEngine.Transform? serviceRoot = null)
            : this(new AIFrameworkHostOptions
            {
                TableLoader = tableLoader,
                StorageSubDirectory = storageSubDirectory,
                RandomSeed = randomSeed,
                SpatialBufferCapacity = spatialBufferCapacity,
                SpatialLayerMask = spatialLayerMask,
                ServiceRoot = serviceRoot
            })
        {
        }

        /// <summary>总线：场景脚本可以自己 <c>Send/Query/Publish</c>，也可注册自己的处理器。</summary>
        public CqeBus Bus { get { return _bus; } }

        /// <summary>会话宿主：<c>Begin / EndAndCollect / Release</c> 的唯一入口。</summary>
        public GameplaySessionHost Sessions { get { return _sessions; } }

        /// <summary>Unity 原生对象与预制体异步资源提供器。</summary>
        public IUnityAssetProvider UnityAssets { get { return _unityAssets; } }

        /// <summary>不可变资源运行上下文。</summary>
        public IUnityAssetRuntimeContext AssetRuntimeContext { get { return _assetRuntimeContext; } }

        /// <summary>与宿主资源上下文绑定的场景加载器。</summary>
        public IUnitySceneLoader SceneLoader { get { return _sceneLoader; } }

        /// <summary>宿主根级资源作用域；Dispose 时统一归还全部活跃句柄。</summary>
        public AssetScope AssetsScope { get { return _assetsScope; } }

        /// <summary>轻量 UI 窗口栈管理器。</summary>
        public UIManager Ui { get { return _ui; } }

        internal IBinaryTableLoader TableLoader => _tableLoader;

        /// <summary>特效服务端口：业务只发"播什么"，池/资源/回收由适配层决定。</summary>
        public UnityVfxService Vfx { get { return _vfx; } }

        /// <summary>IAP 端口。</summary>
        public UnityIapService? Iap { get { return _iap; } }

        /// <summary>音频服务（全局共享一个实例）。</summary>
        public UnityAudioService Audio { get { return _audio; } }

        /// <summary>广告端口；接真实 SDK 前 IsAvailable 恒为 false，调用方必须先判 IsAvailable。</summary>
        public UnityAdService? Ads { get { return _ads; } }

        /// <summary>空间查询端口：场景对象要靠它把 <c>Collider</c> 绑成战场句柄。</summary>
        public UnitySpatialQuery Spatial { get { return _spatial; } }

        /// <summary>内核工厂；战局通过创建时返回的会话访问。</summary>
        public UnityKernelFactory Factory { get { return _factory; } }

        /// <summary>时间源；编辑器里用它 <c>SetUtcOverride</c> 做跨天验证。</summary>
        public UnityTimeProvider Time { get { return _time; } }

        /// <summary>局外随机源。</summary>
        public IRandomSource Random { get { return _random; } }

        /// <summary>存档端口。</summary>
        public IStoragePort Storage { get { return _storage; } }

        /// <summary>资源端口。</summary>
        public IAssetLoader Assets { get { return _assets; } }

        /// <summary>异步资源端口。</summary>
        public IAsyncAssetLoader AsyncAssets { get { return _asyncAssets; } }

        /// <summary>开放式玩法卡带注册表。</summary>
        public IGameplayCartridgeRegistry Cartridges { get { return _factory; } }

        /// <summary>可插拔模块宿主。</summary>
        public FrameworkModuleHost Modules { get { return _modules; } }

        /// <summary>注册可插拔业务或玩法模块（在 <see cref="Initialize"/> 时安装）。</summary>
        public void RegisterModule(IFrameworkModule module)
        {
            _modules.Register(module);
        }

        /// <summary>日志端口。</summary>
        public ILogger Log { get { return _logger; } }

        /// <summary>全链路关联上下文（UI → 命令 → 事务 → 会话 → 外部请求）。</summary>
        public ICorrelationContext Correlation { get { return _correlation; } }

        /// <summary>统一结构化诊断日志（本地定长环形缓冲 + 隐私脱敏 + 按关联编号导出）。</summary>
        public IDiagnosticLogger Diagnostics { get { return _diagnostics; } }

        /// <summary>可选通用 HTTP 传输端口；未装配时为 <c>null</c>。</summary>
        public IHttpTransport? Http { get { return _http; } }

        /// <summary>因果日志（导出/断言用，不要进热路径）。</summary>
        public RingCausalLog CausalLog { get { return _causalLog; } }

        /// <summary>Tag 注册表：把数值 Tag 翻成可读名，只用于导出与断言。</summary>
        public CausalTagRegistry CausalTags { get { return _tagRegistry; } }

        /// <summary>游客档 → 账号档迁移服务。</summary>
        public SaveMigrationService SaveMigration { get { return _saveMigration; } }

        /// <summary>错误上报器。</summary>
        public ErrorReportAggregator? ErrorReporter { get { return _errorReporter; } }

        /// <summary>推送后端。</summary>
        public UnityPushService? Push { get { return _push; } }

        /// <summary>推送排期器。</summary>
        public PushScheduler? PushScheduler { get { return _pushScheduler; } }

        /// <summary>好友服务。</summary>
        public FriendService? Friends { get { return _friends; } }

        /// <summary>社交后端。</summary>
        public UnitySocialService? Social { get { return _social; } }

        /// <summary>账号会话。</summary>
        public AccountSessionManager? Account { get { return _accountSession; } }

        /// <summary>可选排行榜服务。</summary>
        public UnityLeaderboardService? Leaderboard { get { return _leaderboard; } }

        /// <summary>可选云存档服务。</summary>
        public UnityCloudSaveService? CloudSave { get { return _cloudSave; } }

        /// <summary>Toast 表现层。</summary>
        public UnityToastPresenter ToastPresenter { get { return _toastPresenter; } }

        /// <summary>错误码 → 本地化 → Toast 路由。</summary>
        public ErrorToastRouter ToastRouter { get { return _toastRouter; } }

        /// <summary>是否已完成装配。</summary>
        public bool IsInitialized { get { return _initialized; } }

        /// <summary>
        /// 把一局结果翻成 <see cref="GameFinishedEvent"/> 广播出去：任务/活动/成就类切片只依赖这个事实，
        /// 不需要知道打的是哪个内核、更不需要引用内核类型。
        /// </summary>
        public void PublishGameFinished(
            GameSessionId sessionId,
            GameplayCartridgeId cartridgeId,
            int levelId,
            bool isVictory)
        {
            var finished = new GameFinishedEvent(sessionId, cartridgeId, levelId, isVictory);
            _bus.Publish(in finished);
        }

        /// <summary>
        /// 注册背包处理器、大厅存档与全部内置/外挂模块。可重复调用。
        /// </summary>
        /// <exception cref="ObjectDisposedException">宿主已释放。</exception>
        public void Initialize()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(AIFrameworkUnityHost));
            }

            if (_initialized) return;
            if (_demoModulesInstalled)
            {
                WireInventory();
                TryWireSignIn();
            }

            _modules.InstallAll(_moduleContext);

            _causalLog.Record(_tagRegistry.Register(InitTagName), _sourceTagId, CausalOutcome.Success);
            _initialized = true;
        }

        /// <summary>
        /// 释放全部模块、UI、音频、特效与活跃会话；由 <see cref="AIFrameworkApp"/> 在应用退出时调用，可重复调用。
        /// 任一步骤异常不得阻断其余服务与根级 <see cref="AssetsScope"/> 的释放。
        /// </summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            List<Exception>? errors = null;
            SafeDisposeStep(() => _modules.UninstallAll(), ref errors);
            SafeDisposeStep(DisposeSignInPresenter, ref errors);
            SafeDisposeStep(() => _ui.Dispose(), ref errors);
            SafeDisposeStep(() => _audio.Dispose(), ref errors);
            SafeDisposeStep(() => _vfx.Dispose(), ref errors);
            SafeDisposeStep(() => _sessions.Dispose(), ref errors);
            SafeDisposeStep(() => _spatial.Clear(), ref errors);
            SafeDisposeStep(() => _assetsScope.Dispose(), ref errors);

            if (errors != null)
            {
                if (errors.Count == 1)
                {
                    throw errors[0];
                }

                throw new AggregateException("释放 AIFrameworkUnityHost 时出现多项异常。", errors);
            }
        }

        private static void SafeDisposeStep(Action action, ref List<Exception>? errors)
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                errors ??= new List<Exception>();
                errors.Add(exception);
            }
        }
    }
}
