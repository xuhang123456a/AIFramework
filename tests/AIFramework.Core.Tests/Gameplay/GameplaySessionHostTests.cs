using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AIFramework.Contracts.Gameplay;
using AIFramework.Core.Gameplay;
using Xunit;

namespace AIFramework.Core.Tests.Gameplay
{
    /// <summary>
    /// <see cref="GameplaySessionHost"/> 的进出门口契约：Begin 独占、EndAndCollect 结算即释放、
    /// 无会话结算抛异常、<c>CollectResult</c> 自身抛异常时"原样冒泡且不丢会话"，
    /// 以及会话身份的确定性分配与多宿主隔离。
    /// </summary>
    public sealed class GameplaySessionHostTests
    {
        private static readonly GameplayCartridgeId TestCartridge = new GameplayCartridgeId("TestGame");
        private static readonly GameplayCartridgeId AltCartridge = new GameplayCartridgeId("AltGame");

        private sealed class ScoreDetail { }
        private sealed class RouteDetail { }

        private sealed class ResultSession : IGameplaySession
        {
            private readonly Func<GameplayResult> _collect;
            private bool _collected;

            public ResultSession(Func<GameplayResult> collect) => _collect = collect;
            public bool IsFinished { get; private set; }
            public void Step(float deltaSeconds) => IsFinished = true;

            public GameplayResult CollectResult()
            {
                if (!IsFinished || _collected) throw new InvalidOperationException();
                _collected = true;
                return _collect();
            }
        }

