using System;
using AIFramework.Contracts.Gameplay;
using AIFramework.Core.Gameplay;
using AIFramework.Kernel.Turn;
using Xunit;

namespace AIFramework.Core.Tests.Gameplay
{
    /// <summary>
    /// <see cref="GameplaySessionHost"/> 的进出门口契约：Begin 独占、EndAndCollect 结算即释放、
    /// 无会话结算抛异常，以及 <c>CollectResult</c> 自身抛异常时"原样冒泡且不丢会话"。
    /// </summary>
    public sealed class GameplaySessionHostTests
    {
        [Fact]
        public void LateCallbacks_CannotReleaseOrCollectReusedSession()
        {
            var factory = new FakeKernelFactory();
            var host = new GameplaySessionHost(factory);
            var init = new GameplayInitData(1, 7, 2);
            var old = host.BeginOwned(GameplayKernelType.Turn, in init);
            var first = old.Session;
            Action cancelled = old.Dispose;
            Action loaded = () => { if (old.IsCurrent) old.Session.Step(1); };
            old.Dispose();
            using var current = host.BeginOwned(GameplayKernelType.Turn, in init);
            Assert.Same(first, current.Session);
            cancelled();
            loaded();
            old.Dispose();
            host.Release();
            Assert.Throws<InvalidOperationException>(() => host.EndAndCollect());
            Assert.Throws<ObjectDisposedException>(() => old.EndAndCollect());
            Assert.Throws<ObjectDisposedException>(() => old.Session);
            Assert.True(current.IsCurrent);
            Assert.Same(current.Session, host.Current);
            Assert.Equal(0, factory.Session.CollectCount);
            Assert.Equal(0, factory.Session.StepCount);
        }

        [Fact]
        public void OwnedRequest_CollectFailureRetainsLease_SuccessInvalidatesIt()
        {
            var factory = new FakeKernelFactory();
            var host = new GameplaySessionHost(factory);
            var request = new GameplaySessionRequest(GameplayCartridgeId.FromKernelType(GameplayKernelType.Turn), new GameplayInitData(1, 7, 2));
            using var owner = host.BeginOwned(in request);
            Assert.Throws<InvalidOperationException>(() => host.BeginOwned(in request));
            factory.Session.CollectException = new InvalidOperationException();
            Assert.Throws<InvalidOperationException>(() => owner.EndAndCollect());
            Assert.True(owner.IsCurrent);
            factory.Session.CollectException = null;
            Assert.Same(factory.Session.Result, owner.EndAndCollect());
            Assert.False(owner.IsCurrent);
            Assert.Null(host.CurrentCartridgeId);
            Assert.Null(host.Current);
            Assert.Throws<ObjectDisposedException>(() => owner.EndAndCollect());
            var legacy = host.Begin(in request);
            owner.Dispose();
            Assert.Same(legacy, host.Current);
        }

        [Fact]
        public void HostShutdown_InvalidatesLeaseAndPreventsLateBegin()
        {
            var host = new GameplaySessionHost(new TurnKernelFactory());
            var init = new GameplayInitData(1, 7, 2);
            using var owner = host.BeginOwned(GameplayKernelType.Turn, in init);
            host.Dispose();
            host.Dispose();
            Assert.False(owner.IsCurrent);
            Assert.False(host.HasActiveSession);
            Assert.Throws<ObjectDisposedException>(() => host.Begin(GameplayKernelType.Turn, in init));
        }

        [Fact]
        public void Begin_CreatesSessionAndForwardsInitDataToFactory()
        {
            FakeKernelFactory factory = new FakeKernelFactory();
            GameplaySessionHost host = new GameplaySessionHost(factory);
            GameplayInitData init = new GameplayInitData(7, 123456, 4);

            Assert.False(host.HasActiveSession);

            IGameplaySession session = host.Begin(GameplayKernelType.Turn, in init);

            Assert.Same(factory.Session, session);
            Assert.True(host.HasActiveSession);
            Assert.Equal(1, factory.CreateCount);
            Assert.Equal(GameplayKernelType.Turn, factory.LastType);
            Assert.Equal(7, factory.LastLevelId);
            Assert.Equal(123456, factory.LastRandomSeed);
            Assert.Equal(4, factory.LastUnitCount);
        }

        [Fact]
        public void Begin_WhileSessionIsActive_ThrowsWithoutTouchingFactory()
        {
            FakeKernelFactory factory = new FakeKernelFactory();
            GameplaySessionHost host = new GameplaySessionHost(factory);
            GameplayInitData init = new GameplayInitData(1, 1, 1);

            host.Begin(GameplayKernelType.Turn, in init);
            Assert.Throws<InvalidOperationException>(() => host.Begin(GameplayKernelType.Turn, in init));

            Assert.Equal(1, factory.CreateCount);
            Assert.True(host.HasActiveSession);
        }

