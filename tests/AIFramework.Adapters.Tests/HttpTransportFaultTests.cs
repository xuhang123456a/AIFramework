#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AIFramework.Adapters.Console.Http;
using AIFramework.Contracts.Meta;
using AIFramework.Contracts.Ports;
using AIFramework.Contracts.Services;
using AIFramework.Core.Services;
using Xunit;

namespace AIFramework.Adapters.Tests
{
    /// <summary>
    /// 07B 本地故障注入 HTTP 服务器实测：基于真实回环 TCP 套接字 + 真实 <see cref="HttpClientRawTransport"/> + <see cref="GovernedHttpTransport"/>，
    /// 覆盖 401/403/409/5xx、超时、响应体超限（含 int.MaxValue 边界）、半截 TCP 截断响应、无幂等键重复保护、
    /// 非法 Content-Type 收敛、路径前缀拼接、取消无回调及全链路 CorrelationId 与脱敏。
    /// </summary>
    public sealed class HttpTransportFaultTests
    {
        [Fact]
        public async Task Server5xxAndTimeout_RetriesReuseExactSameIdempotencyKeyAndCorrelationId()
        {
            using var server = new LoopbackFaultHttpServer();
            server.EnqueueAction((stream, req, ct) => WriteResponseAsync(stream, 503, "Service Unavailable", "busy", ct));
            server.EnqueueAction(async (stream, req, ct) =>
            {
                await Task.Delay(500, ct);
            });
            server.EnqueueAction((stream, req, ct) => WriteResponseAsync(stream, 200, "OK", "{\"ok\":true}", ct));

            using var raw = new HttpClientRawTransport(server.BaseUrl + "/api");
            var time = new FakeTime();
            var correlation = new CorrelationContext("http-test");
            var diagnostics = new StructuredDiagnosticLogger(time, correlation, capacity: 32);
            var transport = new GovernedHttpTransport(
                raw, time, correlation, diagnostics, delayer: ZeroDelayer.Instance);

            CorrelationId cid = correlation.NextId("order");
            var opId = new OperationId("idem:order-1001");

            HttpTransportResponse response;
            using (correlation.BeginScope(cid))
            {
                response = await transport.SendAsync(new HttpTransportRequest(
                    HttpMethodKind.Post,
                    "/v1/orders",
                    headers: new[] { new HttpHeader("Authorization", "Bearer top-secret-token-xyz") },
                    body: Encoding.UTF8.GetBytes("{\"sku\":1}"),
                    contentType: "application/json",
                    timeoutMs: 120,
                    maxResponseBytes: int.MaxValue,
                    idempotencyKey: opId,
                    maxRetries: 2));
            }

            Assert.True(response.IsSuccess);
            Assert.Equal(200, response.StatusCode);
            Assert.Equal(3, response.AttemptCount);
            Assert.Equal("{\"ok\":true}", Encoding.UTF8.GetString(response.Body));

            IReadOnlyList<CapturedHttpRequest> hits = server.GetRequests();
            Assert.Equal(3, hits.Count);
            foreach (CapturedHttpRequest hit in hits)
            {
                Assert.Equal("POST", hit.Method);
                Assert.Equal("/api/v1/orders", hit.Path);
                Assert.Equal(opId.Value, hit.GetHeader("Idempotency-Key"));
                Assert.Equal(cid.Value, hit.GetHeader("X-Correlation-Id"));
                Assert.Equal("1", hit.GetHeader("X-Schema-Version"));
            }

            IReadOnlyList<DiagnosticLogEntry> chain = diagnostics.ExportByCorrelation(cid);
            Assert.Equal(3, chain.Count);
            Assert.All(chain, e => Assert.Equal(cid, e.CorrelationId));
            Assert.All(chain, e => Assert.DoesNotContain("top-secret-token-xyz", e.Message));
        }

