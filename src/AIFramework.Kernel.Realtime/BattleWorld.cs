#nullable enable
using System;
using System.Collections.Generic;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Numerics;

namespace AIFramework.Kernel.Realtime
{
    /// <summary>
    /// 强实时固定帧战斗沙盒。
    /// <para>
    /// <see cref="Step(float)"/> 严格按固定 6 阶段推进，每帧顺序写死：
    /// 1 输入采集 → 2 Buff 步进 → 3 技能时间轴 → 4 空间碰撞与伤害仲裁 →
    /// 5 移动与控制权仲裁 → 6 清理与快照输出。
    /// </para>
    /// <para>
    /// <b>零分配契约</b>：单位槽位、飞行物槽位、四类意图缓冲、触发标签表、阶段数组全部在构造期一次分配；
    /// <see cref="Step(float)"/> 内不出现 LINQ、闭包 / lambda、<c>params</c>、装箱、字符串、
    /// <c>foreach over IEnumerable</c>，空间查询统一走 <c>stackalloc</c> + <see cref="Span{T}"/>。
    /// 预热后连续 1000 帧 <c>GC.GetAllocatedBytesForCurrentThread()</c> 增量严格为 0 字节。
    /// </para>
    /// </summary>
    public sealed partial class BattleWorld
        : IGameplaySession,
          IGameplayStepContract,
          IRealtimeSandbox,
          IUnitWorldReadView,
          IProjectileWorldReadView,
          IIntentWriter
    {
        /// <summary>强实时战斗内核默认卡带标识。</summary>
        public static readonly GameplayCartridgeId DefaultCartridgeId = new GameplayCartridgeId("Realtime");

        public const float DefaultFixedDeltaSeconds = 1f / 60f;

        /// <summary>单位槽位下限容量（构造期一次分配）。</summary>
        private const int MinUnitCapacity = 64;

        /// <summary>单位槽位上限容量，防止异常容量撑爆内存。</summary>
        private const int MaxUnitCapacity = 1024;

        /// <summary>单次空间查询的栈上命中缓冲容量（容量不足按容量截断，不扩容）。</summary>
        private const int MaxUnitsPerQuery = 32;

        /// <summary>
        /// 逻辑帧上限：<see cref="FrameId"/> 触达该值即视为对局结束。
        /// 上限必须覆盖预热和后续 1000 个测量帧，避免把结束后的空调用计入测量。
        /// </summary>
        private const int MaxFrames = 1200;

        /// <summary>飞行物判定半径（命中条件：中心距 &lt;= 单位半径 + 本半径）。</summary>
        private const float ProjectileRadius = 0.1f;

        /// <summary>
        /// 飞行物出界回收半径（米）：坐标绝对值超过它就回收槽位。
        /// <b>为什么必须有</b>：契约里没有 despawn 通道，内核原先只在命中时回收槽位，
        /// 打空/出界的弹幕会永久占槽并被 Phase 4 每帧扫描——弹幕玩法（如竞技场/弹幕场景）
        /// 跑满 1200 帧后会把 <c>unitCapacity*2</c> 的槽位打满，新弹幕静默生成失败。
        /// </summary>
        private const float ProjectileDespawnRadius = 40f;

        /// <summary>被打断后施加的硬直帧数（60 fps 下约 1/6 秒）。</summary>
        private const int InterruptControlFrames = 10;

        /// <summary>控制位 - 定身。</summary>
        private const int ControlFlagRooted = 1;

        /// <summary>控制位 - 沉默。</summary>
        private const int ControlFlagSilenced = 2;

        /// <summary>打断时施加的控制位组合。</summary>
        private const int InterruptControlFlags = ControlFlagRooted | ControlFlagSilenced;

        /// <summary>本局触发标签上限。</summary>
        private const int MaxTriggeredTags = 8;

        private readonly UnitSlot[] _units;

        private readonly ProjectileSlot[] _projectiles;

        // 按单位槽、技能槽展开。相同原型重复注册也对应不同技能槽。
        private readonly int _skillCount;
        private readonly ISkillInteractionPhase[] _phases;

        private readonly ISpatialQuery _spatial;

        private readonly float _fixedDeltaSeconds;
        private readonly GameSessionId _sessionId;
        private readonly GameplayCartridgeId _cartridgeId;

        /// <summary>控制意图缓冲（构造期一次分配）。</summary>
        private IntentBuffer<ControlIntent> _controlIntents;

        /// <summary>位移意图缓冲（构造期一次分配）。</summary>
        private IntentBuffer<MoveIntent> _moveIntents;

        /// <summary>伤害意图缓冲（构造期一次分配）。</summary>
        private IntentBuffer<DamageIntent> _damageIntents;

        /// <summary>反射意图缓冲（构造期一次分配）。</summary>
        private IntentBuffer<ReflectProjectileIntent> _reflectIntents;

        /// <summary>本局触发标签表（构造期一次分配）。</summary>
        private TriggeredTagBuffer _triggeredTags;

        /// <summary>已消费的控制意图游标：Phase 1 / Phase 5 各自续读，Phase 6 归零。</summary>
        private int _controlCursor;

        /// <summary>已消费的位移意图游标。</summary>
        private int _moveCursor;

        /// <summary>已消费的伤害意图游标。</summary>
        private int _damageCursor;

        /// <summary>已消费的反射意图游标。</summary>
        private int _reflectCursor;

        private int _frameId;

        private int _unitCount;

        private int _projectileCount;

        private int _interruptedCount;

        private int _reflectedCount;

        /// <summary>所有已占用单位里的最大半径，用于给空间查询算外包圆。</summary>
        private float _maxUnitRadius;

        /// <summary>主角世代句柄：首个成功 <see cref="SpawnUnit"/> 的单位，复用槽位不继承主角身份。</summary>
        private UnitHandle _protagonist;

        /// <summary>Phase 1 本帧结算的控制意图数（诊断计数，不参与玩法）。</summary>
        private int _appliedControlIntentCount;

        /// <summary>Phase 1 本帧暂存的位移意图数（诊断计数）。</summary>
        private int _stagedMoveIntentCount;

        /// <summary>Phase 5 本帧落位的挂起位移数（诊断计数）。</summary>
        private int _committedMoveCount;

        /// <summary>Phase 4 本帧结算的显式伤害意图数（诊断计数）。</summary>
        private int _settledDamageIntentCount;

        private bool _resultCollected;

        private Func<IUnitWorldReadView, int, bool?>? _evaluateCompletion;

        public BattleWorld(
            in GameplayInitData init,
            ISpatialQuery? spatial,
            IReadOnlyList<ISkillInteractionPhase> phases,
            float fixedDeltaSeconds = DefaultFixedDeltaSeconds,
            GameSessionId sessionId = default,
            GameplayCartridgeId cartridgeId = default,
            int unitCapacity = MinUnitCapacity)
        {
            if (fixedDeltaSeconds <= 0f || float.IsNaN(fixedDeltaSeconds) || float.IsInfinity(fixedDeltaSeconds))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(fixedDeltaSeconds),
                    fixedDeltaSeconds,
                    "固定步长必须为有限正数。");
            }

