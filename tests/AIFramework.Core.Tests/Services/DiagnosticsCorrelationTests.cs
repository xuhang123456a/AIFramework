#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AIFramework.Contracts.Cqe;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Meta;
using AIFramework.Contracts.Ports;
using AIFramework.Contracts.Services;
using AIFramework.Core.Cqe;
using AIFramework.Core.Gameplay;
using AIFramework.Core.Services;
using Xunit;

namespace AIFramework.Core.Tests.Services
{
    public sealed class DiagnosticsCorrelationTests
    {
        [Fact]
        public void CorrelationId_AcceptsValidAndRejectsInvalidTokens()
        {
            Assert.False(CorrelationId.None.IsValid);
            Assert.Equal(string.Empty, CorrelationId.None.Value);

            var valid = new CorrelationId("ui:req-01/step_2.a");
            Assert.True(valid.IsValid);
            Assert.Equal("ui:req-01/step_2.a", valid.Value);
            Assert.Equal(valid, new CorrelationId("ui:req-01/step_2.a"));
            Assert.NotEqual(valid, new CorrelationId("ui:req-02"));

            Assert.Throws<ArgumentException>(() => new CorrelationId(""));
            Assert.Throws<ArgumentException>(() => new CorrelationId("   "));
            Assert.Throws<ArgumentException>(() => new CorrelationId(" cid-1"));
            Assert.Throws<ArgumentException>(() => new CorrelationId("cid-1\nfake"));
            Assert.Throws<ArgumentException>(() => new CorrelationId("cid with space"));
            Assert.Throws<ArgumentException>(() => new CorrelationId(new string('a', CorrelationId.MaxLength + 1)));
        }

        [Fact]
        public async Task CorrelationContext_SupportsDeterministicIdsNestedAndAsyncScopes()
        {
            var ctx = new CorrelationContext();
            Assert.Equal(CorrelationId.None, ctx.Current);

            CorrelationId id1 = ctx.NextId("ui");
            CorrelationId id2 = ctx.NextId("ui");
            CorrelationId id3 = ctx.NextId("bad prefix!!");
            Assert.Equal("ui-1", id1.Value);
            Assert.Equal("ui-2", id2.Value);
            Assert.Equal("badprefix-3", id3.Value);

            Assert.Throws<ArgumentException>(() => ctx.BeginScope(CorrelationId.None));

            using (IDisposable outer = ctx.BeginScope(id1))
            {
                Assert.Equal(id1, ctx.Current);
                await Task.Yield();
                Assert.Equal(id1, ctx.Current);

                IDisposable inner = ctx.BeginScope(id2);
                Assert.Equal(id2, ctx.Current);
                await Task.Yield();
                Assert.Equal(id2, ctx.Current);

                inner.Dispose();
                inner.Dispose(); // 幂等
                Assert.Equal(id1, ctx.Current);
            }

            Assert.Equal(CorrelationId.None, ctx.Current);

            // 乱序 Dispose 仍能安全恢复到活跃外层并最终清空
            IDisposable first = ctx.BeginScope(id1);
            IDisposable second = ctx.BeginScope(id2);
            first.Dispose();
            Assert.Equal(id2, ctx.Current);
            second.Dispose();
            Assert.Equal(CorrelationId.None, ctx.Current);

            // 并发子任务隔离：父作用域释放后，已启动的子任务仍保留继承的 CorrelationId
            var childEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseChild = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<CorrelationId> childTask;
            using (ctx.BeginScope(id1))
            {
                childTask = Task.Run(async () =>
                {
                    childEntered.TrySetResult(true);
                    await releaseChild.Task;
                    return ctx.Current;
                });
                await childEntered.Task;
            }

            Assert.Equal(CorrelationId.None, ctx.Current);
            releaseChild.TrySetResult(true);
            Assert.Equal(id1, await childTask);
        }

