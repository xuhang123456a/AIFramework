using System;
using AIFramework.Contracts.Ai;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Numerics;
using AIFramework.Core.Ai;
using AIFramework.Kernel.Realtime;
using AIFramework.Features.Arena;
using Xunit;

namespace AIFramework.Features.Tests.Arena
{
    public sealed class ArenaRulesTests
    {
        private const float StepSeconds = 1f / 60f;

        [Theory]
        [InlineData(1, 1200)]
        [InlineData(3, 1200)]
        [InlineData(4, 1600)]
        [InlineData(10, 4000)]
        public void Budget_PreservesShortRunsAndScalesLongRuns(int waves, int budget)
        {
            Assert.Equal(budget, ArenaRules.FrameBudget(waves));
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(int.MaxValue)]
        public void Budget_RejectsInvalidOrOverflowingWaveCount(int waves)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => ArenaRules.FrameBudget(waves));
        }

        [Fact]
        public void NextWave_RequiresBothClearAndInterval_WithoutDelayingVictory()
        {
            var waves = new[] { new WaveSpec(1, 0.35f), new WaveSpec(1, 0.35f, 950) };
            var script = new ArenaReplayScript(42, 2, waves);
            waves[1] = default;
            int start = script.NextWaveStartFrame(1, 100, StepSeconds);
            Assert.Equal(157, start);

            BattleWorld world = CreateWorld();
            UnitHandle hero = ArenaRules.DeployWave(world, 1, 0.35f);
            Assert.Null(ArenaRules.EvaluateCompletion(world, hero, 1, 2, start, start));
            UnitHandle enemy = ((IUnitWorldReadView)world)[1].Handle;
            world.Submit(new DamageIntent(hero, enemy, 100, 0));
            world.Step(0f);
            ArenaField field = ArenaRules.ReadField(world, hero);
            Assert.Null(ArenaRules.EvaluateCompletion(world, hero, 1, 2, start - 1, start));
            Assert.True(ArenaRules.EvaluateCompletion(world, hero, 1, 2, start, start));
            Assert.Equal(ArenaWaveOutcome.NextWave, ArenaRules.ResolveWave(in field, 1, 2, start + 1, start));
            Assert.Equal(ArenaWaveOutcome.Victory, ArenaRules.ResolveWave(in field, 2, 2, start - 1, start));
            Assert.Equal(ArenaWaveOutcome.Timeout, ArenaRules.ResolveWave(in field, 1, 2, 1200, 1200));
        }

        [Fact]
        public void SpawnInterval_RoundsUpAndNeverExtendsBudget()
        {
            var script = new ArenaReplayScript(42, 2, new[] { new WaveSpec(1, 0.35f), new WaveSpec(2, 0.35f, 901) });
            Assert.Equal(55, script.NextWaveStartFrame(1, 0, StepSeconds));
            Assert.Equal(1200, script.NextWaveStartFrame(1, 1199, StepSeconds));
            Assert.Equal(100, script.NextWaveStartFrame(2, 100, StepSeconds));
            Assert.Throws<ArgumentOutOfRangeException>(() => script.NextWaveStartFrame(1, 0, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new WaveSpec(1, 0.35f, -1));
        }

        [Fact]
        public void TenWaves_ShareBudgetUntilFinalFrame_AndReplayWithoutTruncation()
        {
            BattleWorld world = CreateWorld();
            UnitHandle hero = ArenaRules.DeployWave(world, 2, 0.35f);
            ArenaField field = ArenaRules.ReadField(world, hero);
            var recorder = new ArenaRecorder(new ArenaReplayScript(42, 10, new WaveSpec[10]));
            for (int frame = 1; frame <= 4000; frame++)
            {
                ArenaWaveOutcome outcome = ArenaRules.ResolveWave(in field, 10, 10, frame);
                Assert.Equal(frame == 4000 ? ArenaWaveOutcome.Timeout : ArenaWaveOutcome.Continue, outcome);
                recorder.RecordFrame(frame, outcome);
            }

            Assert.False(recorder.DroppedFrames);
            Assert.Equal(4000, recorder.FrameCount);
            var verifier = new ArenaReplayVerifier(recorder);
            for (int frame = 1; frame <= 4000; frame++)
            {
                Assert.True(verifier.PushFrame(frame, frame == 4000 ? ArenaWaveOutcome.Timeout : ArenaWaveOutcome.Continue));
            }
            Assert.True(verifier.IsComplete);
            Assert.True(verifier.IsMatch);
        }

        [Fact]
        public void DeployWave_CreatesShieldedProtagonistAndAnInwardShotPerEnemy()
        {
            BattleWorld world = CreateWorld();
            UnitHandle protagonist = ArenaRules.DeployWave(world, 3, 0.35f);
            IUnitWorldReadView units = world;
            IProjectileWorldReadView projectiles = world;
            ArenaField field = ArenaRules.ReadField(units, protagonist);

            Assert.Equal(protagonist, units[0].Handle);
            Assert.True(units[0].Tags.Has(GameplayTags.UnitShieldActive));
            Assert.Equal(ArenaRules.ProtagonistHp, field.ProtagonistHp);
            Assert.Equal(3, field.AliveEnemies);
            Assert.Equal(3, projectiles.Count);
            for (int i = 0; i < projectiles.Count; i++)
            {
                ProjectileReadView shot = projectiles[i];
                UnitReadView enemy = units[i + 1];
                Assert.Equal(enemy.Handle, shot.Owner);
                Assert.Equal(0.35f, enemy.Radius);
                Assert.True(Vec2.Dot(shot.Velocity, enemy.Position) < 0f);
            }
        }

        [Fact]
        public void ResolveWave_ChangesWaveOrWinsWhenTheEnemyIsDefeated()
        {
            BattleWorld world = CreateWorld();
            UnitHandle protagonist = ArenaRules.DeployWave(world, 1, 0.35f);
            UnitHandle enemy = ((IUnitWorldReadView)world)[1].Handle;
            world.Submit(new DamageIntent(protagonist, enemy, 100, 0));
            world.Step(0f);
            ArenaField field = ArenaRules.ReadField(world, protagonist);

            Assert.True(field.IsCleared);
            Assert.Equal(ArenaWaveOutcome.NextWave, ArenaRules.ResolveWave(in field, 1, 2, 1));
            Assert.Equal(ArenaWaveOutcome.Victory, ArenaRules.ResolveWave(in field, 2, 2, 1));
        }

        [Fact]
        public void ResolveWave_ProtagonistDefeatWinsTheTieAgainstClearingTheWave()
        {
            BattleWorld world = CreateWorld();
            UnitHandle protagonist = ArenaRules.DeployWave(world, 1, 0.35f);
            UnitHandle enemy = ((IUnitWorldReadView)world)[1].Handle;
            world.Submit(new DamageIntent(protagonist, enemy, 100, 0));
            world.Submit(new DamageIntent(enemy, protagonist, 100, 0));
            world.Step(0f);
            ArenaField field = ArenaRules.ReadField(world, protagonist);

            Assert.Equal(0, field.AliveEnemies);
            Assert.Equal(ArenaWaveOutcome.Defeat, ArenaRules.ResolveWave(in field, 1, 1, 1));
        }

        [Fact]
        public void SessionWithLiveEnemy_ContinuesUntilAllEnemiesAreDefeated()
        {
            BattleWorld world = CreateWorld();
            UnitHandle protagonist = ArenaRules.DeployWave(world, 2, 0.35f);
            world.SetCompletionRule((units, frames) => ArenaRules.EvaluateCompletion(units, protagonist, 1, 1, frames));
            IUnitWorldReadView fieldView = world;

            world.Submit(new DamageIntent(protagonist, fieldView[1].Handle, 100, 0));
            world.Step(0f);

            Assert.Equal(1, ArenaRules.ReadField(world, protagonist).AliveEnemies);
            Assert.False(world.IsFinished);

            world.Submit(new DamageIntent(protagonist, fieldView[2].Handle, 100, 0));
            world.Step(0f);

            Assert.True(world.IsFinished);
            GameplayResult result = world.CollectResult();
            Assert.True(result.IsVictory);
            Assert.Single(result.Loots);
            Assert.Equal(2, result.StepCount);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1100)]
        public void Timeout_EndsAtTheSharedBudgetWithoutDamageOrLoot(int previousFrames)
        {
            BattleWorld world = CreateWorld();
            UnitHandle protagonist = ArenaRules.DeployWave(world, 2, 0.35f);
            world.SetCompletionRule((units, frames) =>
                ArenaRules.EvaluateCompletion(units, protagonist, 1, 1, previousFrames + frames));
            int remaining = ArenaRules.MaxTotalFrames - previousFrames;
            for (int frame = 1; frame < remaining; frame++)
            {
                world.Step(0.000001f);
            }

            Assert.False(world.IsFinished);
            world.Step(0.000001f);
            Assert.True(world.IsFinished);
            ArenaField field = ArenaRules.ReadField(world, protagonist);
            Assert.Equal(ArenaRules.ProtagonistHp, field.ProtagonistHp);
            Assert.Equal(2, field.AliveEnemies);
            Assert.Equal(ArenaWaveOutcome.Timeout, ArenaRules.ResolveWave(in field, 1, 1, previousFrames + remaining));

            world.Step(0.000001f);
            GameplayResult result = world.CollectResult();
            Assert.False(result.IsVictory);
            Assert.Empty(result.Loots);
            Assert.Equal(remaining, result.StepCount);
        }

        [Theory]
        [InlineData(1, ArenaWaveOutcome.Timeout)]
        [InlineData(2, ArenaWaveOutcome.Victory)]
        public void ClearingAtBudget_WinsOnlyIfItWasTheFinalWave(int wave, ArenaWaveOutcome expected)
        {
            BattleWorld world = CreateWorld();
            UnitHandle protagonist = ArenaRules.DeployWave(world, 1, 0.35f);
            UnitHandle enemy = ((IUnitWorldReadView)world)[1].Handle;
            world.Submit(new DamageIntent(protagonist, enemy, 100, 0));
            world.Step(0f);
            ArenaField field = ArenaRules.ReadField(world, protagonist);

            Assert.Equal(expected, ArenaRules.ResolveWave(in field, wave, 2, ArenaRules.MaxTotalFrames));
        }

        [Theory]
        [InlineData(100, 4, false, BehaviorAction.MoveToward)]
        [InlineData(20, 1, true, BehaviorAction.MoveAway)]
        [InlineData(100, 1, true, BehaviorAction.Attack)]
        [InlineData(100, 1, false, BehaviorAction.Wait)]
        public void EnemyStrategy_MapsBlackboardToAction(int hpPercent, int distance, bool ready, BehaviorAction expected)
        {
            var tree = new BehaviorTree(ArenaEnemyStrategy.Create());
            var board = new Blackboard(hpPercent, distance, 3, ready, 1, 30);
            Assert.Equal(expected, tree.Evaluate(in board));
            Assert.Equal(9001, tree.TreeId);
        }

        [Fact]
        public void EnemyDecision_SubmitsChaseThroughTheIntentBuffer()
        {
            BattleWorld world = CreateWorld();
            UnitHandle protagonist = ArenaRules.DeployWave(world, 1, 0.35f);
            IUnitWorldReadView units = world;
            UnitReadView enemy = units[1];
            BehaviorTree tree = new BehaviorTree(ArenaEnemyStrategy.Create());

            int moved = ArenaEnemyMotion.SubmitMoves(tree.Evaluate, units, world, world, protagonist, 1, 1, StepSeconds);
            Assert.Equal(1, moved);
            Assert.Equal(enemy.Position, units[1].Position);

            world.Step(StepSeconds);

            Assert.True(units[1].Position.Length < enemy.Position.Length);
        }

        [Theory]
        [InlineData(BehaviorAction.MoveToward, 2f)]
        [InlineData(BehaviorAction.MoveAway, 5.5f)]
        [InlineData(BehaviorAction.Attack, 4f)]
        public void EnemyDecision_RespectsMotionLimits(BehaviorAction action, float distance)
        {
            BattleWorld world = CreateWorld();
            var shield = GameplayTagMask.Empty.Add(GameplayTags.UnitShieldActive);
            UnitHandle protagonist = world.SpawnUnit(Vec2.Zero, 1f, 5, 60, shield);
            world.SpawnUnit(new Vec2(distance, 0f), 0.35f, 0, 10, GameplayTagMask.Empty);
            BehaviorAction Decide(in Blackboard _) => action;

            Assert.Equal(0, ArenaEnemyMotion.SubmitMoves(Decide, world, world, world, protagonist, 1, 1, StepSeconds));
        }

        [Fact]
        public void ArenaRulesAndEnemyDecisions_AllocateNothingDuring1000Steps()
        {
            BattleWorld world = CreateWorld();
            UnitHandle protagonist = ArenaRules.DeployWave(world, 2, 0.35f);
            ArenaEnemyDecision decide = new BehaviorTree(ArenaEnemyStrategy.Create()).Evaluate;
            world.SetCompletionRule((units, frames) => ArenaRules.EvaluateCompletion(units, protagonist, 1, 2, frames));

            void Advance(int frames)
            {
                for (int frame = 1; frame <= frames; frame++)
                {
                    world.Step(StepSeconds);
                    ArenaField field = ArenaRules.ReadField(world, protagonist);
                    ArenaEnemyMotion.SubmitMoves(decide, world, world, world, protagonist, field.AliveEnemies, 1, StepSeconds);
                    ArenaRules.ResolveWave(in field, 1, 2, frame);
                }
            }

            Advance(60);
            long before = GC.GetAllocatedBytesForCurrentThread();
            Advance(1000);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.Equal(1060, world.FrameId);
            Assert.Equal(0L, allocated);
        }

        private static BattleWorld CreateWorld()
        {
            var init = new GameplayInitData(1, 42, 8);
            return new BattleWorld(in init, null!, Array.Empty<ISkillInteractionPhase>());
        }
    }
}
