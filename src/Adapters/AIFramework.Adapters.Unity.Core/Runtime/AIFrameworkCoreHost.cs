#nullable enable
using System;
using System.Collections.Generic;
using AIFramework.Adapters.Unity.Assets;
using AIFramework.Adapters.Unity.Ui;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Modules;
using AIFramework.Contracts.Ports;
using AIFramework.Contracts.Services;
using AIFramework.Core.Cqe;
using AIFramework.Core.Gameplay;
using AIFramework.Core.Modules;
using AIFramework.Core.Services;

namespace AIFramework.Adapters.Unity
{
    /// <summary>通用无 Demo 运行时宿主的装配选项（仅依赖 Contracts / Core / YooAsset）。</summary>
    public sealed class AIFrameworkCoreHostOptions
    {
        public string StorageSubDirectory { get; set; } = "AIFramework";
        public string TableRelativeDirectory { get; set; } = string.Empty;
        public int RandomSeed { get; set; } = UnityRandomSource.DefaultSeed;
        public UnityEngine.Transform? ServiceRoot { get; set; }
        public IUnityAssetRuntimeContext? AssetRuntimeContext { get; set; }
        public IBinaryTableLoader? TableLoader { get; set; }
        public ICorrelationContext? Correlation { get; set; }
        public IDiagnosticLogger? Diagnostics { get; set; }
        public IHttpTransport? Http { get; set; }
    }

    /// <summary>
    /// 面向外部产品的通用 Unity 运行时宿主（位于 <c>AIFramework.Adapters.Unity.Core</c>）：
    /// 零引用框架示例模块（Features / Kernel.* / Demo），提供总线、卡带注册表、会话宿主、
    /// 可插拔模块宿主、资源作用域、场景加载器、按需分包加载器、UI 管理器、音频/特效与关联诊断。
    /// </summary>
    public sealed class AIFrameworkCoreHost : IDisposable
    {
        private readonly CqeBus _bus;
        private readonly GameplayCartridgeRegistry _cartridges;
        private readonly GameplaySessionHost _sessions;
        private readonly FrameworkModuleHost _modules;
        private readonly FrameworkModuleContext _moduleContext;
        private readonly UnityTimeProvider _time;
        private readonly UnityRandomSource _random;
        private readonly UnityLogger _logger;
        private readonly UnityStoragePort _storage;
        private readonly ICorrelationContext _correlation;
        private readonly IDiagnosticLogger _diagnostics;
        private readonly IUnityAssetRuntimeContext _assetRuntimeContext;
        private readonly AssetScope _assetsScope;
        private readonly IUnitySceneLoader _sceneLoader;
        private readonly IAssetLoader _assets;
        private readonly IAsyncAssetLoader _asyncAssets;
        private readonly IUnityAssetProvider _unityAssets;
        private readonly IBinaryTableLoader _tableLoader;
        private readonly UnityAudioService _audio;
        private readonly UnityVfxService _vfx;
        private readonly UIManager _ui;
        private readonly YooAssetSubpackageLoader _subpackages;
        private readonly IHttpTransport? _http;
        private bool _initialized;
        private bool _disposed;

        public AIFrameworkCoreHost(AIFrameworkCoreHostOptions? options = null)
        {
            AIFrameworkCoreHostOptions resolved = options ?? new AIFrameworkCoreHostOptions();
            _logger = new UnityLogger();
            _time = new UnityTimeProvider();
            _random = new UnityRandomSource(resolved.RandomSeed);
            _storage = new UnityStoragePort(resolved.StorageSubDirectory);
            _correlation = resolved.Correlation ?? new CorrelationContext();
            _diagnostics = resolved.Diagnostics ?? new StructuredDiagnosticLogger(_time, _correlation, _logger);
            _assetRuntimeContext = resolved.AssetRuntimeContext ?? UnityAssetRuntimeContext.ForEditorPreview();
            _assetsScope = new AssetScope();
            _sceneLoader = _assetRuntimeContext.CreateSceneLoader();
            _assets = _assetRuntimeContext.CreateAssetLoader();
            _asyncAssets = _assetRuntimeContext.CreateAsyncAssetLoader();
            _unityAssets = new ScopedUnityAssetProvider(_assetRuntimeContext.CreateUnityAssetProvider(), _assetsScope);
            _tableLoader = resolved.TableLoader
                ?? (_assets as IBinaryTableLoader)
                ?? new UnityStreamingAssetsTableLoader(_assets, resolved.TableRelativeDirectory);
            _audio = new UnityAudioService(_assets, _logger, _unityAssets, resolved.ServiceRoot);
            _vfx = new UnityVfxService(_logger, _unityAssets, resolved.ServiceRoot);
            _ui = new UIManager(_unityAssets);
            _subpackages = new YooAssetSubpackageLoader();
            _http = resolved.Http;
            _cartridges = new GameplayCartridgeRegistry();
            _sessions = new GameplaySessionHost(_cartridges, diagnostics: _diagnostics);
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
                _cartridges);
        }

        public CqeBus Bus => _bus;
        public IGameplayCartridgeRegistry Cartridges => _cartridges;
        public GameplaySessionHost Sessions => _sessions;
        public FrameworkModuleHost Modules => _modules;
        public UnityTimeProvider Time => _time;
        public IRandomSource Random => _random;
        public ILogger Log => _logger;
        public IStoragePort Storage => _storage;
        public ICorrelationContext Correlation => _correlation;
        public IDiagnosticLogger Diagnostics => _diagnostics;
        public IUnityAssetRuntimeContext AssetRuntimeContext => _assetRuntimeContext;
        public AssetScope AssetsScope => _assetsScope;
        public IUnitySceneLoader SceneLoader => _sceneLoader;
        public IAssetLoader Assets => _assets;
        public IAsyncAssetLoader AsyncAssets => _asyncAssets;
        public IUnityAssetProvider UnityAssets => _unityAssets;
        public IBinaryTableLoader TableLoader => _tableLoader;
        public UnityAudioService Audio => _audio;
        public UnityVfxService Vfx => _vfx;
        public UIManager Ui => _ui;
        public YooAssetSubpackageLoader Subpackages => _subpackages;
        public IHttpTransport? Http => _http;
        public bool IsInitialized => _initialized;

        public void RegisterModule(IFrameworkModule module)
        {
            _modules.Register(module);
        }

        public void Initialize()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(AIFrameworkCoreHost));
            }

            if (_initialized)
            {
                return;
            }

            _modules.InstallAll(_moduleContext);
            _initialized = true;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            List<Exception>? errors = null;
            SafeStep(() => _modules.UninstallAll(), ref errors);
            SafeStep(() => _ui.Dispose(), ref errors);
            SafeStep(() => _audio.Dispose(), ref errors);
            SafeStep(() => _vfx.Dispose(), ref errors);
            SafeStep(() => _sessions.Dispose(), ref errors);
            SafeStep(() => _assetsScope.Dispose(), ref errors);

            if (errors != null)
            {
                if (errors.Count == 1)
                {
                    throw errors[0];
                }

                throw new AggregateException("Errors occurred while disposing AIFrameworkCoreHost.", errors);
            }
        }

        private static void SafeStep(Action action, ref List<Exception>? errors)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                errors ??= new List<Exception>();
                errors.Add(ex);
            }
        }
    }
}
