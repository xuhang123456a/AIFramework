#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using AIFramework.Contracts.Ports;
using AIFramework.Contracts.Services;
using AIFramework.Core.Services;

namespace AIFramework.Adapters.Console.Http
{
    /// <summary>
    /// Console 侧基于 <see cref="HttpClient"/> 的单次 HTTP 传输实现：
    /// 流式读取响应体并强制执行 <see cref="HttpTransportRequest.MaxResponseBytes"/> 硬上限，
    /// 区分取消、超时与网络/截断错误，绝不向业务层抛出 <see cref="HttpRequestException"/>。
    /// </summary>
    public sealed class HttpClientRawTransport : IHttpRawTransport, IDisposable
    {
        private readonly HttpClient _client;
        private readonly Uri? _baseUri;
        private readonly ITimeProvider? _time;
        private readonly bool _ownsClient;

        public HttpClientRawTransport(
            string? baseUrl = null,
            HttpClient? client = null,
            ITimeProvider? time = null)
        {
            if (!string.IsNullOrWhiteSpace(baseUrl))
            {
                string normalized = baseUrl!.TrimEnd('/') + "/";
                _baseUri = new Uri(normalized, UriKind.Absolute);
            }

            if (client != null)
            {
                _client = client;
                _ownsClient = false;
            }
            else
            {
                _client = new HttpClient
                {
                    Timeout = Timeout.InfiniteTimeSpan
                };
                _ownsClient = true;
            }

            _time = time;
        }

        public async Task<HttpTransportResponse> SendOnceAsync(
            HttpTransportRequest request,
            CancellationToken cancellationToken = default)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            double startSeconds = _time != null ? _time.ElapsedSeconds : 0d;

            if (!TryResolveUri(request.Path, out Uri? targetUri))
            {
                return new HttpTransportResponse(
                    0, HttpErrorKind.InvalidRequest, "Invalid request URI: " + PrivacyRedactor.Redact(request.Path),
                    null, null, request.CorrelationId, 1, ElapsedMs(startSeconds));
            }

            HttpMethod httpMethod;
            try
            {
                httpMethod = ToHttpMethod(request.Method);
            }
            catch (ArgumentOutOfRangeException ex)
            {
                return new HttpTransportResponse(
                    0, HttpErrorKind.InvalidRequest, PrivacyRedactor.Redact(ex.Message),
                    null, null, request.CorrelationId, 1, ElapsedMs(startSeconds));
            }

            using var message = new HttpRequestMessage(httpMethod, targetUri);
            if (request.Body != null && request.Body.Length > 0)
            {
                var content = new ByteArrayContent(request.Body);
                if (!string.IsNullOrWhiteSpace(request.ContentType))
                {
                    if (!MediaTypeHeaderValue.TryParse(request.ContentType, out MediaTypeHeaderValue? parsedMediaType))
                    {
                        return new HttpTransportResponse(
                            0, HttpErrorKind.InvalidRequest, "Invalid Content-Type header.",
                            null, null, request.CorrelationId, 1, ElapsedMs(startSeconds));
                    }

                    content.Headers.ContentType = parsedMediaType;
                }

                message.Content = content;
            }

            for (int i = 0; i < request.Headers.Count; i++)
            {
                HttpHeader header = request.Headers[i];
                if (string.Equals(header.Name, "Content-Type", StringComparison.OrdinalIgnoreCase))
                {
                    if (message.Content != null && !string.IsNullOrWhiteSpace(header.Value))
                    {
                        if (!MediaTypeHeaderValue.TryParse(header.Value, out MediaTypeHeaderValue? parsedMediaType))
                        {
                            return new HttpTransportResponse(
                                0, HttpErrorKind.InvalidRequest, "Invalid Content-Type header.",
                                null, null, request.CorrelationId, 1, ElapsedMs(startSeconds));
                        }

                        message.Content.Headers.ContentType = parsedMediaType;
                    }

                    continue;
                }

                if (!message.Headers.TryAddWithoutValidation(header.Name, header.Value) && message.Content != null)
                {
                    message.Content.Headers.TryAddWithoutValidation(header.Name, header.Value);
                }
            }

            using var timeoutCts = new CancellationTokenSource(request.TimeoutMs);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

