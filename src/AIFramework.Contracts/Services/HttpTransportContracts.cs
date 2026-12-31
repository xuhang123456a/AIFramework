#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AIFramework.Contracts.Meta;

namespace AIFramework.Contracts.Services
{
    /// <summary>通用 HTTP 方法枚举。</summary>
    public enum HttpMethodKind : byte
    {
        Get = 0,
        Post = 1,
        Put = 2,
        Delete = 3,
        Patch = 4
    }

    /// <summary>
    /// 稳定 HTTP 错误分类枚举：业务切片仅依赖本枚举，绝不直接捕获或依赖 <c>HttpRequestException</c> / <c>UnityWebRequest</c> 细节。
    /// </summary>
    public enum HttpErrorKind : byte
    {
        None = 0,
        Offline = 1,
        Timeout = 2,
        Canceled = 3,
        NetworkFailure = 4,
        Unauthorized = 5,
        Forbidden = 6,
        NotFound = 7,
        Conflict = 8,
        RateLimited = 9,
        ClientError = 10,
        ServerError = 11,
        ResponseTooLarge = 12,
        ProtocolError = 13,
        InvalidRequest = 14
    }

    /// <summary>不可变 HTTP 头键值对。</summary>
    public readonly struct HttpHeader
    {
        public HttpHeader(string name, string value)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("HTTP 头名称不能为空。", nameof(name));
            }