        [Fact]
        public void PrivacyRedactor_MasksSecretsAndPreservesSafeDiagnosticFields()
        {
            Assert.True(PrivacyRedactor.IsSensitiveHeader("Authorization"));
            Assert.True(PrivacyRedactor.IsSensitiveHeader("x-api-key"));
            Assert.True(PrivacyRedactor.IsSensitiveHeader("Cookie"));
            Assert.False(PrivacyRedactor.IsSensitiveHeader("X-Correlation-Id"));
            Assert.Equal("[REDACTED]", PrivacyRedactor.RedactHeaderValue("Authorization", "Bearer top-secret-token"));

            string jwt = "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NSJ9.signaturePart99";
            string raw = "Cookie: sid=top1; theme=dark\n"
                + "x-api-key: sk-hdr-888\n"
                + "header Authorization: Bearer abcdef12345 jwt=" + jwt
                + " {\"password\":\"abc\\\"def\",\"client_secret\":\"csec-777\",\"access_token\":\"tok_9988\",\"user\":\"alice@example.com\"}"
                + " api_key=sk-live-999 client_secret=qs_secret_1 phone=13812345678 cid=ui-42 op=gacha:7 status=503 level=12";

            string redacted = PrivacyRedactor.Redact(raw);

            Assert.DoesNotContain("top1", redacted);
            Assert.DoesNotContain("theme=dark", redacted);
            Assert.DoesNotContain("sk-hdr-888", redacted);
            Assert.DoesNotContain("abcdef12345", redacted);
            Assert.DoesNotContain("signaturePart99", redacted);
            Assert.DoesNotContain("abc\\\"def", redacted);
            Assert.DoesNotContain("def\"", redacted);
            Assert.DoesNotContain("csec-777", redacted);
            Assert.DoesNotContain("qs_secret_1", redacted);
            Assert.DoesNotContain("tok_9988", redacted);
            Assert.DoesNotContain("sk-live-999", redacted);
            Assert.DoesNotContain("alice@example.com", redacted);
            Assert.DoesNotContain("13812345678", redacted);

            Assert.Contains("[REDACTED]", redacted);
            Assert.Contains("[REDACTED_JWT]", redacted);
            Assert.Contains("[REDACTED_EMAIL]", redacted);
            Assert.Contains("[REDACTED_NUM]", redacted);
            // 排障关键上下文不被误伤
            Assert.Contains("cid=ui-42", redacted);
            Assert.Contains("op=gacha:7", redacted);
            Assert.Contains("status=503", redacted);
            Assert.Contains("level=12", redacted);
        }

        [Fact]
        public void StructuredDiagnosticLogger_RingBufferWrapsRedactsAndSurvivesSinkFailure()
        {
            var time = new FakeTimeProvider { ElapsedSeconds = 12.5 };
            var ctx = new CorrelationContext();
            var throwingSink = new ThrowingLogger();

            Assert.Throws<ArgumentOutOfRangeException>(() => new StructuredDiagnosticLogger(time, ctx, capacity: 0));

            var logger = new StructuredDiagnosticLogger(time, ctx, throwingSink, capacity: 3);
            CorrelationId cidA = ctx.NextId("chain");
            CorrelationId cidB = ctx.NextId("chain");

            using (ctx.BeginScope(cidA))
            {
                logger.Log(DiagnosticLogLevel.Info, "UI", "click", "secret=alpha-1");
                logger.Log(DiagnosticLogLevel.Warning, "Http", "retry", "Bearer secret-2");
            }

            using (ctx.BeginScope(cidB))
            {
                logger.Log(DiagnosticLogLevel.Error, "Http", "fail", "token=beta-3");
            }

            using (ctx.BeginScope(cidA))
            {
                logger.Log(DiagnosticLogLevel.Info, "UI", "done", "ok-4");
            }

            Assert.Equal(3, logger.Capacity);
            Assert.Equal(4, logger.TotalWritten);
            Assert.Equal(1, logger.DroppedCount);
            Assert.Equal(3, logger.BufferedCount);
            Assert.Equal(4, throwingSink.Calls);

            IReadOnlyList<DiagnosticLogEntry> snap = logger.Snapshot();
            Assert.Equal(3, snap.Count);
            Assert.Equal(2L, snap[0].Sequence);
            Assert.Equal(3L, snap[1].Sequence);
            Assert.Equal(4L, snap[2].Sequence);
            Assert.DoesNotContain("secret-2", snap[0].Message);
            Assert.DoesNotContain("beta-3", snap[1].Message);

            IReadOnlyList<DiagnosticLogEntry> chainA = logger.ExportByCorrelation(cidA);
            Assert.Equal(2, chainA.Count);
            Assert.Equal(2L, chainA[0].Sequence);
            Assert.Equal(4L, chainA[1].Sequence);

            Assert.Empty(logger.ExportByCorrelation(CorrelationId.None));

            logger.Clear();
            Assert.Equal(0, logger.BufferedCount);
            Assert.Empty(logger.Snapshot());
            // Clear 后再写未满环：DroppedCount 保持历史覆盖数 1，不因 TotalWritten - Capacity 误增
            logger.Log(DiagnosticLogLevel.Info, "UI", "after-clear", "ok-5");
            Assert.Equal(1, logger.BufferedCount);
            Assert.Equal(5, logger.TotalWritten);
            Assert.Equal(1, logger.DroppedCount);
        }

