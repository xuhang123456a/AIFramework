#nullable enable
using System;
using System.Threading;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Services;

namespace AIFramework.Core.Gameplay
{
    /// <summary>
    /// 玩法会话宿主（主板）。
    /// <para>
    /// <c>Core</c> 绝不 <c>new</c> 任何内核：进出门只走 <see cref="IGameplayCartridgeRegistry"/>，
    /// 由适配壳（Console / Unity Bootstrap）决定装配哪一套卡带。
    /// </para>
    /// </summary>
    public sealed class GameplaySessionHost : IDisposable
    {
        private static int _nextDefaultHostScope;

        private readonly object _gate = new object();
        private readonly IGameplayCartridgeRegistry _registry;
        private readonly IDiagnosticLogger? _diagnostics;
        private readonly uint _hostScopeId;
        private IGameplaySession? _session;
        private bool _creating;
        private GameplayCartridgeId? _currentCartridgeId;
        private GameSessionId _currentSessionId;
        private int _nextSessionSequence;
        private Lease? _owner;
        private bool _disposed;

        public sealed class Lease : IDisposable
        {
            private readonly GameplaySessionHost _host;
            private readonly GameSessionId _sessionId;
            private readonly GameplayCartridgeId _cartridgeId;

            internal Lease(GameplaySessionHost host, GameSessionId sessionId, GameplayCartridgeId cartridgeId)
            {
                _host = host;
                _sessionId = sessionId;
                _cartridgeId = cartridgeId;
            }

            public bool IsCurrent
            {
                get
                {
                    lock (_host._gate)
                    {
                        return ReferenceEquals(_host._owner, this);
                    }
                }
            }

            public IGameplaySession Session
            {
                get
                {
                    lock (_host._gate)
                    {
                        return ReferenceEquals(_host._owner, this)
                            ? _host._session!
                            : throw new ObjectDisposedException(nameof(Lease));
                    }
                }
            }

            public GameSessionId SessionId
            {
                get { return _sessionId; }
            }

            public GameplayResult EndAndCollect()
            {
                IGameplaySession session = Session;
                GameplayResult result = session.CollectResult();
                Dispose();
                ValidateResult(result, _sessionId, _cartridgeId);
                _host.LogSessionSafe(DiagnosticLogLevel.Info, "session.end",
                    result.CartridgeId.Value + " victory=" + result.IsVictory + " steps=" + result.StepCount,
                    _sessionId);
                return result;
            }

            public void Dispose()
            {
                lock (_host._gate)
                {
                    if (ReferenceEquals(_host._owner, this))
                    {
                        _host.ClearUnlocked();
                    }
                }
            }
        }

        public Lease BeginOwned(
            GameplayCartridgeId cartridgeId,
            in GameplayInitData init,
            object? payload = null,
            GameSessionId sessionId = default)
        {
            var request = new GameplaySessionRequest(cartridgeId, in init, payload, sessionId);
            return BeginOwned(in request);
        }

        public Lease BeginOwned(in GameplaySessionRequest request)
        {
            Lease lease;
            GameSessionId sessionId;
            string cartridgeValue = request.CartridgeId.Value;
            int levelId = request.Init.LevelId;
            lock (_gate)
            {
                BeginUnlocked(in request);
                sessionId = _currentSessionId;
                _owner = new Lease(this, sessionId, request.CartridgeId);
                lease = _owner;
            }

            LogSessionSafe(DiagnosticLogLevel.Info, "session.begin",
                cartridgeValue + " level=" + levelId,
                sessionId);
            return lease;
        }

        /// <summary>用装配层提供的卡带注册表创建宿主；此时还没有活跃会话。</summary>
        /// <param name="registry">卡带注册表，由适配壳注入。</param>
        /// <param name="hostScopeId">可选的确定性宿主作用域编号；为 0 时按进程内递增序列分配，防止多宿主共享总线时默认会话编号碰撞。</param>
        /// <exception cref="ArgumentNullException"><paramref name="registry"/> 为 <c>null</c>。</exception>
        public GameplaySessionHost(
            IGameplayCartridgeRegistry registry,
            uint hostScopeId = 0,
            IDiagnosticLogger? diagnostics = null)
        {
            if (registry == null)
            {
                throw new ArgumentNullException(nameof(registry));
            }

            _registry = registry;
            _diagnostics = diagnostics;
            _hostScopeId = hostScopeId != 0 ? hostScopeId : AllocateHostScopeId();
            _session = null;
            _currentCartridgeId = null;
            _currentSessionId = GameSessionId.None;
            _nextSessionSequence = 0;
        }