            Name = name.Trim();
            Value = value ?? string.Empty;
        }

        public string Name { get; }

        public string Value { get; }
    }

    /// <summary>最小通用 HTTP 请求描述（不可变）。</summary>
    public sealed class HttpTransportRequest
    {
        public const int DefaultTimeoutMs = 10000;
        public const int DefaultMaxResponseBytes = 1024 * 1024;
        public const int DefaultSchemaVersion = 1;

        public HttpTransportRequest(
            HttpMethodKind method,
            string path,
            IReadOnlyList<HttpHeader>? headers = null,
            byte[]? body = null,
            string? contentType = null,
            int timeoutMs = DefaultTimeoutMs,
            int maxResponseBytes = DefaultMaxResponseBytes,
            CorrelationId correlationId = default,
            OperationId idempotencyKey = default,
            int schemaVersion = DefaultSchemaVersion,
            int maxRetries = 2)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("请求路径不能为空。", nameof(path));
            }

            if (timeoutMs <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(timeoutMs), timeoutMs, "超时毫秒数必须大于 0。");
            }

            if (maxResponseBytes <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxResponseBytes), maxResponseBytes, "响应体上限必须大于 0。");
            }

            if (schemaVersion <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(schemaVersion), schemaVersion, "协议版本号必须大于 0。");
            }

            if (maxRetries < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxRetries), maxRetries, "最大重试次数不能为负数。");
            }

            Method = method;
            Path = path.Trim();
            Headers = CopyHeaders(headers);
            Body = body != null && body.Length > 0 ? (byte[])body.Clone() : null;
            ContentType = string.IsNullOrWhiteSpace(contentType) ? null : contentType!.Trim();
            TimeoutMs = timeoutMs;
            MaxResponseBytes = maxResponseBytes;
            CorrelationId = correlationId;
            IdempotencyKey = idempotencyKey;
            SchemaVersion = schemaVersion;
            MaxRetries = maxRetries;
        }

        private static IReadOnlyList<HttpHeader> CopyHeaders(IReadOnlyList<HttpHeader>? headers)
        {
            if (headers == null || headers.Count == 0)
            {
                return Array.Empty<HttpHeader>();
            }

            var copy = new HttpHeader[headers.Count];
            for (int i = 0; i < headers.Count; i++)
            {
                copy[i] = headers[i];
            }

            return Array.AsReadOnly(copy);
        }

        public HttpMethodKind Method { get; }

        public string Path { get; }

        public IReadOnlyList<HttpHeader> Headers { get; }

        public byte[]? Body { get; }

        public string? ContentType { get; }

        public int TimeoutMs { get; }

        public int MaxResponseBytes { get; }

        public CorrelationId CorrelationId { get; }

        public OperationId IdempotencyKey { get; }

        public int SchemaVersion { get; }

        public int MaxRetries { get; }
    }

    /// <summary>最小通用 HTTP 响应（永不向上泄漏底层传输异常）。</summary>
    public sealed class HttpTransportResponse
    {
        public HttpTransportResponse(
            int statusCode,
            HttpErrorKind errorKind,
            string? errorMessage,
            byte[]? body,
            IReadOnlyList<HttpHeader>? headers,
            CorrelationId correlationId,
            int attemptCount,
            double elapsedMs,
            int retryAfterSeconds = 0)
        {
            StatusCode = statusCode;
            ErrorKind = errorKind;
            ErrorMessage = errorMessage ?? string.Empty;
            Body = body != null && body.Length > 0 ? (byte[])body.Clone() : Array.Empty<byte>();
            Headers = CopyHeaders(headers);
            CorrelationId = correlationId;
            AttemptCount = attemptCount < 0 ? 0 : attemptCount;
            ElapsedMs = elapsedMs < 0d ? 0d : elapsedMs;
            RetryAfterSeconds = retryAfterSeconds < 0 ? 0 : retryAfterSeconds;
        }

        private static IReadOnlyList<HttpHeader> CopyHeaders(IReadOnlyList<HttpHeader>? headers)
        {
            if (headers == null || headers.Count == 0)
            {
                return Array.Empty<HttpHeader>();
            }

            var copy = new HttpHeader[headers.Count];
            for (int i = 0; i < headers.Count; i++)
            {
                copy[i] = headers[i];
            }

            return Array.AsReadOnly(copy);
        }

        public int StatusCode { get; }

        public HttpErrorKind ErrorKind { get; }

        public bool IsSuccess => ErrorKind == HttpErrorKind.None && StatusCode >= 200 && StatusCode < 300;

        public string ErrorMessage { get; }

        public byte[] Body { get; }

        public IReadOnlyList<HttpHeader> Headers { get; }

        public CorrelationId CorrelationId { get; }

        public int AttemptCount { get; }

        public double ElapsedMs { get; }

        public int RetryAfterSeconds { get; }

        public string? TryGetHeader(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }

            for (int i = 0; i < Headers.Count; i++)
            {
                if (string.Equals(Headers[i].Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return Headers[i].Value;
                }
            }

            return null;
        }
    }

    /// <summary>鉴权刷新与凭据注入钩子：遇到 401 时由治理层最多触发一次刷新再重试。</summary>
    public interface IHttpAuthProvider
    {
        /// <summary>可选返回当前需要附加到请求上的鉴权头（如 <c>Authorization</c>）；返回 <c>null</c> 表示不附加。</summary>
        HttpHeader? GetAuthHeader();

        /// <summary>尝试刷新鉴权凭据；返回 <c>true</c> 表示已更新凭据可安全重试一次原请求。</summary>
        Task<bool> TryRefreshAsync(CorrelationId correlationId, CancellationToken cancellationToken = default);
    }

    /// <summary>离线/网络连通性探针（由 Console/Unity 宿主提供）。</summary>
    public interface IHttpConnectivityProbe
    {
        /// <summary>当前设备是否处于离线状态；返回 <c>true</c> 时治理层直接短路返回 <see cref="HttpErrorKind.Offline"/>。</summary>
        bool IsOffline { get; }
    }

    /// <summary>退避等待器抽象：生产适配层用 <c>Task.Delay</c>，无头单测可注入零等待确定性桩。</summary>
    public interface IHttpRetryDelayer
    {
        Task DelayAsync(int milliseconds, CancellationToken cancellationToken);
    }

    /// <summary>
    /// 底层单次 HTTP 发送器（由 Console <c>HttpClient</c>、Unity <c>UnityWebRequest</c> 或测试桩实现）。
    /// 只负责执行单次网络往返、超时截断、响应体上限保护与取消，不做重试或鉴权刷新策略。
    /// </summary>
    public interface IHttpRawTransport
    {
        Task<HttpTransportResponse> SendOnceAsync(
            HttpTransportRequest request,
            CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// 业务与框架服务使用的最小通用 HTTP 端口：统一承载超时、退避重试、幂等键复用、鉴权刷新、脱敏诊断与离线短路。
    /// </summary>
    public interface IHttpTransport
    {
        Task<HttpTransportResponse> SendAsync(
            HttpTransportRequest request,
            CancellationToken cancellationToken = default);
    }
}
