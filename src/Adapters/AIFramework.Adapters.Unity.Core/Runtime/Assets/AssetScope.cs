#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace AIFramework.Adapters.Unity.Assets
{
    /// <summary>轻量可审计资源作用域账本：追踪每个保留句柄，并保证按逆序归还。</summary>
    public sealed class AssetScope : IDisposable
    {
        private readonly object _gate = new object();
        private readonly List<Entry> _entries = new List<Entry>();
        private ulong _nextId;
        private bool _disposed;

        public int ActiveHandleCount
        {
            get
            {
                lock (_gate)
                {
                    return _entries.Count;
                }
            }
        }

        public bool IsDisposed
        {
            get
            {
                lock (_gate)
                {
                    return _disposed;
                }
            }
        }

        public AssetLease Retain(UnityEngine.Object asset, Action release)
        {
            if (ReferenceEquals(asset, null))
            {
                throw new ArgumentNullException(nameof(asset));
            }

            if (release == null)
            {
                throw new ArgumentNullException(nameof(release));
            }

            lock (_gate)
            {
                if (_disposed)
                {
                    throw new ObjectDisposedException(nameof(AssetScope));
                }

                ulong id = ++_nextId;
                _entries.Add(new Entry(id, asset, release));
                return new AssetLease(id, this, asset);
            }
        }

        public void ReleaseAll()
        {
            List<Entry> toRelease;
            lock (_gate)
            {
                toRelease = new List<Entry>(_entries);
                _entries.Clear();
            }

            for (int i = toRelease.Count - 1; i >= 0; i--)
            {
                try
                {
                    toRelease[i].Release();
                }
                catch
                {
                    // 单个释放失败不得阻断其余句柄归还。
                }
            }
        }

        public void Dispose()
        {
            bool shouldRelease;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                shouldRelease = _entries.Count > 0;
            }

            if (shouldRelease)
            {
                ReleaseAll();
            }
        }

        internal bool Contains(ulong id)
        {
            lock (_gate)
            {
                for (int i = 0; i < _entries.Count; i++)
                {
                    if (_entries[i].Id == id)
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        internal void Release(ulong id)
        {
            Entry entry = default;
            bool found = false;
            lock (_gate)
            {
                for (int i = _entries.Count - 1; i >= 0; i--)
                {
                    if (_entries[i].Id == id)
                    {
                        entry = _entries[i];
                        _entries.RemoveAt(i);
                        found = true;
                        break;
                    }
                }
            }

            if (found)
            {
                entry.Release();
            }
        }

        private readonly struct Entry
        {
            public Entry(ulong id, UnityEngine.Object asset, Action release)
            {
                Id = id;
                Asset = asset;
                Release = release;
            }

            public ulong Id { get; }

            public UnityEngine.Object Asset { get; }

            public Action Release { get; }
        }
    }
}
