#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AIFramework.Contracts.Services;

namespace AIFramework.Core.Services
{
    /// <summary>
    /// 无头单测与离线开发用的内存 HTTP 桩：支持按序返回预置响应或自定义处理器，记录每次发送的完整请求头与幂等键。
    /// </summary>
    public sealed class MockHttpRawTransport : IHttpRawTransport
    {
        private readonly Queue<Func<HttpTransportRequest, CancellationToken, Task<HttpTransportResponse>>> _handlers =
            new Queue<Func<HttpTransportRequest, CancellationToken, Task<HttpTransportResponse>>>();
        private readonly List<HttpTransportRequest> _recorded = new List<HttpTransportRequest>();

        public IReadOnlyList<HttpTransportRequest> RecordedRequests => _recorded;

        public void EnqueueResponse(HttpTransportResponse response)
        {
            if (response == null)
            {
                throw new ArgumentNullException(nameof(response));
            }

            _handlers.Enqueue((_, _) => Task.FromResult(response));
        }

        public void EnqueueHandler(Func<HttpTransportRequest, CancellationToken, Task<HttpTransportResponse>> handler)
        {
            if (handler == null)
            {
                throw new ArgumentNullException(nameof(handler));
            }

            _handlers.Enqueue(handler);
        }

        public Task<HttpTransportResponse> SendOnceAsync(
            HttpTransportRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _recorded.Add(request);
            if (_handlers.Count == 0)
            {
                return Task.FromResult(new HttpTransportResponse(
                    503, HttpErrorKind.ServerError, "No mock response queued.", null, null,
                    request.CorrelationId, 1, 0));
            }

            return _handlers.Dequeue()(request, cancellationToken);
        }
    }
}