        [Fact]
        public void IndependentCartridges_ReopenWithDistinctDetailsAndRejectLateCallbacks()
        {
            var registry = new GameplayCartridgeRegistry();
            var score = new GameplayCartridgeId("fixture.score");
            var route = new GameplayCartridgeId("fixture.route");
            registry.Register(score, (in GameplaySessionRequest request) =>
            {
                var id = request.SessionId;
                return new ResultSession(() => new GameplayResult(id, score, true, 1, new ScoreDetail()));
            });
            registry.Register(route, (in GameplaySessionRequest request) =>
            {
                var id = request.SessionId;
                return new ResultSession(() => new GameplayResult(id, route, true, 1, new RouteDetail()));
            });
            using var host = new GameplaySessionHost(registry);
            var init = new GameplayInitData(1, 7);
            using var first = host.BeginOwned(score, init);
            first.Session.Step(1);
            var result = first.EndAndCollect();
            Assert.True(result.TryGetDetail<ScoreDetail>(out _));
            Assert.False(result.TryGetDetail<RouteDetail>(out _));
            using var second = host.BeginOwned(route, init);
            Assert.Throws<ObjectDisposedException>(() => first.EndAndCollect());
            second.Session.Step(1);
            var next = second.EndAndCollect();
            Assert.NotEqual(result.SessionId, next.SessionId);
            Assert.True(next.TryGetDetail<RouteDetail>(out _));
            Assert.False(host.HasActiveSession);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ForeignResult_IsRejectedAfterCollectionAndDoesNotBlockReopen(bool wrongSession)
        {
            var registry = new GameplayCartridgeRegistry();
            var key = TestCartridge;
            var other = new GameplayCartridgeId("ForeignOther");
            registry.Register(key, (in GameplaySessionRequest request) =>
            {
                var id = request.SessionId;
                return new ResultSession(() => new GameplayResult(
                    wrongSession ? GameSessionId.None : id,
                    wrongSession ? key : other, true, 1));
            });
            using var host = new GameplaySessionHost(registry);
            var init = new GameplayInitData(1, 7);
            using var lease = host.BeginOwned(key, init);
            lease.Session.Step(1);
            Assert.Throws<InvalidOperationException>(() => lease.EndAndCollect());
            Assert.False(host.HasActiveSession);
            using var reopened = host.BeginOwned(key, init);
            Assert.True(reopened.IsCurrent);
        }

        [Fact]
        public void Factory_ReentrantBeginCannotReplaceAnotherLease_AndFailureAllowsRetry()
        {
            var registry = new GameplayCartridgeRegistry();
            using var host = new GameplaySessionHost(registry);
            var init = new GameplayInitData(1, 7);
            var other = new GameplayCartridgeId("other");
            registry.Register(other, (in GameplaySessionRequest _) => new FakeSession());
            registry.Register(TestCartridge, (in GameplaySessionRequest _) =>
                host.BeginOwned(other, init).Session);

            Assert.Throws<InvalidOperationException>(() => host.BeginOwned(TestCartridge, init));
            Assert.False(host.HasActiveSession);
            Assert.Equal(GameSessionId.None, host.CurrentSessionId);
            using var lease = host.BeginOwned(other, init);
            Assert.IsType<FakeSession>(lease.Session);
        }

        [Fact]
        public void Factory_DisposingHostCannotPublishSessionAfterDisposal()
        {
            var registry = new GameplayCartridgeRegistry();
            var host = new GameplaySessionHost(registry);
            registry.Register(TestCartridge, (in GameplaySessionRequest _) =>
            {
                host.Dispose();
                return new FakeSession();
            });
            var init = new GameplayInitData(1, 7);
            Assert.Throws<ObjectDisposedException>(() => host.BeginOwned(TestCartridge, init));
            Assert.False(host.HasActiveSession);
        }

        [Fact]
        public void Factory_NullSessionCannotBeReportedAsCreated()
        {
            var registry = new GameplayCartridgeRegistry();
            registry.Register(TestCartridge, (in GameplaySessionRequest _) => null!);
            var request = new GameplaySessionRequest(TestCartridge, new GameplayInitData(1, 7));
            Assert.Throws<InvalidOperationException>(() => registry.TryCreate(request, out _));
            using var host = new GameplaySessionHost(registry);
            Assert.Throws<InvalidOperationException>(() => host.BeginOwned(request));
            Assert.Equal(GameSessionId.None, host.CurrentSessionId);
        }

        [Fact]
        public void LateCallbacks_CannotReleaseOrCollectReusedSession()
        {
            var factory = new FakeRegistryFactory();
            var host = new GameplaySessionHost(factory);
            var init = new GameplayInitData(1, 7);
            var old = host.BeginOwned(TestCartridge, in init);
            var first = old.Session;
            Action cancelled = old.Dispose;
            Action loaded = () => { if (old.IsCurrent) old.Session.Step(1); };
            old.Dispose();
            using var current = host.BeginOwned(TestCartridge, in init);
            Assert.Same(first, current.Session);
            cancelled();
            loaded();
            old.Dispose();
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
            var factory = new FakeRegistryFactory();
            var host = new GameplaySessionHost(factory);
            var request = new GameplaySessionRequest(TestCartridge, new GameplayInitData(1, 7));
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
            Assert.Equal(GameSessionId.None, host.CurrentSessionId);
            Assert.Throws<ObjectDisposedException>(() => owner.EndAndCollect());
            using var next = host.BeginOwned(in request);
            owner.Dispose();
            Assert.Same(next.Session, host.Current);
        }

        [Fact]
        public void HostShutdown_InvalidatesLeaseAndPreventsLateBegin()
        {
            var host = new GameplaySessionHost(new TurnCartridgeRegistry());
            var init = new GameplayInitData(1, 7);
            using var owner = host.BeginOwned(TestCartridge, in init);
            host.Dispose();
            host.Dispose();
            Assert.False(owner.IsCurrent);
            Assert.False(host.HasActiveSession);
            Assert.Throws<ObjectDisposedException>(() => host.BeginOwned(TestCartridge, in init));
        }

        [Fact]
        public void BeginOwned_CreatesSessionAndForwardsInitDataToFactory()
        {
            FakeRegistryFactory factory = new FakeRegistryFactory();
            GameplaySessionHost host = new GameplaySessionHost(factory);
            GameplayInitData init = new GameplayInitData(7, 123456);

            Assert.False(host.HasActiveSession);

            using GameplaySessionHost.Lease lease = host.BeginOwned(TestCartridge, in init);

            Assert.Same(factory.Session, lease.Session);
            Assert.True(host.HasActiveSession);
            Assert.Equal(1, factory.CreateCount);
            Assert.Equal(TestCartridge, factory.LastCartridgeId);
            Assert.Equal(7, factory.LastLevelId);
            Assert.Equal(123456, factory.LastRandomSeed);
            // 宿主按作用域序列分配会话身份，并把有效身份透传给卡带创建器。
            Assert.True(factory.LastSessionId.IsValid);
            Assert.Equal(1UL, factory.LastSessionId.Value & 0xFFFFFFFFUL);
            Assert.Equal(factory.LastSessionId, host.CurrentSessionId);
        }

        [Fact]
        public void BeginOwned_WhileSessionIsActive_ThrowsWithoutTouchingFactory()
        {
            FakeRegistryFactory factory = new FakeRegistryFactory();
            GameplaySessionHost host = new GameplaySessionHost(factory);
            GameplayInitData init = new GameplayInitData(1, 1);

            using var lease = host.BeginOwned(TestCartridge, in init);
            Assert.Throws<InvalidOperationException>(() => host.BeginOwned(TestCartridge, in init));

            Assert.Equal(1, factory.CreateCount);
            Assert.True(host.HasActiveSession);
        }

        [Fact]
        public void EndAndCollect_ReturnsResultAndClearsActiveSession()
        {
            FakeRegistryFactory factory = new FakeRegistryFactory();
            GameplaySessionHost host = new GameplaySessionHost(factory);
            GameplayInitData init = new GameplayInitData(2, 2);

            using (var lease = host.BeginOwned(TestCartridge, in init))
            {
                GameplayResult result = lease.EndAndCollect();

                Assert.Same(factory.Session.Result, result);
                Assert.False(host.HasActiveSession);
                Assert.Equal(1, factory.Session.CollectCount);
            }

            // 结算后可以再开新局。
            using var next = host.BeginOwned(TestCartridge, in init);
            Assert.True(host.HasActiveSession);
            Assert.Equal(2, factory.CreateCount);
        }

        [Fact]
        public void LeaseDispose_DropsSessionAndAllowsBeginAgain()
        {
            FakeRegistryFactory factory = new FakeRegistryFactory();
            GameplaySessionHost host = new GameplaySessionHost(factory);
            GameplayInitData init = new GameplayInitData(1, 1);

            var lease = host.BeginOwned(TestCartridge, in init);
            lease.Dispose();

            Assert.False(host.HasActiveSession);
            Assert.Throws<ObjectDisposedException>(() => lease.EndAndCollect());

            using var next = host.BeginOwned(TestCartridge, in init);
            Assert.True(host.HasActiveSession);
            Assert.Equal(2, factory.CreateCount);
        }

        [Fact]
        public void Current_ReflectsActiveSessionLifecycle()
        {
            FakeRegistryFactory factory = new FakeRegistryFactory();
            GameplaySessionHost host = new GameplaySessionHost(factory);
            GameplayInitData init = new GameplayInitData(2, 2);

            Assert.Null(host.Current);

            using (var first = host.BeginOwned(TestCartridge, in init))
            {
                Assert.Same(first.Session, host.Current);
                first.EndAndCollect();
                Assert.Null(host.Current);
            }

            using (var second = host.BeginOwned(TestCartridge, in init))
            {
                Assert.NotNull(host.Current);
                second.Dispose();
                Assert.Null(host.Current);
            }
        }

        [Fact]
        public void EndAndCollect_WhenCollectResultThrows_PropagatesSameExceptionAndKeepsSession()
        {
            FakeRegistryFactory factory = new FakeRegistryFactory();
            GameplaySessionHost host = new GameplaySessionHost(factory);
            GameplayInitData init = new GameplayInitData(3, 3);
            InvalidOperationException boom = new InvalidOperationException("collect failed on purpose");
            factory.Session.CollectException = boom;

            using var lease = host.BeginOwned(TestCartridge, in init);

            InvalidOperationException thrown =
                Assert.Throws<InvalidOperationException>(() => lease.EndAndCollect());

            // 原样冒泡：不包装、不换类型。
            Assert.Same(boom, thrown);

            // 会话没有被提前丢弃，调用方还能决定 Dispose 还是继续等待结束。
            Assert.True(host.HasActiveSession);

            lease.Dispose();
            Assert.False(host.HasActiveSession);
        }

        [Fact]
        public void EndAndCollect_WithUnfinishedTurnWorld_PropagatesAndKeepsSession()
        {
            TurnCartridgeRegistry factory = new TurnCartridgeRegistry();
            GameplaySessionHost host = new GameplaySessionHost(factory);
            GameplayInitData init = new GameplayInitData(1, 20241118);

            using var lease = host.BeginOwned(TestCartridge, in init);

            InvalidOperationException thrown =
                Assert.Throws<InvalidOperationException>(() => lease.EndAndCollect());

            // 具体实现抛的是 TurnWorld 自己的文案：宿主没有包装异常。
            Assert.Contains("尚未结束", thrown.Message);
            Assert.True(host.HasActiveSession);

            // 继续推进到结束再结算，仍然能正常出门。
            IGameplaySession session = lease.Session;
            while (!session.IsFinished)
            {
                session.Step(1f);
            }

            GameplayResult result = lease.EndAndCollect();
            Assert.True(result.IsVictory);
            Assert.Equal(TestCartridge, result.CartridgeId);
            Assert.False(host.HasActiveSession);
            Assert.Null(host.CurrentCartridgeId);
            Assert.Equal(GameSessionId.None, host.CurrentSessionId);
        }

        [Fact]
        public void BeginOwned_WithCartridgeIdAndPayload_RoutesToRegistry()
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
            GameplayInitData init = new GameplayInitData(11, 22);

            using var lease = host.BeginOwned(customId, in init, payload);

            Assert.Same(customSession, lease.Session);
            Assert.Equal(1, createCount);
            Assert.Equal(customId, host.CurrentCartridgeId);
            Assert.Same(payload, capturedRequest.Payload);
            Assert.Equal(11, capturedRequest.Init.LevelId);
            Assert.True(capturedRequest.SessionId.IsValid);
            Assert.Equal(capturedRequest.SessionId, host.CurrentSessionId);
        }