        [Fact]
        public async Task Unauthorized401_RefreshesAuthOnceAndSucceeds_While403And409NeverRetry()
        {
            using var server = new LoopbackFaultHttpServer();
            server.EnqueueAction((stream, req, ct) =>
                req.GetHeader("Authorization") == "Bearer fresh-token"
                    ? WriteResponseAsync(stream, 200, "OK", "authed", ct)
                    : WriteResponseAsync(stream, 401, "Unauthorized", "expired", ct));
            server.EnqueueAction((stream, req, ct) =>
                req.GetHeader("Authorization") == "Bearer fresh-token"
                    ? WriteResponseAsync(stream, 200, "OK", "authed", ct)
                    : WriteResponseAsync(stream, 401, "Unauthorized", "still-bad", ct));
            server.EnqueueAction((stream, _, ct) => WriteResponseAsync(stream, 403, "Forbidden", "denied", ct));
            server.EnqueueAction((stream, _, ct) => WriteResponseAsync(stream, 409, "Conflict", "version-conflict", ct));

            using var raw = new HttpClientRawTransport(server.BaseUrl);
            var time = new FakeTime();
            var correlation = new CorrelationContext();
            var diagnostics = new StructuredDiagnosticLogger(time, correlation, capacity: 32);
            var auth = new RefreshableAuth("Bearer stale-token", "Bearer fresh-token");
            var transport = new GovernedHttpTransport(
                raw, time, correlation, diagnostics, auth: auth, delayer: ZeroDelayer.Instance);

            HttpTransportResponse r401 = await transport.SendAsync(new HttpTransportRequest(HttpMethodKind.Get, "/v1/profile", maxRetries: 2));
            Assert.True(r401.IsSuccess);
            Assert.Equal("authed", Encoding.UTF8.GetString(r401.Body));
            Assert.Equal(2, r401.AttemptCount);
            Assert.Equal(1, auth.RefreshCount);

            HttpTransportResponse r403 = await transport.SendAsync(new HttpTransportRequest(HttpMethodKind.Get, "/v1/admin", maxRetries: 3));
            Assert.Equal(HttpErrorKind.Forbidden, r403.ErrorKind);
            Assert.Equal(403, r403.StatusCode);
            Assert.Empty(r403.Body);
            Assert.Equal(1, r403.AttemptCount);

            HttpTransportResponse r409 = await transport.SendAsync(new HttpTransportRequest(HttpMethodKind.Put, "/v1/save", maxRetries: 3));
            Assert.Equal(HttpErrorKind.Conflict, r409.ErrorKind);
            Assert.Equal(409, r409.StatusCode);
            Assert.Empty(r409.Body);
            Assert.Equal(1, r409.AttemptCount);

            Assert.Equal(4, server.GetRequests().Count);
        }

        [Fact]
        public async Task HalfBodyTruncatedOversizedAndInvalidContentType_AreRejectedCleanly()
        {
            using var server = new LoopbackFaultHttpServer();
            server.EnqueueAction(async (stream, _, ct) =>
            {
                byte[] partial = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\nContent-Length: 500\r\nConnection: close\r\n\r\npartial10b");
                await stream.WriteAsync(partial, 0, partial.Length, ct);
                await stream.FlushAsync(ct);
            });
            server.EnqueueAction((stream, _, ct) => WriteResponseAsync(stream, 200, "OK", new string('X', 128), ct));

            using var raw = new HttpClientRawTransport(server.BaseUrl);
            var transport = new GovernedHttpTransport(raw, new FakeTime(), delayer: ZeroDelayer.Instance);

            HttpTransportResponse halfBody = await transport.SendAsync(new HttpTransportRequest(
                HttpMethodKind.Get, "/v1/half", maxRetries: 0));
            Assert.False(halfBody.IsSuccess);
            Assert.Equal(HttpErrorKind.NetworkFailure, halfBody.ErrorKind);

            HttpTransportResponse oversized = await transport.SendAsync(new HttpTransportRequest(
                HttpMethodKind.Get, "/v1/oversized", maxResponseBytes: 32, maxRetries: 2));
            Assert.False(oversized.IsSuccess);
            Assert.Equal(HttpErrorKind.ResponseTooLarge, oversized.ErrorKind);
            Assert.Empty(oversized.Body);
            Assert.Equal(1, oversized.AttemptCount);

            // 非法 Content-Type 返回 InvalidRequest，绝不误判为 NetworkFailure 重复发送
            HttpTransportResponse invalidCt = await transport.SendAsync(new HttpTransportRequest(
                HttpMethodKind.Post, "/v1/badct", body: Encoding.UTF8.GetBytes("{}"), contentType: "not a valid media type", maxRetries: 2));
            Assert.Equal(HttpErrorKind.InvalidRequest, invalidCt.ErrorKind);
            Assert.Equal(1, invalidCt.AttemptCount);
            Assert.Equal(2, server.GetRequests().Count);
        }

