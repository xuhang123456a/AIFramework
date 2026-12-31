using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AIFramework.Adapters.Unity;
using AIFramework.Adapters.Unity.Assets;
using AIFramework.Adapters.Unity.Demo;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Ports;
using AIFramework.Kernel.Realtime;
using NUnit.Framework;
using UnityEngine;

namespace AIFramework.Tests.EditMode
{
    /// <summary>
    /// 06A-3 波次 1 重构的 EditMode 验收：
    /// 通用宿主保持空白（零 Demo 模块/卡带/Mock 服务、无 <c>SettleRealtime</c>），
    /// 资源后端由不可变上下文提供，<see cref="AssetScope"/> / <see cref="AssetLease"/> 负责句柄账本。
    /// </summary>
    public sealed class HostAcceptanceTests
    {
        private const string TestStorageDir = "aiframework-editmode-acceptance-";

        private static string NewStorageDir(string tag)
        {
            return TestStorageDir + tag + "-" + Guid.NewGuid().ToString("N");
        }

        // ── 最小通用宿主 ────────────────────────────────────────────────

        [Test]
        public void MinimalHost_StartsWithoutDemoModulesOrSettlement()
        {
            Assert.IsNull(
                typeof(AIFrameworkUnityHost).GetMethod("SettleRealtime", System.Reflection.BindingFlags.Public
                    | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.Static),
                "结算编排已迁出通用宿主：SettleRealtime 不得再出现在 AIFrameworkUnityHost 上。");

            using AIFrameworkUnityHost host = new AIFrameworkUnityHost(new AIFrameworkHostOptions
            {
                StorageSubDirectory = NewStorageDir("minimal"),
                TableLoader = new EmptyTableLoader()
            });
            host.Initialize();

            Assert.IsTrue(host.IsInitialized, "最小宿主应完成装配。");
            Assert.AreEqual(0, host.Modules.InstalledCount, "通用宿主不得自动安装任何模块。");
            Assert.AreEqual(0, host.Cartridges.RegisteredIds.Count, "通用宿主不得自动注册任何卡带。");
            Assert.IsNull(host.Account, "Account Mock 默认应为 null。");
            Assert.IsNull(host.Iap, "Iap Mock 默认应为 null。");
            Assert.IsNull(host.Social, "Social Mock 默认应为 null。");
            Assert.IsNull(host.Friends, "Friends Mock 默认应为 null。");
            Assert.IsNull(host.Push, "Push Mock 默认应为 null。");
            Assert.IsNull(host.PushScheduler, "PushScheduler Mock 默认应为 null。");
            Assert.IsNull(host.CloudSave, "CloudSave Mock 默认应为 null。");
            Assert.IsNull(host.Leaderboard, "Leaderboard Mock 默认应为 null。");
            Assert.IsNull(host.Ads, "Ads 端口默认应为 null。");
            Assert.IsNull(host.ErrorReporter, "ErrorReporter 默认应为 null。");
            Assert.IsFalse(host.SignInAvailable, "Demo 签到切片不应被装配。");
            Assert.IsFalse(host.GachaAvailable, "Demo 抽卡切片不应被装配。");

            // 内置卡带未注册：直接开局必须显式失败，而不是静默创建 Demo 会话。
            var init = new GameplayInitData(1, 42, 1);
            Assert.Throws<InvalidOperationException>(
                () => host.Sessions.Begin(GameplayCartridgeId.Realtime, in init),
                "未注册内置卡带时不应能直接开 Demo 局。");

            // 注册一个极简自定义无战斗卡带，走完 BeginOwned → Step → EndAndCollect → Dispose。
            var customId = new GameplayCartridgeId("MinimalProbe");
            MinimalSession session = null;
            GameSessionId capturedSessionId = GameSessionId.None;
            host.Cartridges.Register(customId, (in GameplaySessionRequest request) =>
            {
                capturedSessionId = request.SessionId;
                session = new MinimalSession(request.SessionId);
                return session;
            });

            Assert.AreEqual(1, host.Cartridges.RegisteredIds.Count);
            Assert.IsTrue(host.Cartridges.IsRegistered(customId));

            var lease = host.Sessions.BeginOwned(customId, in init);
            var sessionId = lease.SessionId;
            Assert.IsTrue(sessionId.IsValid, "宿主应分配有效会话身份。");
            Assert.AreEqual(sessionId, capturedSessionId, "卡带创建时应收到宿主分配的同一会话身份。");
            Assert.IsTrue(lease.IsCurrent);

            lease.Session.Step(BattleWorld.DefaultFixedDeltaSeconds);
            lease.Session.Step(BattleWorld.DefaultFixedDeltaSeconds);
            Assert.IsTrue(session.IsFinished, "极简会话完成固定步数后应结束。");

            GameplayResult result = lease.EndAndCollect();
            Assert.AreEqual(sessionId, result.SessionId);
            Assert.AreEqual(customId, result.CartridgeId);
            Assert.IsTrue(result.IsVictory);
            Assert.AreEqual(2, result.StepCount);
            Assert.IsFalse(lease.IsCurrent, "EndAndCollect 后租约应不再是当前会话。");
            Assert.IsFalse(host.Sessions.HasActiveSession);

            lease.Dispose();
            host.Dispose();
        }

