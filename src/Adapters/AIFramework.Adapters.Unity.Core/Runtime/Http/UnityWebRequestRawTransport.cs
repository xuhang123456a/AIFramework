#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AIFramework.Contracts.Ports;
using AIFramework.Contracts.Services;
using AIFramework.Core.Services;
using UnityEngine;
using UnityEngine.Networking;

namespace AIFramework.Adapters.Unity.Http
{
    /// <summary>Unity 设备网络可达性探针（在主线程调用）。</summary>
    public sealed class UnityConnectivityProbe : IHttpConnectivityProbe
    {
        public bool IsOffline => Application.internetReachability == NetworkReachability.NotReachable;
    }

    /// <summary>
    /// Unity 侧基于 <see cref="UnityWebRequest"/> 的单次 HTTP 传输实现（全 <c>async Task</c>，零协程）：
    /// - 使用流式有界 <see cref="DownloadHandlerScript"/> 在接收分片期即时拦截超过 <c>MaxResponseBytes</c> 的响应，防止移动端 OOM；
    /// - 显式核对 <c>Content-Length</c> 与实际接收字节数，拦截半截响应；
    /// - 取消与完成路径通过原子 CAS 抢占所有权，并将 <see cref="UnityWebRequest.Abort"/> / <see cref="UnityWebRequest.Dispose"/>
    ///   投递回捕获的 Unity 主线程同步上下文执行，避免跨线程访问 Unity 原生对象与释放竞态。
    /// </summary>
    public sealed class UnityWebRequestRawTransport : IHttpRawTransport
    {
        private readonly string? _baseUrl;
        private readonly ITimeProvider? _time;

        public UnityWebRequestRawTransport(string? baseUrl = null, ITimeProvider? time = null)
        {
            _baseUrl = string.IsNullOrWhiteSpace(baseUrl) ? null : baseUrl!.TrimEnd('/');
            _time = time;
        }

        public Task<HttpTransportResponse> SendOnceAsync(
            HttpTransportRequest request,
            CancellationToken cancellationToken = default)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            double startSeconds = _time != null ? _time.ElapsedSeconds : 0d;

            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromResult(new HttpTransportResponse(
                    0, HttpErrorKind.Canceled, "Request canceled before send.", null, null,
                    request.CorrelationId, 1, ElapsedMs(startSeconds)));
            }

            if (!TryResolveUrl(request.Path, out string url))
            {
                return Task.FromResult(new HttpTransportResponse(
                    0, HttpErrorKind.InvalidRequest, "Invalid request URL: " + PrivacyRedactor.Redact(request.Path),
                    null, null, request.CorrelationId, 1, ElapsedMs(startSeconds)));
            }

            UnityWebRequest? webRequest = null;
            BoundedDownloadHandler? downloadHandler = null;
            try
            {
                string methodName = ToMethodName(request.Method);
                webRequest = new UnityWebRequest(url, methodName);
                downloadHandler = new BoundedDownloadHandler(request.MaxResponseBytes);
                webRequest.downloadHandler = downloadHandler;
                if (request.Body != null && request.Body.Length > 0)
                {
                    webRequest.uploadHandler = new UploadHandlerRaw(request.Body);
                }

                if (!string.IsNullOrWhiteSpace(request.ContentType))
                {
                    webRequest.SetRequestHeader("Content-Type", request.ContentType!);
                }

                for (int i = 0; i < request.Headers.Count; i++)
                {
                    HttpHeader header = request.Headers[i];
                    webRequest.SetRequestHeader(header.Name, header.Value);
                }

                webRequest.timeout = Math.Max(1, (int)Math.Ceiling(request.TimeoutMs / 1000.0));
            }
            catch (Exception ex)
            {
                if (webRequest != null)
                {
                    webRequest.Dispose();
                }

                return Task.FromResult(new HttpTransportResponse(
                    0, HttpErrorKind.InvalidRequest, PrivacyRedactor.Redact(ex.Message),
                    null, null, request.CorrelationId, 1, ElapsedMs(startSeconds)));
            }

            SynchronizationContext? mainContext = SynchronizationContext.Current;
            var tcs = new TaskCompletionSource<HttpTransportResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            int finalized = 0;
            CancellationTokenRegistration cancelRegistration = default;

            void DisposeOnMainThread(UnityWebRequest req, bool abortFirst)
            {
                void Cleanup()
                {
                    if (abortFirst)
                    {
                        try { req.Abort(); } catch (Exception) { }
                    }

                    try { req.Dispose(); } catch (Exception) { }
                }

                if (mainContext != null && !ReferenceEquals(SynchronizationContext.Current, mainContext))
                {
                    mainContext.Post(_ => Cleanup(), null);
                }
                else
                {
                    Cleanup();
                }
            }

