#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AIFramework.Contracts.Meta;
using AIFramework.Contracts.Ports;
using AIFramework.Contracts.Services;
using AIFramework.Core.Services;
using Xunit;

namespace AIFramework.Core.Tests.Services
{
    public sealed class GovernedHttpTransportTests
    {
        [Fact]
        public async Task MockTransport_ConcurrentConsumersTakeEachResponseOnceAndKeepStableHistory()
        {
            const int count = 512;
            var raw = new MockHttpRawTransport();
            var before = raw.RecordedRequests;
            var start = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var tasks = new Task<HttpTransportResponse>[count];
            for (int i = 0; i < count; i++)
            {
                raw.EnqueueResponse(new HttpTransportResponse(200, HttpErrorKind.None, null,
                    BitConverter.GetBytes(i), null, default, 1, 0));
                var request = new HttpTransportRequest(HttpMethodKind.Get, "/mock/" + i);
                tasks[i] = Task.Run(async () =>
                {
                    await start.Task;
                    return await raw.SendOnceAsync(request);
                });
            }
            start.SetResult(true);
            var results = await Task.WhenAll(tasks);
            var seen = new HashSet<int>();
            foreach (var response in results)
            {
                Assert.True(response.IsSuccess);
                Assert.True(seen.Add(BitConverter.ToInt32(response.Body, 0)));
            }
            var history = raw.RecordedRequests;
            Assert.Equal(count, history.Count);
            var paths = new HashSet<string>();
            foreach (var request in history) Assert.True(paths.Add(request.Path));
            Assert.Empty(before);
        }

        [Fact]
        public async Task RetryableErrors_ReuseExactSameIdempotencyKeyAndCorrelationId()
        {
            var raw = new MockHttpRawTransport();
            var time = new FakeTime();
            var correlation = new CorrelationContext();
            var diagnostics = new StructuredDiagnosticLogger(time, correlation, capacity: 32);
            var delayer = new RecordingDelayer();

            raw.EnqueueResponse(new HttpTransportResponse(0, HttpErrorKind.Timeout, "timed out", null, null, default, 1, 10));
            raw.EnqueueResponse(new HttpTransportResponse(503, HttpErrorKind.ServerError, "busy", null, null, default, 1, 10));
            raw.EnqueueResponse(new HttpTransportResponse(200, HttpErrorKind.None, null, Encoding.UTF8.GetBytes("ok"), null, default, 1, 10));

            var transport = new GovernedHttpTransport(raw, time, correlation, diagnostics, delayer: delayer, baseBackoffMs: 100, maxBackoffMs: 500);
            CorrelationId cid = correlation.NextId("shop");
            var opId = new OperationId("buy:order-42");

            HttpTransportResponse response;
            using (correlation.BeginScope(cid))
            {
                response = await transport.SendAsync(new HttpTransportRequest(
                    HttpMethodKind.Post,
                    "/api/v1/purchase",
                    body: Encoding.UTF8.GetBytes("{\"item\":1}"),
                    contentType: "application/json",
                    idempotencyKey: opId,
                    maxRetries: 2));
            }

            Assert.True(response.IsSuccess);
            Assert.Equal(200, response.StatusCode);
            Assert.Equal(3, response.AttemptCount);
            Assert.Equal(cid, response.CorrelationId);
            Assert.Equal(new[] { 100, 200 }, delayer.Delays);

            Assert.Equal(3, raw.RecordedRequests.Count);
            for (int i = 0; i < 3; i++)
            {
                HttpTransportRequest sent = raw.RecordedRequests[i];
                Assert.Equal(cid, sent.CorrelationId);
                Assert.Equal(opId, sent.IdempotencyKey);
                Assert.Contains(sent.Headers, h => h.Name == GovernedHttpTransport.CorrelationHeaderName && h.Value == cid.Value);
                Assert.Contains(sent.Headers, h => h.Name == GovernedHttpTransport.IdempotencyHeaderName && h.Value == opId.Value);
                Assert.Contains(sent.Headers, h => h.Name == GovernedHttpTransport.SchemaVersionHeaderName && h.Value == "1");
            }

            IReadOnlyList<DiagnosticLogEntry> chain = diagnostics.ExportByCorrelation(cid);
            Assert.Equal(3, chain.Count);
            Assert.Equal("http.retry", chain[0].Code);
            Assert.Equal("http.retry", chain[1].Code);
            Assert.Equal("http.ok", chain[2].Code);
            Assert.All(chain, e => Assert.Equal(opId, e.OperationId));
        }

