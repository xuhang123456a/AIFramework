#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AIFramework.Contracts.Ports;
using UnityEngine;
using UnityEngine.SceneManagement;
using YooAsset;

namespace AIFramework.Adapters.Unity.Assets
{
    /// <summary>不可变资源运行上下文；不持有任何可变静态状态。</summary>
    public sealed class UnityAssetRuntimeContext : IUnityAssetRuntimeContext
    {
        private const string DefaultPackageName = "DefaultPackage";
        private readonly IReadOnlyList<string>? _editorPreviewSearchRoots;
        private readonly IReadOnlyDictionary<string, string>? _editorPreviewPrefixAliases;
        private readonly string _tablePrefix;

        private UnityAssetRuntimeContext(
            UnityAssetBackend backend,
            string packageName,
            IReadOnlyList<string>? editorPreviewSearchRoots = null,
            IReadOnlyDictionary<string, string>? editorPreviewPrefixAliases = null,
            string tablePrefix = "")
        {
            Backend = backend;
            PackageName = packageName;
            _editorPreviewSearchRoots = editorPreviewSearchRoots;
            _editorPreviewPrefixAliases = editorPreviewPrefixAliases;
            _tablePrefix = tablePrefix;
        }

        public UnityAssetBackend Backend { get; }

        public string PackageName { get; }

        public static UnityAssetRuntimeContext ForEditorPreview(
            IReadOnlyList<string>? searchRoots = null,
            IReadOnlyDictionary<string, string>? prefixAliases = null)
        {
            return new UnityAssetRuntimeContext(
                UnityAssetBackend.EditorPreview,
                DefaultPackageName,
                searchRoots,
                prefixAliases);
        }

        public static UnityAssetRuntimeContext ForYooAsset(string packageName, string tablePrefix = "")
        {
            if (string.IsNullOrWhiteSpace(packageName))
            {
                throw new ArgumentException("YooAsset 包名不能为空。", nameof(packageName));
            }

            return new UnityAssetRuntimeContext(
                UnityAssetBackend.YooAsset,
                packageName.Trim(),
                tablePrefix: tablePrefix);
        }