        [TestCase("Turn")]
        [TestCase("Realtime")]
        [TestCase("MineSweeper")]
        public void DemoCartridge_RejectsForeignPayloadBeforeOpeningSession(string id)
        {
            using AIFrameworkUnityHost host = AIFrameworkDemoCompositionRoot.CreateHost(new AIFrameworkHostOptions
            {
                StorageSubDirectory = NewStorageDir("payload")
            });
            host.Initialize();
            var key = new GameplayCartridgeId(id);
            var init = new GameplayInitData(1, 77, 2);
            var request = new GameplaySessionRequest(key, in init, new object());
            Assert.Throws<ArgumentException>(() => host.Sessions.BeginOwned(request));
            Assert.IsFalse(host.Sessions.HasActiveSession);
            using var lease = host.Sessions.BeginOwned(key, in init);
            Assert.IsTrue(lease.IsCurrent);
        }

        [Test]
        public void DemoCompositionRoot_CreateHost_InstallsDemoModulesCartridgesAndMocks()
        {
            using AIFrameworkUnityHost host = AIFrameworkDemoCompositionRoot.CreateHost(new AIFrameworkHostOptions
            {
                StorageSubDirectory = NewStorageDir("demo")
            });
            host.Initialize();

            Assert.Greater(host.Modules.InstalledCount, 0, "Demo 组合根应安装内置模块。");
            Assert.IsTrue(host.Cartridges.IsRegistered(GameplayCartridgeId.Turn));
            Assert.IsTrue(host.Cartridges.IsRegistered(GameplayCartridgeId.Realtime));
            Assert.IsTrue(host.Cartridges.IsRegistered(GameplayCartridgeId.MineSweeper));
            Assert.IsNotNull(host.Account);
            Assert.IsNotNull(host.Iap);
            Assert.IsNotNull(host.Social);
            Assert.IsNotNull(host.Push);
            Assert.IsNotNull(host.CloudSave);
            Assert.IsNotNull(host.Leaderboard);
            Assert.IsNotNull(host.ErrorReporter);
        }

        // ── 不可变资源上下文 ─────────────────────────────────────────────