        [Fact]
        public void BeginOwned_WithUnregisteredCartridge_ThrowsAndLeavesHostIdle()
        {
            GameplayCartridgeRegistry registry = new GameplayCartridgeRegistry();
            GameplaySessionHost host = new GameplaySessionHost(registry);
            GameplayInitData init = new GameplayInitData(5, 9);

            Assert.Throws<InvalidOperationException>(() => host.BeginOwned(TestCartridge, in init));
            Assert.False(host.HasActiveSession);
            Assert.Null(host.Current);
            Assert.Equal(GameSessionId.None, host.CurrentSessionId);
        }

        [Fact]
        public void BeginOwned_AllocatesDeterministicIncreasingSessionIds()
        {
            var factory = new FakeRegistryFactory();
            var host = new GameplaySessionHost(factory, hostScopeId: 7u);
            GameplayInitData init = new GameplayInitData(1, 1);

            // 无活跃会话时宿主尚未分配任何身份。
            Assert.Equal(GameSessionId.None, host.CurrentSessionId);
            Assert.False(host.CurrentSessionId.IsValid);

            ulong[] expected = { (7UL << 32) | 1UL, (7UL << 32) | 2UL, (7UL << 32) | 3UL };
            for (int i = 0; i < expected.Length; i++)
            {
                using var lease = host.BeginOwned(TestCartridge, in init);
                Assert.NotNull(lease.Session);
                Assert.Equal(new GameSessionId(expected[i]), host.CurrentSessionId);
                Assert.Equal(new GameSessionId(expected[i]), factory.LastSessionId);
                Assert.Equal(expected[i], host.CurrentSessionId.Value);
                Assert.True(host.CurrentSessionId.IsValid);
                lease.EndAndCollect();
            }

            // 释放 / 结算后回到 None，但序列继续递增、不回收旧 ID。
            Assert.Equal(GameSessionId.None, host.CurrentSessionId);
            using var fourth = host.BeginOwned(TestCartridge, in init);
            Assert.Equal(new GameSessionId((7UL << 32) | 4UL), host.CurrentSessionId);
        }