        [Fact]
        public async Task NonRetryableClientErrorsAndPostWithoutIdempotency_DoNotAmplifyTraffic()
        {
            var time = new FakeTime();
            var delayer = new RecordingDelayer();

            foreach (int status in new[] { 400, 403, 404, 409 })
            {
                var raw = new MockHttpRawTransport();
                raw.EnqueueResponse(new HttpTransportResponse(status, HttpErrorKind.None, "err", null, null, default, 1, 1));
                var transport = new GovernedHttpTransport(raw, time, delayer: delayer);
                HttpTransportResponse res = await transport.SendAsync(new HttpTransportRequest(
                    HttpMethodKind.Get, "/api/item", maxRetries: 3));

                Assert.False(res.IsSuccess);
                Assert.Equal(status, res.StatusCode);
                Assert.Equal(1, res.AttemptCount);
                Assert.Single(raw.RecordedRequests);
            }

            // POST 无幂等键遇到 503 绝不重试，防止重复扣款/发奖
            var postRaw = new MockHttpRawTransport();
            postRaw.EnqueueResponse(new HttpTransportResponse(503, HttpErrorKind.ServerError, "down", null, null, default, 1, 1));
            var postTransport = new GovernedHttpTransport(postRaw, time, delayer: delayer);
            HttpTransportResponse postRes = await postTransport.SendAsync(new HttpTransportRequest(
                HttpMethodKind.Post, "/api/charge", maxRetries: 3));

            Assert.Equal(HttpErrorKind.ServerError, postRes.ErrorKind);
            Assert.Equal(1, postRes.AttemptCount);
            Assert.Single(postRaw.RecordedRequests);
            Assert.Empty(delayer.Delays);
        }

