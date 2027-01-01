#if UNITY_EDITOR
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace AIFramework.Adapters.Unity.Assets
{
    /// <summary>仅供编辑器绕过 BootScene 直接调试单个场景或运行测试。正常启动使用 YooAsset 模拟包。</summary>
    internal sealed class EditorPreviewAssetProvider : IUnityAssetProvider
    {
        private static readonly string[] DefaultSearchRoots = { "Assets/Business" };

        private readonly IReadOnlyList<string> _searchRoots;
        private readonly IReadOnlyDictionary<string, string>? _prefixAliases;
        private readonly Dictionary<UnityEngine.Object, int> _persistentReferences =
            new Dictionary<UnityEngine.Object, int>();
        private readonly HashSet<UnityEngine.Object> _instances = new HashSet<UnityEngine.Object>();
        private int _activeHandleCount;

        public EditorPreviewAssetProvider(
            IReadOnlyList<string>? searchRoots = null,
            IReadOnlyDictionary<string, string>? prefixAliases = null)
        {
            _searchRoots = (searchRoots != null && searchRoots.Count > 0)
                ? searchRoots
                : DefaultSearchRoots;
            _prefixAliases = prefixAliases;
        }

        public int ActiveHandleCount
        {
            get { return _activeHandleCount; }
        }

        public T? TryLoad<T>(string key) where T : UnityEngine.Object
        {
            T? asset = LoadRaw<T>(key);
            return asset != null ? Retain(asset) : null;
        }

        public Task<T> LoadAsync<T>(string key, CancellationToken cancellationToken = default) where T : UnityEngine.Object
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(TryLoad<T>(key) ?? throw new FileNotFoundException(key));
        }

        public Task<GameObject> InstantiateAsync(string key, Transform? parent = null, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromCanceled<GameObject>(cancellationToken);
            }

            try
            {
                GameObject prefab = LoadRaw<GameObject>(key)
                    ?? throw new FileNotFoundException(key);
                GameObject instance = UnityEngine.Object.Instantiate(prefab, parent);
                _instances.Add(instance);
                _activeHandleCount++;
                return Task.FromResult(instance);
            }
            catch (Exception ex)
            {
                return Task.FromException<GameObject>(ex);
            }
        }

        public void Release(UnityEngine.Object? asset)
        {
            if (ReferenceEquals(asset, null))
            {
                return;
            }

            if (_instances.Remove(asset))
            {
                _activeHandleCount--;
                if (asset is GameObject go)
                {
                    UnityServiceObjects.DestroyInstance(go);
                }
                else
                {
                    UnityEngine.Object.Destroy(asset);
                }

                return;
            }

            if (_persistentReferences.TryGetValue(asset!, out int count))
            {
                _activeHandleCount--;
                if (count <= 1)
                {
                    _persistentReferences.Remove(asset!);
                }
                else
                {
                    _persistentReferences[asset!] = count - 1;
                }
            }
        }

        private T Retain<T>(T asset) where T : UnityEngine.Object
        {
            _persistentReferences.TryGetValue(asset, out int count);
            _persistentReferences[asset] = count + 1;
            _activeHandleCount++;
            return asset;
        }

        private T? LoadRaw<T>(string key) where T : UnityEngine.Object
        {
            key = key.Replace('\\', '/');
            if (key.Contains("..") || Path.IsPathRooted(key))
            {
                throw new ArgumentException("非法资源键", nameof(key));
            }

            if (key.StartsWith("Assets/", StringComparison.Ordinal))
            {
                T direct = AssetDatabase.LoadAssetAtPath<T>(key);
                if (direct != null)
                {
                    return direct;
                }
            }

            for (int i = 0; i < _searchRoots.Count; i++)
            {
                string root = _searchRoots[i].Replace('\\', '/').TrimEnd('/');
                string candidate = root + "/" + key;
                T direct = AssetDatabase.LoadAssetAtPath<T>(candidate);
                if (direct != null)
                {
                    return direct;
                }

                string? folder = Path.GetDirectoryName(candidate);
                if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
                {
                    string baseName = Path.GetFileName(candidate);
                    foreach (string file in Directory.GetFiles(folder, baseName + ".*"))
                    {
                        if (file.EndsWith(".meta", StringComparison.Ordinal)
                            || Path.GetFileNameWithoutExtension(file) != baseName)
                        {
                            continue;
                        }

                        T value = AssetDatabase.LoadAssetAtPath<T>(file.Replace('\\', '/'));
                        if (value != null)
                        {
                            return value;
                        }
                    }
                }
            }

            if (_prefixAliases != null)
            {
                foreach (KeyValuePair<string, string> alias in _prefixAliases)
                {
                    if (!key.StartsWith(alias.Key, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    string mappedRoot = alias.Value.Replace('\\', '/').TrimEnd('/');
                    string relative = key.Substring(alias.Key.Length).TrimStart('/');
                    string candidate = mappedRoot + "/" + relative;
                    T direct = AssetDatabase.LoadAssetAtPath<T>(candidate);
                    if (direct != null)
                    {
                        return direct;
                    }

                    T prefab = AssetDatabase.LoadAssetAtPath<T>(candidate + ".prefab");
                    if (prefab != null)
                    {
                        return prefab;
                    }
                }
            }

            return null;
        }
    }
}
#endif