        [Fact]
        public void TwoIndependentHosts_AllocateNonCollidingDefaultSessionIds()
        {
            var hostA = new GameplaySessionHost(new FakeRegistryFactory());
            var hostB = new GameplaySessionHost(new FakeRegistryFactory());
            GameplayInitData init = new GameplayInitData(1, 1);

            using var leaseA = hostA.BeginOwned(TestCartridge, in init);
            using var leaseB = hostB.BeginOwned(TestCartridge, in init);

            Assert.True(hostA.CurrentSessionId.IsValid);
            Assert.True(hostB.CurrentSessionId.IsValid);
            Assert.NotEqual(hostA.CurrentSessionId, hostB.CurrentSessionId);
        }

        [Fact]
        public void ExplicitSessionId_IsHonoredAndDoesNotConsumeAllocatedSequence()
        {
            var factory = new FakeRegistryFactory();
            var host = new GameplaySessionHost(factory, hostScopeId: 9u);
            GameplayInitData init = new GameplayInitData(1, 1);
            GameSessionId explicitId = new GameSessionId(777UL);

            using (var explicitLease = host.BeginOwned(TestCartridge, in init, null, explicitId))
            {
                Assert.Equal(explicitId, host.CurrentSessionId);
                Assert.Equal(explicitId, factory.LastSessionId);
            }

            // 宿主分配序列不受显式身份影响：下一局仍为该宿主的首个序号。
            using var next = host.BeginOwned(TestCartridge, in init);
            Assert.Equal(new GameSessionId((9UL << 32) | 1UL), host.CurrentSessionId);
        }

