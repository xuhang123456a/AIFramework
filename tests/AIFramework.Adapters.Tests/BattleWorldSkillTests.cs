using System;
using AIFramework.Adapters.Console;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Numerics;
using AIFramework.Contracts.Ports;
using AIFramework.Core.Gameplay;
using AIFramework.Core.Replay;
using AIFramework.Kernel.Realtime;
using Xunit;

namespace AIFramework.Adapters.Tests
{
    public sealed class BattleWorldSkillTests
    {
        private const float Dt = 1f / 60f;
        private static readonly GameplayTagMask Shield = GameplayTagMask.Empty.Add(GameplayTags.UnitShieldActive);

        private sealed class ManualClock : ITimeProvider
        {
            public double ElapsedSeconds { get; set; }
            public DateTime UtcNow => DateTime.UnixEpoch.AddSeconds(ElapsedSeconds);
        }

        private sealed class Construction
        {
            private readonly ITimeProvider _clock;
            private double _lastTick;

            public Construction(ITimeProvider clock)
            {
                _clock = clock;
                _lastTick = clock.ElapsedSeconds;
            }

            public double WorkSeconds { get; private set; }
            public bool Paused { get; set; }

            public void Tick()
            {
                double now = _clock.ElapsedSeconds;
                if (!Paused) WorkSeconds += now - _lastTick;
                _lastTick = now;
            }
        }

        [Theory]
        [InlineData(false, 5)]
        [InlineData(true, 2)]
        public void ClosingTemporaryBattle_PreservesIndependentConstructionPolicy(bool paused, int expectedWork)
        {
            var clock = new ManualClock { ElapsedSeconds = 10 };
            var building = new Construction(clock);
            clock.ElapsedSeconds += 2;
            building.Tick();
            building.Paused = paused;
            using var host = new GameplaySessionHost(new DemoKernelFactory(new MockSpatialWorld(), DemoKernelFactory.DefaultPhases()));
            var init = new GameplayInitData(1, 42, 2);
            using (var battle = host.BeginOwned(GameplayCartridgeId.Realtime, in init))
            {
                var world = Assert.IsType<BattleWorld>(battle.Session);
                Spawn(world, 0);
                Spawn(world, 10, false);
                for (int second = 0; second < 3; second++)
                {
                    clock.ElapsedSeconds++;
                    building.Tick();
                    for (int frame = 0; frame < 60; frame++) world.Step(Dt);
                }
                Assert.Equal(180, world.FrameId);
                Assert.False(world.IsFinished);
            }
            Assert.False(host.HasActiveSession);
            Assert.Equal(paused, building.Paused);
            Assert.Equal(expectedWork, building.WorkSeconds);
            clock.ElapsedSeconds++;
            building.Tick();
            Assert.Equal(expectedWork + (paused ? 0 : 1), building.WorkSeconds);
            building.Paused = false;
            clock.ElapsedSeconds += 4;
            building.Tick();
            building.Tick();
            Assert.Equal(paused ? 6 : 10, building.WorkSeconds);
        }

        private static BattleWorld Create(DemoKernelFactory factory)
        {
            var init = new GameplayInitData(1, 42, 3);
            return Assert.IsType<BattleWorld>(factory.Create(new GameplaySessionRequest(GameplayCartridgeId.Realtime, in init)));
        }

        private static UnitHandle Spawn(BattleWorld world, float x, bool shield = true) =>
            world.SpawnUnit(new Vec2(x, 0), 0.5f, 1, 100, shield ? Shield : GameplayTagMask.Empty);

        private static ProjectileHandle Fire(BattleWorld world, UnitHandle source, float x) =>
            world.SpawnProjectile(source, new Vec2(x, 0.8f), new Vec2(0, 0.01f), 1, GameplayTagMask.Empty);

