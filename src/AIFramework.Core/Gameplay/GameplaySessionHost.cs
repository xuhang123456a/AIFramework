#nullable enable
using System;
using AIFramework.Contracts.Gameplay;

namespace AIFramework.Core.Gameplay
{
    /// <summary>
    /// 玩法会话宿主（主板）。
    /// <para>
    /// <c>Core</c> 绝不 <c>new</c> 任何内核：进出门只走 <see cref="IGameplayKernelFactory"/>，
    /// 由适配壳（Console / Unity Bootstrap）决定装配哪一套卡带。
    /// </para>
    /// </summary>
    public sealed class GameplaySessionHost : IDisposable
    {
        private readonly IGameplayKernelFactory _factory;
        private IGameplaySession? _session;
        private GameplayCartridgeId? _currentCartridgeId;
        private Lease? _owner;
        private bool _disposed;

        public sealed class Lease : IDisposable
        {
            private readonly GameplaySessionHost _host;

            internal Lease(GameplaySessionHost host) => _host = host;

            public bool IsCurrent => ReferenceEquals(_host._owner, this);

            public IGameplaySession Session => IsCurrent ? _host._session! : throw new ObjectDisposedException(nameof(Lease));

            public GameplayResult EndAndCollect()
            {
                GameplayResult result = Session.CollectResult();
                Dispose();
                return result;
            }

            public void Dispose()
            {
                if (IsCurrent) _host.Clear();
            }
        }

        public Lease BeginOwned(GameplayKernelType type, in GameplayInitData init)
        {
            Begin(type, in init);
            return _owner = new Lease(this);
        }

        public Lease BeginOwned(in GameplaySessionRequest request)
        {
            Begin(in request);
            return _owner = new Lease(this);
        }

        /// <summary>用装配层提供的工厂创建宿主；此时还没有活跃会话。</summary>
        /// <param name="factory">内核工厂，由适配壳注入。</param>
        /// <exception cref="ArgumentNullException"><paramref name="factory"/> 为 <c>null</c>。</exception>
        public GameplaySessionHost(IGameplayKernelFactory factory)
        {
            if (factory == null)
            {
                throw new ArgumentNullException(nameof(factory));
            }

            _factory = factory;
            _session = null;
            _currentCartridgeId = null;
        }

        /// <summary>当前是否存在未结算的活跃会话。</summary>
        public bool HasActiveSession
        {
            get { return _session != null; }
        }

        /// <summary>
        /// 当前活跃会话；无会话时为 <c>null</c>。
        /// <para>
        /// <b>为什么必须有这个属性</b>：宿主/关卡脚本常常需要"拿到刚开的这局"（例如转成
        /// <see cref="IRealtimeSandbox"/> 布场）。若只暴露 <see cref="HasActiveSession"/>，调用方只能自己
        /// 镜像一份引用，两侧一旦不同步就会重复 <see cref="Begin"/> 抛异常。
        /// </para>
        /// <para>借用引用不授予释放权。场景仅使用开局时取得的 Lease 结算或释放。</para>
        /// </summary>
        public IGameplaySession? Current
        {
            get { return _session; }
        }

        /// <summary>当前活跃会话的卡带标识；无活跃会话时为 <c>null</c>。</summary>
        public GameplayCartridgeId? CurrentCartridgeId
        {
            get { return _currentCartridgeId; }
        }

        /// <summary>开启一局：向工厂申请会话并接管所有权。</summary>
        /// <param name="type">要装配的玩法卡带类型。</param>
        /// <param name="init">战前数据快照（<c>in</c> 只读引用，不复制）。</param>
        /// <returns>新建的会话，调用方只允许 <c>Step</c> 推进；结算必须走 <see cref="EndAndCollect"/>。</returns>
        /// <exception cref="InvalidOperationException">已有活跃会话未结算。</exception>
        public IGameplaySession Begin(GameplayKernelType type, in GameplayInitData init)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(GameplaySessionHost));
            if (_session != null)
            {
                throw new InvalidOperationException(
                    "A gameplay session is already active; call EndAndCollect or Release before Begin.");
            }

            IGameplaySession session = _factory.Create(type, in init);
            _session = session;
            _currentCartridgeId = GameplayCartridgeId.FromKernelType(type);
            return session;
        }

        /// <summary>按开放式卡带标识开启一局，支持可选卡带负载透传。</summary>
        public IGameplaySession Begin(GameplayCartridgeId cartridgeId, in GameplayInitData init, object? payload = null)
        {
            var request = new GameplaySessionRequest(cartridgeId, in init, payload);
            return Begin(in request);
        }

        /// <summary>按开放式开局请求开启一局；若底层工厂实现了 <see cref="IGameplayCartridgeRegistry"/> 则直接路由，否则尝试兼容回退。</summary>
        public IGameplaySession Begin(in GameplaySessionRequest request)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(GameplaySessionHost));
            if (_session != null)
            {
                throw new InvalidOperationException(
                    "A gameplay session is already active; call EndAndCollect or Release before Begin.");
            }

            IGameplaySession session;
            if (_factory is IGameplayCartridgeRegistry registry)
            {
                session = registry.Create(in request);
            }
            else if (request.Payload == null && request.CartridgeId.TryToKernelType(out GameplayKernelType legacyType))
            {
                session = _factory.Create(legacyType, request.Init);
            }
            else
            {
                throw new NotSupportedException(
                    "Current kernel factory does not implement IGameplayCartridgeRegistry for cartridge '"
                    + request.CartridgeId.Value + "'.");
            }

            _session = session;
            _currentCartridgeId = request.CartridgeId;
            return session;
        }

        /// <summary>
        /// 结算当前会话：调用 <see cref="IGameplaySession.CollectResult"/> 后立即释放引用。
        /// <para>
        /// <c>CollectResult</c> 自身抛出的异常（未结束就结算、二次结算等）原样冒泡，不包装、不吞；
        /// 抛出时引用保持不动，由调用方决定 <see cref="Release"/> 还是继续等待结束。
        /// </para>
        /// </summary>
        /// <returns>本局结算报告。</returns>
        /// <exception cref="InvalidOperationException">当前没有活跃会话。</exception>
        public GameplayResult EndAndCollect()
        {
            if (_owner != null) throw new InvalidOperationException("Use the owning lease to collect this session.");
            IGameplaySession session = _session
                ?? throw new InvalidOperationException("No active gameplay session to end.");

            GameplayResult result = session.CollectResult();
            Clear();
            return result;
        }

        /// <summary>只释放通过普通 Begin 创建的会话，不干预场景持有的 Lease。</summary>
        public void Release()
        {
            if (_owner == null) Clear();
        }

        public void Dispose()
        {
            _disposed = true;
            Clear();
        }

        private void Clear()
        {
            _owner = null;
            _session = null;
            _currentCartridgeId = null;
        }
    }
}