        [Test]
        public void AssetRuntimeContext_TwoInstancesDoNotShareStaticState()
        {
            IUnityAssetRuntimeContext editor = UnityAssetRuntimeContext.ForEditorPreview();
            IUnityAssetRuntimeContext yoo = UnityAssetRuntimeContext.ForYooAsset("CustomPkg");

            Assert.AreEqual(UnityAssetBackend.EditorPreview, editor.Backend);
            Assert.AreEqual("DefaultPackage", editor.PackageName);
            Assert.AreEqual(UnityAssetBackend.YooAsset, yoo.Backend);
            Assert.AreEqual("CustomPkg", yoo.PackageName);
            Assert.AreNotSame(editor, yoo);

            // 两个上下文各自产出的场景加载器绑定各自后端，互不串扰。
            IUnitySceneLoader editorScenes = editor.CreateSceneLoader();
            IUnitySceneLoader yooScenes = yoo.CreateSceneLoader();
            Assert.AreEqual(UnityAssetBackend.EditorPreview, editorScenes.Backend);
            Assert.AreEqual(UnityAssetBackend.YooAsset, yooScenes.Backend);
            Assert.AreNotSame(editorScenes, yooScenes);

            // 资源加载器按后端区分实现。
            Assert.IsInstanceOf<UnityAssetLoader>(editor.CreateAssetLoader());
            Assert.AreEqual(UnityAssetBackend.EditorPreview, editor.Backend, "Yoo 上下文不得改写编辑器上下文。");
            Assert.AreEqual("DefaultPackage", editor.PackageName);
            Assert.AreEqual(UnityAssetBackend.YooAsset, yoo.Backend);
            Assert.AreEqual("CustomPkg", yoo.PackageName);

            // 编辑器预览后端可真实产出提供器；Yoo 包未初始化时必须显式失败且不影响编辑器上下文。
            IUnityAssetProvider provider = editor.CreateUnityAssetProvider();
            Assert.IsNotNull(provider);
            var canceled = provider.InstantiateAsync("../invalid", null, new System.Threading.CancellationToken(true));
            Assert.IsTrue(canceled.IsCanceled, "取消应先于资源查找。");
            var invalid = provider.InstantiateAsync("../invalid");
            Assert.IsTrue(invalid.IsFaulted);
            Assert.IsInstanceOf<ArgumentException>(invalid.Exception!.InnerException);
            Assert.AreEqual(0, provider.ActiveHandleCount);

            Assert.Throws<InvalidOperationException>(() => yoo.CreateUnityAssetProvider());
            Assert.Throws<InvalidOperationException>(() => yoo.CreateAssetLoader());

            // 再取一次编辑器上下文仍是编辑器后端（静态状态已被彻底移除）。
            IUnityAssetRuntimeContext editorAgain = UnityAssetRuntimeContext.ForEditorPreview();
            Assert.AreEqual(UnityAssetBackend.EditorPreview, editorAgain.Backend);
            Assert.AreNotSame(editor, editorAgain);

            // 场景卸载器/加载器在 Yoo 后端下对不存在的包必须返回 false，而不是落到编辑器路径。
            Assert.IsFalse(yooScenes.LoadSync("NoSuchScene"), "Yoo 包无效时 LoadSync 应返回 false。");
            Assert.Throws<ArgumentException>(() => UnityAssetRuntimeContext.ForYooAsset("  "));
            Assert.AreEqual("TrimmedPkg", UnityAssetRuntimeContext.ForYooAsset(" TrimmedPkg ").PackageName);
        }

        // ── AssetScope / AssetLease ─────────────────────────────────────

        private static Texture2D CreateDummyAsset(string name)
        {
            var tex = new Texture2D(2, 2);
            tex.name = name;
            return tex;
        }

        [Test]
        public void AssetScope_SameAssetRetainedTwice_TracksIndependentLeases()
        {
            using var scope = new AssetScope();
            var asset = CreateDummyAsset("scope-test");
            int releaseCount = 0;

            try
            {
                AssetLease first = scope.Retain(asset, () => releaseCount++);
                AssetLease second = scope.Retain(asset, () => releaseCount++);

                Assert.AreEqual(2, scope.ActiveHandleCount);
                Assert.IsTrue(first.IsActive);
                Assert.IsTrue(second.IsActive);
                Assert.AreNotEqual(first.Id, second.Id, "同一资源多次 Retain 应分配不同句柄 Id。");
                Assert.AreSame(scope, first.Scope);
                Assert.AreSame(asset, first.Asset);

                first.Dispose();
                Assert.AreEqual(1, scope.ActiveHandleCount, "释放一个句柄不应影响另一个。");
                Assert.IsFalse(first.IsActive);
                Assert.IsTrue(second.IsActive);
                Assert.AreEqual(1, releaseCount);

                second.Dispose();
                Assert.AreEqual(0, scope.ActiveHandleCount);
                Assert.IsFalse(second.IsActive);
                Assert.AreEqual(2, releaseCount);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(asset);
            }
        }

        [Test]
        public void AssetScope_DisposeLeaseTwice_IsIdempotent()
        {
            using var scope = new AssetScope();
            var asset = CreateDummyAsset("scope-idempotent");
            int releaseCount = 0;

            try
            {
                AssetLease lease = scope.Retain(asset, () => releaseCount++);
                lease.Dispose();
                lease.Dispose();
                lease.Dispose();

                Assert.AreEqual(1, releaseCount, "重复 Dispose 不得二次触发底层归还。");
                Assert.AreEqual(0, scope.ActiveHandleCount);
                Assert.IsFalse(lease.IsActive);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(asset);
            }

            // default(AssetLease) 也不得抛。
            default(AssetLease).Dispose();
            Assert.IsFalse(default(AssetLease).IsActive);
        }