        [Fact]
        public async Task Unauthorized401_RefreshesAuthAtMostOnce()
        {
            var raw = new MockHttpRawTransport();
            var time = new FakeTime();
            var auth = new FakeAuthProvider("Bearer old-token", "Bearer fresh-token", succeedRefresh: true);
            raw.EnqueueResponse(new HttpTransportResponse(401, HttpErrorKind.Unauthorized, "expired", null, null, default, 1, 1));
            raw.EnqueueResponse(new HttpTransportResponse(200, HttpErrorKind.None, null, Encoding.UTF8.GetBytes("ok"), null, default, 1, 1));

            var transport = new GovernedHttpTransport(raw, time, auth: auth, delayer: new RecordingDelayer());
            HttpTransportResponse res = await transport.SendAsync(new HttpTransportRequest(HttpMethodKind.Get, "/api/me"));

            Assert.True(res.IsSuccess);
            Assert.Equal(2, res.AttemptCount);
            Assert.Equal(1, auth.RefreshCalls);
            Assert.Contains(raw.RecordedRequests[0].Headers, h => h.Name == "Authorization" && h.Value == "Bearer old-token");
            Assert.Contains(raw.RecordedRequests[1].Headers, h => h.Name == "Authorization" && h.Value == "Bearer fresh-token");

            // 连续两次 401 时绝不死循环
            var rawLoop = new MockHttpRawTransport();
            var authLoop = new FakeAuthProvider("Bearer t1", "Bearer t2", succeedRefresh: true);
            rawLoop.EnqueueResponse(new HttpTransportResponse(401, HttpErrorKind.Unauthorized, "e1", null, null, default, 1, 1));
            rawLoop.EnqueueResponse(new HttpTransportResponse(401, HttpErrorKind.Unauthorized, "e2", null, null, default, 1, 1));
            var transportLoop = new GovernedHttpTransport(rawLoop, time, auth: authLoop, delayer: new RecordingDelayer());

            HttpTransportResponse loopRes = await transportLoop.SendAsync(new HttpTransportRequest(HttpMethodKind.Get, "/api/me", maxRetries: 3));
            Assert.Equal(HttpErrorKind.Unauthorized, loopRes.ErrorKind);
            Assert.Equal(2, loopRes.AttemptCount);
            Assert.Equal(1, authLoop.RefreshCalls);

            // POST 无幂等键遇 401：可刷新凭据供后续请求使用，但绝不重发当前非幂等 POST
            var rawPost = new MockHttpRawTransport();
            var authPost = new FakeAuthProvider("Bearer old", "Bearer new", succeedRefresh: true);
            rawPost.EnqueueResponse(new HttpTransportResponse(401, HttpErrorKind.Unauthorized, "expired", Encoding.UTF8.GetBytes("{\"access_token\":\"leaked\"}"), null, default, 1, 1));
            var transportPost = new GovernedHttpTransport(rawPost, time, auth: authPost, delayer: new RecordingDelayer());

            HttpTransportResponse post401 = await transportPost.SendAsync(new HttpTransportRequest(
                HttpMethodKind.Post, "/api/charge", body: Encoding.UTF8.GetBytes("{}"), maxRetries: 2));
            Assert.Equal(HttpErrorKind.Unauthorized, post401.ErrorKind);
            Assert.Equal(1, post401.AttemptCount);
            Assert.Empty(post401.Body);
            Assert.Equal(1, authPost.RefreshCalls);
            Assert.Single(rawPost.RecordedRequests);
        }

        [Fact]
        public async Task Concurrent401_SharesSingleFlightRefresh_AndCallerMutationCannotAlterRetries()
        {
            var raw = new MockHttpRawTransport();
            var time = new FakeTime();
            var refreshStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var finishRefresh = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var auth = new SingleFlightAuthProvider(refreshStarted, finishRefresh);

            int hitCount = 0;
            raw.EnqueueHandler((req, _) =>
            {
                Interlocked.Increment(ref hitCount);
                return Task.FromResult(new HttpTransportResponse(401, HttpErrorKind.Unauthorized, "expired", null, null, req.CorrelationId, 1, 1));
            });
            raw.EnqueueHandler((req, _) =>
            {
                Interlocked.Increment(ref hitCount);
                return Task.FromResult(new HttpTransportResponse(401, HttpErrorKind.Unauthorized, "expired", null, null, req.CorrelationId, 1, 1));
            });
            raw.EnqueueResponse(new HttpTransportResponse(200, HttpErrorKind.None, null, Encoding.UTF8.GetBytes("ok1"), null, default, 1, 1));
            raw.EnqueueResponse(new HttpTransportResponse(200, HttpErrorKind.None, null, Encoding.UTF8.GetBytes("ok2"), null, default, 1, 1));

            var transport = new GovernedHttpTransport(raw, time, auth: auth, delayer: new RecordingDelayer());
            Task<HttpTransportResponse> t1 = transport.SendAsync(new HttpTransportRequest(HttpMethodKind.Get, "/api/a"));
            Task<HttpTransportResponse> t2 = transport.SendAsync(new HttpTransportRequest(HttpMethodKind.Get, "/api/b"));

            await refreshStarted.Task;
            finishRefresh.TrySetResult(true);
            HttpTransportResponse[] results = await Task.WhenAll(t1, t2);

            Assert.All(results, r => Assert.True(r.IsSuccess));
            Assert.Equal(1, auth.RefreshCalls);

            // 不可变请求快照与规范保留头覆写
            var mutableHeaders = new List<HttpHeader>
            {
                new HttpHeader(GovernedHttpTransport.CorrelationHeaderName, "spoofed-cid"),
                new HttpHeader(GovernedHttpTransport.IdempotencyHeaderName, "spoofed-key"),
                new HttpHeader("X-Custom", "v1")
            };
            byte[] mutableBody = Encoding.UTF8.GetBytes("payload-v1");
            var reqImmutable = new HttpTransportRequest(
                HttpMethodKind.Post,
                "/api/idem",
                headers: mutableHeaders,
                body: mutableBody,
                correlationId: new CorrelationId("real-cid"),
                idempotencyKey: new OperationId("real-op"),
                maxRetries: 1);

            mutableHeaders.Clear();
            mutableBody[0] = (byte)'X';

            var immRaw = new MockHttpRawTransport();
            immRaw.EnqueueResponse(new HttpTransportResponse(503, HttpErrorKind.ServerError, "busy", Encoding.UTF8.GetBytes("secret-body"), null, default, 1, 1));
            immRaw.EnqueueResponse(new HttpTransportResponse(200, HttpErrorKind.None, null, Encoding.UTF8.GetBytes("done"), null, default, 1, 1));
            var immTransport = new GovernedHttpTransport(immRaw, time, delayer: new RecordingDelayer());

            HttpTransportResponse immRes = await immTransport.SendAsync(reqImmutable);
            Assert.True(immRes.IsSuccess);
            Assert.Equal(2, immRaw.RecordedRequests.Count);
            foreach (HttpTransportRequest sent in immRaw.RecordedRequests)
            {
                Assert.Equal("payload-v1", Encoding.UTF8.GetString(sent.Body!));
                Assert.Single(sent.Headers, h => h.Name == GovernedHttpTransport.CorrelationHeaderName && h.Value == "real-cid");
                Assert.Single(sent.Headers, h => h.Name == GovernedHttpTransport.IdempotencyHeaderName && h.Value == "real-op");
                Assert.Contains(sent.Headers, h => h.Name == "X-Custom" && h.Value == "v1");
            }
        }