            try
            {
                using HttpResponseMessage response = await _client.SendAsync(
                    message,
                    HttpCompletionOption.ResponseHeadersRead,
                    linkedCts.Token).ConfigureAwait(false);

                int statusCode = (int)response.StatusCode;
                List<HttpHeader> responseHeaders = CollectHeaders(response);
                int retryAfterSeconds = ParseRetryAfterSeconds(response);

                long? declaredLength = response.Content.Headers.ContentLength;
                if (declaredLength.HasValue && declaredLength.Value > request.MaxResponseBytes)
                {
                    return new HttpTransportResponse(
                        statusCode,
                        HttpErrorKind.ResponseTooLarge,
                        "Response Content-Length exceeds MaxResponseBytes (" + request.MaxResponseBytes + ").",
                        Array.Empty<byte>(),
                        responseHeaders,
                        request.CorrelationId,
                        1,
                        ElapsedMs(startSeconds),
                        retryAfterSeconds);
                }

                (bool tooLarge, byte[] body) = await ReadBodyBoundedAsync(
                    response.Content,
                    request.MaxResponseBytes,
                    linkedCts.Token).ConfigureAwait(false);

                if (tooLarge)
                {
                    return new HttpTransportResponse(
                        statusCode,
                        HttpErrorKind.ResponseTooLarge,
                        "Response body exceeds MaxResponseBytes (" + request.MaxResponseBytes + ").",
                        Array.Empty<byte>(),
                        responseHeaders,
                        request.CorrelationId,
                        1,
                        ElapsedMs(startSeconds),
                        retryAfterSeconds);
                }

                if (declaredLength.HasValue && body.LongLength != declaredLength.Value)
                {
                    return new HttpTransportResponse(
                        statusCode,
                        HttpErrorKind.NetworkFailure,
                        "Response body truncated before Content-Length.",
                        Array.Empty<byte>(),
                        responseHeaders,
                        request.CorrelationId,
                        1,
                        ElapsedMs(startSeconds),
                        retryAfterSeconds);
                }

                HttpErrorKind kind = GovernedHttpTransport.ClassifyStatusCode(statusCode);
                return new HttpTransportResponse(
                    statusCode,
                    kind,
                    kind == HttpErrorKind.None ? string.Empty : ("HTTP " + statusCode.ToString(CultureInfo.InvariantCulture)),
                    kind == HttpErrorKind.None ? body : Array.Empty<byte>(),
                    responseHeaders,
                    request.CorrelationId,
                    1,
                    ElapsedMs(startSeconds),
                    retryAfterSeconds);
            }
            catch (OperationCanceledException)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return new HttpTransportResponse(
                        0, HttpErrorKind.Canceled, "Request canceled.", null, null,
                        request.CorrelationId, 1, ElapsedMs(startSeconds));
                }

                return new HttpTransportResponse(
                    0, HttpErrorKind.Timeout, "Request timed out after " + request.TimeoutMs + "ms.", null, null,
                    request.CorrelationId, 1, ElapsedMs(startSeconds));
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is IOException)
            {
                return new HttpTransportResponse(
                    0, HttpErrorKind.NetworkFailure, PrivacyRedactor.Redact(ex.Message), null, null,
                    request.CorrelationId, 1, ElapsedMs(startSeconds));
            }
        }

        public void Dispose()
        {
            if (_ownsClient)
            {
                _client.Dispose();
            }
        }

        private bool TryResolveUri(string path, out Uri? uri)
        {
            if (Uri.TryCreate(path, UriKind.Absolute, out Uri? absolute)
                && (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps))
            {
                uri = absolute;
                return true;
            }

            if (_baseUri != null && Uri.TryCreate(_baseUri, path.TrimStart('/'), out Uri? combined))
            {
                uri = combined;
                return true;
            }

            uri = null;
            return false;
        }

        private static HttpMethod ToHttpMethod(HttpMethodKind method)
        {
            switch (method)
            {
                case HttpMethodKind.Get: return HttpMethod.Get;
                case HttpMethodKind.Post: return HttpMethod.Post;
                case HttpMethodKind.Put: return HttpMethod.Put;
                case HttpMethodKind.Delete: return HttpMethod.Delete;
                case HttpMethodKind.Patch: return new HttpMethod("PATCH");
                default: throw new ArgumentOutOfRangeException(nameof(method), method, "不支持的 HTTP 方法。");
            }
        }

        private static async Task<(bool TooLarge, byte[] Body)> ReadBodyBoundedAsync(
            HttpContent content,
            int maxBytes,
            CancellationToken cancellationToken)
        {
            using Stream stream = await content.ReadAsStreamAsync().ConfigureAwait(false);
            int chunkSize = Math.Min(maxBytes, 8192);
            using var buffer = new MemoryStream(chunkSize);
            byte[] chunk = new byte[chunkSize];
            long total = 0L;

            while (true)
            {
                int read = await stream.ReadAsync(chunk, 0, chunk.Length, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    return (false, buffer.ToArray());
                }

                if (total + read > maxBytes)
                {
                    return (true, Array.Empty<byte>());
                }

                total += read;
                buffer.Write(chunk, 0, read);
            }
        }

        private static List<HttpHeader> CollectHeaders(HttpResponseMessage response)
        {
            var list = new List<HttpHeader>();
            foreach (KeyValuePair<string, IEnumerable<string>> h in response.Headers)
            {
                list.Add(new HttpHeader(h.Key, string.Join(", ", h.Value)));
            }

            foreach (KeyValuePair<string, IEnumerable<string>> h in response.Content.Headers)
            {
                list.Add(new HttpHeader(h.Key, string.Join(", ", h.Value)));
            }

            return list;
        }

        private static int ParseRetryAfterSeconds(HttpResponseMessage response)
        {
            RetryConditionHeaderValue? retryAfter = response.Headers.RetryAfter;
            if (retryAfter != null && retryAfter.Delta.HasValue && retryAfter.Delta.Value.TotalSeconds > 0)
            {
                return (int)Math.Ceiling(retryAfter.Delta.Value.TotalSeconds);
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
    }
}
