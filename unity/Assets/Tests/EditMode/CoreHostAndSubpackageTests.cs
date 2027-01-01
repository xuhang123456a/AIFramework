#nullable enable
using System;
using AIFramework.Adapters.Unity;
using AIFramework.Adapters.Unity.Assets;
using AIFramework.Boot.AOT;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Modules;
using NUnit.Framework;
using UnityEngine;

namespace AIFramework.Tests.EditMode
{
    /// <summary>
    /// 通用无 Demo 底座原语测试：验证 <see cref="AIFrameworkCoreHost"/>、自定义搜索根的预览资源加载、
    /// <see cref="YooAssetSubpackageLoader"/> 边界校验与 <see cref="BootStatusOverlay"/> 进度/失败状态机。
    /// </summary>
    public sealed class CoreHostAndSubpackageTests
    {
        [Test]
        public void CoreHost_InitializesRegistersCartridgeAndModule_AndDisposesIdempotently()
        {
            var module = new ProbeModule();
            using var host = new AIFrameworkCoreHost(new AIFrameworkCoreHostOptions
            {
                StorageSubDirectory = "aifw-core-host-" + Guid.NewGuid().ToString("N")
            });

            host.RegisterModule(module);
            host.Cartridges.Register(new ProbeCartridgeProvider());
            host.Initialize();

            Assert.IsTrue(host.IsInitialized);
            Assert.IsTrue(module.Installed);
            Assert.IsFalse(module.Uninstalled);
            Assert.IsTrue(host.Cartridges.IsRegistered(new GameplayCartridgeId("ProbeGame")));

            var init = new GameplayInitData(1, 42, 0);
            using (var lease = host.Sessions.BeginOwned(new GameplayCartridgeId("ProbeGame"), in init))
            {
                lease.Session.Step(0.1f);
                GameplayResult result = lease.EndAndCollect();
                Assert.IsTrue(result.IsVictory);
            }

            host.Dispose();
            host.Dispose(); // 幂等
            Assert.IsTrue(module.Uninstalled);
            Assert.AreEqual(0, host.AssetsScope.ActiveHandleCount);
            Assert.Throws<ObjectDisposedException>(() => host.Initialize());
        }

        [Test]
        public void EditorPreviewContext_SupportsCustomSearchRoots_AndRejectsPathTraversal()
        {
            IUnityAssetRuntimeContext ctx = UnityAssetRuntimeContext.ForEditorPreview(new[] { "Assets/AIFrameworkDemo/Prefabs" });
            IUnityAssetProvider provider = ctx.CreateUnityAssetProvider();

            Assert.Throws<ArgumentException>(() => provider.TryLoad<GameObject>("../escape"));
            Assert.IsNull(provider.TryLoad<GameObject>("DefinitelyMissingPrefab_9999"));
            Assert.AreEqual(0, provider.ActiveHandleCount);
        }

        [Test]
        public void SubpackageLoader_RejectsInvalidArguments_AndStartsNotReady()
        {
            var loader = new YooAssetSubpackageLoader();
            Assert.IsFalse(loader.IsPackageReady("MahjongPackage"));
            Assert.Throws<ArgumentNullException>(() => loader.AcquireAssetProviderAsync(null!));
            Assert.Throws<ArgumentException>(() => loader.AcquireAssetProviderAsync(new SubpackageLoadOptions { PackageName = "  " }));
            Assert.Throws<ArgumentNullException>(() => loader.ProbeUpdateAsync(null!));
            Assert.Throws<ArgumentException>(() => loader.ProbeUpdateAsync(new SubpackageLoadOptions { PackageName = "" }));
            Assert.Throws<ArgumentNullException>(() => loader.RefreshAssetProviderAsync(null!));
            Assert.Throws<ArgumentException>(() => loader.RefreshAssetProviderAsync(new SubpackageLoadOptions { PackageName = " " }));
            Assert.Throws<ArgumentException>(() => loader.ClearUnusedCacheAsync(" "));

            // 未初始化的包清理缓存应安全返回 false 而非抛异常
            Assert.IsFalse(loader.ClearUnusedCacheAsync("NonExistentSubpackage_9999").GetAwaiter().GetResult());

            var updateInfo = new SubpackageUpdateInfo("MahjongPackage", "0.1.0", "0.1.1", 3, 12345);
            Assert.IsTrue(updateInfo.NeedsDownload);
            Assert.AreEqual("MahjongPackage", updateInfo.PackageName);
            Assert.AreEqual("0.1.0", updateInfo.ActiveVersion);
            Assert.AreEqual("0.1.1", updateInfo.TargetVersion);
            Assert.AreEqual(3, updateInfo.DownloadFileCount);
            Assert.AreEqual(12345L, updateInfo.DownloadBytes);

            var upToDate = new SubpackageUpdateInfo("MahjongPackage", "0.1.1", "0.1.1", 0, 0);
            Assert.IsFalse(upToDate.NeedsDownload);
        }

