using System;
using System.Collections.Generic;
using System.IO;
using AIFramework.Contracts.Cqe;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Modules;
using AIFramework.Contracts.Ports;
using AIFramework.Core.Cqe;
using AIFramework.Core.Gameplay;
using AIFramework.Core.Modules;
using Xunit;

namespace AIFramework.Core.Tests.Modules
{
    public sealed class FrameworkModuleHostTests
    {
        [Fact]
        public void Register_DuplicateOrEmptyName_ThrowsExpectedExceptions()
        {
            FrameworkModuleHost host = new FrameworkModuleHost();
            List<string> trace = new List<string>();
            host.Register(new RecordingModule("Alpha", false, trace));

            Assert.Throws<InvalidOperationException>(() =>
                host.Register(new RecordingModule("Alpha", false, trace)));
            Assert.Throws<ArgumentException>(() =>
                host.Register(new RecordingModule("   ", false, trace)));
        }

        [Fact]
        public void InstallAll_AndUninstallAll_IsIdempotentAndUninstalledInReverseOrder()
        {
            FrameworkModuleHost host = new FrameworkModuleHost();
            FrameworkModuleContext context = CreateContext(out _);
            List<string> trace = new List<string>();

            var first = new RecordingModule("First", false, trace);
            var second = new RecordingModule("Second", false, trace);
            host.Register(first);
            host.Register(second);

            host.InstallAll(context);
            host.InstallAll(context); // 幂等：不重复安装。

            Assert.Equal(2, host.Count);
            Assert.Equal(2, host.InstalledCount);
            Assert.True(host.IsInstalled("First"));
            Assert.True(host.IsInstalled("Second"));
            Assert.True(host.TryGet<RecordingModule>(out var resolved));
            Assert.NotNull(resolved);
            Assert.Equal(new[] { "install:First", "install:Second" }, trace);

            host.UninstallAll();
            Assert.Equal(0, host.InstalledCount);
            Assert.False(host.IsInstalled("First"));
            Assert.False(host.IsInstalled("Second"));
            Assert.Equal(
                new[] { "install:First", "install:Second", "uninstall:Second", "uninstall:First" },
                trace);
        }

        [Fact]
        public void InstallAll_RequiredModuleFailure_PropagatesException()
        {
            FrameworkModuleHost host = new FrameworkModuleHost();
            FrameworkModuleContext context = CreateContext(out _);
            host.Register(new FailingModule("Required", false, new InvalidDataException("bad table")));

            Assert.Throws<InvalidDataException>(() => host.InstallAll(context));
            Assert.False(host.IsInstalled("Required"));
        }

        [Fact]
        public void InstallAll_OptionalRecoverableFailure_SkipsAndLogsError()
        {
            FrameworkModuleHost host = new FrameworkModuleHost();
            FrameworkModuleContext context = CreateContext(out FakeLogger logger);
            List<string> trace = new List<string>();

            host.Register(new FailingModule("OptionalBroken", true, new InvalidDataException("corrupt bin")));
            host.Register(new RecordingModule("Healthy", false, trace));

            host.InstallAll(context);

            Assert.False(host.IsInstalled("OptionalBroken"));
            Assert.True(host.IsFailed("OptionalBroken"));
            Assert.True(host.IsInstalled("Healthy"));
            Assert.Single(logger.Errors);
            Assert.Contains("OptionalBroken", logger.Errors[0]);
            Assert.Equal(new[] { "install:Healthy" }, trace);
        }

        [Fact]
        public void InstallAll_OptionalUnrecoverableFailure_PropagatesException()
        {
            FrameworkModuleHost host = new FrameworkModuleHost();
            FrameworkModuleContext context = CreateContext(out _);
            host.Register(new FailingModule("OptionalBug", true, new NullReferenceException("bug")));

            Assert.Throws<NullReferenceException>(() => host.InstallAll(context));
        }

