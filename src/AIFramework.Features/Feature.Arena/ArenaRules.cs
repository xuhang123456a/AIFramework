#nullable enable
using System;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Meta;
using AIFramework.Contracts.Numerics;

namespace AIFramework.Features.Arena
{
    public enum ArenaWaveOutcome
    {
        Continue,
        NextWave,
        Victory,
        Defeat,
        Timeout,
    }

    public readonly struct ArenaField
    {
        internal ArenaField(int protagonistHp, int aliveEnemies)
        {
            ProtagonistHp = protagonistHp;
            AliveEnemies = aliveEnemies;
        }

        public int ProtagonistHp { get; }
        public int AliveEnemies { get; }
        public bool IsCleared => ProtagonistHp > 0 && AliveEnemies == 0;
    }

    /// <summary>布场、换波和胜负判定，供竞技场正常运行和回放共用。</summary>
    public static class ArenaRules
    {
        public const int BuiltInWaves = 3;
        private const int FramesPerWave = 400;
        /// <summary>内置三波及更短脚本保留原有预算。</summary>
        public const int MaxTotalFrames = BuiltInWaves * FramesPerWave;

        /// <summary>整局累计，提前清波节省的帧可留给后续波次。</summary>
        public static int FrameBudget(int waveCount)
        {
            if (waveCount < 0 || waveCount > int.MaxValue / FramesPerWave)
            {
                throw new ArgumentOutOfRangeException(nameof(waveCount));
            }

            return Math.Max(MaxTotalFrames, waveCount * FramesPerWave);
        }

        public const int ProtagonistHp = 60;
        public const float DefaultEnemyRadius = 0.35f;
        internal const int EnemyHp = 10;
        /// <summary>敌人弹伤害下限；配置血量更高时抬到同值，保证一次护盾反射可清掉对应敌人。</summary>
        private const int MinEnemyProjectileDamage = 14;

        public static UnitHandle DeployWave(IRealtimeSandbox sandbox, int enemyCount, float enemyRadius)
            => DeployWave(sandbox, new WaveSpec(enemyCount, enemyRadius));

        public static UnitHandle DeployWave(IRealtimeSandbox sandbox, in WaveSpec spec)
        {
            int enemyCount = spec.EnemyCount;
            float enemyRadius = spec.Radius;
            var shield = GameplayTagMask.Empty.Add(GameplayTags.UnitShieldActive);
            UnitHandle protagonist = sandbox.SpawnUnit(Vec2.Zero, 1f, 5, ProtagonistHp, shield);
            if (!protagonist.IsValid)
            {
                return protagonist;
            }

            for (int i = 0; i < enemyCount; i++)
            {
                // 敌人等距布置，齐射沿原射线反弹回各自的站位。
                const float ringDistance = 4f;
                double angle = (Math.PI * 2.0 * i / enemyCount) + (Math.PI * 0.5);
                var position = new Vec2(
                    (float)(Math.Cos(angle) * ringDistance),
                    (float)(Math.Sin(angle) * ringDistance));
                UnitHandle enemy = sandbox.SpawnUnit(position, enemyRadius, 0, spec.EnemyHp, GameplayTagMask.Empty);
                if (!enemy.IsValid)
                {
                    continue;
                }

                Vec2 direction = (-position).Normalized;
                Vec2 muzzle = position + (direction * (enemyRadius + 0.2f));
                // 反射弹沿用原伤害；伤害不低于配置血量，护盾反射才能沿原射线一击清掉该敌人。
                int projectileDamage = Math.Max(MinEnemyProjectileDamage, spec.EnemyHp);
                sandbox.SpawnProjectile(enemy, muzzle, direction * 8f, projectileDamage, GameplayTagMask.Empty);
            }

            return protagonist;
        }

        public static LootItem[] Rewards(bool victory, ArenaReplayScript? script = null)
        {
            if (!victory) return Array.Empty<LootItem>();
            int gold = 0;
            if (script != null)
            {
                foreach (var wave in script.Waves) gold = checked(gold + wave.RewardGold);
            }
            var trophy = new LootItem(2001, 1);
            return gold == 0 ? new[] { trophy } : new[] { trophy, new LootItem(MetaItemIds.Gold, gold) };
        }

        public static ArenaField ReadField(IUnitWorldReadView units, UnitHandle protagonist)
        {
            int protagonistHp = units.TryGetUnit(protagonist, out UnitReadView hero) ? hero.Hp : 0;
            int aliveEnemies = 0;
            int count = units.Count;
            for (int i = 0; i < count; i++)
            {
                UnitReadView unit = units[i];
                if (unit.Handle != protagonist && unit.Hp > 0)
                {
                    aliveEnemies++;
                }
            }

            return new ArenaField(protagonistHp, aliveEnemies);
        }

        public static ArenaWaveOutcome ResolveWave(
            in ArenaField field, int wave, int waveCount, int frames, int nextWaveStartFrame = 0)
        {
            if (field.ProtagonistHp <= 0)
            {
                return ArenaWaveOutcome.Defeat;
            }

            if (field.IsCleared && wave == waveCount)
            {
                return ArenaWaveOutcome.Victory;
            }

            if (frames >= FrameBudget(waveCount))
            {
                return ArenaWaveOutcome.Timeout;
            }

            return field.IsCleared && frames >= nextWaveStartFrame
                ? ArenaWaveOutcome.NextWave
                : ArenaWaveOutcome.Continue;
        }

        public static bool? EvaluateCompletion(
            IUnitWorldReadView units, UnitHandle protagonist, int wave, int waveCount, int frames,
            int nextWaveStartFrame = 0)
        {
            ArenaField field = ReadField(units, protagonist);
            return ResolveWave(in field, wave, waveCount, frames, nextWaveStartFrame) switch
            {
                ArenaWaveOutcome.Continue => null,
                ArenaWaveOutcome.NextWave => true,
                ArenaWaveOutcome.Victory => true,
                _ => false,
            };
        }
    }
}
