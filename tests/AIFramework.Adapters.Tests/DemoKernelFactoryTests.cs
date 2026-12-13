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
        [Fact]
        public void BuiltInCartridges_AllSixteenRegisteredAndCreatable()
        {
            var factory = new DemoKernelFactory(new NoOpSpatialQuery(), DemoKernelFactory.DefaultPhases());

            string[] ids =
            {
                "Turn", "Realtime", "CardBattle", "Match3", "Puzzle",
                "MineSweeper", "Tetris", "AutoChess", "BoardGame", "Monopoly", "Platformer",
                "Rhythm", "Roguelike", "Runner", "Tactics", "VisualNovel"
            };

            Assert.Equal(ids.Length, factory.RegisteredIds.Count);

            var init = new GameplayInitData(1, 2026, 2);
            foreach (string id in ids)
            {
                var cartridgeId = new GameplayCartridgeId(id);
                Assert.True(factory.IsRegistered(cartridgeId));

                object? payload = id == "VisualNovel"
                    ? new VisualNovelScriptPayload(new[]
                    {
                        new VisualNovelNode(0, VisualNovelNodeKind.End, "N", "End", -1, null, 0, 0)
                    })
                    : null;

                IGameplaySession session = factory.Create(new GameplaySessionRequest(cartridgeId, in init, payload));
                Assert.NotNull(session);
            }
        }

        [Fact]
        public void BuiltInCartridges_CustomPayloadsAndCustomCartridgeRegistration_WorkWithoutEnumChanges()
        {
            var factory = new DemoKernelFactory(new NoOpSpatialQuery(), DemoKernelFactory.DefaultPhases());
            var init = new GameplayInitData(1, 77, 1);

            IGameplaySession puzzle = factory.Create(new GameplaySessionRequest(
                new GameplayCartridgeId("Puzzle"),
                in init,
                new PuzzleCustomLevelPayload(new[] { "###", "#@#", "#$.", "###" }, "unit-test")));
            Assert.IsAssignableFrom<IPuzzleReadView>(puzzle);

            IGameplaySession rhythm = factory.Create(new GameplaySessionRequest(
                new GameplayCartridgeId("Rhythm"),
                in init,
                new RhythmLaunchOptions(autoPlay: true)));
            Assert.True(((IRhythmInput)rhythm).AutoPlay);

            Assert.Throws<ArgumentException>(() =>
                factory.Create(new GameplaySessionRequest(new GameplayCartridgeId("VisualNovel"), in init)));

            var customId = new GameplayCartridgeId("TowerDefenseExtra");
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