        [Fact]
        public void InstallAll_OptionalRecoverableFailure_RollsBackCommandQueryEventAndCartridge()
        {
            FrameworkModuleHost host = new FrameworkModuleHost();
            FrameworkModuleContext context = CreateRollbackContext(out CqeBus bus, out FakeLogger logger, out GameplayCartridgeRegistry cartridges);
            int cartridgesBefore = cartridges.RegisteredIds.Count;

            host.Register(new HalfInstalledModule("OptionalHalf", isOptional: true, new InvalidOperationException("recoverable")));
            host.Register(new RecordingModule("Healthy", false, new List<string>()));

            host.InstallAll(context);

            // 可选可恢复异常：模块被跳过、记录失败、写入日志，健康模块照常安装。
            Assert.False(host.IsInstalled("OptionalHalf"));
            Assert.True(host.IsFailed("OptionalHalf"));
            Assert.True(host.IsInstalled("Healthy"));
            Assert.Single(logger.Errors);
            Assert.Contains("OptionalHalf", logger.Errors[0]);

            // 半途注册的全部痕迹必须零残留：命令处理器、查询处理器、事件订阅、卡带。
            Assert.Equal(0, bus.RegisteredCommandHandlerCount);
            Assert.Equal(0, bus.RegisteredQueryHandlerCount);
            Assert.Equal(0, bus.SubscriberCount);
            Assert.Equal(cartridgesBefore, cartridges.RegisteredIds.Count);
            Assert.False(cartridges.IsRegistered(HalfInstalledModule.CartridgeId));

            // 半途注册的命令处理器已回滚：发送该命令类型必须抛未注册异常。
            Assert.Throws<InvalidOperationException>(() => bus.Send(new RollbackProbeCommand(1)));

            // 反例实证：零残留不是"总线根本没接上"——同一总线仍可正常注册并处理，
            // 且已回滚的查询/订阅确实不存在。
            ProbeCommandHandler probe = new ProbeCommandHandler();
            bus.RegisterCommandHandler(probe);
            bus.Send(new ProbeCommand(5));
            Assert.Equal(1, probe.CallCount);
            Assert.Equal(5, probe.LastValue);
            Assert.Throws<InvalidOperationException>(() => bus.Query<ProbeQuery, int>(new ProbeQuery()));
            bus.Publish(new ProbeEvent(1));
            Assert.Equal(0, bus.SubscriberCount);
        }

        [Fact]
        public void InstallAll_RequiredOrUnrecoverableFailure_AlsoRollsBackPartialRegistrations()
        {
            FrameworkModuleHost host = new FrameworkModuleHost();
            FrameworkModuleContext context = CreateRollbackContext(out CqeBus bus, out FakeLogger logger, out GameplayCartridgeRegistry cartridges);
            int cartridgesBefore = cartridges.RegisteredIds.Count;
            NullReferenceException bug = new NullReferenceException("unrecoverable");
            host.Register(new HalfInstalledModule("OptionalBug", isOptional: true, bug));

            // 不可恢复异常：原样向上抛出（可选模块也不能被吞）。
            NullReferenceException thrown = Assert.Throws<NullReferenceException>(() => host.InstallAll(context));
            Assert.Same(bug, thrown);

            Assert.False(host.IsInstalled("OptionalBug"));
            Assert.False(host.IsFailed("OptionalBug"));
            Assert.Equal(0, bus.RegisteredCommandHandlerCount);
            Assert.Equal(0, bus.RegisteredQueryHandlerCount);
            Assert.Equal(0, bus.SubscriberCount);
            Assert.Equal(cartridgesBefore, cartridges.RegisteredIds.Count);
            Assert.False(cartridges.IsRegistered(HalfInstalledModule.CartridgeId));
            Assert.Empty(logger.Errors);

            // 同一总线仍可用：注册并命中成功，证明回滚没有破坏总线槽位。
            ProbeCommandHandler probe = new ProbeCommandHandler();
            bus.RegisterCommandHandler(probe);
            bus.Send(new ProbeCommand(7));
            Assert.Equal(1, probe.CallCount);
            Assert.Equal(7, probe.LastValue);

            // 必填模块中途失败同样回滚。
            FrameworkModuleHost requiredHost = new FrameworkModuleHost();
            FrameworkModuleContext requiredContext = CreateRollbackContext(out CqeBus requiredBus, out _, out GameplayCartridgeRegistry requiredCartridges);
            int requiredBefore = requiredCartridges.RegisteredIds.Count;
            requiredHost.Register(new HalfInstalledModule("RequiredHalf", isOptional: false, new InvalidOperationException("required")));

            Assert.Throws<InvalidOperationException>(() => requiredHost.InstallAll(requiredContext));

            Assert.Equal(0, requiredBus.RegisteredCommandHandlerCount);
            Assert.Equal(0, requiredBus.RegisteredQueryHandlerCount);
            Assert.Equal(0, requiredBus.SubscriberCount);
            Assert.Equal(requiredBefore, requiredCartridges.RegisteredIds.Count);
            Assert.False(requiredHost.IsInstalled("RequiredHalf"));
        }