        [Test]
        public void AssetScope_ReleaseAll_ReleasesInReverseOrder_AndIsIdempotent()
        {
            using var scope = new AssetScope();
            var assets = new[]
            {
                CreateDummyAsset("scope-order-1"),
                CreateDummyAsset("scope-order-2"),
                CreateDummyAsset("scope-order-3")
            };
            var released = new List<int>();

            try
            {
                AssetLease a = scope.Retain(assets[0], () => released.Add(1));
                AssetLease b = scope.Retain(assets[1], () => released.Add(2));
                AssetLease c = scope.Retain(assets[2], () => released.Add(3));
                Assert.AreEqual(3, scope.ActiveHandleCount);

                scope.ReleaseAll();

                CollectionAssert.AreEqual(new[] { 3, 2, 1 }, released, "归还顺序必须是逆序。");
                Assert.AreEqual(0, scope.ActiveHandleCount);
                Assert.IsFalse(a.IsActive);
                Assert.IsFalse(b.IsActive);
                Assert.IsFalse(c.IsActive);

                // 已释放的旧句柄再 Dispose 不得重复归还；再次 ReleaseAll 不得重复触发。
                a.Dispose();
                b.Dispose();
                c.Dispose();
                scope.ReleaseAll();
                CollectionAssert.AreEqual(new[] { 3, 2, 1 }, released);
            }
            finally
            {
                for (int i = 0; i < assets.Length; i++)
                {
                    UnityEngine.Object.DestroyImmediate(assets[i]);
                }
            }
        }

        [Test]
        public void AssetScope_RetainAfterDispose_ThrowsObjectDisposedException()
        {
            var scope = new AssetScope();
            var asset = CreateDummyAsset("scope-disposed");
            try
            {
                AssetLease lease = scope.Retain(asset, () => { });
                Assert.AreEqual(1, scope.ActiveHandleCount);
                Assert.IsFalse(scope.IsDisposed);

                scope.Dispose();

                Assert.IsTrue(scope.IsDisposed);
                Assert.AreEqual(0, scope.ActiveHandleCount, "Dispose 应归还全部活跃句柄。");
                Assert.IsFalse(lease.IsActive);

                Assert.Throws<ObjectDisposedException>(() => scope.Retain(asset, () => { }));

                // 重复 Dispose 幂等。
                scope.Dispose();
                Assert.IsTrue(scope.IsDisposed);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(asset);
            }
        }

        [Test]
        public void AssetScope_ReleaseThrowing_DoesNotBlockRemainingReleases()
        {
            using var scope = new AssetScope();
            var assets = new[]
            {
                CreateDummyAsset("scope-throw-1"),
                CreateDummyAsset("scope-throw-2"),
                CreateDummyAsset("scope-throw-3")
            };
            var released = new List<int>();

            try
            {
                scope.Retain(assets[0], () => released.Add(1));
                scope.Retain(assets[1], () =>
                {
                    released.Add(2);
                    throw new InvalidOperationException("boom");
                });
                scope.Retain(assets[2], () => released.Add(3));
                Assert.AreEqual(3, scope.ActiveHandleCount);

                Assert.DoesNotThrow(() => scope.ReleaseAll(), "单条释放委托抛错不得阻断其余释放。");

                CollectionAssert.AreEqual(new[] { 3, 2, 1 }, released, "抛错条目的前后句柄都应被归还。");
                Assert.AreEqual(0, scope.ActiveHandleCount);
                Assert.IsFalse(scope.IsDisposed);
            }
            finally
            {
                for (int i = 0; i < assets.Length; i++)
                {
                    UnityEngine.Object.DestroyImmediate(assets[i]);
                }
            }

            // Dispose 路径同样不能被单条异常阻断。
            var scope2 = new AssetScope();
            var a = CreateDummyAsset("scope-throw-dispose-1");
            var b = CreateDummyAsset("scope-throw-dispose-2");
            int firstReleased = 0;
            try
            {
                scope2.Retain(a, () => firstReleased++);
                scope2.Retain(b, () => throw new InvalidOperationException("boom on dispose"));
                Assert.DoesNotThrow(() => scope2.Dispose());
                Assert.IsTrue(scope2.IsDisposed);
                Assert.AreEqual(0, scope2.ActiveHandleCount);
                Assert.AreEqual(1, firstReleased, "抛错条目之后的底层句柄仍应被归还。");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(a);
                UnityEngine.Object.DestroyImmediate(b);
            }
        }

