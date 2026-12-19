#if UNITY_EDITOR
#nullable enable
using System;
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
        public T? TryLoad<T>(string key) where T : UnityEngine.Object
        {
            key = key.Replace('\\', '/');
            if (key.Contains("..") || Path.IsPathRooted(key))
                throw new ArgumentException("非法资源键", nameof(key));
            if (key.StartsWith("MineSweeper/", StringComparison.Ordinal))
                return AssetDatabase.LoadAssetAtPath<T>("Assets/AIFrameworkDemo/" + key);

            string path = "Assets/Business/" + key;
            string folder = Path.GetDirectoryName(path)!;
            if (Directory.Exists(folder))
            {
                foreach (string file in Directory.GetFiles(folder, Path.GetFileName(path) + ".*"))
                {
                    if (file.EndsWith(".meta", StringComparison.Ordinal) || Path.GetFileNameWithoutExtension(file) != Path.GetFileName(path))
                        continue;
                    T value = AssetDatabase.LoadAssetAtPath<T>(file.Replace('\\', '/'));
                    if (value != null)
                        return value;
                }
            }
            return key.StartsWith("UI/", StringComparison.Ordinal)
                ? AssetDatabase.LoadAssetAtPath<T>("Assets/AIFrameworkDemo/Prefabs/" + key.Substring(3) + ".prefab")
                : null;
        }

        public Task<T> LoadAsync<T>(string key, CancellationToken cancellationToken = default) where T : UnityEngine.Object
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(TryLoad<T>(key) ?? throw new FileNotFoundException(key));
        }

        public async Task<GameObject> InstantiateAsync(string key, Transform? parent = null, CancellationToken cancellationToken = default)
        {
            var prefab = await LoadAsync<GameObject>(key, cancellationToken);
            return UnityEngine.Object.Instantiate(prefab, parent);
        }

        public void Release(UnityEngine.Object? asset)
        {
            if (asset is GameObject go && !EditorUtility.IsPersistent(go))
                UnityEngine.Object.Destroy(go);
        }
    }
}
#endif