        [Fact]
        public async Task OfflineOversizedAndCanceled_ReturnStableErrorsWithoutLeakingExceptions()
        {
            var raw = new MockHttpRawTransport();
            var time = new FakeTime();
            var correlation = new CorrelationContext();
            var diagnostics = new StructuredDiagnosticLogger(time, correlation, capacity: 16);

            // 离线短路
            var offlineTransport = new GovernedHttpTransport(raw, time, correlation, diagnostics, connectivity: new FixedConnectivity(true));
            HttpTransportResponse offlineRes = await offlineTransport.SendAsync(new HttpTransportRequest(HttpMethodKind.Get, "/api/ping"));
            Assert.Equal(HttpErrorKind.Offline, offlineRes.ErrorKind);
            Assert.Equal(0, offlineRes.AttemptCount);
            Assert.Empty(raw.RecordedRequests);

            // 响应体超限
            var oversizeRaw = new MockHttpRawTransport();
            oversizeRaw.EnqueueResponse(new HttpTransportResponse(200, HttpErrorKind.None, null, new byte[64], null, default, 1, 1));
            var oversizeTransport = new GovernedHttpTransport(oversizeRaw, time, correlation, diagnostics);
            HttpTransportResponse oversizeRes = await oversizeTransport.SendAsync(new HttpTransportRequest(
                HttpMethodKind.Get, "/api/big", maxResponseBytes: 32, maxRetries: 2));
            Assert.Equal(HttpErrorKind.ResponseTooLarge, oversizeRes.ErrorKind);
            Assert.Empty(oversizeRes.Body);
            Assert.Equal(1, oversizeRes.AttemptCount);

            // 取消不触发重试，且底层异常被脱敏收敛
            using var cts = new CancellationTokenSource();
            var cancelRaw = new MockHttpRawTransport();
            cancelRaw.EnqueueHandler((req, ct) =>
            {
                cts.Cancel();
                return Task.FromResult(new HttpTransportResponse(503, HttpErrorKind.ServerError, "Bearer leaked-secret", null, null, req.CorrelationId, 1, 1));
            });
            var cancelTransport = new GovernedHttpTransport(cancelRaw, time, correlation, diagnostics, delayer: new RecordingDelayer());
            HttpTransportResponse cancelRes = await cancelTransport.SendAsync(new HttpTransportRequest(
                HttpMethodKind.Get, "/api/cancel?token=secret99", maxRetries: 3), cts.Token);
            Assert.Equal(HttpErrorKind.Canceled, cancelRes.ErrorKind);
            Assert.Equal(1, cancelRes.AttemptCount);
            Assert.Single(cancelRaw.RecordedRequests);

            // 原始异常被收敛且脱敏
            var exRaw = new MockHttpRawTransport();
            exRaw.EnqueueHandler((_, _) => Task.FromException<HttpTransportResponse>(
                new InvalidOperationException("socket fail Authorization: Bearer super-secret-xyz")));
            var exTransport = new GovernedHttpTransport(exRaw, time, correlation, diagnostics, delayer: new RecordingDelayer());
            HttpTransportResponse exRes = await exTransport.SendAsync(new HttpTransportRequest(
                HttpMethodKind.Get, "/api/boom?api_key=abc123", maxRetries: 0));
            Assert.Equal(HttpErrorKind.NetworkFailure, exRes.ErrorKind);
            Assert.DoesNotContain("super-secret-xyz", exRes.ErrorMessage);
            IReadOnlyList<DiagnosticLogEntry> logs = diagnostics.Snapshot();
            Assert.All(logs, l => Assert.DoesNotContain("super-secret-xyz", l.Message));
            Assert.All(logs, l => Assert.DoesNotContain("abc123", l.Message));
            Assert.All(logs, l => Assert.DoesNotContain("secret99", l.Message));
        }

