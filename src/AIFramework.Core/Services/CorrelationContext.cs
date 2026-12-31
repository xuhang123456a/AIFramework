#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using AIFramework.Contracts.Services;

namespace AIFramework.Core.Services
{
    /// <summary>
    /// 基于不可变 <see cref="AsyncLocal{T}"/> 链的确定性关联上下文：
    /// 贯穿同步调用栈与 <c>async/await</c> 延续；子任务继承当前作用域快照，父作用域释放不会篡改并发子任务的 <see cref="Current"/>。
    /// 不依赖 <c>Guid.NewGuid</c> 或系统时钟。
    /// </summary>
    public sealed class CorrelationContext : ICorrelationContext
    {
        private const string DefaultPrefix = "cid";
        private readonly AsyncLocal<ScopeNode?> _current = new AsyncLocal<ScopeNode?>();
        private readonly string? _scopeTag;
        private long _sequence;
        private long _scopeToken;

        public CorrelationContext(string? scopeTag = null)
        {
            _scopeTag = string.IsNullOrWhiteSpace(scopeTag) ? null : SanitizePrefix(scopeTag);
        }

        /// <inheritdoc />
        public CorrelationId Current
        {
            get
            {
                ScopeNode? node = _current.Value;
                return node != null ? node.Id : CorrelationId.None;
            }
        }

        /// <inheritdoc />
        public CorrelationId NextId(string? prefix = null)
        {
            long seq = Interlocked.Increment(ref _sequence);
            string cleanPrefix = SanitizePrefix(prefix);
            string composed = _scopeTag != null
                ? _scopeTag + "." + cleanPrefix + "-" + seq.ToString(CultureInfo.InvariantCulture)
                : cleanPrefix + "-" + seq.ToString(CultureInfo.InvariantCulture);
            return new CorrelationId(composed);
        }

        /// <inheritdoc />
        public IDisposable BeginScope(CorrelationId correlationId)
        {
            if (!correlationId.IsValid)
            {
                throw new ArgumentException("必须传入有效的关联编号。", nameof(correlationId));
            }

            long token = Interlocked.Increment(ref _scopeToken);
            var node = new ScopeNode(token, correlationId, _current.Value);
            _current.Value = node;
            return new ScopeHandle(this, token);
        }

        private void RemoveFromCurrentChain(long targetToken)
        {
            ScopeNode? head = _current.Value;
            if (head == null)
            {
                return;
            }

            if (head.Token == targetToken)
            {
                _current.Value = head.Parent;
                return;
            }

            // 乱序 Dispose：不可变重建当前 ExecutionContext 链，仅按 Token 移除目标层，绝不修改共享节点。
            var above = new List<ScopeNode>(4);
            ScopeNode? cursor = head;
            while (cursor != null && cursor.Token != targetToken)
            {
                above.Add(cursor);
                cursor = cursor.Parent;
            }

            if (cursor == null)
            {
                return;
            }

            ScopeNode? rebuilt = cursor.Parent;
            for (int i = above.Count - 1; i >= 0; i--)
            {
                rebuilt = new ScopeNode(above[i].Token, above[i].Id, rebuilt);
            }

            _current.Value = rebuilt;
        }

        private static string SanitizePrefix(string? prefix)
        {
            if (string.IsNullOrWhiteSpace(prefix))
            {
                return DefaultPrefix;
            }

            string trimmed = prefix!.Trim();
            var sb = new StringBuilder(Math.Min(trimmed.Length, 20));
            for (int i = 0; i < trimmed.Length && sb.Length < 20; i++)
            {
                char c = trimmed[i];
                bool safe = (c >= 'a' && c <= 'z')
                    || (c >= 'A' && c <= 'Z')
                    || (c >= '0' && c <= '9')
                    || c == '-' || c == '_' || c == '.';
                if (safe)
                {
                    sb.Append(c);
                }
            }

            return sb.Length > 0 ? sb.ToString() : DefaultPrefix;
        }

        private sealed class ScopeNode
        {
            public ScopeNode(long token, CorrelationId id, ScopeNode? parent)
            {
                Token = token;
                Id = id;
                Parent = parent;
            }

            public long Token { get; }

            public CorrelationId Id { get; }

            public ScopeNode? Parent { get; }
        }

        private sealed class ScopeHandle : IDisposable
        {
            private readonly CorrelationContext _owner;
            private long _token;

            public ScopeHandle(CorrelationContext owner, long token)
            {
                _owner = owner;
                _token = token;
            }

            public void Dispose()
            {
                long token = Interlocked.Exchange(ref _token, 0L);
                if (token != 0L)
                {
                    _owner.RemoveFromCurrentChain(token);
                }
            }
        }
    }
}