            UnityWebRequestAsyncOperation op = webRequest.SendWebRequest();
            cancelRegistration = cancellationToken.Register(() =>
            {
                if (Interlocked.Exchange(ref finalized, 1) != 0)
                {
                    return;
                }

                cancelRegistration.Dispose();
                DisposeOnMainThread(webRequest, abortFirst: true);
                tcs.TrySetResult(new HttpTransportResponse(
                    0, HttpErrorKind.Canceled, "Request canceled.", null, null,
                    request.CorrelationId, 1, ElapsedMs(startSeconds)));
            });

            op.completed += _ =>
            {
                // 先原子抢占完成所有权，再读取 webRequest，彻底消除与取消路径的释放竞态。
                if (Interlocked.Exchange(ref finalized, 1) != 0)
                {
                    return;
                }

                cancelRegistration.Dispose();
                HttpTransportResponse built;
                try
                {
                    built = BuildResponse(webRequest, downloadHandler, request, startSeconds);
                }
                finally
                {
                    DisposeOnMainThread(webRequest, abortFirst: false);
                }

                tcs.TrySetResult(built);
            };

            return tcs.Task;
        }

        private HttpTransportResponse BuildResponse(
            UnityWebRequest webRequest,
            BoundedDownloadHandler downloadHandler,
            HttpTransportRequest request,
            double startSeconds)
        {
            int statusCode = (int)webRequest.responseCode;
            List<HttpHeader> headers = CollectHeaders(webRequest);
            int retryAfter = ParseRetryAfter(webRequest);

            if (downloadHandler.Overflowed)
            {
                return new HttpTransportResponse(
                    statusCode,
                    HttpErrorKind.ResponseTooLarge,
                    "Response body exceeds MaxResponseBytes (" + request.MaxResponseBytes + ").",
                    Array.Empty<byte>(),
                    headers,
                    request.CorrelationId,
                    1,
                    ElapsedMs(startSeconds),
                    retryAfter);
            }

            long? declaredLength = TryParseContentLength(webRequest.GetResponseHeader("Content-Length"));
            if (declaredLength.HasValue && declaredLength.Value > request.MaxResponseBytes)
            {
                return new HttpTransportResponse(
                    statusCode,
                    HttpErrorKind.ResponseTooLarge,
                    "Response Content-Length exceeds MaxResponseBytes (" + request.MaxResponseBytes + ").",
                    Array.Empty<byte>(),
                    headers,
                    request.CorrelationId,
                    1,
                    ElapsedMs(startSeconds),
                    retryAfter);
            }

            if (webRequest.result == UnityWebRequest.Result.ConnectionError)
            {
                string safeError = PrivacyRedactor.Redact(webRequest.error);
                bool isTimeout = !string.IsNullOrEmpty(webRequest.error)
                    && webRequest.error.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0;
                return new HttpTransportResponse(
                    0,
                    isTimeout ? HttpErrorKind.Timeout : HttpErrorKind.NetworkFailure,
                    safeError,
                    Array.Empty<byte>(),
                    headers,
                    request.CorrelationId,
                    1,
                    ElapsedMs(startSeconds),
                    retryAfter);
            }

            if (webRequest.result == UnityWebRequest.Result.DataProcessingError)
            {
                return new HttpTransportResponse(
                    statusCode,
                    HttpErrorKind.ProtocolError,
                    PrivacyRedactor.Redact(webRequest.error),
                    Array.Empty<byte>(),
                    headers,
                    request.CorrelationId,
                    1,
                    ElapsedMs(startSeconds),
                    retryAfter);
            }

            byte[] data = downloadHandler.CopyBytes();
            if (data.Length > request.MaxResponseBytes)
            {
                return new HttpTransportResponse(
                    statusCode,
                    HttpErrorKind.ResponseTooLarge,
                    "Response body exceeds MaxResponseBytes (" + request.MaxResponseBytes + ").",
                    Array.Empty<byte>(),
                    headers,
                    request.CorrelationId,
                    1,
                    ElapsedMs(startSeconds),
                    retryAfter);
            }

            if (declaredLength.HasValue)
            {
                if (data.LongLength < declaredLength.Value)
                {
                    return new HttpTransportResponse(
                        statusCode,
                        HttpErrorKind.NetworkFailure,
                        "Response body truncated before Content-Length.",
                        Array.Empty<byte>(),
                        headers,
                        request.CorrelationId,
                        1,
                        ElapsedMs(startSeconds),
                        retryAfter);
                }

                if (data.LongLength > declaredLength.Value)
                {
                    return new HttpTransportResponse(
                        statusCode,
                        HttpErrorKind.ProtocolError,
                        "Response body length exceeds Content-Length.",
                        Array.Empty<byte>(),
                        headers,
                        request.CorrelationId,
                        1,
                        ElapsedMs(startSeconds),
                        retryAfter);
                }
            }

            HttpErrorKind kind = GovernedHttpTransport.ClassifyStatusCode(statusCode);
            return new HttpTransportResponse(
                statusCode,
                kind,
                kind == HttpErrorKind.None ? string.Empty : PrivacyRedactor.Redact(webRequest.error),
                kind == HttpErrorKind.None ? data : Array.Empty<byte>(),
                headers,
                request.CorrelationId,
                1,
                ElapsedMs(startSeconds),
                retryAfter);
        }

        private bool TryResolveUrl(string path, out string url)
        {
            if (Uri.TryCreate(path, UriKind.Absolute, out Uri? absolute)
                && (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps))
            {
                url = absolute.AbsoluteUri;
                return true;
            }

            if (_baseUrl != null)
            {
                string combined = _baseUrl + "/" + path.TrimStart('/');
                if (Uri.TryCreate(combined, UriKind.Absolute, out Uri? resolved)
                    && (resolved.Scheme == Uri.UriSchemeHttp || resolved.Scheme == Uri.UriSchemeHttps))
                {
                    url = resolved.AbsoluteUri;
                    return true;
                }
            }

            url = string.Empty;
            return false;
        }

        private static string ToMethodName(HttpMethodKind method)
        {
            switch (method)
            {
                case HttpMethodKind.Get: return "GET";
                case HttpMethodKind.Post: return "POST";
                case HttpMethodKind.Put: return "PUT";
                case HttpMethodKind.Delete: return "DELETE";
                case HttpMethodKind.Patch: return "PATCH";
                default: throw new ArgumentOutOfRangeException(nameof(method), method, "不支持的 HTTP 方法。");
            }
        }

        private static long? TryParseContentLength(string? headerValue)
        {
            if (!string.IsNullOrWhiteSpace(headerValue)
                && long.TryParse(headerValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value)
                && value >= 0)
            {
                return value;
            }

            return null;
        }

        private static List<HttpHeader> CollectHeaders(UnityWebRequest webRequest)
        {
            var result = new List<HttpHeader>();
            Dictionary<string, string>? rawHeaders = webRequest.GetResponseHeaders();
            if (rawHeaders != null)
            {
                foreach (KeyValuePair<string, string> kv in rawHeaders)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key))
                    {
                        result.Add(new HttpHeader(kv.Key, kv.Value));
                    }
                }
            }

            return result;
        }

        private static int ParseRetryAfter(UnityWebRequest webRequest)
        {
            string? value = webRequest.GetResponseHeader("Retry-After");
            if (!string.IsNullOrWhiteSpace(value)
                && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int seconds)
                && seconds > 0)
            {
                return seconds;
            }

            return 0;
        }

        private double ElapsedMs(double startSeconds)
        {
            if (_time == null)
            {
                return 0d;
            }

            double delta = _time.ElapsedSeconds - startSeconds;
            return delta > 0d ? delta * 1000d : 0d;
        }

        /// <summary>流式有界下载处理器：收到超限头或超限数据块立即中止底层下载，防止大包打爆内存。</summary>
        private sealed class BoundedDownloadHandler : DownloadHandlerScript
        {
            private readonly int _maxBytes;
            private readonly MemoryStream _buffer;
            private long _received;

            public BoundedDownloadHandler(int maxBytes)
                : base(new byte[Math.Min(maxBytes, 8192)])
            {
                _maxBytes = maxBytes;
                _buffer = new MemoryStream(Math.Min(maxBytes, 8192));
            }

            public bool Overflowed { get; private set; }

            protected override void ReceiveContentLengthHeader(ulong contentLength)
            {
                if (contentLength > (ulong)_maxBytes)
                {
                    Overflowed = true;
                }
            }

            protected override bool ReceiveData(byte[] data, int dataLength)
            {
                if (Overflowed)
                {
                    return false;
                }

                if (data == null || dataLength <= 0)
                {
                    return true;
                }

                if (_received + dataLength > _maxBytes)
                {
                    Overflowed = true;
                    _buffer.SetLength(0);
                    return false;
                }

                _received += dataLength;
                _buffer.Write(data, 0, dataLength);
                return true;
            }

            public byte[] CopyBytes()
            {
                return Overflowed ? Array.Empty<byte>() : _buffer.ToArray();
            }
        }
    }
}