        [Test]
        public void AssetScope_RetainNullArguments_ThrowsArgumentNullException()
        {
            using var scope = new AssetScope();
            var asset = CreateDummyAsset("scope-null");
            try
            {
                Assert.Throws<ArgumentNullException>(() => scope.Retain(null, () => { }));
                Assert.Throws<ArgumentNullException>(() => scope.Retain(asset, null));
                Assert.AreEqual(0, scope.ActiveHandleCount);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(asset);
            }
        }

        [Test]
        public void UnityHost_Dispose_DisposesAssetsScope_AndDrainsHandles()
        {
            var host = new AIFrameworkUnityHost(new AIFrameworkHostOptions
            {
                StorageSubDirectory = NewStorageDir("scope-host"),
                TableLoader = new EmptyTableLoader()
            });
            host.Initialize();

            var asset = CreateDummyAsset("host-scope");
            int releaseCount = 0;
            try
            {
                AssetLease lease = host.AssetsScope.Retain(asset, () => releaseCount++);
                Assert.AreEqual(1, host.AssetsScope.ActiveHandleCount);
                Assert.IsFalse(host.AssetsScope.IsDisposed);

                host.Dispose();

                Assert.IsTrue(host.AssetsScope.IsDisposed, "宿主 Dispose 后 AssetsScope 应标记为已释放。");
                Assert.AreEqual(0, host.AssetsScope.ActiveHandleCount, "宿主 Dispose 后不得残留活跃句柄。");
                Assert.AreEqual(1, releaseCount, "宿主 Dispose 应归还租约。");
                Assert.IsFalse(lease.IsActive);
                Assert.Throws<ObjectDisposedException>(() => host.AssetsScope.Retain(asset, () => { }));

                // 宿主 Dispose 幂等。
                Assert.DoesNotThrow(() => host.Dispose());
                Assert.AreEqual(1, releaseCount);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(asset);
            }
        }

        [Test]
        public async Task UnityHost_AudioPreload_RegistersLeaseInAssetsScope_AndDisposeDrainsIt()
        {
            var host = new AIFrameworkUnityHost(new AIFrameworkHostOptions
            {
                StorageSubDirectory = NewStorageDir("scope-audio"),
                TableLoader = new EmptyTableLoader()
            });
            host.Initialize();

            try
            {
                // 编辑器预览资源器接管 Audio/ 键，真实产出 AudioClip 并登记到宿主根作用域。
                bool loaded = await host.Audio.PreloadClipAsync(1001);
                Assert.IsTrue(loaded, "编辑器预览下音频预加载应成功。");
                Assert.AreEqual(1, host.Audio.RetainedClipCount);
                Assert.AreEqual(1, host.AssetsScope.ActiveHandleCount, "预加载的音频应登记为宿主作用域句柄。");
                Assert.AreEqual(1, host.UnityAssets.ActiveHandleCount);

                host.Dispose();

                Assert.AreEqual(0, host.Audio.RetainedClipCount, "宿主 Dispose 应释放预加载音频。");
                Assert.AreEqual(0, host.AssetsScope.ActiveHandleCount, "宿主 Dispose 后 AssetsScope 不得残留句柄。");
                Assert.AreEqual(0, host.UnityAssets.ActiveHandleCount, "作用域归还后提供器句柄数应归零。");
                Assert.IsTrue(host.AssetsScope.IsDisposed);
            }
            finally
            {
                host.Dispose();
            }
        }

        // ── 夹具 ────────────────────────────────────────────────────────

        /// <summary>不提供任何子表的加载器：验证最小宿主不会因缺表而失败。</summary>
        private sealed class EmptyTableLoader : IBinaryTableLoader
        {
            public byte[] Load(string tableName)
            {
                return null;
            }
        }

        /// <summary>极简无战斗卡带会话：固定步数后结束并产出通用胜利结算（零战斗详情）。</summary>
        private sealed class MinimalSession : IGameplaySession
        {
            private const int FinishAfterSteps = 2;

            private readonly GameSessionId _sessionId;
            private int _stepCount;

            public MinimalSession(GameSessionId sessionId)
            {
                _sessionId = sessionId;
            }

            public bool IsFinished
            {
                get { return _stepCount >= FinishAfterSteps; }
            }

            public void Step(float deltaSeconds)
            {
                _stepCount++;
            }

            public GameplayResult CollectResult()
            {
                if (!IsFinished)
                {
                    throw new InvalidOperationException("对局尚未结束。");
                }

                return new GameplayResult(
                    _sessionId,
                    new GameplayCartridgeId("MinimalProbe"),
                    isVictory: true,
                    _stepCount);
            }
        }
    }
}