        private static FrameworkModuleContext CreateContext(out FakeLogger logger)
        {
            logger = new FakeLogger();
            return new FrameworkModuleContext(
                new NoOpBus(),
                new FakeTime(),
                new FakeRandom(),
                logger,
                new NullTables(),
                new FakeStorage(),
                new FakeAssets(),
                new FakeAsyncAssets(),
                new GameplayCartridgeRegistry());
        }

        /// <summary>使用真实 <see cref="CqeBus"/> 与 <see cref="GameplayCartridgeRegistry"/> 的上下文，用于验证回滚零残留。</summary>
        private static FrameworkModuleContext CreateRollbackContext(
            out CqeBus bus,
            out FakeLogger logger,
            out GameplayCartridgeRegistry cartridges)
        {
            bus = new CqeBus();
            logger = new FakeLogger();
            cartridges = new GameplayCartridgeRegistry();
            return new FrameworkModuleContext(
                bus,
                new FakeTime(),
                new FakeRandom(),
                logger,
                new NullTables(),
                new FakeStorage(),
                new FakeAssets(),
                new FakeAsyncAssets(),
                cartridges);
        }

        private readonly struct ProbeCommand : ICommand
        {
            public ProbeCommand(int value)
            {
                Value = value;
            }

            public int Value { get; }
        }

        private readonly struct ProbeQuery : IQuery<int>
        {
        }

        private readonly struct ProbeEvent : IEvent
        {
            public ProbeEvent(int value)
            {
                Value = value;
            }

            public int Value { get; }
        }

        private sealed class ProbeCommandHandler : ICommandHandler<ProbeCommand>
        {
            public int CallCount;

            public int LastValue;

            public void Handle(in ProbeCommand command)
            {
                CallCount++;
                LastValue = command.Value;
            }
        }

        /// <summary>半途注册的命令处理器：若回滚失效，第一次 Send 才会暴露问题。</summary>
        [Fact]
        public void InstallAll_RollbackAfterManualUnsubscribe_PreservesExternalSubscription()
        {
            FrameworkModuleContext ctx = CreateRollbackContext(out CqeBus bus, out _, out _);
            var existingHandler = new ThrowingRollbackProbeEventHandler();
            bus.Subscribe(existingHandler);

            var host = new FrameworkModuleHost();
            host.Register(new DelegateModule("ResubscribeThenFail", isOptional: true, c =>
            {
                c.Bus.Subscribe(existingHandler);
                Assert.True(c.Bus.Unsubscribe(existingHandler));
                // 作用域内已消费完本模块订阅，再退订不得误删外部已有订阅。
                Assert.False(c.Bus.Unsubscribe(existingHandler));
                throw new InvalidOperationException("install failed after manual unsubscribe");
            }));

            host.InstallAll(ctx);

            Assert.True(host.IsFailed("ResubscribeThenFail"));
            Assert.False(host.IsInstalled("ResubscribeThenFail"));
            bus.Publish(new ProbeEvent(1));
            Assert.Equal(1, existingHandler.CallCount);
        }

        private sealed class DelegateModule : IFrameworkModule
        {
            private readonly Action<IFrameworkModuleContext> _install;
            public DelegateModule(string name, bool isOptional, Action<IFrameworkModuleContext> install)
            {
                Name = name;
                IsOptional = isOptional;
                _install = install;
            }
            public string Name { get; }
            public bool IsOptional { get; }
            public void Install(IFrameworkModuleContext context) => _install(context);
            public void Uninstall() { }
        }

        private sealed class RollbackProbeCommandHandler : ICommandHandler<RollbackProbeCommand>
        {
            public int CallCount;

            public void Handle(in RollbackProbeCommand command)
            {
                CallCount++;
            }
        }

        private readonly struct RollbackProbeCommand : ICommand
        {
            public RollbackProbeCommand(int value)
            {
                Value = value;
            }

            public int Value { get; }
        }

        private sealed class RollbackProbeQueryHandler : IQueryHandler<ProbeQuery, int>
        {
            public int Handle(in ProbeQuery query) => 1;
        }

        private sealed class ThrowingRollbackProbeEventHandler : IEventHandler<ProbeEvent>
        {
            public int CallCount;

            public void Handle(in ProbeEvent evt)
            {
                CallCount++;
            }
        }

        /// <summary>在 Install 中先成功注册命令、查询、事件与卡带，再抛出指定异常。</summary>
        private sealed class HalfInstalledModule : IFrameworkModule
        {
            public static readonly GameplayCartridgeId CartridgeId = new GameplayCartridgeId("RollbackProbeCartridge");

