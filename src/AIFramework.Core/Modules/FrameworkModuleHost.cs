#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using AIFramework.Contracts.Cqe;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Modules;
using AIFramework.Contracts.Ports;

namespace AIFramework.Core.Modules
{
    /// <summary>
    /// 默认模块上下文实现（供宿主装配层构造）。
    /// </summary>
    public sealed class FrameworkModuleContext : IFrameworkModuleContext
    {
        public FrameworkModuleContext(
            ICqeBus bus,
            ITimeProvider time,
            IRandomSource random,
            ILogger logger,
            IBinaryTableLoader tables,
            IStoragePort storage,
            IAssetLoader assets,
            IAsyncAssetLoader asyncAssets,
            IGameplayCartridgeRegistry cartridges)
        {
            Bus = bus ?? throw new ArgumentNullException(nameof(bus));
            Time = time ?? throw new ArgumentNullException(nameof(time));
            Random = random ?? throw new ArgumentNullException(nameof(random));
            Logger = logger ?? throw new ArgumentNullException(nameof(logger));
            Tables = tables ?? throw new ArgumentNullException(nameof(tables));
            Storage = storage ?? throw new ArgumentNullException(nameof(storage));
            Assets = assets ?? throw new ArgumentNullException(nameof(assets));
            AsyncAssets = asyncAssets ?? throw new ArgumentNullException(nameof(asyncAssets));
            Cartridges = cartridges ?? throw new ArgumentNullException(nameof(cartridges));
        }

        public ICqeBus Bus { get; }

        public ITimeProvider Time { get; }

        public IRandomSource Random { get; }

        public ILogger Logger { get; }

        public IBinaryTableLoader Tables { get; }

        public IStoragePort Storage { get; }

        public IAssetLoader Assets { get; }

        public IAsyncAssetLoader AsyncAssets { get; }

        public IGameplayCartridgeRegistry Cartridges { get; }
    }

    /// <summary>
    /// 可插拔模块宿主：管理模块注册、按模块幂等安装（可选模块容错降级）与逆序卸载。
    /// </summary>
    public sealed class FrameworkModuleHost
    {
        private readonly List<IFrameworkModule> _modules = new List<IFrameworkModule>();
        private readonly Dictionary<string, IFrameworkModule> _byName =
            new Dictionary<string, IFrameworkModule>(StringComparer.Ordinal);
        private readonly HashSet<string> _installed = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _failed = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<IFrameworkModule> _installedOrder = new List<IFrameworkModule>();

        /// <summary>已注册模块总数。</summary>
        public int Count
        {
            get { return _modules.Count; }
        }

        /// <summary>已成功安装的模块总数。</summary>
        public int InstalledCount
        {
            get { return _installedOrder.Count; }
        }

        /// <summary>注册一个模块；同名模块重复注册抛 <see cref="InvalidOperationException"/>。</summary>
        public void Register(IFrameworkModule module)
        {
            if (module == null)
            {
                throw new ArgumentNullException(nameof(module));
            }

            if (string.IsNullOrWhiteSpace(module.Name))
            {
                throw new ArgumentException("模块名称不能为空。", nameof(module));
            }

            if (_byName.ContainsKey(module.Name))
            {
                throw new InvalidOperationException("模块重复注册：" + module.Name + "。");
            }

            _modules.Add(module);
            _byName.Add(module.Name, module);
        }