        private sealed class FakeTime : ITimeProvider
        {
            public double ElapsedSeconds { get; set; } = 1.0;
            public DateTime UtcNow => new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        }

        private sealed class RecordingDelayer : IHttpRetryDelayer
        {
            public List<int> Delays { get; } = new List<int>();
            public Task DelayAsync(int milliseconds, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Delays.Add(milliseconds);
                return Task.CompletedTask;
            }
        }

        private sealed class FixedConnectivity : IHttpConnectivityProbe
        {
            public FixedConnectivity(bool isOffline) => IsOffline = isOffline;
            public bool IsOffline { get; }
        }

        private sealed class FakeAuthProvider : IHttpAuthProvider
        {
            private string _current;
            private readonly string _refreshed;
            private readonly bool _succeed;
            public int RefreshCalls { get; private set; }
            public FakeAuthProvider(string initial, string refreshed, bool succeedRefresh)
            {
                _current = initial;
                _refreshed = refreshed;
                _succeed = succeedRefresh;
            }
            public HttpHeader? GetAuthHeader() => new HttpHeader("Authorization", _current);
            public Task<bool> TryRefreshAsync(CorrelationId correlationId, CancellationToken cancellationToken = default)
            {
                RefreshCalls++;
                if (_succeed) _current = _refreshed;
                return Task.FromResult(_succeed);
            }
        }

        private sealed class SingleFlightAuthProvider : IHttpAuthProvider
        {
            private readonly TaskCompletionSource<bool> _started;
            private readonly TaskCompletionSource<bool> _release;
            private string _token = "Bearer old";
            private int _refreshCalls;

            public int RefreshCalls => Volatile.Read(ref _refreshCalls);

            public SingleFlightAuthProvider(TaskCompletionSource<bool> started, TaskCompletionSource<bool> release)
            {
                _started = started;
                _release = release;
            }

            public HttpHeader? GetAuthHeader() => new HttpHeader("Authorization", _token);

            public async Task<bool> TryRefreshAsync(CorrelationId correlationId, CancellationToken cancellationToken = default)
            {
                Interlocked.Increment(ref _refreshCalls);
                _started.TrySetResult(true);
                await _release.Task;
                _token = "Bearer refreshed";
                return true;
            }
        }
    }
}
