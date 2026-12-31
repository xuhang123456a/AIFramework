#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using AIFramework.Contracts.Meta;
using AIFramework.Contracts.Ports;
using AIFramework.Contracts.Services;

namespace AIFramework.Core.Services
{
    /// <summary>
    /// 最小 HTTP 请求治理层（纯逻辑，Console 与 Unity 共享同一份策略）：
    /// - 离线短路；
    /// - 清除并统一注入规范头 <c>X-Correlation-Id</c>、<c>X-Schema-Version</c> 与 <c>Idempotency-Key</c>；
    /// - 仅对可重试错误按指数退避重试，且非幂等方法（POST/PATCH）无幂等键时不重试；
    /// - 重试严格复用同一幂等键与关联编号；
    /// - 401 并发单飞触发最多一次 <see cref="IHttpAuthProvider.TryRefreshAsync"/>，刷新后仍遵守幂等重试守卫；
    /// - 失败响应默认清空原始响应体，防止错误页/栈回显敏感数据；
    /// - 取消后立即返回 <see cref="HttpErrorKind.Canceled"/>，不再发起重试或回调；
    /// - 任何底层或钩子异常一律收敛为稳定 <see cref="HttpErrorKind"/> 并写入脱敏诊断日志。
    /// </summary>
    public sealed class GovernedHttpTransport : IHttpTransport
    {
        public const string CorrelationHeaderName = "X-Correlation-Id";
        public const string IdempotencyHeaderName = "Idempotency-Key";
        public const string SchemaVersionHeaderName = "X-Schema-Version";
        public const int DefaultBaseBackoffMs = 200;
        public const int DefaultMaxBackoffMs = 4000;

        private readonly object _refreshGate = new object();
        private Task<bool>? _inFlightRefresh;

        private readonly IHttpRawTransport _raw;
        private readonly ITimeProvider _time;
        private readonly ICorrelationContext? _correlation;
        private readonly IDiagnosticLogger? _diagnostics;
        private readonly IHttpAuthProvider? _auth;
        private readonly IHttpConnectivityProbe? _connectivity;
        private readonly IHttpRetryDelayer _delayer;
        private readonly int _baseBackoffMs;
        private readonly int _maxBackoffMs;

        public GovernedHttpTransport(
            IHttpRawTransport raw,
            ITimeProvider time,
            ICorrelationContext? correlation = null,
            IDiagnosticLogger? diagnostics = null,
            IHttpAuthProvider? auth = null,
            IHttpConnectivityProbe? connectivity = null,
            IHttpRetryDelayer? delayer = null,
            int baseBackoffMs = DefaultBaseBackoffMs,
            int maxBackoffMs = DefaultMaxBackoffMs)
        {
            _raw = raw ?? throw new ArgumentNullException(nameof(raw));
            _time = time ?? throw new ArgumentNullException(nameof(time));
            _correlation = correlation;
            _diagnostics = diagnostics;
            _auth = auth;
            _connectivity = connectivity;
            _delayer = delayer ?? TaskDelayRetryDelayer.Instance;
            _baseBackoffMs = baseBackoffMs < 0 ? 0 : baseBackoffMs;
            _maxBackoffMs = maxBackoffMs < _baseBackoffMs ? _baseBackoffMs : maxBackoffMs;
        }

        public async Task<HttpTransportResponse> SendAsync(
            HttpTransportRequest request,
            CancellationToken cancellationToken = default)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            double startSeconds = _time.ElapsedSeconds;
            CorrelationId correlationId = ResolveCorrelationId(request.CorrelationId);

            if (cancellationToken.IsCancellationRequested)
            {
                LogSafe(DiagnosticLogLevel.Info, "http.canceled",
                    request.Method + " " + SanitizePathForLog(request.Path) + " canceled before send",
                    correlationId, request.IdempotencyKey);
                return new HttpTransportResponse(
                    0, HttpErrorKind.Canceled, "Request canceled before send.", null, null,
                    correlationId, 0, ElapsedMs(startSeconds));
            }

            if (CheckOfflineSafe())
            {
                LogSafe(DiagnosticLogLevel.Warning, "http.offline",
                    request.Method + " " + SanitizePathForLog(request.Path) + " short-circuited offline",
                    correlationId, request.IdempotencyKey);
                return new HttpTransportResponse(
                    0, HttpErrorKind.Offline, "Device is offline.", null, null,
                    correlationId, 0, ElapsedMs(startSeconds));
            }

            bool authRefreshed = false;
            int retryCount = 0;
            int attempts = 0;