        /// <summary>幂等安装全部已注册模块；已安装模块不重复调用 <see cref="IFrameworkModule.Install"/>。</summary>
        public void InstallAll(IFrameworkModuleContext context)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            for (int i = 0; i < _modules.Count; i++)
            {
                IFrameworkModule module = _modules[i];
                if (_installed.Contains(module.Name))
                {
                    continue;
                }

                ScopedModuleContext scoped = new ScopedModuleContext(context);
                try
                {
                    module.Install(scoped);
                    scoped.Seal();
                    _installed.Add(module.Name);
                    _failed.Remove(module.Name);
                    _installedOrder.Add(module);
                }
                catch (Exception exception)
                {
                    Exception? cleanupError = scoped.Rollback();
                    cleanupError = TryUninstall(module) ?? cleanupError;

                    if (module.IsOptional && IsRecoverableOptionalFailure(exception))
                    {
                        _failed.Add(module.Name);
                        string message = "可选模块 '" + module.Name + "' 装配失败，已跳过：" + exception.Message;
                        if (cleanupError != null)
                        {
                            message += "；回滚或卸载失败：" + cleanupError.Message;
                        }

                        context.Logger.Error(message);
                        continue;
                    }

                    if (cleanupError != null)
                    {
                        exception.Data["FrameworkModuleHost.CleanupFailure"] = cleanupError;
                    }

                    throw;
                }
            }
        }

        /// <summary>判断指定名称的模块是否已安装成功。</summary>
        public bool IsInstalled(string name)
        {
            return !string.IsNullOrEmpty(name) && _installed.Contains(name);
        }

        /// <summary>判断指定可选模块是否在最近一次安装中失败跳过。</summary>
        public bool IsFailed(string name)
        {
            return !string.IsNullOrEmpty(name) && _failed.Contains(name);
        }

        /// <summary>按类型查询已注册（或已安装）的模块实例。</summary>
        public bool TryGet<TModule>(out TModule? module)
            where TModule : class, IFrameworkModule
        {
            for (int i = 0; i < _modules.Count; i++)
            {
                if (_modules[i] is TModule typed)
                {
                    module = typed;
                    return true;
                }
            }

            module = null;
            return false;
        }

        /// <summary>按安装顺序逆序卸载全部已安装模块。</summary>
        public void UninstallAll()
        {
            for (int i = _installedOrder.Count - 1; i >= 0; i--)
            {
                IFrameworkModule module = _installedOrder[i];
                try
                {
                    module.Uninstall();
                }
                finally
                {
                    _installed.Remove(module.Name);
                }
            }

            _installedOrder.Clear();
        }

        private static bool IsRecoverableOptionalFailure(Exception exception)
        {
            return exception is InvalidOperationException
                || exception is InvalidDataException
                || exception is IOException
                || exception is ArgumentException;
        }

        private static Exception? TryUninstall(IFrameworkModule module)
        {
            try
            {
                module.Uninstall();
                return null;
            }
            catch (Exception exception)
            {
                return exception;
            }
        }

        /// <summary>安装期作用域上下文：记录新增注册，消费作用域内主动取消，并在失败时仅逆序回滚仍活跃的注册。</summary>
        private sealed class ScopedModuleContext : IFrameworkModuleContext, ICqeBus, IGameplayCartridgeRegistry
        {
            private enum EntryKind
            {
                Command,
                Query,
                Event,
                Cartridge
            }

            private sealed class RollbackEntry
            {
                public EntryKind Kind;
                public Type? PrimaryType;
                public Type? SecondaryType;
                public object? Target;
                public GameplayCartridgeId CartridgeId;
                public Action Undo;
                public bool Active;

                public RollbackEntry(
                    EntryKind kind,
                    Type? primaryType,
                    Type? secondaryType,
                    object? target,
                    GameplayCartridgeId cartridgeId,
                    Action undo)
                {
                    Kind = kind;
                    PrimaryType = primaryType;
                    SecondaryType = secondaryType;
                    Target = target;
                    CartridgeId = cartridgeId;
                    Undo = undo;
                    Active = true;
                }
            }

            private sealed class ScopedEventRelay<TEvent> : IEventHandler<TEvent>
                where TEvent : struct, IEvent
            {
                private readonly IEventHandler<TEvent> _inner;

                public ScopedEventRelay(IEventHandler<TEvent> inner)
                {
                    _inner = inner;
                }

                public void Handle(in TEvent evt)
                {
                    _inner.Handle(in evt);
                }
            }