        [Fact]
        public void SessionHostAndBus_IsolateDiagnosticExceptionsAndPreventLockReentry()
        {
            var throwingDiag = new ThrowingDiagnosticLogger();
            var bus = new CqeBus(throwingDiag, logCommandDispatch: true);
            int handled = 0;
            bus.RegisterCommandHandler<NoOpCommand>(new CountingHandler(() => handled++));
            bus.Send(new NoOpCommand());
            Assert.Equal(1, handled);

            // 失败时原始异常不被诊断异常覆盖
            bus.RegisterCommandHandler<FailingCommand>(new FailingCommandHandler(new ErrorReportAggregator(new FakeTimeProvider())));
            InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => bus.Send(new FailingCommand("boom")));
            Assert.Contains("failed auth=", ex.Message);

            // SessionHost 在锁外调用诊断日志：回调中重入读取状态或再次 BeginOwned 不会死锁也不破坏刚建立的 Lease
            var registry = new GameplayCartridgeRegistry();
            registry.Register(new GameplayCartridgeId("Reentry"),
                (in GameplaySessionRequest req) => new ProbeSession(req.SessionId, req.CartridgeId));
            GameplaySessionHost? hostRef = null;
            bool reentrySawActive = false;
            var reentryDiag = new ActionDiagnosticLogger((cat, code) =>
            {
                if (cat == "Session" && code == "session.begin")
                {
                    reentrySawActive = hostRef!.HasActiveSession;
                    Assert.Throws<InvalidOperationException>(() => hostRef.BeginOwned(
                        new GameplayCartridgeId("Reentry"), new GameplayInitData(1, 1)));
                }
            });
            hostRef = new GameplaySessionHost(registry, hostScopeId: 9, diagnostics: reentryDiag);
            using (GameplaySessionHost.Lease lease = hostRef.BeginOwned(
                new GameplayCartridgeId("Reentry"), new GameplayInitData(1, 1)))
            {
                Assert.True(reentrySawActive);
                Assert.True(lease.IsCurrent);
                Assert.True(lease.SessionId.IsValid);
                lease.Session.Step(0.1f);
                GameplayResult result = lease.EndAndCollect();
                Assert.Equal(lease.SessionId, result.SessionId);
            }
        }

        [Fact]
        public void ErrorReportAggregator_DistinctCorrelationsDoNotOverwriteEachOther()
        {
            var time = new FakeTimeProvider { ElapsedSeconds = 10 };
            var correlation = new CorrelationContext();
            var uploaded = new List<ErrorReportBatch>();
            var reporter = new ErrorReportAggregator(time, uploader: new RecordingUploader(uploaded), correlation: correlation);

            CorrelationId cid1 = correlation.NextId("a");
            CorrelationId cid2 = correlation.NextId("b");
            using (correlation.BeginScope(cid1))
            {
                reporter.Report(ErrorReportLevel.Error, "net.err", "timeout");
                reporter.Report(ErrorReportLevel.Error, "net.err", "timeout");
            }
            using (correlation.BeginScope(cid2))
            {
                reporter.Report(ErrorReportLevel.Error, "net.err", "timeout");
            }

            Assert.Equal(2, reporter.PendingCount);
            Assert.True(reporter.TryFlush());
            ErrorReportBatch batch = Assert.Single(uploaded);
            Assert.Equal(2, batch.Entries.Length);
            Assert.Equal(cid1, batch.Entries[0].CorrelationId);
            Assert.Equal(2, batch.Entries[0].RepeatCount);
            Assert.Equal(cid2, batch.Entries[1].CorrelationId);
            Assert.Equal(1, batch.Entries[1].RepeatCount);
        }

