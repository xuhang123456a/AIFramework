#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace AIFramework.Adapters.Unity.Assets
{
    /// <summary>
    /// 轻量级 Unity 表现层对象池（泛型组件版）：复用高频实例（飘字、格子、弹幕、特效节点），
    /// 避免在局内高频 <c>Instantiate/Destroy</c> 造成主线程卡顿与托管堆抖动。
    /// </summary>
    /// <typeparam name="T">池化预制体上的核心组件类型。</typeparam>
    public sealed class ComponentPool<T> : IDisposable
        where T : Component
    {
        private readonly T _prefab;
        private readonly Transform? _poolRoot;
        private readonly int _maxCapacity;
        private readonly Stack<T> _available;
        private readonly Action<T>? _onRent;
        private readonly Action<T>? _onReturn;
        private readonly HashSet<T> _rented;
        private bool _disposed;

        public ComponentPool(
            T prefab,
            Transform? poolRoot = null,
            int initialCapacity = 0,
            int maxCapacity = 256,
            Action<T>? onRent = null,
            Action<T>? onReturn = null)
        {
            if (prefab == null)
            {
                throw new ArgumentNullException(nameof(prefab));
            }

            if (initialCapacity < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(initialCapacity));
            }

            if (maxCapacity <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxCapacity));
            }

            _prefab = prefab;
            _poolRoot = poolRoot;
            _maxCapacity = maxCapacity;
            _onRent = onRent;
            _onReturn = onReturn;
            _available = new Stack<T>(initialCapacity > 0 ? initialCapacity : 16);
            _rented = new HashSet<T>(Math.Min(initialCapacity, maxCapacity));

            if (initialCapacity > 0)
            {
                Prewarm(initialCapacity);
            }
        }

        /// <summary>当前已借出且尚未归还的实例数。</summary>
        public int ActiveCount
        {
            get { return _rented.Count; }
        }

        /// <summary>池中待命的空闲实例数。</summary>
        public int AvailableCount
        {
            get { return _available.Count; }
        }

        /// <summary>预热指定数量的空闲实例（受 <c>maxCapacity</c> 上限约束）。</summary>
        public void Prewarm(int count)
        {
            ThrowIfDisposed();
            if (count <= 0)
            {
                return;
            }

            int target = Math.Min(count, _maxCapacity);
            while (_available.Count < target)
            {
                T created = CreateInstance(_poolRoot);
                created.gameObject.SetActive(false);
                _available.Push(created);
            }
        }

        /// <summary>借出一个激活态实例并挂到指定父节点。</summary>
        public T Rent(Transform? parent = null)
        {
            ThrowIfDisposed();

            T? instance = null;
            while (_available.Count > 0 && instance == null)
            {
                T candidate = _available.Pop();
                if (candidate != null)
                {
                    instance = candidate;
                }
            }

            if (instance == null)
            {
                instance = CreateInstance(parent ?? _poolRoot);
            }
            else if (parent != null)
            {
                instance.transform.SetParent(parent, false);
            }

            instance.gameObject.SetActive(true);
            _rented.Add(instance);
            try
            {
                _onRent?.Invoke(instance);
            }
            catch
            {
                if (_rented.Remove(instance) && instance != null)
                    UnityEngine.Object.Destroy(instance.gameObject);
                throw;
            }
            return instance;
        }

        /// <summary>归还实例：失活并移回池根节点；若超出容量上限或池已释放则直接销毁。</summary>
        public void Return(T instance)
        {
            // 先注销再回调，避免回调重入。Unity 已销毁的包装对象仍需从借出集合移除。
            if (ReferenceEquals(instance, null) || !_rented.Remove(instance) || instance == null)
            {
                return;
            }

            try
            {
                _onReturn?.Invoke(instance);
            }
            catch
            {
                if (instance != null) UnityEngine.Object.Destroy(instance.gameObject);
                throw;
            }

            if (_disposed || _available.Count >= _maxCapacity)
            {
                UnityEngine.Object.Destroy(instance.gameObject);
                return;
            }

            instance.gameObject.SetActive(false);
            if (_poolRoot != null)
            {
                instance.transform.SetParent(_poolRoot, false);
            }

            _available.Push(instance);
        }

        /// <summary>销毁池中全部空闲实例（不影响当前借出中的实例）。</summary>
        public void Clear()
        {
            while (_available.Count > 0)
            {
                T instance = _available.Pop();
                if (instance != null)
                {
                    UnityEngine.Object.Destroy(instance.gameObject);
                }
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Clear();
        }

        private T CreateInstance(Transform? parent)
        {
            return parent != null
                ? UnityEngine.Object.Instantiate(_prefab, parent)
                : UnityEngine.Object.Instantiate(_prefab);
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(ComponentPool<T>));
            }
        }
    }

    /// <summary>
    /// 轻量级 Unity 表现层对象池（<see cref="GameObject"/> 版），用于无单一脚本组件的纯特效/道具节点。
    /// </summary>
    public sealed class GameObjectPool : IDisposable
    {
        private readonly GameObject _prefab;
        private readonly Transform? _poolRoot;
        private readonly int _maxCapacity;
        private readonly Stack<GameObject> _available;
        private readonly HashSet<GameObject> _rented;
        private bool _disposed;

        public GameObjectPool(GameObject prefab, Transform? poolRoot = null, int initialCapacity = 0, int maxCapacity = 256)
        {
            if (prefab == null)
            {
                throw new ArgumentNullException(nameof(prefab));
            }

            if (initialCapacity < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(initialCapacity));
            }

            if (maxCapacity <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxCapacity));
            }

            _prefab = prefab;
            _poolRoot = poolRoot;
            _maxCapacity = maxCapacity;
            _available = new Stack<GameObject>(initialCapacity > 0 ? initialCapacity : 16);
            _rented = new HashSet<GameObject>(Math.Min(initialCapacity, maxCapacity));

            if (initialCapacity > 0)
            {
                Prewarm(initialCapacity);
            }
        }

        public int ActiveCount
        {
            get { return _rented.Count; }
        }

        public int AvailableCount
        {
            get { return _available.Count; }
        }

        public void Prewarm(int count)
        {
            ThrowIfDisposed();
            if (count <= 0)
            {
                return;
            }

            int target = Math.Min(count, _maxCapacity);
            while (_available.Count < target)
            {
                GameObject created = CreateInstance(_poolRoot);
                created.SetActive(false);
                _available.Push(created);
            }
        }

        public GameObject Rent(Transform? parent = null)
        {
            ThrowIfDisposed();

            GameObject? instance = null;
            while (_available.Count > 0 && instance == null)
            {
                GameObject candidate = _available.Pop();
                if (candidate != null)
                {
                    instance = candidate;
                }
            }

            if (instance == null)
            {
                instance = CreateInstance(parent ?? _poolRoot);
            }
            else if (parent != null)
            {
                instance.transform.SetParent(parent, false);
            }

            instance.SetActive(true);
            _rented.Add(instance);
            return instance;
        }

        public void Return(GameObject instance)
        {
            if (ReferenceEquals(instance, null) || !_rented.Remove(instance) || instance == null)
            {
                return;
            }

            if (_disposed || _available.Count >= _maxCapacity)
            {
                UnityEngine.Object.Destroy(instance);
                return;
            }

            instance.SetActive(false);
            if (_poolRoot != null)
            {
                instance.transform.SetParent(_poolRoot, false);
            }

            _available.Push(instance);
        }

        public void Clear()
        {
            while (_available.Count > 0)
            {
                GameObject instance = _available.Pop();
                if (instance != null)
                {
                    UnityEngine.Object.Destroy(instance);
                }
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Clear();
        }

        private GameObject CreateInstance(Transform? parent)
        {
            return parent != null
                ? UnityEngine.Object.Instantiate(_prefab, parent)
                : UnityEngine.Object.Instantiate(_prefab);
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(GameObjectPool));
            }
        }
    }
}