        [Fact]
        public void LeaseSessionId_MatchesHostAndCollectResult()
        {
            var factory = new FakeRegistryFactory();
            var host = new GameplaySessionHost(factory, hostScopeId: 11u);
            GameplayInitData init = new GameplayInitData(1, 7);

            using (var owner = host.BeginOwned(TestCartridge, in init))
            {
                Assert.True(owner.IsCurrent);
                Assert.Equal(host.CurrentSessionId, owner.SessionId);
                Assert.Equal(new GameSessionId((11UL << 32) | 1UL), owner.SessionId);

                // Create 时透传给卡带的身份、Lease 暴露的身份、宿主当前身份三处一致。
                Assert.Equal(owner.SessionId, factory.LastSessionId);

                GameSessionId leased = owner.SessionId;
                factory.Session.CollectException = null;
                GameplayResult result = owner.EndAndCollect();

                Assert.Equal(leased, result.SessionId);
                Assert.Equal(GameSessionId.None, host.CurrentSessionId);
                Assert.False(owner.IsCurrent);
            }

            Assert.Equal(GameSessionId.None, host.CurrentSessionId);

            // 真实内核：TurnWorld 把宿主分配的身份原样带进结算报告。
            using var realHost = new GameplaySessionHost(new TurnCartridgeRegistry());
            using var lease = realHost.BeginOwned(TestCartridge, in init);
            IGameplaySession turn = lease.Session;
            while (!turn.IsFinished)
            {
                turn.Step(1f);
            }

            GameSessionId realLeaseId = lease.SessionId;
            GameplayResult realResult = lease.EndAndCollect();
            Assert.Equal(realLeaseId, realResult.SessionId);
            Assert.True(realResult.SessionId.IsValid);
            Assert.Equal(TestCartridge, realResult.CartridgeId);
        }