        private static void Check(BattleWorld world, ProjectileHandle shot, UnitHandle owner, bool reflected)
        {
            Assert.True(world.TryGetProjectile(shot, out var view));
            Assert.Equal(owner, view.Owner);
            Assert.Equal(reflected, view.Tags.Has(GameplayTags.ProjReflected));
            Assert.Equal(reflected ? -0.01f : 0.01f, view.Velocity.Y);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void SeparateTargetsAndReplacement(bool reverse)
        {
            var factory = new DemoKernelFactory(new MockSpatialWorld(), DemoKernelFactory.DefaultPhases());
            var world = Create(factory);
            var first = Spawn(world, reverse ? 10 : 0);
            var second = Spawn(world, reverse ? 0 : 10);
            var a = reverse ? second : first;
            var b = reverse ? first : second;
            var c = Spawn(world, 20, false);
            var left = Fire(world, c, 0);
            var right = Fire(world, c, 10);
            var outside = Fire(world, a, 20);
            world.Step(Dt);
            Check(world, left, a, true);
            Check(world, right, b, true);
            Check(world, outside, a, false);

            var next = Fire(world, c, 0);
            world.Submit(new ReflectProjectileIntent(a, next));
            Assert.True(world.DespawnUnit(a));
            var replacement = Spawn(world, 0);
            Assert.Equal(a.Index, replacement.Index);
            Assert.NotEqual(a.Generation, replacement.Generation);
            Assert.False(world.DespawnUnit(a));
            world.Step(Dt);
            Check(world, next, replacement, true);
            Check(world, left, a, true);
            Assert.Equal(3, world.ReflectedCount);
        }

        [Theory]
        [InlineData(7)]
        [InlineData(8)]
        [InlineData(9)]
        public void OverlapAndReplay(int count)
        {
            var factory = new DemoKernelFactory(new MockSpatialWorld(), DemoKernelFactory.DefaultPhases());
            long[] Run()
            {
                var world = Create(factory);
                var first = Spawn(world, 0);
                Spawn(world, 0);
                var source = Spawn(world, 10, false);
                var shots = new ProjectileHandle[count];
                for (int i = 0; i < count; i++) shots[i] = Fire(world, source, 0);
                var frames = new long[12];
                for (int frame = 0; frame < frames.Length; frame++)
                {
                    world.Step(Dt);
                    Assert.Equal(Math.Min(8, count), world.ReflectedCount);
                    for (int i = 0; i < count; i++) Check(world, shots[i], i < 8 ? first : source, i < 8);
                    frames[frame] = StateFingerprint.Of(world, world);
                }
                Assert.NotEqual(frames[0], frames[11]);
                return frames;
            }

            Assert.Equal(Run(), Run());
        }

        private sealed class Accelerate : IStatefulSkillPhase
        {
            private int _ticks;
            public IStatefulSkillPhase CreateInstance() => new Accelerate();
            public void Reset() => _ticks = 0;
            public void Execute(in PhaseContext context, IIntentWriter writer) =>
                writer.Submit(new MoveIntent(context.Owner.Handle, new Vec2(++_ticks, 0)));
        }

        private static float X(BattleWorld world, UnitHandle unit)
        {
            Assert.True(world.TryGetUnit(unit, out var view));
            return view.Position.X;
        }

        [Fact]
        public void SamePrototype_IsolatedByWorldOwnerSlotAndGeneration()
        {
            var skill = new Accelerate();
            var factory = new DemoKernelFactory(new MockSpatialWorld(), new ISkillInteractionPhase[]
            {
                DemoKernelFactory.DefaultPhases()[0], skill, skill
            });
            var one = Create(factory);
            var two = Create(factory);
            var a = Spawn(one, 0);
            var b = Spawn(one, 10, false);
            var c = Spawn(two, 20);
            var d = Spawn(two, 30, false);
            var hit = Fire(one, b, 0);
            var miss = Fire(two, d, 0);
            one.Step(Dt);
            two.Step(Dt);
            Check(one, hit, a, true);
            Check(two, miss, d, false);
            Assert.Equal(2f, X(one, a));
            Assert.Equal(12f, X(one, b));
            Assert.Equal(22f, X(two, c));
            Assert.True(one.DespawnUnit(a));
            var replacement = Spawn(one, 0);
            two.Step(Dt);
            one.Step(Dt);
            Assert.Equal(2f, X(one, replacement));
            Assert.Equal(16f, X(one, b));
            Assert.Equal(26f, X(two, c));
        }

        [Fact]
        public void TwoShields_ThousandLiveFrames_AllocateNothing()
        {
            var world = Create(new DemoKernelFactory(new MockSpatialWorld(), DemoKernelFactory.DefaultPhases()));
            var a = Spawn(world, 0);
            var b = Spawn(world, 10);
            for (int i = 0; i < 32; i++) world.Step(Dt);
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
            {
                world.SpawnProjectile(a, new Vec2(10, 0.8f), new Vec2(0, 600), 1, GameplayTagMask.Empty);
                world.SpawnProjectile(b, new Vec2(0, 0.8f), new Vec2(0, 600), 1, GameplayTagMask.Empty);
                world.Step(Dt);
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            Assert.Equal(1032, world.FrameId);
            Assert.Equal(2000, world.ReflectedCount);
            Assert.Equal(0, allocated);
        }
    }
}
