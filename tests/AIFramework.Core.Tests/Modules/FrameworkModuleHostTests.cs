using System;
using System.Collections.Generic;
using System.IO;
using AIFramework.Contracts.Cqe;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Modules;
using AIFramework.Contracts.Ports;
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
