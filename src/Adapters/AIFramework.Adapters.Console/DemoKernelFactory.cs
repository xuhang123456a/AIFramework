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

namespace AIFramework.Adapters.Console
{
    /// <summary>
    /// 装配层的内核工厂：基于开放式 <see cref="GameplayCartridgeRegistry"/> 注册全部内置卡带，
    /// 支持外部动态追加新玩法，不再通过封闭枚举与硬编码分支扩展。
    /// </summary>
    public sealed class DemoKernelFactory : IGameplayKernelFactory, IGameplayCartridgeRegistry
    {
        private readonly ISpatialQuery _spatial;
        private readonly IReadOnlyList<ISkillInteractionPhase> _phases;
        private readonly IBinaryTableLoader? _cardTable;
        private readonly GameplayCartridgeRegistry _registry;

        public DemoKernelFactory(
            ISpatialQuery spatial,
            IReadOnlyList<ISkillInteractionPhase> phases,
            IBinaryTableLoader? cardTable = null)
        {
            _spatial = spatial ?? throw new ArgumentNullException(nameof(spatial));
            _phases = phases;
            _cardTable = cardTable;
            _registry = new GameplayCartridgeRegistry();
            RegisterBuiltInCartridges();
        }

        public BattleWorld? LastRealtime { get; private set; }

        /// <inheritdoc />
        public IReadOnlyCollection<GameplayCartridgeId> RegisteredIds
        {
            get { return _registry.RegisteredIds; }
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
                return new TetrisWorld(in init);            });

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

        /// <summary>默认战斗阶段：盾牌反射技能切片。</summary>
        public static IReadOnlyList<ISkillInteractionPhase> DefaultPhases()
        {
            ISkillInteractionPhase[] phases = new ISkillInteractionPhase[]
            {
                new ShieldReflectSkillStep()
            };
            return phases;
        }
    }
}
