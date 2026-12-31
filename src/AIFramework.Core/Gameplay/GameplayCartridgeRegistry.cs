#nullable enable
using System;
using System.Collections.Generic;
using AIFramework.Contracts.Gameplay;

namespace AIFramework.Core.Gameplay
{
    /// <summary>
    /// 开放式玩法卡带注册表：新增玩法只需外部注册，不必修改核心宿主。
    /// </summary>
    public sealed class GameplayCartridgeRegistry : IGameplayCartridgeRegistry
    {
        private readonly Dictionary<GameplayCartridgeId, GameplaySessionCreator> _creators =
            new Dictionary<GameplayCartridgeId, GameplaySessionCreator>();

        /// <inheritdoc />
        public IReadOnlyCollection<GameplayCartridgeId> RegisteredIds
        {
            get { return _creators.Keys; }
        }

        /// <inheritdoc />
        public void Register(GameplayCartridgeId id, GameplaySessionCreator creator)
        {
            if (!id.IsValid)
            {
                throw new ArgumentException("玩法卡带标识无效。", nameof(id));
            }

            if (creator == null)
            {
                throw new ArgumentNullException(nameof(creator));
            }

            if (_creators.ContainsKey(id))
            {
                throw new InvalidOperationException("玩法卡带已注册：" + id.Value + "。");
            }

            _creators.Add(id, creator);
        }

        /// <inheritdoc />
        public void Register(IGameplayCartridgeProvider provider)
        {
            if (provider == null)
            {
                throw new ArgumentNullException(nameof(provider));
            }

            Register(provider.Id, provider.Create);
        }

        /// <inheritdoc />
        public bool Unregister(GameplayCartridgeId id)
        {
            if (!id.IsValid)
            {
                return false;
            }

            return _creators.Remove(id);
        }

        /// <inheritdoc />
        public bool IsRegistered(GameplayCartridgeId id)
        {
            return id.IsValid && _creators.ContainsKey(id);
        }

        /// <inheritdoc />
        public bool TryCreate(in GameplaySessionRequest request, out IGameplaySession? session)
        {
            if (!request.CartridgeId.IsValid)
            {
                session = null;
                return false;
            }

            if (_creators.TryGetValue(request.CartridgeId, out GameplaySessionCreator? creator))
            {
                session = CreateChecked(creator, in request);
                return true;
            }

            session = null;
            return false;
        }

        /// <inheritdoc />
        public IGameplaySession Create(in GameplaySessionRequest request)
        {
            if (!request.CartridgeId.IsValid)
            {
                throw new ArgumentException("玩法卡带标识无效。", nameof(request));
            }

            if (_creators.TryGetValue(request.CartridgeId, out GameplaySessionCreator? creator))
            {
                return CreateChecked(creator, in request);
            }

            throw new InvalidOperationException("未注册玩法卡带：" + request.CartridgeId.Value + "。");
        }

        private static IGameplaySession CreateChecked(GameplaySessionCreator creator, in GameplaySessionRequest request)
        {
            return creator(in request)
                ?? throw new InvalidOperationException("玩法工厂返回了空会话：" + request.CartridgeId.Value);
        }
    }
}