        [Fact]
        public void EndToEndFailureChain_SharesSingleCorrelationIdAcrossUiCommandSessionAndErrorReport()
        {
            var time = new FakeTimeProvider { ElapsedSeconds = 100 };
            var correlation = new CorrelationContext();
            var diagnostics = new StructuredDiagnosticLogger(time, correlation, capacity: 32);
            var bus = new CqeBus(diagnostics, logCommandDispatch: true);
            var registry = new GameplayCartridgeRegistry();
            registry.Register(
                new GameplayCartridgeId("DiagProbe"),
                (in GameplaySessionRequest req) => new ProbeSession(req.SessionId, req.CartridgeId));
            var sessions = new GameplaySessionHost(registry, hostScopeId: 7, diagnostics: diagnostics);

            var uploaded = new List<ErrorReportBatch>();
            var uploader = new RecordingUploader(uploaded);
            var reporter = new ErrorReportAggregator(
                time,
                bus: bus,
                uploader: uploader,
                correlation: correlation,
                diagnostics: diagnostics);

            var reportedEvents = new List<ErrorReportedEvent>();
            bus.Subscribe(new DelegateEventHandler<ErrorReportedEvent>(reportedEvents.Add));
            bus.RegisterCommandHandler<FailingCommand>(new FailingCommandHandler(reporter));

            CorrelationId cid = correlation.NextId("ui");
            CorrelationId unrelated = correlation.NextId("other");

            using (correlation.BeginScope(unrelated))
            {
                diagnostics.Log(DiagnosticLogLevel.Info, "Other", "noise", "unrelated");
            }

            GameSessionId sessionId;
            using (correlation.BeginScope(cid))
            {
                diagnostics.Log(DiagnosticLogLevel.Info, "UI", "button.click", "start diag flow");
                using (GameplaySessionHost.Lease lease = sessions.BeginOwned(
                    new GameplayCartridgeId("DiagProbe"),
                    new GameplayInitData(1, 1)))
                {
                    sessionId = lease.SessionId;
                    Assert.Throws<InvalidOperationException>(() => bus.Send(new FailingCommand("Bearer super-secret-999")));
                    lease.Session.Step(0.1f);
                    lease.EndAndCollect();
                }
            }

            Assert.True(reporter.TryFlush());
            ErrorReportBatch batch = Assert.Single(uploaded);
            ErrorReportEntry entry = Assert.Single(batch.Entries);
            Assert.Equal(cid, entry.CorrelationId);
            Assert.DoesNotContain("super-secret-999", entry.Message);
            Assert.Contains("[REDACTED]", entry.Message);
            Assert.Single(reportedEvents);
            Assert.Equal(cid, reportedEvents[0].Entry.CorrelationId);

            IReadOnlyList<DiagnosticLogEntry> chain = diagnostics.ExportByCorrelation(cid);
            Assert.Contains(chain, e => e.Category == "UI" && e.Code == "button.click");
            Assert.Contains(chain, e => e.Category == "Session" && e.Code == "session.begin" && e.SessionId == sessionId);
            Assert.Contains(chain, e => e.Category == "CqeBus" && e.Code == "command.dispatch");
            Assert.Contains(chain, e => e.Category == "ErrorReport" && e.Code == "cmd.boom" && !e.Message.Contains("super-secret-999"));
            Assert.Contains(chain, e => e.Category == "CqeBus" && e.Code == "command.failed" && !e.Message.Contains("super-secret-999"));
            Assert.Contains(chain, e => e.Category == "Session" && e.Code == "session.end" && e.SessionId == sessionId);
            Assert.DoesNotContain(chain, e => e.Category == "Other");
            Assert.All(chain, e => Assert.Equal(cid, e.CorrelationId));
        }

        private readonly struct FailingCommand : ICommand
        {
            public readonly string SecretPayload;
            public FailingCommand(string secretPayload) => SecretPayload = secretPayload;
        }

