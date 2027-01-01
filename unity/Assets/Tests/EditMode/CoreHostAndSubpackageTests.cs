#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AIFramework.Adapters.Unity;
using AIFramework.Adapters.Unity.Assets;
using AIFramework.Adapters.Unity.Ui;
using AIFramework.Boot.AOT;
using AIFramework.Contracts.Gameplay;
using AIFramework.Core.Gameplay;
using NUnit.Framework;
using UnityEngine;

namespace AIFramework.Tests.EditMode
{
    /// <summary>
    /// 通用无 Demo 底座原语测试：验证直接组合 <see cref="GameplaySessionHost"/> + <see cref="AssetScope"/>、
    /// 自定义搜索根的预览资源加载、<see cref="YooAssetSubpackageLoader"/> 边界校验与
    /// <see cref="BootStatusOverlay"/> / 遥测状态机。
    /// </summary>
    public sealed class CoreHostAndSubpackageTests
    {
        [Test]
        public void DirectSessionHostAndAssetScope_WorkWithoutAllInOneHost()
        {
            var cartridges = new GameplayCartridgeRegistry();
            cartridges.Register(new ProbeCartridgeProvider());
            using var sessions = new GameplaySessionHost(cartridges);
            using var scope = new AssetScope();

            Assert.IsTrue(cartridges.IsRegistered(new GameplayCartridgeId("ProbeGame")));

            var init = new GameplayInitData(1, 42);
            using (var lease = sessions.BeginOwned(new GameplayCartridgeId("ProbeGame"), in init))
            {
                lease.Session.Step(0.1f);
                GameplayResult result = lease.EndAndCollect();
                Assert.IsTrue(result.IsVictory);
            }

            scope.Dispose();
            scope.Dispose();
            Assert.AreEqual(0, scope.ActiveHandleCount);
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
            Assert.IsFalse(YooAssetSubpackageLoader.TryClearUnusedPackageCacheAsync("NonExistentSubpackage_9999").GetAwaiter().GetResult());
            Assert.IsFalse(YooAssetSubpackageLoader.TryClearUnusedPackageCacheAsync(" ").GetAwaiter().GetResult());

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

        [Test]
        public void MobileLifecycleMonitor_DispatchesEventsAndIsolatesSubscriberFailures()
        {
            var go = new GameObject("TestLifecycleMonitor");
            try
            {
                MobileLifecycleMonitor monitor = go.AddComponent<MobileLifecycleMonitor>();
                monitor.AutoUnloadUnusedAssetsOnLowMemory = false;

                var pauseLog = new List<bool>();
                var focusLog = new List<bool>();
                int lowMemCalls = 0;

                monitor.ApplicationPaused += _ => throw new InvalidOperationException("bad pause listener");
                monitor.ApplicationPaused += paused => pauseLog.Add(paused);
                monitor.ApplicationFocused += focused => focusLog.Add(focused);
                monitor.LowMemoryWarning += () => throw new InvalidOperationException("bad lowmem listener");
                monitor.LowMemoryWarning += () => lowMemCalls++;

                UnityEngine.TestTools.LogAssert.Expect(LogType.Exception, "InvalidOperationException: bad pause listener");
                monitor.NotifyApplicationPause(true);
                Assert.AreEqual(true, monitor.LastPausedState);
                CollectionAssert.AreEqual(new[] { true }, pauseLog);

                monitor.NotifyApplicationFocus(false);
                Assert.AreEqual(false, monitor.LastFocusState);
                CollectionAssert.AreEqual(new[] { false }, focusLog);

                UnityEngine.TestTools.LogAssert.Expect(LogType.Exception, "InvalidOperationException: bad lowmem listener");
                monitor.NotifyLowMemory();
                Assert.AreEqual(1, monitor.LowMemoryCount);
                Assert.AreEqual(1, lowMemCalls);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void UIManager_PreventsDuplicateOpen_CoalescesInFlight_AndCompactsSortingOrder()
        {
            var provider = new StubUiAssetProvider();
            using var ui = new UIManager(provider);

            // 1. 并发连点同一个 key：只实例化一次，两个调用拿到同一实例
            var gate = new TaskCompletionSource<bool>();
            provider.DelayGate = gate;
            Task<ProbePanel> firstOpen = ui.OpenAsync<ProbePanel>("UI/Shop", UiLayerKind.Popup);
            Task<ProbePanel> secondOpen = ui.OpenAsync<ProbePanel>("UI/Shop", UiLayerKind.Popup);
            Assert.AreEqual(1, provider.InstantiateCalls, "在途重复打开同一 key 不应重复实例化预制体。");

            gate.SetResult(true);
            ProbePanel shop1 = firstOpen.GetAwaiter().GetResult();
            ProbePanel shop2 = secondOpen.GetAwaiter().GetResult();
            Assert.AreSame(shop1, shop2);
            Assert.AreEqual(1, ui.OpenCount);

            // 2. 打开另外两个弹窗并验证 sortingOrder 连续递增
            provider.DelayGate = null;
            ProbePanel mail = ui.OpenAsync<ProbePanel>("UI/Mail", UiLayerKind.Popup).GetAwaiter().GetResult();
            ProbePanel bag = ui.OpenAsync<ProbePanel>("UI/Bag", UiLayerKind.Popup).GetAwaiter().GetResult();
            Assert.AreEqual(3, ui.OpenCount);
            Assert.AreEqual((int)UiLayerKind.Popup + 0, shop1.GetComponent<Canvas>().sortingOrder);
            Assert.AreEqual((int)UiLayerKind.Popup + 1, mail.GetComponent<Canvas>().sortingOrder);
            Assert.AreEqual((int)UiLayerKind.Popup + 2, bag.GetComponent<Canvas>().sortingOrder);

            // 3. 再次打开已打开的 Shop：不新建实例，而是置顶并重排 sortingOrder
            ProbePanel shopPromoted = ui.OpenAsync<ProbePanel>("UI/Shop", UiLayerKind.Popup).GetAwaiter().GetResult();
            Assert.AreSame(shop1, shopPromoted);
            Assert.AreEqual(3, ui.OpenCount);
            Assert.AreEqual(3, provider.InstantiateCalls);
            Assert.AreEqual((int)UiLayerKind.Popup + 0, mail.GetComponent<Canvas>().sortingOrder);
            Assert.AreEqual((int)UiLayerKind.Popup + 1, bag.GetComponent<Canvas>().sortingOrder);
            Assert.AreEqual((int)UiLayerKind.Popup + 2, shop1.GetComponent<Canvas>().sortingOrder);

            // 4. 关闭中间窗口 Bag：剩余窗口 sortingOrder 紧缩无空洞
            Assert.IsTrue(ui.Close(bag));
            Assert.AreEqual(2, ui.OpenCount);
            Assert.AreEqual((int)UiLayerKind.Popup + 0, mail.GetComponent<Canvas>().sortingOrder);
            Assert.AreEqual((int)UiLayerKind.Popup + 1, shop1.GetComponent<Canvas>().sortingOrder);

            // 5. allowDuplicate=true 允许显式打开第二个实例
            ProbePanel mail2 = ui.OpenAsync<ProbePanel>("UI/Mail", UiLayerKind.Popup, allowDuplicate: true).GetAwaiter().GetResult();
            Assert.AreNotSame(mail, mail2);
            Assert.AreEqual(3, ui.OpenCount);
            Assert.AreEqual(4, provider.InstantiateCalls);

            ui.Dispose();
            Assert.AreEqual(0, provider.ActiveHandleCount);
        }

        private sealed class ProbePanel : MonoBehaviour
        {
        }

        private sealed class StubUiAssetProvider : IUnityAssetProvider
        {
            private readonly HashSet<UnityEngine.Object> _live = new HashSet<UnityEngine.Object>();

            public int InstantiateCalls { get; private set; }
            public TaskCompletionSource<bool>? DelayGate { get; set; }
            public int ActiveHandleCount => _live.Count;

            public T? TryLoad<T>(string key) where T : UnityEngine.Object => null;
            public Task<T> LoadAsync<T>(string key, CancellationToken cancellationToken = default) where T : UnityEngine.Object
                => Task.FromException<T>(new NotSupportedException());

            public async Task<GameObject> InstantiateAsync(string key, Transform? parent = null, CancellationToken cancellationToken = default)
            {
                InstantiateCalls++;
                TaskCompletionSource<bool>? gate = DelayGate;
                if (gate != null)
                {
                    await gate.Task;
                }

                cancellationToken.ThrowIfCancellationRequested();
                var go = new GameObject(key);
                if (parent != null) go.transform.SetParent(parent, false);
                go.AddComponent<Canvas>();
                go.AddComponent<ProbePanel>();
                _live.Add(go);
                return go;
            }

            public void Release(UnityEngine.Object? asset)
            {
                if (asset != null && _live.Remove(asset))
                {
                    UnityEngine.Object.DestroyImmediate(asset);
                }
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