        [Fact]
        public void EndAndCollect_ReturnsResultAndClearsActiveSession()
        {
            FakeKernelFactory factory = new FakeKernelFactory();
            GameplaySessionHost host = new GameplaySessionHost(factory);
            GameplayInitData init = new GameplayInitData(2, 2, 2);

            host.Begin(GameplayKernelType.Turn, in init);
            GameplayResult result = host.EndAndCollect();

            Assert.Same(factory.Session.Result, result);
            Assert.False(host.HasActiveSession);
            Assert.Equal(1, factory.Session.CollectCount);

            // 结算后可以再开新局。
            host.Begin(GameplayKernelType.Turn, in init);
            Assert.True(host.HasActiveSession);
            Assert.Equal(2, factory.CreateCount);
        }

        [Fact]
        public void EndAndCollect_WithoutActiveSession_Throws()
        {
            FakeKernelFactory factory = new FakeKernelFactory();
            GameplaySessionHost host = new GameplaySessionHost(factory);

            Assert.Throws<InvalidOperationException>(() => host.EndAndCollect());
            Assert.Equal(0, factory.CreateCount);
        }

        [Fact]
        public void Release_DropsSessionAndAllowsBeginAgain()
        {
            FakeKernelFactory factory = new FakeKernelFactory();
            GameplaySessionHost host = new GameplaySessionHost(factory);
            GameplayInitData init = new GameplayInitData(1, 1, 1);

            host.Begin(GameplayKernelType.Turn, in init);
            host.Release();

            Assert.False(host.HasActiveSession);

            host.Begin(GameplayKernelType.Turn, in init);
            Assert.True(host.HasActiveSession);
            Assert.Equal(2, factory.CreateCount);
        }

        [Fact]
        public void Current_ReflectsActiveSessionLifecycle()
        {
            FakeKernelFactory factory = new FakeKernelFactory();
            GameplaySessionHost host = new GameplaySessionHost(factory);
            GameplayInitData init = new GameplayInitData(2, 2, 2);

            Assert.Null(host.Current);

            IGameplaySession session = host.Begin(GameplayKernelType.Turn, in init);
            Assert.Same(session, host.Current);

            host.EndAndCollect();
            Assert.Null(host.Current);

            host.Begin(GameplayKernelType.Turn, in init);
            Assert.NotNull(host.Current);

            host.Release();
            Assert.Null(host.Current);
        }

        [Fact]
        public void EndAndCollect_WhenCollectResultThrows_PropagatesSameExceptionAndKeepsSession()
        {
            FakeKernelFactory factory = new FakeKernelFactory();
            GameplaySessionHost host = new GameplaySessionHost(factory);
            GameplayInitData init = new GameplayInitData(3, 3, 3);
            InvalidOperationException boom = new InvalidOperationException("collect failed on purpose");
            factory.Session.CollectException = boom;

            host.Begin(GameplayKernelType.Turn, in init);

            InvalidOperationException thrown =
                Assert.Throws<InvalidOperationException>(() => host.EndAndCollect());

            // 原样冒泡：不包装、不换类型。
            Assert.Same(boom, thrown);

            // 会话没有被提前丢弃，调用方还能决定 Release 还是继续等待结束。
            Assert.True(host.HasActiveSession);

            host.Release();
            Assert.False(host.HasActiveSession);
        }

        [Fact]
        public void EndAndCollect_WithUnfinishedTurnWorld_PropagatesAndKeepsSession()
        {
            TurnKernelFactory factory = new TurnKernelFactory();
            GameplaySessionHost host = new GameplaySessionHost(factory);
            GameplayInitData init = new GameplayInitData(1, 20241118, 2);

            host.Begin(GameplayKernelType.Turn, in init);

            InvalidOperationException thrown =
                Assert.Throws<InvalidOperationException>(() => host.EndAndCollect());

            // 具体实现抛的是 TurnWorld 自己的文案：宿主没有包装异常。
            Assert.Contains("尚未结束", thrown.Message);
            Assert.True(host.HasActiveSession);

            // 继续推进到结束再结算，仍然能正常出门。
            IGameplaySession session = factory.LastSession!;
            while (!session.IsFinished)
            {
                session.Step(1f);
            }

            GameplayResult result = host.EndAndCollect();
            Assert.True(result.IsVictory);
            Assert.Equal(GameplayKernelType.Turn, result.KernelType);
            Assert.False(host.HasActiveSession);
            Assert.Null(host.CurrentCartridgeId);
        }

