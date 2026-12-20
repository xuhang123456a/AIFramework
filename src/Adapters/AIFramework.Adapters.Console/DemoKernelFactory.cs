#nullable enable
using System;
using System.Collections.Generic;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Ports;
using AIFramework.Core.Gameplay;
using AIFramework.Kernel.Realtime;

namespace AIFramework.Adapters.Console
{
    /// <summary>
    /// 装配层的内核工厂：基于开放式 <see cref="GameplayCartridgeRegistry"/> 注册全部内置卡带，
    /// 支持外部动态追加新玩法，不再通过封闭枚举与硬编码分支扩展。
    /// </summary>
    public sealed partial class DemoKernelFactory : IGameplayKernelFactory, IGameplayCartridgeRegistry
    {
        private readonly ISpatialQuery? _spatial;
        private readonly IReadOnlyList<ISkillInteractionPhase> _phases;
        private readonly GameplayCartridgeRegistry _registry;

        public DemoKernelFactory(
            ISpatialQuery spatial,
            IReadOnlyList<ISkillInteractionPhase> phases,
            IBinaryTableLoader? tableLoader = null)
        {
            _ = tableLoader;
            // MockSpatialWorld 只能绑定一局。默认使用每局自有的线性查询，保留外部查询注入。
            if (spatial == null) throw new ArgumentNullException(nameof(spatial));
            _spatial = spatial is MockSpatialWorld ? null : spatial;
            _phases = phases;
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
    }
}
