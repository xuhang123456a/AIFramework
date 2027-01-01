#nullable enable
using System;
using System.Collections.Generic;
using AIFramework.Contracts.Gameplay;

namespace AIFramework.Contracts.Services
{
    /// <summary>请求/事务幂等标识；<see cref="None"/> 表示无幂等键。</summary>
    public readonly struct OperationId : IEquatable<OperationId>
    {
        private readonly string? _value;

        public OperationId(string? value)
        {
            if (value != null && string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException("幂等编号不能为空白。", nameof(value));
            }

            _value = value;
        }

        public static OperationId None => default;

        public bool IsDefined => _value != null;

        public string? Value => _value;

        public bool Equals(OperationId other) => string.Equals(_value, other._value, StringComparison.Ordinal);

        public override bool Equals(object? obj) => obj is OperationId other && Equals(other);

        public override int GetHashCode() => _value == null ? 0 : StringComparer.Ordinal.GetHashCode(_value);

        public override string ToString() => _value ?? string.Empty;

        public static bool operator ==(OperationId left, OperationId right) => left.Equals(right);

        public static bool operator !=(OperationId left, OperationId right) => !left.Equals(right);
    }

    /// <summary>
    /// 贯穿 UI → 命令 → 事务 → 会话 → 外部请求的关联编号（不可变值类型）。
    /// 仅接受 1～64 位安全 ASCII 字符，拒绝空白与控制字符，避免日志注入。
    /// </summary>
    public readonly struct CorrelationId : IEquatable<CorrelationId>
    {
        public const int MaxLength = 64;

        private readonly string? _value;

        /// <summary>未关联/缺省哨兵。</summary>
        public static CorrelationId None => default;

        public CorrelationId(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException("关联编号不能为空或空白。", nameof(value));
            }

            if (!string.Equals(value, value.Trim(), StringComparison.Ordinal))
            {
                throw new ArgumentException("关联编号不能包含首尾空白。", nameof(value));
            }

            if (value.Length > MaxLength)
            {
                throw new ArgumentException("关联编号长度不能超过 " + MaxLength + "。", nameof(value));
            }

            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                bool safe = (c >= 'a' && c <= 'z')
                    || (c >= 'A' && c <= 'Z')
                    || (c >= '0' && c <= '9')
                    || c == '-' || c == '_' || c == '.' || c == ':' || c == '/';
                if (!safe)
                {
                    throw new ArgumentException("关联编号包含非法字符：" + value, nameof(value));
                }
            }

            _value = value;
        }

        /// <summary>关联编号原文；<see cref="None"/> 时返回空串。</summary>
        public string Value => _value ?? string.Empty;

        /// <summary>是否为有效关联编号。</summary>
        public bool IsValid => !string.IsNullOrEmpty(_value);

        public bool Equals(CorrelationId other)
        {
            return string.Equals(Value, other.Value, StringComparison.Ordinal);
        }

        public override bool Equals(object? obj)
        {
            return obj is CorrelationId other && Equals(other);
        }

        public override int GetHashCode()
        {
            return StringComparer.Ordinal.GetHashCode(Value);
        }

        public override string ToString()
        {
            return Value;
        }

        public static bool operator ==(CorrelationId left, CorrelationId right)
        {
            return left.Equals(right);
        }

        public static bool operator !=(CorrelationId left, CorrelationId right)
        {
            return !left.Equals(right);
        }
    }

    /// <summary>
    /// 关联上下文：负责生成确定性关联编号并维护同步/异步调用链的当前 <see cref="CorrelationId"/> 作用域。
    /// </summary>
    public interface ICorrelationContext
    {
        /// <summary>当前逻辑调用链的关联编号；未进入作用域时为 <see cref="CorrelationId.None"/>。</summary>
        CorrelationId Current { get; }

        /// <summary>分配一个新的确定性关联编号（不依赖 <c>Guid.NewGuid</c> 或系统时钟）。</summary>
        CorrelationId NextId(string? prefix = null);

        /// <summary>压入关联作用域，支持同步嵌套与跨 <c>await</c> 传播；释放时幂等恢复外层作用域。</summary>
        IDisposable BeginScope(CorrelationId correlationId);
    }

    /// <summary>结构化诊断日志级别。</summary>
    public enum DiagnosticLogLevel : byte
    {
        Debug = 0,
        Info = 1,
        Warning = 2,
        Error = 3,
        Fatal = 4
    }

    /// <summary>单条结构化诊断日志（消息内容已完成隐私脱敏）。</summary>
    public readonly struct DiagnosticLogEntry
    {
        public DiagnosticLogEntry(
            long sequence,
            double occurredAtSeconds,
            DiagnosticLogLevel level,
            string category,
            string code,
            string message,
            CorrelationId correlationId = default,
            GameSessionId sessionId = default,
            OperationId operationId = default)
        {
            Sequence = sequence;
            OccurredAtSeconds = occurredAtSeconds;
            Level = level;
            Category = category ?? string.Empty;
            Code = code ?? string.Empty;
            Message = message ?? string.Empty;
            CorrelationId = correlationId;
            SessionId = sessionId;
            OperationId = operationId;
        }

        public long Sequence { get; }

        public double OccurredAtSeconds { get; }

        public DiagnosticLogLevel Level { get; }

        public string Category { get; }

        public string Code { get; }

        public string Message { get; }

        public CorrelationId CorrelationId { get; }

        public GameSessionId SessionId { get; }

        public OperationId OperationId { get; }
    }

    /// <summary>
    /// 统一结构化诊断日志端口：自带定长本地环形缓冲、隐私脱敏与按 <see cref="CorrelationId"/> 导出。
    /// </summary>
    public interface IDiagnosticLogger
    {
        /// <summary>环形缓冲容量（大于 0）。</summary>
        int Capacity { get; }

        /// <summary>历史累计写入条数（可超过 <see cref="Capacity"/>）。</summary>
        long TotalWritten { get; }

        /// <summary>因环形覆盖被挤出的条数。</summary>
        long DroppedCount { get; }

        /// <summary>当前保留在环形缓冲中的条数。</summary>
        int BufferedCount { get; }

        /// <summary>写入一条诊断日志；若 <paramref name="correlationId"/> 无效则自动继承当前上下文关联编号。</summary>
        void Log(
            DiagnosticLogLevel level,
            string category,
            string code,
            string message,
            CorrelationId correlationId = default,
            GameSessionId sessionId = default,
            OperationId operationId = default);

        /// <summary>按时间顺序（从旧到新）返回当前缓冲快照。</summary>
        IReadOnlyList<DiagnosticLogEntry> Snapshot();

        /// <summary>按时间顺序（从旧到新）导出匹配指定 <see cref="CorrelationId"/> 的日志条目。</summary>
        IReadOnlyList<DiagnosticLogEntry> ExportByCorrelation(CorrelationId correlationId);

        /// <summary>清空当前环形缓冲。</summary>
        void Clear();
    }
}