            private readonly IFrameworkModuleContext _context;
            private readonly ICqeBus _bus;
            private readonly IGameplayCartridgeRegistry _cartridges;
            private readonly List<RollbackEntry> _entries = new List<RollbackEntry>();
            private bool _recording = true;

            internal ScopedModuleContext(IFrameworkModuleContext context)
            {
                _context = context;
                _bus = context.Bus;
                _cartridges = context.Cartridges;
            }

            public ICqeBus Bus
            {
                get { return this; }
            }

            public ITimeProvider Time
            {
                get { return _context.Time; }
            }

            public IRandomSource Random
            {
                get { return _context.Random; }
            }

            public ILogger Logger
            {
                get { return _context.Logger; }
            }

            public IBinaryTableLoader Tables
            {
                get { return _context.Tables; }
            }

            public IStoragePort Storage
            {
                get { return _context.Storage; }
            }

            public IAssetLoader Assets
            {
                get { return _context.Assets; }
            }

            public IAsyncAssetLoader AsyncAssets
            {
                get { return _context.AsyncAssets; }
            }

            public IGameplayCartridgeRegistry Cartridges
            {
                get { return this; }
            }

            public IReadOnlyCollection<GameplayCartridgeId> RegisteredIds
            {
                get { return _cartridges.RegisteredIds; }
            }

            public void Send<TCommand>(in TCommand command)
                where TCommand : struct, ICommand
            {
                _bus.Send(in command);
            }

            public TResult Query<TQuery, TResult>(in TQuery query)
                where TQuery : struct, IQuery<TResult>
            {
                return _bus.Query<TQuery, TResult>(in query);
            }

            public void Publish<TEvent>(in TEvent evt)
                where TEvent : struct, IEvent
            {
                _bus.Publish(in evt);
            }

            public void RegisterCommandHandler<TCommand>(ICommandHandler<TCommand> handler)
                where TCommand : struct, ICommand
            {
                _bus.RegisterCommandHandler(handler);
                if (_recording)
                {
                    _entries.Add(new RollbackEntry(
                        EntryKind.Command,
                        typeof(TCommand),
                        null,
                        handler,
                        default,
                        () => _bus.UnregisterCommandHandler<TCommand>()));
                }
            }

            public void RegisterQueryHandler<TQuery, TResult>(IQueryHandler<TQuery, TResult> handler)
                where TQuery : struct, IQuery<TResult>
            {
                _bus.RegisterQueryHandler(handler);
                if (_recording)
                {
                    _entries.Add(new RollbackEntry(
                        EntryKind.Query,
                        typeof(TQuery),
                        typeof(TResult),
                        handler,
                        default,
                        () => _bus.UnregisterQueryHandler<TQuery, TResult>()));
                }
            }

            public void UnregisterCommandHandler<TCommand>()
                where TCommand : struct, ICommand
            {
                if (_recording)
                {
                    RollbackEntry? owned = FindLastActive(EntryKind.Command, typeof(TCommand), null, null, default);
                    if (owned == null)
                    {
                        return;
                    }

                    owned.Active = false;
                }

                _bus.UnregisterCommandHandler<TCommand>();
            }

            public void UnregisterQueryHandler<TQuery, TResult>()
                where TQuery : struct, IQuery<TResult>
            {
                if (_recording)
                {
                    RollbackEntry? owned = FindLastActive(EntryKind.Query, typeof(TQuery), typeof(TResult), null, default);
                    if (owned == null)
                    {
                        return;
                    }

                    owned.Active = false;
                }

                _bus.UnregisterQueryHandler<TQuery, TResult>();
            }

