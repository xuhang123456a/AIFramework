#nullable enable
using System;
using UnityEngine;

namespace AIFramework.Adapters.Unity.Assets
{
    /// <summary>单次资源保留句柄；释放幂等，重复释放不会二次触发底层归还。</summary>
    public readonly struct AssetLease : IDisposable, IEquatable<AssetLease>
    {
        private readonly AssetScope? _scope;

        internal AssetLease(ulong id, AssetScope scope, UnityEngine.Object asset)
        {
            Id = id;
            Asset = asset;
            _scope = scope;
        }

        public ulong Id { get; }

        public AssetScope? Scope
        {
            get { return _scope; }
        }

        public UnityEngine.Object Asset { get; }

        public bool IsActive
        {
            get { return _scope != null && _scope.Contains(Id); }
        }

        public void Dispose()
        {
            _scope?.Release(Id);
        }

        public bool Equals(AssetLease other)
        {
            return Id == other.Id && ReferenceEquals(_scope, other._scope);
        }

        public override bool Equals(object? obj)
        {
            return obj is AssetLease other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                return ((int)(Id ^ (Id >> 32)) * 397) ^ (_scope != null ? _scope.GetHashCode() : 0);
            }
        }
    }
}