        [Fact]
        public void Begin_WithCartridgeIdAndPayload_RoutesToRegistry()
        {
            GameplayCartridgeRegistry registry = new GameplayCartridgeRegistry();
            GameplayCartridgeId customId = new GameplayCartridgeId("CustomPuzzle");
            object payload = new object();
            FakeSession customSession = new FakeSession();
            GameplaySessionRequest capturedRequest = default;
            int createCount = 0;

            registry.Register(customId, (in GameplaySessionRequest request) =>
            {
                createCount++;
                capturedRequest = request;
                return customSession;
            });

            GameplaySessionHost host = new GameplaySessionHost(registry);
            GameplayInitData init = new GameplayInitData(11, 22, 3);

            IGameplaySession session = host.Begin(customId, in init, payload);

            Assert.Same(customSession, session);
            Assert.Equal(1, createCount);
            Assert.Equal(customId, host.CurrentCartridgeId);
            Assert.Same(payload, capturedRequest.Payload);
            Assert.Equal(11, capturedRequest.Init.LevelId);
        }

        [Fact]
        public void Begin_WithUnregisteredCartridgeAndLegacyFactory_FallsBackToLegacyEnum()
        {
            FakeKernelFactory factory = new FakeKernelFactory();
            GameplaySessionHost host = new GameplaySessionHost(factory);
            GameplayCartridgeId turnId = GameplayCartridgeId.FromKernelType(GameplayKernelType.Turn);
            GameplayInitData init = new GameplayInitData(5, 9, 2);

            IGameplaySession session = host.Begin(turnId, in init);

            Assert.Same(factory.Session, session);
            Assert.Equal(GameplayKernelType.Turn, factory.LastType);
            Assert.Equal(turnId, host.CurrentCartridgeId);
        }

        [Fact]
        public void Begin_WithCustomCartridgeAndLegacyFactory_ThrowsNotSupportedException()
        {
            FakeKernelFactory factory = new FakeKernelFactory();
            GameplaySessionHost host = new GameplaySessionHost(factory);
            GameplayCartridgeId customId = new GameplayCartridgeId("CustomGameMode");
            GameplayInitData init = new GameplayInitData(1, 2, 3);

            Assert.Throws<NotSupportedException>(() => host.Begin(customId, in init));
            Assert.False(host.HasActiveSession);
        }

        [Fact]
        public void CartridgeRegistry_RegisterDuplicateAndUnregister_FollowsContract()
        {
            GameplayCartridgeRegistry registry = new GameplayCartridgeRegistry();
            GameplayCartridgeId id = new GameplayCartridgeId("ArenaPlus");
            FakeSession session = new FakeSession();

            registry.Register(id, (in GameplaySessionRequest _) => session);
            Assert.True(registry.IsRegistered(id));
            Assert.Contains(id, registry.RegisteredIds);

            Assert.Throws<InvalidOperationException>(() =>
                registry.Register(id, (in GameplaySessionRequest _) => session));
            Assert.Throws<ArgumentException>(() =>
                registry.Register(default(GameplayCartridgeId), (in GameplaySessionRequest _) => session));

            Assert.True(registry.Unregister(id));
            Assert.False(registry.IsRegistered(id));
            Assert.False(registry.Unregister(id));
            Assert.Throws<InvalidOperationException>(() =>
                registry.Create(new GameplaySessionRequest(id, new GameplayInitData(1, 1, 1))));
        }

        // ── 假实现 ──────────────────────────────────────────────────────

        private sealed class FakeKernelFactory : IGameplayKernelFactory
        {
            public FakeSession Session { get; } = new FakeSession();

            public int CreateCount { get; private set; }

            public GameplayKernelType LastType { get; private set; }

            public int LastLevelId { get; private set; }

            public int LastRandomSeed { get; private set; }

            public int LastUnitCount { get; private set; }

            public IGameplaySession Create(GameplayKernelType type, in GameplayInitData init)
            {
                CreateCount++;
                LastType = type;
                LastLevelId = init.LevelId;
                LastRandomSeed = init.RandomSeed;
                LastUnitCount = init.UnitCount;
                return Session;
            }
        }

        private sealed class FakeSession : IGameplaySession
        {
            public FakeSession()
            {
                Result = new GameplayResult(
                    GameplayKernelType.Turn,
                    true,
                    3,
                    0,
                    Array.Empty<GameplayTag>(),
                    Array.Empty<LootItem>());
            }

            public GameplayResult Result { get; }

            public Exception? CollectException { get; set; }

            public int StepCount { get; private set; }

            public int CollectCount { get; private set; }

            public bool IsFinished => true;

            public void Step(float deltaSeconds)
            {
                StepCount++;
            }

            public GameplayResult CollectResult()
            {
                CollectCount++;

                if (CollectException != null)
                {
                    throw CollectException;
                }

                return Result;
            }
        }

        /// <summary>生产真实 <see cref="TurnWorld"/> 的工厂，用来验证真实内核的异常语义。</summary>
        private sealed class TurnKernelFactory : IGameplayKernelFactory
        {
            public IGameplaySession? LastSession { get; private set; }

            public IGameplaySession Create(GameplayKernelType type, in GameplayInitData init)
            {
                TurnWorld world = new TurnWorld(in init);
                LastSession = world;
                return world;
            }
        }
    }
}
