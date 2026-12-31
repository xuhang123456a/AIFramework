#nullable enable
using System;
using AIFramework.Adapters.Unity.Assets;
using AIFramework.Adapters.Unity.Ui;
using AIFramework.Contracts.Cqe;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Meta;
using AIFramework.Contracts.Modules;
using AIFramework.Contracts.Ports;
using AIFramework.Core.Cqe;
using AIFramework.Core.Gameplay;
using AIFramework.Core.Meta;
using AIFramework.Core.Modules;
using AIFramework.Core.Save;
using AIFramework.Core.Services;
using AIFramework.Core.Ui;
using AIFramework.Features.Arena;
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
        private readonly UnityStoragePort _storage;
        private readonly IAssetLoader _assets;
        private readonly IAsyncAssetLoader _asyncAssets;
        private readonly UnitySpatialQuery _spatial;
        private readonly UnityVfxService _vfx;
        private readonly UnityIapService _iap;
        private readonly UnityAudioService _audio;
        private readonly UnityAdService _ads;
        private readonly UnityToastPresenter _toastPresenter;
        private readonly ErrorToastRouter _toastRouter;
        private readonly AccountSessionManager _accountSession;
        private readonly UnitySocialService _social;
        private readonly FriendService _friends;
        private readonly UnityPushService _push;
        private readonly PushScheduler _pushScheduler;
        private readonly ErrorReportAggregator _errorReporter;
        private readonly SaveMigrationService _saveMigration;
        private readonly IBinaryTableLoader _tableLoader;
        private readonly UnityKernelFactory _factory;
        private readonly GameplaySessionHost _sessions;
        private readonly FrameworkModuleHost _modules;
        private readonly FrameworkModuleContext _moduleContext;
        private readonly UIManager _ui;

        private readonly IUnityAssetProvider _unityAssets;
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
            _random = new UnityRandomSource(options.RandomSeed);
            _storage = new UnityStoragePort(options.StorageSubDirectory);
            _assets = UnityAssetRuntime.CreateAssetLoader();
            _asyncAssets = (IAsyncAssetLoader)_assets;
            _unityAssets = UnityAssetRuntime.CreateUnityAssetProvider();
            _spatial = new UnitySpatialQuery(options.SpatialBufferCapacity, options.SpatialLayerMask);
            _vfx = new UnityVfxService(_logger, transform: options.ServiceRoot, assetProvider: _unityAssets);
            _iap = new UnityIapService(storage: _storage, storeId: "purchases");
            _audio = new UnityAudioService(_assets, _logger, transform: options.ServiceRoot, assetProvider: _unityAssets);
            _ads = new UnityAdService(_time, available: false);
            _tableLoader = options.TableLoader ?? _assets as IBinaryTableLoader
                ?? new UnityStreamingAssetsTableLoader(_assets, TableRelativeDirectory);

            _factory = new UnityKernelFactory(_spatial, UnityKernelFactory.CreateDefaultPhases(), _tableLoader);
            _sessions = new GameplaySessionHost(_factory);
            _bus = new CqeBus();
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
            RegisterBuiltInFeatureModules();
            _toastPresenter = new UnityToastPresenter(_logger);
            _toastRouter = new ErrorToastRouter(_bus, _toastPresenter);
            _accountSession = new AccountSessionManager(new UnityAccountService(_storage, _time, available: true), _time);
            _social = new UnitySocialService(new UnityStoragePort("social"), _time, available: true);
            _friends = new FriendService(_social, _time);
            _push = new UnityPushService(new UnityStoragePort("push"), _time, available: true);
            _pushScheduler = new PushScheduler(_push, _time, maxScheduled: 8);
            _errorReporter = new ErrorReportAggregator(_time, bus: null, uploader: new UnityErrorUploader(_logger));
            _saveMigration = new SaveMigrationService(_storage, _time);
            _inventory = new InventoryHandler();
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

        /// <summary>轻量 UI 窗口栈管理器。</summary>
        public UIManager Ui { get { return _ui; } }

        internal IBinaryTableLoader TableLoader => _tableLoader;

        /// <summary>特效服务端口：业务只发"播什么"，池/资源/回收由适配层决定。</summary>
        public UnityVfxService Vfx { get { return _vfx; } }

        /// <summary>IAP 端口。</summary>
        public UnityIapService Iap { get { return _iap; } }

        /// <summary>音频服务（全局共享一个实例）。</summary>
        public UnityAudioService Audio { get { return _audio; } }

        /// <summary>广告端口；接真实 SDK 前 IsAvailable 恒为 false，调用方必须先判 IsAvailable。</summary>
        public UnityAdService Ads { get { return _ads; } }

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

        /// <summary>因果日志（导出/断言用，不要进热路径）。</summary>
        public RingCausalLog CausalLog { get { return _causalLog; } }

        /// <summary>Tag 注册表：把数值 Tag 翻成可读名，只用于导出与断言。</summary>
        public CausalTagRegistry CausalTags { get { return _tagRegistry; } }

        /// <summary>游客档 → 账号档迁移服务。</summary>
        public SaveMigrationService SaveMigration { get { return _saveMigration; } }

        /// <summary>错误上报器。</summary>
        public ErrorReportAggregator ErrorReporter { get { return _errorReporter; } }

        /// <summary>推送后端。</summary>
        public UnityPushService Push { get { return _push; } }

        /// <summary>推送排期器。</summary>
        public PushScheduler PushScheduler { get { return _pushScheduler; } }

        /// <summary>好友服务。</summary>
        public FriendService Friends { get { return _friends; } }

        /// <summary>社交后端。</summary>
        public UnitySocialService Social { get { return _social; } }

        /// <summary>账号会话。</summary>
        public AccountSessionManager Account { get { return _accountSession; } }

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

        internal void SettleRealtime(
            GameSessionId sessionId,
            int levelId,
            bool victory,
            ArenaReplayScript? script = null,
            OperationId operationId = default)
        {
            LootItem[] rewards = ArenaRules.Rewards(victory, script);
            if (rewards.Length == 0 && !operationId.IsDefined)
            {
                PublishGameFinished(sessionId, GameplayCartridgeId.Realtime, levelId, victory);
                return;
            }

            _inventory.Execute(operationId, () =>
            {
                foreach (var reward in rewards)
                    _bus.Send(new GrantItemCommand(reward.ItemId, reward.Count, MetaReasonTags.GameLoot));
            }, () => PublishGameFinished(sessionId, GameplayCartridgeId.Realtime, levelId, victory));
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
            WireInventory();
            TryWireSignIn();
            _modules.InstallAll(_moduleContext);

            _causalLog.Record(_tagRegistry.Register(InitTagName), _sourceTagId, CausalOutcome.Success);
            _initialized = true;
        }

        /// <summary>
        /// 释放全部模块、UI、音频、特效与活跃会话；由 <see cref="AIFrameworkApp"/> 在应用退出时调用，可重复调用。
        /// </summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            _modules.UninstallAll();
            DisposeSignInPresenter();

            _ui.Dispose();
            _audio.Dispose();
            _vfx.Dispose();

            _sessions.Dispose();
            _spatial.Clear();
        }
    }
}
