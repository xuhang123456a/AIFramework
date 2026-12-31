using System;
using AIFramework.Adapters.Console;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Gameplay.Turn;
using AIFramework.Contracts.Numerics;
using Xunit;

namespace AIFramework.Adapters.Tests
{
    public sealed class DemoKernelFactoryTests
    {
        [Theory]
        [InlineData("Turn")]
        [InlineData("Realtime")]
        [InlineData("MineSweeper")]
        public void GeneratedCartridges_RejectForeignPayloadAndAllowRetry(string id)
        {
            var factory = new DemoKernelFactory(new NoOpSpatialQuery(), DemoKernelFactory.DefaultPhases());
            using var host = new AIFramework.Core.Gameplay.GameplaySessionHost(factory);
            var key = new GameplayCartridgeId(id);
            var init = new GameplayInitData(1, 77, 2);
            var invalid = new GameplaySessionRequest(key, in init, new object());
            var error = Assert.Throws<ArgumentException>(() => host.BeginOwned(invalid));
            Assert.Contains(id, error.Message);
            Assert.False(host.HasActiveSession);
            Assert.Equal(GameSessionId.None, host.CurrentSessionId);
            Assert.Throws<ArgumentException>(() => factory.TryCreate(invalid, out _));
            using var lease = host.BeginOwned(key, init);
            Assert.True(lease.IsCurrent);
        }

        [Fact]
        public void BuiltInCartridges_BaselineRegisteredAndCreatable()
        {
            var factory = new DemoKernelFactory(new NoOpSpatialQuery(), DemoKernelFactory.DefaultPhases());

            string[] ids =
            {
                "Turn", "Realtime", "MineSweeper"
            };

            var phases = DemoKernelFactory.DefaultPhases();
            Assert.Contains(phases, p => p is AIFramework.Features.HeroC_Shield.ShieldReflectSkillStep);
            Assert.NotSame(phases[0], DemoKernelFactory.DefaultPhases()[0]);

            var init = new GameplayInitData(1, 2026, 2);
            foreach (string id in ids)
            {
                var cartridgeId = new GameplayCartridgeId(id);
                Assert.True(factory.IsRegistered(cartridgeId));

                IGameplaySession session = factory.Create(new GameplaySessionRequest(cartridgeId, in init));
                Assert.NotNull(session);
            }
        }

        [Fact]
        public void BuiltInCartridges_CustomPayloadsAndCustomCartridgeRegistration_WorkWithoutEnumChanges()
        {
            var factory = new DemoKernelFactory(new NoOpSpatialQuery(), DemoKernelFactory.DefaultPhases());
            var init = new GameplayInitData(1, 77, 1);

            IGameplaySession mineSweeper = factory.Create(new GameplaySessionRequest(
                new GameplayCartridgeId("MineSweeper"),
                in init,
                new MineSweeperSetupPayload(rows: 9, cols: 9, mineCount: 10)));
            var view = Assert.IsAssignableFrom<IMineSweeperReadView>(mineSweeper);
            Assert.Equal(9, view.Rows);
            Assert.Equal(9, view.Cols);
            Assert.Equal(10, view.MineCount);

            var customId = new GameplayCartridgeId("CustomGameExtra");
            factory.Register(customId, (in GameplaySessionRequest req) =>
                factory.Create(new GameplaySessionRequest(new GameplayCartridgeId("Turn"), req.Init)));
            Assert.True(factory.IsRegistered(customId));
            Assert.NotNull(factory.Create(new GameplaySessionRequest(customId, in init)));
        }

        private sealed class NoOpSpatialQuery : ISpatialQuery
        {
            public int QueryCircle(in Vec2 center, float radius, Span<UnitHandle> results) => 0;
            public int QueryProjectilesCircle(in Vec2 center, float radius, Span<ProjectileHandle> results) => 0;
        }
    }
}