        [Test]
        public void BootStatusOverlay_TracksProgressAndRetryableFailure()
        {
            var go = new GameObject("TestBootOverlay");
            try
            {
                BootStatusOverlay overlay = go.AddComponent<BootStatusOverlay>();
                overlay.OnProgress(new BootProgressSnapshot(BootStage.DownloadingResources, "Downloading", 0.5f, 1, 2, 100, 200));
                Assert.AreEqual(BootStage.DownloadingResources, overlay.CurrentSnapshot.Stage);
                Assert.AreEqual(0.5f, overlay.CurrentSnapshot.Progress01, 0.001f);

                // 可重试错误
                overlay.OnFailure("network-timeout", () => { });
                Assert.AreEqual(BootStage.Failed, overlay.CurrentSnapshot.Stage);
                Assert.IsTrue(overlay.CurrentSnapshot.CanRetry);

                // 不可逆激活失败：retryAction 必须为 null -> CanRetry=false
                overlay.OnFailure("activation-crash", null);
                Assert.AreEqual(BootStage.Failed, overlay.CurrentSnapshot.Stage);
                Assert.IsFalse(overlay.CurrentSnapshot.CanRetry);

                // 就绪后复位错误状态
                overlay.OnProgress(new BootProgressSnapshot(BootStage.Ready, "Ready", 1f));
                Assert.AreEqual(BootStage.Ready, overlay.CurrentSnapshot.Stage);
                Assert.IsFalse(overlay.CurrentSnapshot.CanRetry);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void BootTelemetry_RecordsBoundedHistoryAndDispatchesEventWithoutThrowing()
        {
            BootController.ClearTelemetryHistory();
            int received = 0;
            void Handler(BootTelemetryEvent evt)
            {
                received++;
                if (received == 1)
                {
                    throw new InvalidOperationException("simulated analytics sink crash");
                }
            }

            var sink = new ProbeTelemetrySink();
            BootController.TelemetryEmitted += Handler;
            try
            {
                for (int i = 0; i < 40; i++)
                {
                    var evt = new BootTelemetryEvent(
                        i == 39 ? BootTelemetryEventKind.BootSucceeded : BootTelemetryEventKind.BootStarted,
                        elapsedMs: i * 10L,
                        packageName: "DefaultPackage",
                        target: "AndroidArm64",
                        motherId: "mother-1",
                        mode: "Remote",
                        version: "0.1." + i);
                    BootController.PublishTelemetry(in evt, sink);
                }

                BootTelemetryEvent[] history = BootController.GetRecentTelemetryEvents();
                Assert.AreEqual(32, history.Length);
                Assert.AreEqual("0.1.8", history[0].Version);
                Assert.AreEqual("0.1.39", history[31].Version);
                Assert.AreEqual(BootTelemetryEventKind.BootSucceeded, history[31].Kind);
                Assert.AreEqual(40, received);
                Assert.AreEqual(40, sink.Count);
            }
            finally
            {
                BootController.TelemetryEmitted -= Handler;
                BootController.ClearTelemetryHistory();
            }
        }

        private sealed class ProbeTelemetrySink : IBootTelemetrySink
        {
            public int Count { get; private set; }

            public void Record(in BootTelemetryEvent telemetryEvent)
            {
                Count++;
                if (Count == 1)
                {
                    throw new InvalidOperationException("simulated sink failure");
                }
            }
        }

        private sealed class ProbeModule : IFrameworkModule
        {
            public string Name => "Probe.CoreHost";
            public bool IsOptional => false;
            public bool Installed { get; private set; }
            public bool Uninstalled { get; private set; }

            public void Install(IFrameworkModuleContext context)
            {
                Assert.IsNotNull(context.Bus);
                Assert.IsNotNull(context.Cartridges);
                Installed = true;
            }

            public void Uninstall()
            {
                Uninstalled = true;
            }
        }

        private sealed class ProbeCartridgeProvider : IGameplayCartridgeProvider
        {
            public GameplayCartridgeId Id => new GameplayCartridgeId("ProbeGame");

            public IGameplaySession Create(in GameplaySessionRequest request)
            {
                return new ProbeSession(request.SessionId, request.CartridgeId);
            }
        }

        private sealed class ProbeSession : IGameplaySession
        {
            private readonly GameSessionId _sessionId;
            private readonly GameplayCartridgeId _cartridgeId;
            private int _steps;

            public ProbeSession(GameSessionId sessionId, GameplayCartridgeId cartridgeId)
            {
                _sessionId = sessionId;
                _cartridgeId = cartridgeId;
            }

            public bool IsFinished => _steps > 0;

            public void Step(float deltaSeconds)
            {
                _steps++;
            }

            public GameplayResult CollectResult()
            {
                return new GameplayResult(_sessionId, _cartridgeId, isVictory: true, stepCount: _steps);
            }
        }
    }
}