        /// <summary>当前是否存在未结算的活跃会话。</summary>
        public bool HasActiveSession
        {
            get
            {
                lock (_gate)
                {
                    return _session != null;
                }
            }
        }

        /// <summary>
        /// 当前活跃会话；无会话时为 <c>null</c>。
        /// <para>借用引用不授予释放权。调用方必须通过 <see cref="BeginOwned(GameplayCartridgeId, in GameplayInitData, object?, GameSessionId)"/> 返回的 <see cref="Lease"/> 结算或释放。</para>
        /// </summary>
        public IGameplaySession? Current
        {
            get
            {
                lock (_gate)
                {
                    return _session;
                }
            }
        }

        /// <summary>当前活跃会话的卡带标识；无活跃会话时为 <c>null</c>。</summary>
        public GameplayCartridgeId? CurrentCartridgeId
        {
            get
            {
                lock (_gate)
                {
                    return _currentCartridgeId;
                }
            }
        }

        /// <summary>当前活跃会话身份；无活跃会话时返回 <see cref="GameSessionId.None"/>。</summary>
        public GameSessionId CurrentSessionId
        {
            get
            {
                lock (_gate)
                {
                    return _currentSessionId;
                }
            }
        }

        private IGameplaySession BeginUnlocked(in GameplaySessionRequest request)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(GameplaySessionHost));
            // lock 允许同线程重入。工厂完成前不能再向同一宿主申请会话。
            if (_creating) throw new InvalidOperationException("Gameplay session creation is already in progress.");
            if (_session != null)
            {
                throw new InvalidOperationException(
                    "A gameplay session is already active; dispose or collect the active lease before BeginOwned.");
            }

            if (!request.CartridgeId.IsValid)
            {
                throw new ArgumentException("玩法卡带标识无效。", nameof(request));
            }

            GameSessionId sessionId = request.SessionId.IsValid
                ? request.SessionId
                : AllocateSessionIdUnlocked();
            GameplayInitData init = request.Init;
            var effectiveRequest = new GameplaySessionRequest(
                request.CartridgeId,
                in init,
                request.Payload,
                sessionId);
            IGameplaySession session;
            _creating = true;
            try
            {
                session = _registry.Create(in effectiveRequest)
                    ?? throw new InvalidOperationException("Registry returned no session for " + request.CartridgeId.Value);
                if (_disposed) throw new ObjectDisposedException(nameof(GameplaySessionHost));
            }
            finally
            {
                _creating = false;
            }

            _session = session;
            _currentCartridgeId = request.CartridgeId;
            _currentSessionId = sessionId;
            return session;
        }

        // CollectResult 正常返回后所有权已交还，即使报告无效也不能再次收取。
        private static void ValidateResult(GameplayResult result, GameSessionId sessionId, GameplayCartridgeId cartridgeId)
        {
            if (result == null || result.SessionId != sessionId || result.CartridgeId != cartridgeId)
            {
                throw new InvalidOperationException(
                    $"Invalid gameplay result: expected {cartridgeId.Value}/{sessionId.Value}, " +
                    $"received {result?.CartridgeId.Value}/{result?.SessionId.Value}.");
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _disposed = true;
                ClearUnlocked();
            }
        }

        private void ClearUnlocked()
        {
            _owner = null;
            _session = null;
            _currentCartridgeId = null;
            _currentSessionId = GameSessionId.None;
        }

        private static uint AllocateHostScopeId()
        {
            int next;
            do
            {
                next = Interlocked.Increment(ref _nextDefaultHostScope);
            }
            while (next == 0);

            return unchecked((uint)next);
        }

        private void LogSessionSafe(DiagnosticLogLevel level, string code, string message, GameSessionId sessionId)
        {
            IDiagnosticLogger? diagnostics = _diagnostics;
            if (diagnostics == null)
            {
                return;
            }

            try
            {
                diagnostics.Log(level, "Session", code, message, sessionId: sessionId);
            }
            catch (Exception)
            {
                // 诊断端口异常绝不得破坏会话状态机或向外冒泡。
            }
        }

        private GameSessionId AllocateSessionIdUnlocked()
        {
            int sequence;
            do
            {
                sequence = unchecked(++_nextSessionSequence);
            }
            while (sequence == 0);

            ulong combined = ((ulong)_hostScopeId << 32) | unchecked((uint)sequence);
            return new GameSessionId(combined);
        }
    }
}