            private readonly Exception _exception;

            public HalfInstalledModule(string name, bool isOptional, Exception exception)
            {
                Name = name;
                IsOptional = isOptional;
                _exception = exception;
            }

            public string Name { get; }
            public bool IsOptional { get; }

            public void Install(IFrameworkModuleContext context)
            {
                context.Bus.RegisterCommandHandler(new RollbackProbeCommandHandler());
                context.Bus.RegisterQueryHandler<ProbeQuery, int>(new RollbackProbeQueryHandler());
                context.Bus.Subscribe(new ThrowingRollbackProbeEventHandler());
                context.Cartridges.Register(CartridgeId, (in GameplaySessionRequest _) =>
                    throw new InvalidOperationException("不应被创建：卡带注册应已回滚。"));

                // 注册顺序：命令 → 查询 → 事件 → 卡带，之后半途失败。
                throw _exception;
            }

            public void Uninstall() { }
        }

        private sealed class RecordingModule : IFrameworkModule
        {
            private readonly List<string> _trace;

            public RecordingModule(string name, bool isOptional, List<string> trace)
            {
                Name = name;
                IsOptional = isOptional;
                _trace = trace;
            }

            public string Name { get; }
            public bool IsOptional { get; }

            public void Install(IFrameworkModuleContext context) => _trace.Add("install:" + Name);
            public void Uninstall() => _trace.Add("uninstall:" + Name);
        }

        private sealed class FailingModule : IFrameworkModule
        {
            private readonly Exception _exception;

            public FailingModule(string name, bool isOptional, Exception exception)
            {
                Name = name;
                IsOptional = isOptional;
                _exception = exception;
            }

            public string Name { get; }
            public bool IsOptional { get; }

            public void Install(IFrameworkModuleContext context) => throw _exception;
            public void Uninstall() { }
        }

        private sealed class FakeLogger : ILogger
        {
            public List<string> Errors { get; } = new List<string>();
            public void Info(string message) { }
            public void Warn(string message) { }
            public void Error(string message) => Errors.Add(message);
        }

        private sealed class NoOpBus : ICqeBus
        {
            public void Send<TCommand>(in TCommand command) where TCommand : struct, ICommand { }
            public TResult Query<TQuery, TResult>(in TQuery query) where TQuery : struct, IQuery<TResult> => default!;
            public void Publish<TEvent>(in TEvent evt) where TEvent : struct, IEvent { }
            public void RegisterCommandHandler<TCommand>(ICommandHandler<TCommand> handler) where TCommand : struct, ICommand { }
            public void RegisterQueryHandler<TQuery, TResult>(IQueryHandler<TQuery, TResult> handler) where TQuery : struct, IQuery<TResult> { }
            public void UnregisterCommandHandler<TCommand>() where TCommand : struct, ICommand { }
            public void UnregisterQueryHandler<TQuery, TResult>() where TQuery : struct, IQuery<TResult> { }
            public void Subscribe<TEvent>(IEventHandler<TEvent> handler) where TEvent : struct, IEvent { }
            public bool Unsubscribe<TEvent>(IEventHandler<TEvent> handler) where TEvent : struct, IEvent => false;
        }

        private sealed class FakeTime : ITimeProvider
        {
            public double ElapsedSeconds => 0d;
            public DateTime UtcNow => new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        }

        private sealed class FakeRandom : IRandomSource
        {
            public int NextInt(int minInclusive, int maxExclusive) => minInclusive;
        }

        private sealed class NullTables : IBinaryTableLoader
        {
            public byte[]? Load(string tableName) => null;
        }

        private sealed class FakeStorage : IStoragePort
        {
            public bool Exists(string key) => false;
            public byte[]? Read(string key) => null;
            public void Write(string key, byte[] data) { }
            public void Delete(string key) { }
            public string[] ListKeys() => Array.Empty<string>();
        }

        private sealed class FakeAssets : IAssetLoader
        {
            public byte[] LoadBytes(string key) => Array.Empty<byte>();
            public bool Exists(string key) => false;
        }

        private sealed class FakeAsyncAssets : IAsyncAssetLoader
        {
            public System.Threading.Tasks.Task<byte[]> LoadBytesAsync(string key, System.Threading.CancellationToken cancellationToken = default)
                => System.Threading.Tasks.Task.FromResult(Array.Empty<byte>());
            public System.Threading.Tasks.Task<bool> ExistsAsync(string key, System.Threading.CancellationToken cancellationToken = default)
                => System.Threading.Tasks.Task.FromResult(false);
        }
    }
}
