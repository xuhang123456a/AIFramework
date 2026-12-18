#nullable enable
using System;
using System.Collections.Generic;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Gameplay.Turn;
using AIFramework.Contracts.Ports;
using AIFramework.Core.Gameplay;
using AIFramework.Features.HeroC_Shield;
using AIFramework.Kernel.Realtime;
using AIFramework.Kernel.Turn;
using AIFramework.Kernel.Turn.MineSweeper;

namespace AIFramework.Adapters.Unity
{
    /// <summary>
    /// 装配层的内核工厂：基于开放式 <see cref="GameplayCartridgeRegistry"/> 注册全部内置卡带，
    /// 支持业务或新玩法包通过 <see cref="Register(GameplayCartridgeId, GameplaySessionCreator)"/> 动态扩展。
    /// </summary>
    public sealed class UnityKernelFactory : IGameplayKernelFactory, IGameplayCartridgeRegistry
    {
        /// <summary>空间查询端口；<see cref="BattleWorld"/> 每帧按它收集命中。</summary>
        private readonly ISpatialQuery _spatial;

        /// <summary>技能交互阶段列表：构造期传入，<see cref="BattleWorld"/> 会自己拷贝成定长数组，因此这里只借不改。</summary>
        private readonly IReadOnlyList<ISkillInteractionPhase> _phases;

        private readonly GameplayCartridgeRegistry _registry;

        public UnityKernelFactory(ISpatialQuery spatial, IReadOnlyList<ISkillInteractionPhase> phases)
            : this(spatial, phases, null)
        {
        }

        /// <summary>注入端口、阶段与可选子表加载器。</summary>
        /// <param name="spatial">空间查询端口。</param>
        /// <param name="phases">技能交互阶段。</param>
        /// <param name="tableLoader">子表加载器（可空，供扩展卡带按需使用）。</param>
        /// <exception cref="ArgumentNullException"><paramref name="spatial"/> 为 <c>null</c>。</exception>
        public UnityKernelFactory(
            ISpatialQuery spatial,
            IReadOnlyList<ISkillInteractionPhase> phases,
            IBinaryTableLoader? tableLoader)
        {
            if (spatial == null)
            {
                throw new ArgumentNullException(nameof(spatial));
            }

            _ = tableLoader;
            _spatial = spatial;
            _phases = phases;
            _registry = new GameplayCartridgeRegistry();
            RegisterBuiltInCartridges();
        }

        /// <summary>
        /// 最近一次 <see cref="Create(GameplayKernelType, in GameplayInitData)"/> 产出的实时战局。
        /// 创建回合制会话时会被置回 <c>null</c>，避免宿主误用上一局的引用。
        /// </summary>
        public BattleWorld? LastRealtime { get; private set; }

        /// <inheritdoc />
        public IReadOnlyCollection<GameplayCartridgeId> RegisteredIds
        {
            get { return _registry.RegisteredIds; }
        }

        internal void SetRealtimeCompletionRule(Func<IUnitWorldReadView, int, bool?> evaluateCompletion)
        {
            BattleWorld world = LastRealtime ?? throw new InvalidOperationException("当前没有实时会话。");
            world.SetCompletionRule(evaluateCompletion);
        }

        /// <inheritdoc />
        public void Register(GameplayCartridgeId id, GameplaySessionCreator creator)
        {
            _registry.Register(id, creator);
        }

        /// <inheritdoc />
        public void Register(IGameplayCartridgeProvider provider)
        {
            _registry.Register(provider);
        }

        /// <inheritdoc />
        public bool Unregister(GameplayCartridgeId id)
        {
            return _registry.Unregister(id);
        }

        /// <inheritdoc />
        public bool IsRegistered(GameplayCartridgeId id)
        {
            return _registry.IsRegistered(id);
        }

        /// <inheritdoc />
        public bool TryCreate(in GameplaySessionRequest request, out IGameplaySession? session)
        {
            return _registry.TryCreate(in request, out session);
        }

        /// <inheritdoc />
        public IGameplaySession Create(in GameplaySessionRequest request)
        {
            return _registry.Create(in request);
        }

        /// <inheritdoc />
        public IGameplaySession Create(GameplayKernelType type, in GameplayInitData init)
        {
            return _registry.Create(type, in init);
        }

        private void RegisterBuiltInCartridges()
        {
            _registry.Register(new GameplayCartridgeId("Turn"), (in GameplaySessionRequest request) =>
            {
                LastRealtime = null;
                GameplayInitData init = request.Init;
                return new TurnWorld(in init);
            });

            _registry.Register(new GameplayCartridgeId("Realtime"), (in GameplaySessionRequest request) =>
            {
                GameplayInitData init = request.Init;
                var world = new BattleWorld(in init, _spatial, _phases);
                LastRealtime = world;
                return world;
            });

            _registry.Register(new GameplayCartridgeId("MineSweeper"), (in GameplaySessionRequest request) =>
            {
                LastRealtime = null;
                GameplayInitData init = request.Init;
                if (request.Payload is MineSweeperSetupPayload setup)
                {
                    return new MineSweeperWorld(in init, setup);
                }

                return new MineSweeperWorld(in init);
            });
        }

        /// <summary>
        /// 默认战斗阶段集合：目前只有护盾反射。<b>为什么写成静态工厂而不是常量数组</b>：
        /// 阶段实例带内部状态（如 <c>ShieldReflectSkillStep.LastSubmittedCount</c>），
        /// 每局应当拿到新实例，不能跨局共享同一个对象。
        /// </summary>
        public static IReadOnlyList<ISkillInteractionPhase> CreateDefaultPhases()
        {
            ISkillInteractionPhase[] phases = new ISkillInteractionPhase[]
            {
                new ShieldReflectSkillStep()
            };

            return phases;
        }
    }
}