        [Fact]
        public void TwoIndependentHosts_ConcurrentSessions_DoNotCrosstalk()
        {
            var factoryA = new FakeRegistryFactory();
            var factoryB = new FakeRegistryFactory();
            var hostA = new GameplaySessionHost(factoryA);
            var hostB = new GameplaySessionHost(factoryB);
            GameplayInitData initA = new GameplayInitData(1, 11);
            GameplayInitData initB = new GameplayInitData(2, 22);

            using var leaseA = hostA.BeginOwned(TestCartridge, in initA);
            using var leaseB = hostB.BeginOwned(TestCartridge, in initB);

            // 两个独立宿主拥有各自作用域前缀，默认会话身份绝不碰撞且均从各自序列 1 开始。
            Assert.True(leaseA.SessionId.IsValid);
            Assert.True(leaseB.SessionId.IsValid);
            Assert.NotEqual(leaseA.SessionId, leaseB.SessionId);
            Assert.Equal(1UL, leaseA.SessionId.Value & 0xFFFFFFFFUL);
            Assert.Equal(1UL, leaseB.SessionId.Value & 0xFFFFFFFFUL);
            Assert.Same(factoryA.Session, hostA.Current);
            Assert.Same(factoryB.Session, hostB.Current);
            Assert.NotSame(hostA.Current, hostB.Current);

            GameSessionId leaseBId = leaseB.SessionId;
            GameSessionId leaseAId = leaseA.SessionId;
            GameplayResult resultB = leaseB.EndAndCollect();
            Assert.Equal(leaseBId, resultB.SessionId);
            Assert.True(hostA.HasActiveSession);
            Assert.True(leaseA.IsCurrent);
            Assert.False(hostB.HasActiveSession);
            Assert.False(leaseB.IsCurrent);

            // 此时 A 再开新局必须被拒绝（A 仍被占用）。
            Assert.Throws<InvalidOperationException>(() => hostA.BeginOwned(TestCartridge, in initA));
            Assert.Equal(1, factoryA.CreateCount);

            // B 继续推进自己的序列，A 的序列不受影响。
            using var leaseB2 = hostB.BeginOwned(TestCartridge, in initB);
            GameSessionId secondBId = leaseB2.SessionId;
            Assert.Equal(leaseBId.Value + 1UL, secondBId.Value);
            Assert.Equal(leaseAId, hostA.CurrentSessionId);

            GameplayResult resultA = leaseA.EndAndCollect();
            Assert.Equal(leaseAId, resultA.SessionId);
            Assert.Same(factoryA.Session.Result, resultA);
            Assert.False(hostA.HasActiveSession);
            Assert.True(hostB.HasActiveSession);
            Assert.Equal(secondBId, hostB.CurrentSessionId);
        }

        [Fact]
        public void TwoIndependentHosts_RealRegistryStateIsolation()
        {
            GameplayCartridgeRegistry registryA = new GameplayCartridgeRegistry();
            GameplayCartridgeRegistry registryB = new GameplayCartridgeRegistry();
            var mineSweeperId = AltCartridge;
            registryA.Register(mineSweeperId, (in GameplaySessionRequest r) =>
            {
                GameSessionId sid = r.SessionId;
                return new ResultSession(() => new GameplayResult(sid, mineSweeperId, true, 1));
            });
            registryB.Register(TestCartridge, (in GameplaySessionRequest r) =>
                new SteppedSession(r.SessionId, TestCartridge));

            var hostA = new GameplaySessionHost(registryA);
            var hostB = new GameplaySessionHost(registryB);
            GameplayInitData initA = new GameplayInitData(1, 1);
            GameplayInitData initB = new GameplayInitData(2, 2);

            using var leaseA = hostA.BeginOwned(mineSweeperId, in initA);
            using var leaseB = hostB.BeginOwned(TestCartridge, in initB);

            Assert.True(leaseA.SessionId.IsValid);
            Assert.True(leaseB.SessionId.IsValid);
            Assert.Equal(leaseA.SessionId, hostA.CurrentSessionId);
            Assert.NotEqual(leaseA.SessionId, leaseB.SessionId);
            Assert.Equal(mineSweeperId, hostA.CurrentCartridgeId);
            Assert.Equal(TestCartridge, hostB.CurrentCartridgeId);
            Assert.NotEqual(hostA.CurrentCartridgeId, hostB.CurrentCartridgeId);
            Assert.IsType<ResultSession>(hostA.Current);
            Assert.IsType<SteppedSession>(hostB.Current);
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
                registry.Create(new GameplaySessionRequest(id, new GameplayInitData(1, 1))));
        }

        // ── 假实现 ──────────────────────────────────────────────────────

        /// <summary>用委托包一层 <see cref="GameplayCartridgeRegistry"/>，记录宿主透传过来的请求并返回固定假会话。</summary>
        private sealed class FakeRegistryFactory : IGameplayCartridgeRegistry
        {
            private readonly GameplayCartridgeRegistry _inner = new GameplayCartridgeRegistry();

            public FakeRegistryFactory()
            {
                _inner.Register(TestCartridge, (in GameplaySessionRequest request) =>
                {
                    LastSessionId = request.SessionId;
                    return Record(request.SessionId);
                });
            }

            public FakeSession Session { get; } = new FakeSession();

            public int CreateCount { get; private set; }

            public GameplayCartridgeId LastCartridgeId { get; private set; }

            public GameSessionId LastSessionId { get; private set; }

            public int LastLevelId { get; private set; }

            public int LastRandomSeed { get; private set; }

            public IReadOnlyCollection<GameplayCartridgeId> RegisteredIds => _inner.RegisteredIds;

