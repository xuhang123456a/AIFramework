#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace AIFramework.Adapters.Unity.Assets
{
    /// <summary>把资源提供器的每次加载/实例化登记到宿主根级 <see cref="AssetScope"/>，计数与回收走单一出口。</summary>
    internal sealed class ScopedUnityAssetProvider : IUnityAssetProvider
    {
        private readonly object _gate = new object();
        private readonly IUnityAssetProvider _inner;
        private readonly AssetScope _scope;
        private readonly Dictionary<UnityEngine.Object, List<AssetLease>> _loadedLeases =
            new Dictionary<UnityEngine.Object, List<AssetLease>>();
        private readonly Dictionary<GameObject, AssetLease> _instanceLeases =
            new Dictionary<GameObject, AssetLease>();
        private int _activeHandleCount;

        public ScopedUnityAssetProvider(IUnityAssetProvider inner, AssetScope scope)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _scope = scope ?? throw new ArgumentNullException(nameof(scope));
        }

        public int ActiveHandleCount
        {
            get
            {
                lock (_gate)
                {
                    return _activeHandleCount;
                }
            }
        }

        public T? TryLoad<T>(string key) where T : UnityEngine.Object
        {
            if (_scope.IsDisposed)
            {
                throw new ObjectDisposedException(nameof(AssetScope));
            }

            T? asset = _inner.TryLoad<T>(key);
            if (asset != null)
            {
                RetainLoadedOrRelease(asset);
            }

            return asset;
        }

        public async Task<T> LoadAsync<T>(string key, CancellationToken cancellationToken = default)
            where T : UnityEngine.Object
        {
            if (_scope.IsDisposed)
            {
                throw new ObjectDisposedException(nameof(AssetScope));
            }

            T asset = await _inner.LoadAsync<T>(key, cancellationToken);
            RetainLoadedOrRelease(asset);
            return asset;
        }

        public async Task<GameObject> InstantiateAsync(
            string key,
            Transform? parent = null,
            CancellationToken cancellationToken = default)
        {
            if (_scope.IsDisposed)
            {
                throw new ObjectDisposedException(nameof(AssetScope));
            }

            GameObject instance = await _inner.InstantiateAsync(key, parent, cancellationToken);
            RetainInstanceOrRelease(instance);
            return instance;
        }

        public void Release(UnityEngine.Object? asset)
        {
            if (ReferenceEquals(asset, null))
            {
                return;
            }

            AssetLease lease = default;
            bool found = false;
            lock (_gate)
            {
                if (asset is GameObject go && _instanceLeases.TryGetValue(go, out AssetLease instanceLease))
                {
                    lease = instanceLease;
                    found = true;
                }
                else if (_loadedLeases.TryGetValue(asset!, out List<AssetLease>? leases) && leases.Count > 0)
                {
                    lease = leases[leases.Count - 1];
                    found = true;
                }
            }

            if (found)
            {
                lease.Dispose();
            }
        }

        private void RetainLoadedOrRelease(UnityEngine.Object asset)
        {
            AssetLease lease = default;
            try
            {
                lease = _scope.Retain(asset, () =>
                {
                    lock (_gate)
                    {
                        if (_loadedLeases.TryGetValue(asset, out List<AssetLease>? list))
                        {
                            for (int i = list.Count - 1; i >= 0; i--)
                            {
                                if (list[i].Id == lease.Id)
                                {
                                    list.RemoveAt(i);
                                    break;
                                }
                            }

                            if (list.Count == 0)
                            {
                                _loadedLeases.Remove(asset);
                            }
                        }

                        if (_activeHandleCount > 0)
                        {
                            _activeHandleCount--;
                        }
                    }

                    _inner.Release(asset);
                });
            }
            catch (ObjectDisposedException)
            {
                _inner.Release(asset);
                throw;
            }

            lock (_gate)
            {
                if (!_loadedLeases.TryGetValue(asset, out List<AssetLease>? list))
                {
                    _loadedLeases.Add(asset, list = new List<AssetLease>());
                }

                list.Add(lease);
                _activeHandleCount++;
            }
        }

        private void RetainInstanceOrRelease(GameObject instance)
        {
            AssetLease lease = default;
            try
            {
                lease = _scope.Retain(instance, () =>
                {
                    lock (_gate)
                    {
                        if (_instanceLeases.TryGetValue(instance, out AssetLease current) && current.Id == lease.Id)
                        {
                            _instanceLeases.Remove(instance);
                        }

                        if (_activeHandleCount > 0)
                        {
                            _activeHandleCount--;
                        }
                    }

                    _inner.Release(instance);
                });
            }
            catch (ObjectDisposedException)
            {
                _inner.Release(instance);
                throw;
            }

            lock (_gate)
            {
                _instanceLeases[instance] = lease;
                _activeHandleCount++;
            }
        }
    }
}