        private static ResourcePackage? TryGetReadyPackage(string packageName)
        {
            try
            {
                ResourcePackage? package = YooAssets.TryGetPackage(packageName);
                return package != null && package.PackageValid ? package : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public IUnityAssetProvider CreateUnityAssetProvider()
        {
            if (Backend == UnityAssetBackend.EditorPreview)
            {
#if UNITY_EDITOR
                return new EditorPreviewAssetProvider(_editorPreviewSearchRoots, _editorPreviewPrefixAliases);
#else
                throw new InvalidOperationException("EditorPreview 资源后端只能在 Unity 编辑器中使用。");
#endif
            }

            ResourcePackage? package = TryGetReadyPackage(PackageName);
            if (package == null)
            {
                throw new InvalidOperationException("业务资源包未就绪 " + PackageName);
            }

            return new YooAssetProvider(PackageName);
        }

        public IAssetLoader CreateAssetLoader()
        {
            if (Backend == UnityAssetBackend.EditorPreview)
            {
                return new UnityAssetLoader();
            }

            ResourcePackage? package = TryGetReadyPackage(PackageName);
            if (package == null)
            {
                throw new InvalidOperationException("业务资源包未就绪 " + PackageName);
            }

            return new YooAssetRawFileLoader(PackageName, _tablePrefix);
        }

        public IAsyncAssetLoader CreateAsyncAssetLoader()
        {
            if (Backend == UnityAssetBackend.EditorPreview)
            {
                return new UnityAssetLoader();
            }

            ResourcePackage? package = TryGetReadyPackage(PackageName);
            if (package == null)
            {
                throw new InvalidOperationException("业务资源包未就绪 " + PackageName);
            }

            return new YooAssetRawFileLoader(PackageName, _tablePrefix);
        }

        public IUnitySceneLoader CreateSceneLoader()
        {
            return new UnitySceneLoader(Backend, PackageName);
        }

        private sealed class UnitySceneLoader : IUnitySceneLoader
        {
            private readonly string _packageName;
            private readonly Dictionary<string, YooAsset.SceneHandle> _yooSceneHandles =
                new Dictionary<string, YooAsset.SceneHandle>(StringComparer.Ordinal);

            public UnitySceneLoader(UnityAssetBackend backend, string packageName)
            {
                Backend = backend;
                _packageName = packageName;
            }

            public UnityAssetBackend Backend { get; }

            public bool LoadSync(string sceneName)
            {
                if (string.IsNullOrWhiteSpace(sceneName))
                {
                    return false;
                }

                if (Backend == UnityAssetBackend.YooAsset)
                {
                    ResourcePackage? package = TryGetReadyPackage(_packageName);
                    if (package == null || !package.CheckLocationValid(sceneName))
                    {
                        return false;
                    }

                    YooAsset.SceneHandle handle = package.LoadSceneSync(sceneName, LoadSceneMode.Single);
                    if (handle.Status != EOperationStatus.Succeed)
                    {
                        return false;
                    }

                    TrackSingleSceneHandle(sceneName, handle);
                    return true;
                }

                if (!Application.CanStreamedLevelBeLoaded(sceneName))
                {
                    return false;
                }

                SceneManager.LoadScene(sceneName);
                return true;
            }

            public async Task<bool> LoadAsync(
                string sceneName,
                Action<float>? onProgress = null,
                CancellationToken cancellationToken = default)
            {
                if (string.IsNullOrWhiteSpace(sceneName))
                {
                    return false;
                }

                cancellationToken.ThrowIfCancellationRequested();
                onProgress?.Invoke(0f);

                if (Backend == UnityAssetBackend.YooAsset)
                {
                    ResourcePackage? package = TryGetReadyPackage(_packageName);
                    if (package == null || !package.CheckLocationValid(sceneName))
                    {
                        return false;
                    }

                    YooAsset.SceneHandle handle = package.LoadSceneAsync(sceneName, LoadSceneMode.Single);
                    await handle.Task;
                    if (cancellationToken.IsCancellationRequested)
                    {
                        // LoadSceneMode.Single 已经替换了唯一场景，不能对最后一个场景调用 UnloadAsync。
                        if (handle.Status == EOperationStatus.Succeed)
                        {
                            TrackSingleSceneHandle(sceneName, handle);
                        }

                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    if (handle.Status != EOperationStatus.Succeed)
                    {
                        return false;
                    }

                    TrackSingleSceneHandle(sceneName, handle);
                    onProgress?.Invoke(1f);
                    return true;
                }

                UnityEngine.AsyncOperation? operation;
                try
                {
                    operation = SceneManager.LoadSceneAsync(sceneName, LoadSceneMode.Single);
                }
                catch (UnityException)
                {
                    return false;
                }
                catch (ArgumentException)
                {
                    return false;
                }
                if (operation == null)
                {
                    return false;
                }

                if (!operation.isDone)
                {
                    var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    Action<UnityEngine.AsyncOperation>? handler = null;
                    handler = completed =>
                    {
                        operation.completed -= handler;
                        completion.TrySetResult(true);
                    };
                    operation.completed += handler;
                    if (operation.isDone)
                    {
                        operation.completed -= handler;
                        completion.TrySetResult(true);
                    }

                    try
                    {
                        using (cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken)))
                        {
                            await completion.Task;
                        }
                    }
                    finally
                    {
                        operation.completed -= handler;
                    }
                }

                cancellationToken.ThrowIfCancellationRequested();
                onProgress?.Invoke(1f);
                return true;
            }

            public async Task<bool> UnloadAsync(string sceneName, CancellationToken cancellationToken = default)
            {
                if (string.IsNullOrWhiteSpace(sceneName))
                {
                    return false;
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (Backend == UnityAssetBackend.YooAsset && _yooSceneHandles.TryGetValue(sceneName, out YooAsset.SceneHandle handle))
                {
                    _yooSceneHandles.Remove(sceneName);
                    AsyncOperationBase unload = handle.UnloadAsync();
                    await unload.Task;
                    cancellationToken.ThrowIfCancellationRequested();
                    return unload.Status == EOperationStatus.Succeed;
                }

                UnityEngine.SceneManagement.Scene scene = SceneManager.GetSceneByName(sceneName);
                if (!scene.IsValid())
                {
                    return false;
                }

                UnityEngine.AsyncOperation operation = SceneManager.UnloadSceneAsync(scene);
                if (!operation.isDone)
                {
                    var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    Action<UnityEngine.AsyncOperation>? handler = null;
                    handler = completed =>
                    {
                        operation.completed -= handler;
                        completion.TrySetResult(true);
                    };
                    operation.completed += handler;
                    if (operation.isDone)
                    {
                        operation.completed -= handler;
                        completion.TrySetResult(true);
                    }

                    try
                    {
                        using (cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken)))
                        {
                            await completion.Task;
                        }
                    }
                    finally
                    {
                        operation.completed -= handler;
                    }
                }

                return true;
            }

            private void TrackSingleSceneHandle(string sceneName, YooAsset.SceneHandle handle)
            {
                // LoadSceneMode.Single 会替换场景，清空旧条目仅保留当前活跃场景句柄。
                _yooSceneHandles.Clear();
                _yooSceneHandles[sceneName] = handle;
            }
        }
    }
}
