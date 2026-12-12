#nullable enable
using System;
using System.Collections.Generic;

namespace AIFramework.Contracts.Gameplay
{
    /// <summary>
    /// 开放式玩法卡带标识：替代封闭枚举 <see cref="GameplayKernelType"/> 的扩展入口。
    /// 新增玩法只需注册新 ID，无需修改 <c>Contracts</c> 或核心工厂枚举。
    /// </summary>
    public readonly struct GameplayCartridgeId : IEquatable<GameplayCartridgeId>
    {
        private readonly string? _value;

        public GameplayCartridgeId(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException("玩法卡带标识不能为空。", nameof(value));
            }

            _value = value.Trim();
        }

        /// <summary>规范化后的卡带标识字符串；未初始化（<c>default</c>）返回空串。</summary>
        public string Value
        {
            get { return _value ?? string.Empty; }
        }

        /// <summary>是否为有效非空标识。</summary>
        public bool IsValid
        {
            get { return !string.IsNullOrEmpty(_value); }
        }

        /// <summary>将旧版 <see cref="GameplayKernelType"/> 映射为对应的开放式卡带标识。</summary>
        public static GameplayCartridgeId FromKernelType(GameplayKernelType type)
        {
            return new GameplayCartridgeId(type.ToString());
        }

        /// <summary>尝试将当前标识解析为旧版 <see cref="GameplayKernelType"/>（用于向后兼容旧工厂）。</summary>
        public bool TryToKernelType(out GameplayKernelType kernelType)
        {
            if (!IsValid)
            {
                kernelType = default;
                return false;
            }

            return Enum.TryParse(Value, ignoreCase: false, out kernelType)
                && Enum.IsDefined(typeof(GameplayKernelType), kernelType);
        }

        public bool Equals(GameplayCartridgeId other)
        {
            return string.Equals(Value, other.Value, StringComparison.Ordinal);
        }

        public override bool Equals(object? obj)
        {
            return obj is GameplayCartridgeId other && Equals(other);
        }

        public override int GetHashCode()
        {
            return StringComparer.Ordinal.GetHashCode(Value);
        }

        public override string ToString()
        {
            return Value;
        }

        public static bool operator ==(GameplayCartridgeId left, GameplayCartridgeId right)
        {
            return left.Equals(right);
        }

        public static bool operator !=(GameplayCartridgeId left, GameplayCartridgeId right)
        {
            return !left.Equals(right);
        }
    }

    /// <summary>
    /// 开放式开局请求：在标准 <see cref="GameplayInitData"/> 之外允许按需附带卡带专属只读负载（如自定义关卡、剧本）。
    /// </summary>
    public readonly struct GameplaySessionRequest
    {
        public GameplaySessionRequest(
            GameplayCartridgeId cartridgeId,
            in GameplayInitData init,
            object? payload = null)
        {
            if (!cartridgeId.IsValid)
            {
                throw new ArgumentException("玩法卡带标识无效。", nameof(cartridgeId));
            }

            CartridgeId = cartridgeId;
            Init = init;
            Payload = payload;
        }

        /// <summary>目标卡带标识。</summary>
        public GameplayCartridgeId CartridgeId { get; }

        /// <summary>标准进门数据快照。</summary>
        public GameplayInitData Init { get; }

        /// <summary>可选的卡带专属负载对象（无负载时为 <c>null</c>）。</summary>
        public object? Payload { get; }
    }

    /// <summary>按开局请求创建会话实例的工厂委托。</summary>
    public delegate IGameplaySession GameplaySessionCreator(in GameplaySessionRequest request);

    /// <summary>可插拔玩法卡带提供者（供模块向注册表自注册玩法）。</summary>
    public interface IGameplayCartridgeProvider
    {
        /// <summary>卡带唯一标识。</summary>
        GameplayCartridgeId Id { get; }

        /// <summary>按请求创建一局新会话。</summary>
        IGameplaySession Create(in GameplaySessionRequest request);
    }

    /// <summary>
    /// 开放式玩法卡带注册表：支持运行期/装配期动态注册、注销与创建会话，消除封闭枚举限制。
    /// </summary>
    public interface IGameplayCartridgeRegistry
    {
        /// <summary>当前已注册的全部卡带标识。</summary>
        IReadOnlyCollection<GameplayCartridgeId> RegisteredIds { get; }

        /// <summary>注册一个卡带创建器；同一标识重复注册抛 <see cref="InvalidOperationException"/>。</summary>
        void Register(GameplayCartridgeId id, GameplaySessionCreator creator);

        /// <summary>通过提供者接口注册卡带；同一标识重复注册抛 <see cref="InvalidOperationException"/>。</summary>
        void Register(IGameplayCartridgeProvider provider);

        /// <summary>注销卡带；不存在返回 <c>false</c>。</summary>
        bool Unregister(GameplayCartridgeId id);

        /// <summary>判断指定卡带是否已注册。</summary>
        bool IsRegistered(GameplayCartridgeId id);

        /// <summary>尝试按请求创建会话；未注册返回 <c>false</c>。</summary>
        bool TryCreate(in GameplaySessionRequest request, out IGameplaySession? session);

        /// <summary>按请求创建会话；未注册抛 <see cref="InvalidOperationException"/>。</summary>
        IGameplaySession Create(in GameplaySessionRequest request);
    }
}
