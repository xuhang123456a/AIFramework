#nullable enable
using System;

namespace AIFramework.Contracts.Meta
{
    /// <summary>持久化事务幂等标识；<see cref="None"/> 表示无回执编号。</summary>
    public readonly struct OperationId : IEquatable<OperationId>
    {
        private readonly string? _value;

        public OperationId(string? value)
        {
            if (value != null && string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException("事务编号不能为空白。", nameof(value));
            }

            _value = value;
        }

        public static OperationId None
        {
            get { return default; }
        }

        public bool IsDefined
        {
            get { return _value != null; }
        }

        public string? Value
        {
            get { return _value; }
        }

        public bool Equals(OperationId other)
        {
            return string.Equals(_value, other._value, StringComparison.Ordinal);
        }

        public override bool Equals(object? obj)
        {
            return obj is OperationId other && Equals(other);
        }

        public override int GetHashCode()
        {
            return _value == null ? 0 : StringComparer.Ordinal.GetHashCode(_value);
        }

        public override string ToString()
        {
            return _value ?? string.Empty;
        }

        public static bool operator ==(OperationId left, OperationId right)
        {
            return left.Equals(right);
        }

        public static bool operator !=(OperationId left, OperationId right)
        {
            return !left.Equals(right);
        }
    }

    /// <summary>背包原子事务端口：执行命令批次并在成功时提交，拒绝或失败时保持账本不变。</summary>
    public interface IInventoryTransaction
    {
        bool Execute(OperationId operationId, Action commands, Action committed);
    }
}
