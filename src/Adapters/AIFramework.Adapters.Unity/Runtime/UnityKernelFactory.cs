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
using AIFramework.Kernel.Turn.AutoChess;
using AIFramework.Kernel.Turn.BoardGame;
using AIFramework.Kernel.Turn.CardBattle;
using AIFramework.Kernel.Turn.Match3;
using AIFramework.Kernel.Turn.MineSweeper;
using AIFramework.Kernel.Turn.Monopoly;
using AIFramework.Kernel.Turn.Platformer;
using AIFramework.Kernel.Turn.Puzzle;
using AIFramework.Kernel.Turn.Rhythm;
using AIFramework.Kernel.Turn.Roguelike;
using AIFramework.Kernel.Turn.Runner;
using AIFramework.Kernel.Turn.Tactics;
using AIFramework.Kernel.Turn.Tetris;
using AIFramework.Kernel.Turn.VisualNovel;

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

        /// <summary>卡牌子表加载器；为 <c>null</c> 时卡牌内核用内置牌库。</summary>
        private readonly IBinaryTableLoader? _cardTable;

        private readonly GameplayCartridgeRegistry _registry;

        public UnityKernelFactory(ISpatialQuery spatial, IReadOnlyList<ISkillInteractionPhase> phases)
            : this(spatial, phases, null)
        {
        }

        /// <summary>注入端口、阶段与卡牌子表加载器。</summary>
        /// <param name="spatial">空间查询端口。</param>
        /// <param name="phases">技能交互阶段。</param>
        /// <param name="cardTable">卡牌子表加载器（可空）。</param>
        /// <exception cref="ArgumentNullException"><paramref name="spatial"/> 为 <c>null</c>。</exception>
        public UnityKernelFactory(
            ISpatialQuery spatial,
            IReadOnlyList<ISkillInteractionPhase> phases,
            IBinaryTableLoader? cardTable)
        {
            if (spatial == null)
            {
                throw new ArgumentNullException(nameof(spatial));
            }

            _spatial = spatial;
            _phases = phases;
            _cardTable = cardTable;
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

            _registry.Register(new GameplayCartridgeId("CardBattle"), (in GameplaySessionRequest request) =>
            {
                LastRealtime = null;
                GameplayInitData init = request.Init;
                return _cardTable == null
                    ? new CardBattleWorld(in init)
                    : new CardBattleWorld(in init, _cardTable);
            });

            _registry.Register(new GameplayCartridgeId("Match3"), (in GameplaySessionRequest request) =>
            {
                LastRealtime = null;
                GameplayInitData init = request.Init;
                return new Match3World(in init);
            });

            _registry.Register(new GameplayCartridgeId("Puzzle"), (in GameplaySessionRequest request) =>
            {
                LastRealtime = null;
                GameplayInitData init = request.Init;
                if (request.Payload is PuzzleCustomLevelPayload custom)
                {
                    return new PuzzleWorld(in init, custom.Rows, custom.SourceName);
                }

                return new PuzzleWorld(in init);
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

            _registry.Register(new GameplayCartridgeId("Tetris"), (in GameplaySessionRequest request) =>
            {
                LastRealtime = null;
                GameplayInitData init = request.Init;
                return new TetrisWorld(in init);
            });

            _registry.Register(new GameplayCartridgeId("AutoChess"), (in GameplaySessionRequest request) =>
            {
                LastRealtime = null;
                GameplayInitData init = request.Init;
                return new AutoChessWorld(in init);
            });

            _registry.Register(new GameplayCartridgeId("BoardGame"), (in GameplaySessionRequest request) =>
            {
                LastRealtime = null;
                GameplayInitData init = request.Init;
                return new BoardGameWorld(in init);
            });

            _registry.Register(new GameplayCartridgeId("Monopoly"), (in GameplaySessionRequest request) =>
            {
                LastRealtime = null;
                GameplayInitData init = request.Init;
                return new MonopolyWorld(in init);
            });

            _registry.Register(new GameplayCartridgeId("Platformer"), (in GameplaySessionRequest request) =>
            {
                LastRealtime = null;
                GameplayInitData init = request.Init;
                return new PlatformerWorld(in init);
            });

            _registry.Register(new GameplayCartridgeId("Rhythm"), (in GameplaySessionRequest request) =>
            {
                LastRealtime = null;
                GameplayInitData init = request.Init;
                var world = new RhythmWorld(in init);
                if (request.Payload is RhythmLaunchOptions options)
                {
                    world.AutoPlay = options.AutoPlay;
                }

                return world;
            });

            _registry.Register(new GameplayCartridgeId("Roguelike"), (in GameplaySessionRequest request) =>
            {
                LastRealtime = null;
                GameplayInitData init = request.Init;
                return new RoguelikeWorld(in init);
            });

            _registry.Register(new GameplayCartridgeId("Runner"), (in GameplaySessionRequest request) =>
            {
                LastRealtime = null;
                GameplayInitData init = request.Init;
                return new RunnerWorld(in init);
            });

            _registry.Register(new GameplayCartridgeId("Tactics"), (in GameplaySessionRequest request) =>
            {
                LastRealtime = null;
                GameplayInitData init = request.Init;
                return new TacticsWorld(in init);
            });

            _registry.Register(new GameplayCartridgeId("VisualNovel"), (in GameplaySessionRequest request) =>
            {
                LastRealtime = null;
                if (!(request.Payload is VisualNovelScriptPayload scriptPayload))
                {
                    throw new ArgumentException("VisualNovel 卡带需要提供 VisualNovelScriptPayload。");
                }

                GameplayInitData init = request.Init;
                return new VisualNovelWorld(in init, scriptPayload.Script, scriptPayload.StartNodeId);
            });
        }

        /// <summary>
        /// Phase 1 的默认战斗阶段集合：目前只有护盾反射。<b>为什么写成静态工厂而不是常量数组</b>：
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