        [Fact]
        public async Task PostWithoutIdempotencyKey_NeverRetriesOn503_AndCancellationStopsDeterministically()
        {
            using var server = new LoopbackFaultHttpServer();
            var slowRequestReceived = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            server.EnqueueAction((stream, _, ct) => WriteResponseAsync(stream, 503, "Service Unavailable", "{\"secret\":\"drop-me\"}", ct));
            server.EnqueueAction(async (stream, _, ct) =>
            {
                slowRequestReceived.TrySetResult(true);
                await Task.Delay(5000, ct);
            });

            using var raw = new HttpClientRawTransport(server.BaseUrl);
            var transport = new GovernedHttpTransport(raw, new FakeTime(), delayer: ZeroDelayer.Instance);

            // 无幂等键 POST 绝不重试，且 503 错误响应体被清空
            HttpTransportResponse noIdem = await transport.SendAsync(new HttpTransportRequest(
                HttpMethodKind.Post, "/v1/spend", body: Encoding.UTF8.GetBytes("{}"), maxRetries: 3));
            Assert.Equal(HttpErrorKind.ServerError, noIdem.ErrorKind);
            Assert.Equal(1, noIdem.AttemptCount);
            Assert.Empty(noIdem.Body);

            // 等服务器确定解析完请求后再取消，零时序竞态
            using var cts = new CancellationTokenSource();
            Task<HttpTransportResponse> inflight = transport.SendAsync(new HttpTransportRequest(
                HttpMethodKind.Get, "/v1/slow", timeoutMs: 5000, maxRetries: 3), cts.Token);
            await slowRequestReceived.Task;
            cts.Cancel();
            HttpTransportResponse canceled = await inflight;

            Assert.Equal(HttpErrorKind.Canceled, canceled.ErrorKind);
            Assert.Equal(1, canceled.AttemptCount);
            Assert.Equal(2, server.GetRequests().Count);
        }

        private static async Task WriteResponseAsync(
            NetworkStream stream, int statusCode, string reason, string body, CancellationToken ct)
        {
            byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
            string header = "HTTP/1.1 " + statusCode + " " + reason
                + "\r\nContent-Type: application/json\r\nContent-Length: " + bodyBytes.Length
                + "\r\nConnection: close\r\n\r\n";
            byte[] headerBytes = Encoding.ASCII.GetBytes(header);
            await stream.WriteAsync(headerBytes, 0, headerBytes.Length, ct);
            if (bodyBytes.Length > 0)
            {
                await stream.WriteAsync(bodyBytes, 0, bodyBytes.Length, ct);
            }

            await stream.FlushAsync(ct);
        }

        private sealed class FakeTime : ITimeProvider
        {
            public double ElapsedSeconds => 10.0;
            public DateTime UtcNow => new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        }

        private sealed class ZeroDelayer : IHttpRetryDelayer
        {
            public static readonly ZeroDelayer Instance = new ZeroDelayer();
            public Task DelayAsync(int milliseconds, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            }
        }

        private sealed class RefreshableAuth : IHttpAuthProvider
        {
            private string _token;
            private readonly string _refreshed;
            public int RefreshCount { get; private set; }
            public RefreshableAuth(string initial, string refreshed)
            {
                _token = initial;
                _refreshed = refreshed;
            }
            public HttpHeader? GetAuthHeader() => new HttpHeader("Authorization", _token);
            public Task<bool> TryRefreshAsync(CorrelationId correlationId, CancellationToken cancellationToken = default)
            {
                RefreshCount++;
                _token = _refreshed;
                return Task.FromResult(true);
            }
        }

        private sealed class CapturedHttpRequest
        {
            public string Method { get; }
            public string Path { get; }
            public Dictionary<string, string> Headers { get; }

            public CapturedHttpRequest(string method, string path, Dictionary<string, string> headers)
            {
                Method = method;
                Path = path;
                Headers = headers;
            }

            public string? GetHeader(string name)
            {
                return Headers.TryGetValue(name, out string? value) ? value : null;
            }
        }

        private sealed class LoopbackFaultHttpServer : IDisposable
        {
            private readonly TcpListener _listener;
            private readonly CancellationTokenSource _cts = new CancellationTokenSource();
            private readonly ConcurrentQueue<Func<NetworkStream, CapturedHttpRequest, CancellationToken, Task>> _actions =
                new ConcurrentQueue<Func<NetworkStream, CapturedHttpRequest, CancellationToken, Task>>();
            private readonly ConcurrentQueue<CapturedHttpRequest> _requests = new ConcurrentQueue<CapturedHttpRequest>();
            private readonly ConcurrentBag<TcpClient> _clients = new ConcurrentBag<TcpClient>();
            private readonly ConcurrentBag<Task> _clientTasks = new ConcurrentBag<Task>();
            private readonly Task _acceptLoop;