            public void Subscribe<TEvent>(IEventHandler<TEvent> handler)
                where TEvent : struct, IEvent
            {
                if (handler == null)
                {
                    _bus.Subscribe(handler!);
                    return;
                }

                if (_recording)
                {
                    // 用独立中继包装本作用域订阅，确保退订与回滚只撤销本次订阅，绝不误删外部同一 handler 的既有订阅。
                    var relay = new ScopedEventRelay<TEvent>(handler);
                    _bus.Subscribe(relay);
                    _entries.Add(new RollbackEntry(
                        EntryKind.Event,
                        typeof(TEvent),
                        null,
                        handler,
                        default,
                        () => _bus.Unsubscribe(relay)));
                    return;
                }

                _bus.Subscribe(handler);
            }

            public bool Unsubscribe<TEvent>(IEventHandler<TEvent> handler)
                where TEvent : struct, IEvent
            {
                if (_recording)
                {
                    RollbackEntry? owned = FindLastActive(EntryKind.Event, typeof(TEvent), null, handler, default);
                    if (owned == null)
                    {
                        return false;
                    }

                    owned.Active = false;
                    owned.Undo();
                    return true;
                }

                return _bus.Unsubscribe(handler);
            }

            public void Register(GameplayCartridgeId id, GameplaySessionCreator creator)
            {
                _cartridges.Register(id, creator);
                if (_recording)
                {
                    _entries.Add(new RollbackEntry(
                        EntryKind.Cartridge,
                        null,
                        null,
                        null,
                        id,
                        () => _cartridges.Unregister(id)));
                }
            }

            public void Register(IGameplayCartridgeProvider provider)
            {
                _cartridges.Register(provider);
                if (_recording)
                {
                    GameplayCartridgeId id = provider.Id;
                    _entries.Add(new RollbackEntry(
                        EntryKind.Cartridge,
                        null,
                        null,
                        null,
                        id,
                        () => _cartridges.Unregister(id)));
                }
            }

            public bool Unregister(GameplayCartridgeId id)
            {
                if (_recording)
                {
                    RollbackEntry? owned = FindLastActive(EntryKind.Cartridge, null, null, null, id);
                    if (owned == null)
                    {
                        return false;
                    }

                    owned.Active = false;
                }

                return _cartridges.Unregister(id);
            }

            public bool IsRegistered(GameplayCartridgeId id)
            {
                return _cartridges.IsRegistered(id);
            }

            public bool TryCreate(in GameplaySessionRequest request, out IGameplaySession? session)
            {
                return _cartridges.TryCreate(in request, out session);
            }

            public IGameplaySession Create(in GameplaySessionRequest request)
            {
                return _cartridges.Create(in request);
            }

            internal void Seal()
            {
                _recording = false;
                _entries.Clear();
            }

            internal Exception? Rollback()
            {
                _recording = false;
                Exception? firstError = null;
                for (int i = _entries.Count - 1; i >= 0; i--)
                {
                    RollbackEntry entry = _entries[i];
                    if (!entry.Active)
                    {
                        continue;
                    }

                    entry.Active = false;
                    try
                    {
                        entry.Undo();
                    }
                    catch (Exception exception)
                    {
                        if (firstError == null)
                        {
                            firstError = exception;
                        }
                    }
                }

                _entries.Clear();
                return firstError;
            }

            private RollbackEntry? FindLastActive(
                EntryKind kind,
                Type? primaryType,
                Type? secondaryType,
                object? target,
                GameplayCartridgeId cartridgeId)
            {
                for (int i = _entries.Count - 1; i >= 0; i--)
                {
                    RollbackEntry entry = _entries[i];
                    if (!entry.Active || entry.Kind != kind)
                    {
                        continue;
                    }

                    if (primaryType != null && entry.PrimaryType != primaryType)
                    {
                        continue;
                    }

                    if (secondaryType != null && entry.SecondaryType != secondaryType)
                    {
                        continue;
                    }

                    if (target != null && !ReferenceEquals(entry.Target, target))
                    {
                        continue;
                    }

                    if (kind == EntryKind.Cartridge && entry.CartridgeId != cartridgeId)
                    {
                        continue;
                    }

                    return entry;
                }

                return null;
            }
        }
    }
}