        private sealed class FailingCommandHandler : ICommandHandler<FailingCommand>
        {
            private readonly IErrorReporter _reporter;
            public FailingCommandHandler(IErrorReporter reporter) => _reporter = reporter;
            public void Handle(in FailingCommand command)
            {
                _reporter.Report(ErrorReportLevel.Error, "cmd.boom", "failed auth=" + command.SecretPayload);
                throw new InvalidOperationException("failed auth=" + command.SecretPayload);
            }
        }

        private sealed class ProbeSession : IGameplaySession
        {
            private readonly GameSessionId _sessionId;
            private readonly GameplayCartridgeId _cartridgeId;
            private int _steps;
            public ProbeSession(GameSessionId sessionId, GameplayCartridgeId cartridgeId)
            {
                _sessionId = sessionId;
                _cartridgeId = cartridgeId;
            }
            public bool IsFinished => _steps > 0;
            public void Step(float deltaSeconds) => _steps++;
            public GameplayResult CollectResult() => new GameplayResult(_sessionId, _cartridgeId, true, _steps);
        }

        private sealed class FakeTimeProvider : ITimeProvider
        {
            public double ElapsedSeconds { get; set; }
            public DateTime UtcNow { get; set; } = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        }

        private sealed class ThrowingLogger : ILogger
        {
            public int Calls { get; private set; }
            public void Info(string message) { Calls++; throw new InvalidOperationException("sink down"); }
            public void Warn(string message) { Calls++; throw new InvalidOperationException("sink down"); }
            public void Error(string message) { Calls++; throw new InvalidOperationException("sink down"); }
        }

        private sealed class RecordingUploader : IErrorUploader
        {
            private readonly List<ErrorReportBatch> _batches;
            public RecordingUploader(List<ErrorReportBatch> batches) => _batches = batches;
            public bool IsAvailable => true;
            public bool TryUpload(in ErrorReportBatch batch) { _batches.Add(batch); return true; }
        }

        private readonly struct NoOpCommand : ICommand { }

        private sealed class CountingHandler : ICommandHandler<NoOpCommand>
        {
            private readonly Action _onHandle;
            public CountingHandler(Action onHandle) => _onHandle = onHandle;
            public void Handle(in NoOpCommand command) => _onHandle();
        }

        private sealed class ThrowingDiagnosticLogger : IDiagnosticLogger
        {
            public int Capacity => 1;
            public long TotalWritten => 0;
            public long DroppedCount => 0;
            public int BufferedCount => 0;
            public void Log(DiagnosticLogLevel level, string category, string code, string message,
                CorrelationId correlationId = default, GameSessionId sessionId = default, OperationId operationId = default)
                => throw new InvalidOperationException("diagnostic sink exploded");
            public IReadOnlyList<DiagnosticLogEntry> Snapshot() => Array.Empty<DiagnosticLogEntry>();
            public IReadOnlyList<DiagnosticLogEntry> ExportByCorrelation(CorrelationId correlationId) => Array.Empty<DiagnosticLogEntry>();
            public void Clear() { }
        }

        private sealed class ActionDiagnosticLogger : IDiagnosticLogger
        {
            private readonly Action<string, string> _callback;
            public ActionDiagnosticLogger(Action<string, string> callback) => _callback = callback;
            public int Capacity => 1;
            public long TotalWritten => 0;
            public long DroppedCount => 0;
            public int BufferedCount => 0;
            public void Log(DiagnosticLogLevel level, string category, string code, string message,
                CorrelationId correlationId = default, GameSessionId sessionId = default, OperationId operationId = default)
                => _callback(category, code);
            public IReadOnlyList<DiagnosticLogEntry> Snapshot() => Array.Empty<DiagnosticLogEntry>();
            public IReadOnlyList<DiagnosticLogEntry> ExportByCorrelation(CorrelationId correlationId) => Array.Empty<DiagnosticLogEntry>();
            public void Clear() { }
        }

        private sealed class DelegateEventHandler<TEvent> : IEventHandler<TEvent>
            where TEvent : struct, IEvent
        {
            private readonly Action<TEvent> _action;
            public DelegateEventHandler(Action<TEvent> action) => _action = action;
            public void Handle(in TEvent evt) => _action(evt);
        }
    }
}