            public LoopbackFaultHttpServer()
            {
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                BaseUrl = "http://127.0.0.1:" + port;
                _acceptLoop = Task.Run(AcceptLoopAsync);
            }

            public string BaseUrl { get; }

            public void EnqueueAction(Func<NetworkStream, CapturedHttpRequest, CancellationToken, Task> action)
            {
                _actions.Enqueue(action);
            }

            public IReadOnlyList<CapturedHttpRequest> GetRequests()
            {
                return _requests.ToArray();
            }

            private async Task AcceptLoopAsync()
            {
                while (!_cts.IsCancellationRequested)
                {
                    TcpClient client;
                    try
                    {
                        client = await _listener.AcceptTcpClientAsync();
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }
                    catch (SocketException)
                    {
                        break;
                    }

                    _clients.Add(client);
                    _clientTasks.Add(Task.Run(() => HandleClientAsync(client)));
                }
            }

            private async Task HandleClientAsync(TcpClient client)
            {
                using (client)
                {
                    try
                    {
                        using NetworkStream stream = client.GetStream();
                        CapturedHttpRequest? parsed = await ReadRequestAsync(stream, _cts.Token);
                        if (parsed == null)
                        {
                            return;
                        }

                        _requests.Enqueue(parsed);
                        if (_actions.TryDequeue(out Func<NetworkStream, CapturedHttpRequest, CancellationToken, Task>? action))
                        {
                            await action(stream, parsed, _cts.Token);
                        }
                        else
                        {
                            await WriteResponseAsync(stream, 500, "Internal Server Error", "no action queued", _cts.Token);
                        }
                    }
                    catch (Exception)
                    {
                        // 忽略客户端提前断连/取消/关闭。
                    }
                }
            }

            private static async Task<CapturedHttpRequest?> ReadRequestAsync(NetworkStream stream, CancellationToken ct)
            {
                var raw = new List<byte>(512);
                byte[] one = new byte[1];
                while (raw.Count < 16384)
                {
                    int n = await stream.ReadAsync(one, 0, 1, ct);
                    if (n == 0)
                    {
                        break;
                    }

                    raw.Add(one[0]);
                    int c = raw.Count;
                    if (c >= 4 && raw[c - 4] == '\r' && raw[c - 3] == '\n' && raw[c - 2] == '\r' && raw[c - 1] == '\n')
                    {
                        break;
                    }
                }

                if (raw.Count == 0)
                {
                    return null;
                }

                string text = Encoding.ASCII.GetString(raw.ToArray());
                string[] lines = text.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length == 0)
                {
                    return null;
                }

                string[] parts = lines[0].Split(' ');
                if (parts.Length < 2)
                {
                    return null;
                }

                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 1; i < lines.Length; i++)
                {
                    int colon = lines[i].IndexOf(':');
                    if (colon > 0)
                    {
                        headers[lines[i].Substring(0, colon).Trim()] = lines[i].Substring(colon + 1).Trim();
                    }
                }

                if (headers.TryGetValue("Content-Length", out string? cl)
                    && int.TryParse(cl, out int bodyLen)
                    && bodyLen > 0)
                {
                    byte[] drain = new byte[Math.Min(bodyLen, 65536)];
                    int remaining = bodyLen;
                    while (remaining > 0)
                    {
                        int read = await stream.ReadAsync(drain, 0, Math.Min(remaining, drain.Length), ct);
                        if (read <= 0) break;
                        remaining -= read;
                    }
                }

                return new CapturedHttpRequest(parts[0], parts[1], headers);
            }

            public void Dispose()
            {
                _cts.Cancel();
                try { _listener.Stop(); } catch (Exception) { }
                foreach (TcpClient client in _clients)
                {
                    try { client.Dispose(); } catch (Exception) { }
                }

                try { _acceptLoop.Wait(1000); } catch (Exception) { }
                try { Task.WhenAll(_clientTasks.ToArray()).Wait(1000); } catch (Exception) { }
                _cts.Dispose();
            }
        }
    }
}