            while (true)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return new HttpTransportResponse(
                        0, HttpErrorKind.Canceled, "Request canceled.", null, null,
                        correlationId, attempts, ElapsedMs(startSeconds));
                }

                attempts++;
                HttpTransportRequest wireRequest;
                try
                {
                    wireRequest = BuildWireRequest(request, correlationId);
                }
                catch (Exception ex)
                {
                    string safeBuildErr = PrivacyRedactor.Redact(ex.Message);
                    LogSafe(DiagnosticLogLevel.Error, "http.invalid_request", safeBuildErr, correlationId, request.IdempotencyKey);
                    return new HttpTransportResponse(
                        0, HttpErrorKind.InvalidRequest, safeBuildErr, null, null,
                        correlationId, attempts, ElapsedMs(startSeconds));
                }

                HttpTransportResponse response;
                try
                {
                    response = await _raw.SendOnceAsync(wireRequest, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    LogSafe(DiagnosticLogLevel.Info, "http.canceled",
                        request.Method + " " + SanitizePathForLog(request.Path) + " attempts=" + attempts,
                        correlationId, request.IdempotencyKey);
                    return new HttpTransportResponse(
                        0, HttpErrorKind.Canceled, "Request canceled.", null, null,
                        correlationId, attempts, ElapsedMs(startSeconds));
                }
                catch (TimeoutException ex)
                {
                    response = new HttpTransportResponse(
                        0, HttpErrorKind.Timeout, PrivacyRedactor.Redact(ex.Message), null, null,
                        correlationId, attempts, ElapsedMs(startSeconds));
                }
                catch (Exception ex)
                {
                    // 绝不向业务泄漏底层 HttpRequestException / IOException 等传输库异常。
                    response = new HttpTransportResponse(
                        0, HttpErrorKind.NetworkFailure, PrivacyRedactor.Redact(ex.Message), null, null,
                        correlationId, attempts, ElapsedMs(startSeconds));
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    LogSafe(DiagnosticLogLevel.Info, "http.canceled",
                        request.Method + " " + SanitizePathForLog(request.Path) + " canceled after attempt=" + attempts,
                        correlationId, request.IdempotencyKey);
                    return new HttpTransportResponse(
                        0, HttpErrorKind.Canceled, "Request canceled.", null, null,
                        correlationId, attempts, ElapsedMs(startSeconds));
                }

                HttpErrorKind normalizedError = NormalizeErrorKind(response.StatusCode, response.ErrorKind);
                if (normalizedError == HttpErrorKind.None && response.Body.Length > request.MaxResponseBytes)
                {
                    normalizedError = HttpErrorKind.ResponseTooLarge;
                }

                if (normalizedError == HttpErrorKind.None)
                {
                    LogSafe(DiagnosticLogLevel.Info, "http.ok",
                        request.Method + " " + SanitizePathForLog(request.Path)
                        + " status=" + response.StatusCode + " attempts=" + attempts
                        + " bytes=" + response.Body.Length,
                        correlationId, request.IdempotencyKey);
                    return new HttpTransportResponse(
                        response.StatusCode,
                        HttpErrorKind.None,
                        string.Empty,
                        response.Body,
                        response.Headers,
                        correlationId,
                        attempts,
                        ElapsedMs(startSeconds));
                }

                // 401 鉴权刷新：并发请求共享单飞刷新，单请求最多刷新一次；
                // 刷新完成后仅当方法可安全重试或携带幂等键时才重发当前请求，禁止绕过非幂等保护。
                if (normalizedError == HttpErrorKind.Unauthorized && !authRefreshed && _auth != null)
                {
                    authRefreshed = true;
                    bool refreshed;
                    try
                    {
                        refreshed = await WaitSingleFlightRefreshAsync(correlationId, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        return new HttpTransportResponse(
                            0, HttpErrorKind.Canceled, "Auth refresh wait canceled.", null, null,
                            correlationId, attempts, ElapsedMs(startSeconds));
                    }

                    if (cancellationToken.IsCancellationRequested)
                    {
                        return new HttpTransportResponse(
                            0, HttpErrorKind.Canceled, "Request canceled after auth refresh.", null, null,
                            correlationId, attempts, ElapsedMs(startSeconds));
                    }

                    if (refreshed && IsMethodSafeToRetry(request.Method, request.IdempotencyKey))
                    {
                        LogSafe(DiagnosticLogLevel.Info, "http.auth_refreshed",
                            request.Method + " " + SanitizePathForLog(request.Path) + " retrying after auth refresh",
                            correlationId, request.IdempotencyKey);
                        continue;
                    }
                }

                bool canRetry = retryCount < request.MaxRetries
                    && IsRetryableError(normalizedError)
                    && IsMethodSafeToRetry(request.Method, request.IdempotencyKey);

                if (canRetry)
                {
                    int delayMs = ComputeBackoffMs(retryCount, response.RetryAfterSeconds);
                    retryCount++;
                    LogSafe(DiagnosticLogLevel.Warning, "http.retry",
                        request.Method + " " + SanitizePathForLog(request.Path)
                        + " status=" + response.StatusCode + " err=" + normalizedError
                        + " retry=" + retryCount + "/" + request.MaxRetries + " delayMs=" + delayMs,
                        correlationId, request.IdempotencyKey);

                    if (delayMs > 0)
                    {
                        try
                        {
                            await _delayer.DelayAsync(delayMs, cancellationToken).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            return new HttpTransportResponse(
                                0, HttpErrorKind.Canceled, "Retry backoff canceled.", null, null,
                                correlationId, attempts, ElapsedMs(startSeconds));
                        }
                    }

                    continue;
                }

                string safeError = PrivacyRedactor.Redact(response.ErrorMessage);
                LogSafe(DiagnosticLogLevel.Error, "http.failed",
                    request.Method + " " + SanitizePathForLog(request.Path)
                    + " status=" + response.StatusCode + " err=" + normalizedError
                    + " attempts=" + attempts + (string.IsNullOrEmpty(safeError) ? string.Empty : " msg=" + safeError),
                    correlationId, request.IdempotencyKey);

                // 失败响应统一清空原始响应体，防止错误页/服务端回显凭据穿透到业务层。
                return new HttpTransportResponse(
                    response.StatusCode,
                    normalizedError,
                    safeError,
                    Array.Empty<byte>(),
                    response.Headers,
                    correlationId,
                    attempts,
                    ElapsedMs(startSeconds),
                    response.RetryAfterSeconds);
            }
        }

