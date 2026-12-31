#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Meta;
using AIFramework.Contracts.Ports;
using AIFramework.Contracts.Services;

namespace AIFramework.Core.Services
{
    /// <summary>
    /// 统一结构化诊断日志实现：定长环形缓冲 + 自动继承 <see cref="ICorrelationContext"/> + 落盘前隐私脱敏。
    /// 线程安全；写满后覆盖最旧条目，不会产生无界内存增长；<see cref="Clear"/> 只清空缓冲，不篡改累计覆盖丢弃计数。
    /// </summary>
    public sealed class StructuredDiagnosticLogger : IDiagnosticLogger
    {
        public const int DefaultCapacity = 512;

        private readonly object _gate = new object();
        private readonly ITimeProvider _time;
        private readonly ICorrelationContext? _correlation;
        private readonly ILogger? _sink;
        private readonly DiagnosticLogLevel _minSinkLevel;
        private readonly DiagnosticLogEntry[] _ring;
        private int _head;
        private int _bufferedCount;
        private long _totalWritten;
        private long _droppedCount;

        public StructuredDiagnosticLogger(
            ITimeProvider time,
            ICorrelationContext? correlation = null,
            ILogger? sink = null,
            int capacity = DefaultCapacity,
            DiagnosticLogLevel minSinkLevel = DiagnosticLogLevel.Info)
        {
            _time = time ?? throw new ArgumentNullException(nameof(time));
            if (capacity < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "环形缓冲容量必须大于 0。");
            }

            _correlation = correlation;
            _sink = sink;
            _minSinkLevel = minSinkLevel;
            _ring = new DiagnosticLogEntry[capacity];
        }

        /// <inheritdoc />
        public int Capacity => _ring.Length;

        /// <inheritdoc />
        public long TotalWritten
        {
            get
            {
                lock (_gate)
                {
                    return _totalWritten;
                }
            }
        }

        /// <inheritdoc />
        public long DroppedCount
        {
            get
            {
                lock (_gate)
                {
                    return _droppedCount;
                }
            }
        }

        /// <inheritdoc />
        public int BufferedCount
        {
            get
            {
                lock (_gate)
                {
                    return _bufferedCount;
                }
            }
        }

        /// <inheritdoc />
        public void Log(
            DiagnosticLogLevel level,
            string category,
            string code,
            string message,
            CorrelationId correlationId = default,
            GameSessionId sessionId = default,
            OperationId operationId = default)
        {
            CorrelationId effectiveCid = correlationId.IsValid
                ? correlationId
                : (_correlation != null ? _correlation.Current : CorrelationId.None);

            string cleanCategory = SanitizeInlineToken(string.IsNullOrWhiteSpace(category) ? "General" : category.Trim());
            string cleanCode = SanitizeInlineToken(string.IsNullOrWhiteSpace(code) ? "log" : code.Trim());
            string redactedMessage = PrivacyRedactor.Redact(message);

            DiagnosticLogEntry entry;
            lock (_gate)
            {
                double timestamp = _time.ElapsedSeconds;
                long seq = ++_totalWritten;
                entry = new DiagnosticLogEntry(
                    seq,
                    timestamp,
                    level,
                    cleanCategory,
                    cleanCode,
                    redactedMessage,
                    effectiveCid,
                    sessionId,
                    operationId);

                int writeIndex;
                if (_bufferedCount < _ring.Length)
                {
                    writeIndex = (_head + _bufferedCount) % _ring.Length;
                    _bufferedCount++;
                }
                else
                {
                    writeIndex = _head;
                    _head = (_head + 1) % _ring.Length;
                    _droppedCount++;
                }

                _ring[writeIndex] = entry;
            }

            if (level >= _minSinkLevel)
            {
                ForwardToSink(in entry);
            }
        }

        /// <inheritdoc />
        public IReadOnlyList<DiagnosticLogEntry> Snapshot()
        {
            lock (_gate)
            {
                if (_bufferedCount == 0)
                {
                    return Array.Empty<DiagnosticLogEntry>();
                }

                var result = new DiagnosticLogEntry[_bufferedCount];
                for (int i = 0; i < _bufferedCount; i++)
                {
                    result[i] = _ring[(_head + i) % _ring.Length];
                }

                return result;
            }
        }

        /// <inheritdoc />
        public IReadOnlyList<DiagnosticLogEntry> ExportByCorrelation(CorrelationId correlationId)
        {
            if (!correlationId.IsValid)
            {
                return Array.Empty<DiagnosticLogEntry>();
            }

            lock (_gate)
            {
                if (_bufferedCount == 0)
                {
                    return Array.Empty<DiagnosticLogEntry>();
                }

                var matches = new List<DiagnosticLogEntry>();
                for (int i = 0; i < _bufferedCount; i++)
                {
                    DiagnosticLogEntry entry = _ring[(_head + i) % _ring.Length];
                    if (entry.CorrelationId == correlationId)
                    {
                        matches.Add(entry);
                    }
                }

                return matches;
            }
        }

        /// <inheritdoc />
        public void Clear()
        {
            lock (_gate)
            {
                Array.Clear(_ring, 0, _ring.Length);
                _head = 0;
                _bufferedCount = 0;
            }
        }

        private void ForwardToSink(in DiagnosticLogEntry entry)
        {
            ILogger? sink = _sink;
            if (sink == null)
            {
                return;
            }

            string formatted = FormatLine(in entry);
            try
            {
                switch (entry.Level)
                {
                    case DiagnosticLogLevel.Error:
                    case DiagnosticLogLevel.Fatal:
                        sink.Error(formatted);
                        break;
                    case DiagnosticLogLevel.Warning:
                        sink.Warn(formatted);
                        break;
                    default:
                        sink.Info(formatted);
                        break;
                }
            }
            catch (Exception)
            {
                // 诊断转发通道异常不得打断业务或丢失环形缓冲记录。
            }
        }

        public static string FormatLine(in DiagnosticLogEntry entry)
        {
            var sb = new StringBuilder(128);
            sb.Append('[');
            sb.Append(SanitizeInlineToken(entry.Category));
            sb.Append('/');
            sb.Append(SanitizeInlineToken(entry.Code));
            sb.Append("] seq=");
            sb.Append(entry.Sequence.ToString(CultureInfo.InvariantCulture));
            if (entry.CorrelationId.IsValid)
            {
                sb.Append(" cid=");
                sb.Append(entry.CorrelationId.Value);
            }

            if (entry.SessionId.IsValid)
            {
                sb.Append(" sid=");
                sb.Append(entry.SessionId.Value.ToString(CultureInfo.InvariantCulture));
            }

            if (entry.OperationId.IsDefined)
            {
                sb.Append(" op=");
                sb.Append(SanitizeInlineToken(entry.OperationId.Value!));
            }

            if (!string.IsNullOrEmpty(entry.Message))
            {
                sb.Append(' ');
                sb.Append(SanitizeInlineToken(entry.Message));
            }

            return sb.ToString();
        }

        private static string SanitizeInlineToken(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            bool needsEscape = false;
            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] < 0x20 || value[i] == 0x7F)
                {
                    needsEscape = true;
                    break;
                }
            }

            if (!needsEscape)
            {
                return value;
            }

            var sb = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '\r') sb.Append("\\r");
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\t') sb.Append("\\t");
                else if (c < 0x20 || c == 0x7F) sb.Append(' ');
                else sb.Append(c);
            }

            return sb.ToString();
        }
    }
}