            public void Register(GameplayCartridgeId id, GameplaySessionCreator creator) => _inner.Register(id, creator);

            public void Register(IGameplayCartridgeProvider provider) => _inner.Register(provider);

            public bool Unregister(GameplayCartridgeId id) => _inner.Unregister(id);

            public bool IsRegistered(GameplayCartridgeId id) => _inner.IsRegistered(id);

            public bool TryCreate(in GameplaySessionRequest request, out IGameplaySession? session)
                => _inner.TryCreate(in request, out session);

            public IGameplaySession Create(in GameplaySessionRequest request)
            {
                CreateCount++;
                LastCartridgeId = request.CartridgeId;
                LastSessionId = request.SessionId;
                LastLevelId = request.Init.LevelId;
                LastRandomSeed = request.Init.RandomSeed;
                return Record(request.SessionId);
            }

            private IGameplaySession Record(GameSessionId sessionId)
            {
                LastSessionId = sessionId;
                Session.Bind(sessionId);
                return Session;
            }
        }

        private sealed class FakeSession : IGameplaySession
        {
            /// <summary>卡带创建时绑定的会话身份；与结果对象的身份保持一致。</summary>
            public GameSessionId BoundSessionId { get; private set; }

            /// <summary>构造时按绑定身份生成的结算报告（同一实例稳定返回）。</summary>
            public GameplayResult Result { get; private set; }

            public FakeSession()
            {
                BoundSessionId = GameSessionId.None;
                Result = CreateResult(GameSessionId.None);
            }

            public void Bind(GameSessionId sessionId)
            {
                BoundSessionId = sessionId;
                Result = CreateResult(sessionId);
            }

            private static GameplayResult CreateResult(GameSessionId sessionId)
            {
                return new GameplayResult(
                    sessionId,
                    TestCartridge,
                    true,
                    3,
                    new CombatOutcome(0, Array.Empty<GameplayTag>(), Array.Empty<LootItem>()));
            }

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

        private sealed class SteppedSession : IGameplaySession
        {
            private readonly GameSessionId _sessionId;
            private readonly GameplayCartridgeId _cartridgeId;
            private int _steps;
            private bool _collected;

            public SteppedSession(GameSessionId sessionId, GameplayCartridgeId cartridgeId)
            {
                _sessionId = sessionId;
                _cartridgeId = cartridgeId;
            }

            public bool IsFinished => _steps >= 2;

            public void Step(float deltaSeconds) => _steps++;

            public GameplayResult CollectResult()
            {
                if (!IsFinished) throw new InvalidOperationException("对局尚未结束。");
                if (_collected) throw new InvalidOperationException("已结算。");
                _collected = true;
                return new GameplayResult(_sessionId, _cartridgeId, true, _steps);
            }
        }

        /// <summary>生产两步会话的卡带注册表，用来验证未结束结算时的异常透传语义。</summary>
        private sealed class TurnCartridgeRegistry : IGameplayCartridgeRegistry
        {
            private readonly GameplayCartridgeRegistry _inner = new GameplayCartridgeRegistry();

            public TurnCartridgeRegistry()
            {
                _inner.Register(TestCartridge, (in GameplaySessionRequest request) =>
                {
                    var session = new SteppedSession(request.SessionId, request.CartridgeId);
                    LastSession = session;
                    return session;
                });
            }

            public IGameplaySession? LastSession { get; private set; }

            public IReadOnlyCollection<GameplayCartridgeId> RegisteredIds => _inner.RegisteredIds;

            public void Register(GameplayCartridgeId id, GameplaySessionCreator creator) => _inner.Register(id, creator);

            public void Register(IGameplayCartridgeProvider provider) => _inner.Register(provider);

            public bool Unregister(GameplayCartridgeId id) => _inner.Unregister(id);

            public bool IsRegistered(GameplayCartridgeId id) => _inner.IsRegistered(id);

            public bool TryCreate(in GameplaySessionRequest request, out IGameplaySession? session)
                => _inner.TryCreate(in request, out session);

            public IGameplaySession Create(in GameplaySessionRequest request)
            {
                IGameplaySession session = _inner.Create(in request);
                LastSession = session;
                return session;
            }
        }
    }
}