        public static HttpErrorKind ClassifyStatusCode(int statusCode)
        {
            if (statusCode >= 200 && statusCode < 300)
            {
                return HttpErrorKind.None;
            }

            switch (statusCode)
            {
                case 401:
                    return HttpErrorKind.Unauthorized;
                case 403:
                    return HttpErrorKind.Forbidden;
                case 404:
                    return HttpErrorKind.NotFound;
                case 408:
                    return HttpErrorKind.Timeout;
                case 409:
                    return HttpErrorKind.Conflict;
                case 429:
                    return HttpErrorKind.RateLimited;
                default:
                    if (statusCode >= 400 && statusCode < 500)
                    {
                        return HttpErrorKind.ClientError;
                    }

                    if (statusCode >= 500 && statusCode < 600)
                    {
                        return HttpErrorKind.ServerError;
                    }

                    return HttpErrorKind.ProtocolError;
            }
        }

        public static bool IsRetryableError(HttpErrorKind errorKind)
        {
            return errorKind == HttpErrorKind.Timeout
                || errorKind == HttpErrorKind.NetworkFailure
                || errorKind == HttpErrorKind.ServerError
                || errorKind == HttpErrorKind.RateLimited;
        }

        public static bool IsMethodSafeToRetry(HttpMethodKind method, OperationId idempotencyKey)
        {
            if (method == HttpMethodKind.Get || method == HttpMethodKind.Put || method == HttpMethodKind.Delete)
            {
                return true;
            }

            // POST / PATCH 仅在显式携带幂等键时才允许重试，避免重复扣款或重复发奖。
            return idempotencyKey.IsDefined;
        }

        private async Task<bool> WaitSingleFlightRefreshAsync(CorrelationId correlationId, CancellationToken waiterToken)
        {
            Task<bool> sharedTask;
            lock (_refreshGate)
            {
                if (_inFlightRefresh == null || _inFlightRefresh.IsCompleted)
                {
                    _inFlightRefresh = RunAuthRefreshCoreAsync(correlationId);
                }

                sharedTask = _inFlightRefresh;
            }

            if (!waiterToken.CanBeCanceled)
            {
                return await sharedTask.ConfigureAwait(false);
            }

            var cancelTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (waiterToken.Register(() => cancelTcs.TrySetCanceled(waiterToken)))
            {
                Task finished = await Task.WhenAny(sharedTask, cancelTcs.Task).ConfigureAwait(false);
                if (ReferenceEquals(finished, cancelTcs.Task))
                {
                    // 单个等待者取消绝不取消共享刷新任务。
                    waiterToken.ThrowIfCancellationRequested();
                }

                return await sharedTask.ConfigureAwait(false);
            }
        }