            int resolvedCapacity = ResolveUnitCapacity(unitCapacity);
            int projectileCapacity = resolvedCapacity * 2;

            _units = new UnitSlot[resolvedCapacity];
            _projectiles = new ProjectileSlot[projectileCapacity];
            _skillCount = phases?.Count ?? 0;
            _phases = CreatePhases(phases, resolvedCapacity);
            _spatial = spatial != null ? spatial : (ISpatialQuery)new LinearSpatialQuery(this);
            _fixedDeltaSeconds = fixedDeltaSeconds;
            _sessionId = sessionId;
            _cartridgeId = cartridgeId.IsValid ? cartridgeId : DefaultCartridgeId;

            _controlIntents = new IntentBuffer<ControlIntent>(ControlIntentCapacity);
            _moveIntents = new IntentBuffer<MoveIntent>(MoveIntentCapacity);
            _damageIntents = new IntentBuffer<DamageIntent>(DamageIntentCapacity);
            _reflectIntents = new IntentBuffer<ReflectProjectileIntent>(ReflectIntentCapacity);
            _triggeredTags = new TriggeredTagBuffer(MaxTriggeredTags);

            _controlCursor = 0;
            _moveCursor = 0;
            _damageCursor = 0;
            _reflectCursor = 0;
            _frameId = 0;
            _unitCount = 0;
            _projectileCount = 0;
            _interruptedCount = 0;
            _reflectedCount = 0;
            _maxUnitRadius = 0f;
            _protagonist = default;
            _appliedControlIntentCount = 0;
            _stagedMoveIntentCount = 0;
            _committedMoveCount = 0;
            _settledDamageIntentCount = 0;
            _resultCollected = false;
        }

        /// <summary>当前逻辑帧号，从 0 开始，每个 <see cref="Step(float)"/> 的 Phase 6 递增。</summary>
        public int FrameId
        {
            get { return _frameId; }
        }

        public GameplayStepMode StepMode
        {
            get { return GameplayStepMode.Fixed; }
        }

        public float FixedDeltaSeconds
        {
            get { return _fixedDeltaSeconds; }
        }

        public GameSessionId SessionId
        {
            get { return _sessionId; }
        }

        public GameplayCartridgeId CartridgeId
        {
            get { return _cartridgeId; }
        }

        /// <summary>已占用单位槽位数（含已阵亡但仍占位的单位）。</summary>
        public int UnitCount
        {
            get { return _unitCount; }
        }

        /// <summary>存活飞行物槽位数。</summary>
        public int ProjectileCount
        {
            get { return _projectileCount; }
        }

        /// <summary>累计打断次数（<see cref="SkillInterruptResolver.ShouldInterrupt"/> 命中即计）。</summary>
        public int InterruptedCount
        {
            get { return _interruptedCount; }
        }

        /// <summary>累计成功反射次数（已反射过的飞行物不重复计数）。</summary>
        public int ReflectedCount
        {
            get { return _reflectedCount; }
        }

        /// <summary>单位槽位数组（仅内核内部与内置线性查询可见）。</summary>
        internal UnitSlot[] UnitSlots
        {
            get { return _units; }
        }

        /// <summary>飞行物槽位数组（仅内核内部与内置线性查询可见）。</summary>
        internal ProjectileSlot[] ProjectileSlots
        {
            get { return _projectiles; }
        }

        /// <summary>四类意图缓冲的溢出总数（诊断用，缓冲满则丢弃并累加）。</summary>
        internal int IntentOverflowCount
        {
            get
            {
                return _controlIntents.OverflowCount
                    + _moveIntents.OverflowCount
                    + _damageIntents.OverflowCount
                    + _reflectIntents.OverflowCount;
            }
        }

        /// <summary>
        /// 生成一个战场单位。槽位耗尽时返回无效句柄（<c>default</c>），不扩容、不抛异常。
        /// </summary>
        public UnitHandle SpawnUnit(Vec2 position, float radius, int armorLevel, int hp, GameplayTagMask tags)
        {
            for (int i = 0; i < _units.Length; i++)
            {
                if (_units[i].Active)
                {
                    continue;
                }

                float safeRadius = radius > 0f ? radius : 0f;
                for (int skill = 0; skill < _skillCount; skill++)
                {
                    if (_phases[i * _skillCount + skill] is IStatefulSkillPhase instance)
                    {
                        instance.Reset();
                    }
                }

                int generation = _units[i].Generation + 1;
                _units[i].Occupy(generation, in position, safeRadius, armorLevel, hp, tags);
                if (!_protagonist.IsValid)
                {
                    _protagonist = _units[i].ToHandle(i);
                }

                _unitCount++;

                if (safeRadius > _maxUnitRadius)
                {
                    _maxUnitRadius = safeRadius;
                }

                return _units[i].ToHandle(i);
            }

            return default;
        }

        /// <summary>
        /// 生成一个飞行物。槽位耗尽时返回无效句柄（<c>default</c>），不扩容、不抛异常。
        /// </summary>
        public ProjectileHandle SpawnProjectile(
            UnitHandle owner,
            Vec2 position,
            Vec2 velocity,
            int damage,
            GameplayTagMask tags)
        {
            for (int i = 0; i < _projectiles.Length; i++)
            {
                if (_projectiles[i].Active)
                {
                    continue;
                }

                int generation = _projectiles[i].Generation + 1;
                _projectiles[i].Occupy(generation, owner, in position, in velocity, damage, tags);
                _projectileCount++;
                return _projectiles[i].ToHandle(i);
            }

            return default;
        }

        /// <summary>
        /// 推进一个逻辑帧，严格按 6 阶段固定顺序执行。
        /// <paramref name="deltaSeconds"/> 必须严格等于 <see cref="FixedDeltaSeconds"/>，
        /// 否则抛 <see cref="ArgumentOutOfRangeException"/>；已结束的会话以合法步长调用为空操作。
        /// </summary>
        public void Step(float deltaSeconds)
        {
            if (deltaSeconds <= 0f
                || float.IsNaN(deltaSeconds)
                || float.IsInfinity(deltaSeconds)
                || deltaSeconds != _fixedDeltaSeconds)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(deltaSeconds),
                    deltaSeconds,
                    "实时内核只接受固定步长 " + _fixedDeltaSeconds + " 秒。");
            }

            if (IsFinished)
            {
                return;
            }

            StageInputCollect();
            StageBuffTick();
            StageSkillTimeline();
            StageCollisionAndDamage(_fixedDeltaSeconds);
            StageMovementArbitration();
            StageCleanupAndSnapshot();
        }

        /// <summary>设置本会话的结束规则。返回 null 表示继续，布尔值表示终局胜负。</summary>
        /// <remarks>由装配端在首次推进前设置一次。规则仅接收只读视图和帧号。</remarks>
        public void SetCompletionRule(Func<IUnitWorldReadView, int, bool?> evaluateCompletion)
        {
            if (_frameId != 0 || _evaluateCompletion != null || _resultCollected)
            {
                throw new InvalidOperationException("只能在会话首次推进前设置一次结束规则。");
            }

            _evaluateCompletion = evaluateCompletion ?? throw new ArgumentNullException(nameof(evaluateCompletion));
        }

        /// <summary>使用注入的结束规则，缺省时在任一单位阵亡或达到默认帧上限时结束。</summary>
        public bool IsFinished
        {
            get
            {
                if (_evaluateCompletion != null)
                {
                    return _evaluateCompletion(this, _frameId).HasValue;
                }

                if (_frameId >= MaxFrames)
                {
                    return true;
                }

                for (int i = 0; i < _units.Length; i++)
                {
                    if (_units[i].Active && _units[i].Hp <= 0)
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        /// <summary>
        /// 取回结算报告。未结束或第二次调用一律抛 <see cref="InvalidOperationException"/>。
        /// 堆数组只在这里按结果分配一次。
        /// <para>
        /// 胜负判定：Phase 1 契约里没有阵营概念，因此约定 **0 号单位（装配层第一个 <c>SpawnUnit</c> 的单位）为主角，主角存活即胜利**；
        /// 具体玩法在内核外决定奖励。
        /// 空战场（从未生成过单位）没有主角，一律判负、不发战利品。
        /// </para>
        /// </summary>
        public GameplayResult CollectResult()
        {
            if (_resultCollected)
            {
                throw new InvalidOperationException("GameplayResult 已取回，会话所有权已交还，禁止二次结算。");
            }

            bool? victory = _evaluateCompletion?.Invoke(this, _frameId);
            if (_evaluateCompletion == null ? !IsFinished : !victory.HasValue)
            {
                throw new InvalidOperationException("对局尚未结束，禁止取回 GameplayResult。");
            }

            _resultCollected = true;

            int aliveUnits = 0;
            for (int i = 0; i < _units.Length; i++)
            {
                if (_units[i].Active && _units[i].Hp > 0)
                {
                    aliveUnits++;
                }
            }

            // Phase 1 约定：0 号单位（首个 SpawnUnit 的单位）为主角，主角存活即胜利；无单位则无主角、判负。
            bool isVictory = victory ?? (TryGetUnit(_protagonist, out UnitReadView hero) && hero.Hp > 0);

            IReadOnlyList<GameplayTag> triggeredTags = BuildTriggeredTagArray();

            CombatOutcome outcome = new CombatOutcome(
                aliveUnits,
                triggeredTags,
                Array.Empty<LootItem>());
            return new GameplayResult(_sessionId, _cartridgeId, isVictory, _frameId, outcome);
        }

        /// <summary>把触发标签表按实际条数落成出门口 DTO 需要的数组（仅在 CollectResult 内调用）。</summary>
        private GameplayTag[] BuildTriggeredTagArray()
        {
            int count = _triggeredTags.Count;
            if (count <= 0)
            {
                return Array.Empty<GameplayTag>();
            }

            GameplayTag[] tags = new GameplayTag[count];
            for (int i = 0; i < count; i++)
            {
                tags[i] = _triggeredTags.At(i);
            }

            return tags;
        }

        /// <summary>由声明容量推导单位槽位容量（有上下限保护）。</summary>
        private static int ResolveUnitCapacity(int declaredUnitCount)
        {
            int capacity = MinUnitCapacity;
            if (declaredUnitCount > 0)
            {
                int doubled = declaredUnitCount >= MaxUnitCapacity ? MaxUnitCapacity : declaredUnitCount * 2;
                if (doubled > capacity)
                {
                    capacity = doubled;
                }
            }

            return capacity > MaxUnitCapacity ? MaxUnitCapacity : capacity;
        }

        /// <summary>显式移除单位，旧世代的挂起意图由句柄校验拒绝。</summary>
        public bool DespawnUnit(UnitHandle handle)
        {
            int slot = ResolveUnitSlot(handle);
            if (slot < 0) return false;

            _units[slot].Release();
            _unitCount--;
            return true;
        }

        private static ISkillInteractionPhase[] CreatePhases(
            IReadOnlyList<ISkillInteractionPhase>? phases, int capacity)
        {
            if (phases == null || phases.Count == 0)
            {
                return Array.Empty<ISkillInteractionPhase>();
            }

            var instances = new ISkillInteractionPhase[checked(capacity * phases.Count)];
            for (int i = 0; i < instances.Length; i++)
            {
                var phase = phases[i % phases.Count];
                if (phase is IStatefulSkillPhase prototype)
                {
                    var instance = prototype.CreateInstance();
                    if (instance == null || ReferenceEquals(instance, prototype))
                    {
                        throw new InvalidOperationException("技能原型必须创建独立实例。");
                    }

                    phase = instance;
                }

                instances[i] = phase;
            }

            return instances;
        }

        /// <summary>句柄 → 槽位下标；句柄失效（越界 / 空槽 / 世代不符）返回 -1。</summary>
        private int ResolveUnitSlot(UnitHandle handle)
        {
            int index = handle.Index;
            if (index < 0 || index >= _units.Length)
            {
                return -1;
            }

            if (!_units[index].Active)
            {
                return -1;
            }

            return _units[index].Generation == handle.Generation ? index : -1;
        }

        /// <summary>句柄 → 槽位下标；句柄失效返回 -1。</summary>
        private int ResolveProjectileSlot(ProjectileHandle handle)
        {
            int index = handle.Index;
            if (index < 0 || index >= _projectiles.Length)
            {
                return -1;
            }

            if (!_projectiles[index].Active)
            {
                return -1;
            }

            return _projectiles[index].Generation == handle.Generation ? index : -1;
        }

        /// <summary>回收飞行物槽位（世代号保留，下次复用自增使旧句柄失效）。</summary>
        private void RecycleProjectile(int slotIndex)
        {
            if (!_projectiles[slotIndex].Active)
            {
                return;
            }

            _projectiles[slotIndex].Release();
            _projectileCount--;
        }

        /// <summary>点到线段的最短距离（扫掠命中判定，零分配）。</summary>
        private static float DistancePointToSegment(in Vec2 point, in Vec2 start, in Vec2 end)
        {
            float segmentX = end.X - start.X;
            float segmentY = end.Y - start.Y;
            float segmentLengthSqr = (segmentX * segmentX) + (segmentY * segmentY);

            if (segmentLengthSqr <= 0f)
            {
                return Vec2.Distance(in point, in start);
            }

            float t = (((point.X - start.X) * segmentX) + ((point.Y - start.Y) * segmentY)) / segmentLengthSqr;
            if (t < 0f)
            {
                t = 0f;
            }
            else if (t > 1f)
            {
                t = 1f;
            }

            float offsetX = point.X - (start.X + (segmentX * t));
            float offsetY = point.Y - (start.Y + (segmentY * t));
            return (float)Math.Sqrt((offsetX * offsetX) + (offsetY * offsetY));
        }
    }
}