        private async Task<bool> RunAuthRefreshCoreAsync(CorrelationId correlationId)
        {
            try
            {
                return await _auth!.TryRefreshAsync(correlationId, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                LogSafe(DiagnosticLogLevel.Warning, "http.auth_refresh_error",
                    PrivacyRedactor.Redact(ex.Message), correlationId, OperationId.None);
                return false;
            }
        }

        private bool CheckOfflineSafe()
        {
            IHttpConnectivityProbe? probe = _connectivity;
            if (probe == null)
            {
                return false;
            }

            try
            {
                return probe.IsOffline;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private HttpTransportRequest BuildWireRequest(HttpTransportRequest original, CorrelationId correlationId)
        {
            var headers = new List<HttpHeader>(original.Headers.Count + 4);
            HttpHeader? authHeader = _auth != null ? _auth.GetAuthHeader() : null;

            for (int i = 0; i < original.Headers.Count; i++)
            {
                HttpHeader h = original.Headers[i];
                // 统一剥离调用方自带的治理保留头与将被鉴权提供器接管的头，消除身份冲突与重复头。
                if (string.Equals(h.Name, CorrelationHeaderName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(h.Name, IdempotencyHeaderName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(h.Name, SchemaVersionHeaderName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (authHeader.HasValue && string.Equals(h.Name, authHeader.Value.Name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                headers.Add(h);
            }

            if (authHeader.HasValue)
            {
                headers.Add(authHeader.Value);
            }

            if (correlationId.IsValid)
            {
                headers.Add(new HttpHeader(CorrelationHeaderName, correlationId.Value));
            }

            if (original.IdempotencyKey.IsDefined)
            {
                headers.Add(new HttpHeader(IdempotencyHeaderName, original.IdempotencyKey.Value!));
            }

            headers.Add(new HttpHeader(SchemaVersionHeaderName, original.SchemaVersion.ToString(CultureInfo.InvariantCulture)));

            return new HttpTransportRequest(
                original.Method,
                original.Path,
                headers,
                original.Body,
                original.ContentType,
                original.TimeoutMs,
                original.MaxResponseBytes,
                correlationId,
                original.IdempotencyKey,
                original.SchemaVersion,
                original.MaxRetries);
        }

        private CorrelationId ResolveCorrelationId(CorrelationId explicitId)
        {
            if (explicitId.IsValid)
            {
                return explicitId;
            }

            if (_correlation != null)
            {
                CorrelationId ambient = _correlation.Current;
                if (ambient.IsValid)
                {
                    return ambient;
                }

                return _correlation.NextId("http");
            }

            return CorrelationId.None;
        }

        private static HttpErrorKind NormalizeErrorKind(int statusCode, HttpErrorKind rawKind)
        {
            if (rawKind != HttpErrorKind.None)
            {
                return rawKind;
            }

            return ClassifyStatusCode(statusCode);
        }

        private int ComputeBackoffMs(int retryIndex, int retryAfterSeconds)
        {
            if (retryAfterSeconds > 0)
            {
                long retryAfterMs = (long)retryAfterSeconds * 1000L;
                return retryAfterMs > _maxBackoffMs ? _maxBackoffMs : (int)retryAfterMs;
            }

            if (_baseBackoffMs <= 0)
            {
                return 0;
            }

            int shift = retryIndex > 10 ? 10 : retryIndex;
            long computed = (long)_baseBackoffMs << shift;
            return computed > _maxBackoffMs ? _maxBackoffMs : (int)computed;
        }

        private double ElapsedMs(double startSeconds)
        {
            double delta = _time.ElapsedSeconds - startSeconds;
            return delta > 0d ? delta * 1000d : 0d;
        }

        private static string SanitizePathForLog(string path)
        {
            return PrivacyRedactor.Redact(path);
        }

        private void LogSafe(
            DiagnosticLogLevel level,
            string code,
            string message,
            CorrelationId correlationId,
            OperationId operationId)
        {
            IDiagnosticLogger? diagnostics = _diagnostics;
            if (diagnostics == null)
            {
                return;
            }

            try
            {
                diagnostics.Log(level, "Http", code, message, correlationId, operationId: operationId);
            }
            catch (Exception)
            {
                // 诊断通道异常不得影响网络请求返回。
            }
        }

        private sealed class TaskDelayRetryDelayer : IHttpRetryDelayer
        {
            public static readonly TaskDelayRetryDelayer Instance = new TaskDelayRetryDelayer();

            public Task DelayAsync(int milliseconds, CancellationToken cancellationToken)
            {
                return Task.Delay(milliseconds, cancellationToken);
            }
        }
    }
}
