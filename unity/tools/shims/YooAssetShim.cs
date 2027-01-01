// YooAsset 2.3.19 运行时最小形状桩：用于无 Unity 环境下编译校验 Boot.AOT 与 Adapters.Unity。
#nullable enable
using System;
using System.Collections;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace YooAsset
{
    public enum EPlayMode
    {
        EditorSimulateMode = 0,
        OfflinePlayMode = 1,
        HostPlayMode = 2,
        WebPlayMode = 3,
        CustomPlayMode = 4
    }

    public enum EOperationStatus
    {
        None = 0,
        Processing = 1,
        Succeed = 2,
        Failed = 3
    }

    public enum EFileClearMode
    {
        ClearAllBundleFiles,
        ClearUnusedBundleFiles,
        ClearBundleFilesByLocations,
        ClearBundleFilesByTags,
        ClearAllManifestFiles,
        ClearUnusedManifestFiles
    }

    public interface IRemoteServices
    {
        string GetRemoteMainURL(string fileName);
        string GetRemoteFallbackURL(string fileName);
    }

    public interface IDecryptionServices
    {
    }

    public interface IWebDecryptionServices
    {
    }

    public class FileSystemParameters
    {
        public string FileSystemClass { get; private set; }
        public string? PackageRoot { get; private set; }

        public FileSystemParameters(string fileSystemClass, string? packageRoot)
        {
            FileSystemClass = fileSystemClass;
            PackageRoot = packageRoot;
        }

        public void AddParameter(string name, object value)
        {
        }

        public static FileSystemParameters CreateDefaultEditorFileSystemParameters(string packageRoot)
        {
            return new FileSystemParameters("DefaultEditorFileSystem", packageRoot);
        }

        public static FileSystemParameters CreateDefaultBuildinFileSystemParameters(
            IDecryptionServices? decryptionServices = null,
            string? packageRoot = null)
        {
            return new FileSystemParameters("DefaultBuildinFileSystem", packageRoot);
        }

        public static FileSystemParameters CreateDefaultCacheFileSystemParameters(
            IRemoteServices remoteServices,
            IDecryptionServices? decryptionServices = null,
            string? packageRoot = null)
        {
            return new FileSystemParameters("DefaultCacheFileSystem", packageRoot);
        }

        public static FileSystemParameters CreateDefaultWebServerFileSystemParameters(
            IWebDecryptionServices? decryptionServices = null,
            bool disableUnityWebCache = false)
        {
            return new FileSystemParameters("DefaultWebServerFileSystem", null);
        }

        public static FileSystemParameters CreateDefaultWebRemoteFileSystemParameters(
            IRemoteServices remoteServices,
            IWebDecryptionServices? decryptionServices = null,
            bool disableUnityWebCache = false)
        {
            return new FileSystemParameters("DefaultWebRemoteFileSystem", null);
        }
    }

    public abstract class InitializeParameters
    {
        public int BundleLoadingMaxConcurrency = int.MaxValue;
        public bool AutoUnloadBundleWhenUnused = false;
        public bool WebGLForceSyncLoadAsset = false;
    }

    public class EditorSimulateModeParameters : InitializeParameters
    {
        public FileSystemParameters? EditorFileSystemParameters;
    }

    public class OfflinePlayModeParameters : InitializeParameters
    {
        public FileSystemParameters? BuildinFileSystemParameters;
    }

    public class HostPlayModeParameters : InitializeParameters
    {
        public FileSystemParameters? BuildinFileSystemParameters;
        public FileSystemParameters? CacheFileSystemParameters;
    }

    public class WebPlayModeParameters : InitializeParameters
    {
        public FileSystemParameters? WebServerFileSystemParameters;
        public FileSystemParameters? WebRemoteFileSystemParameters;
    }

    public sealed class PackageInvokeBuildResult
    {
        public bool Success { get; set; } = true;
        public string PackageRootDirectory { get; set; } = string.Empty;
    }

    public static class EditorSimulateModeHelper
    {
        public static PackageInvokeBuildResult SimulateBuild(string packageName)
        {
            return new PackageInvokeBuildResult();
        }
    }

    public struct DownloaderFinishData
    {
        public string PackageName { get; set; }
        public bool Succeed { get; set; }
    }

    public struct DownloadUpdateData
    {
        public string PackageName { get; set; }
        public int TotalDownloadCount { get; set; }
        public int CurrentDownloadCount { get; set; }
        public long TotalDownloadBytes { get; set; }
        public long CurrentDownloadBytes { get; set; }
    }

    public struct DownloadErrorData
    {
        public string PackageName { get; set; }
        public string FileName { get; set; }
        public string ErrorInfo { get; set; }
    }

    public struct DownloadFileData
    {
        public string PackageName { get; set; }
        public string FileName { get; set; }
        public long FileSize { get; set; }
    }

    public abstract class AsyncOperationBase : IEnumerator
    {
        public EOperationStatus Status { get; protected set; } = EOperationStatus.Succeed;
        public string Error { get; protected set; } = string.Empty;
        public float Progress { get; protected set; } = 1f;
        public string PackageName { get; protected set; } = string.Empty;
        public bool IsDone => true;
        public event Action<AsyncOperationBase>? Completed;
        public Task Task => Task.CompletedTask;
        public object? Current => null;

        public void WaitForAsyncComplete()
        {
            Completed?.Invoke(this);
        }

        public bool MoveNext() => false;
        public void Reset() { }
    }

    public sealed class DestroyOperation : AsyncOperationBase { }

    public class InitializationOperation : AsyncOperationBase
    {
    }

    public abstract class RequestPackageVersionOperation : AsyncOperationBase
    {
        public string PackageVersion { get; protected set; } = "1.0.0";
    }

    internal sealed class StubRequestPackageVersionOperation : RequestPackageVersionOperation
    {
    }

    public sealed class UpdatePackageManifestOperation : AsyncOperationBase
    {
    }

    public sealed class UnloadUnusedAssetsOperation : AsyncOperationBase
    {
    }

    public sealed class UnloadAllAssetsOperation : AsyncOperationBase
    {
    }

    public sealed class ClearCacheFilesOperation : AsyncOperationBase
    {
    }

    public sealed class InstantiateOperation : AsyncOperationBase
    {
        public GameObject? Result;
    }

    public abstract class DownloaderOperation : AsyncOperationBase
    {
        public delegate void DownloaderFinish(DownloaderFinishData data);
        public delegate void DownloadUpdate(DownloadUpdateData data);
        public delegate void DownloadError(DownloadErrorData data);
        public delegate void DownloadFileBegin(DownloadFileData data);

        public int TotalDownloadCount { get; protected set; }
        public long TotalDownloadBytes { get; protected set; }
        public int CurrentDownloadCount { get; protected set; }
        public long CurrentDownloadBytes { get; protected set; }

        public DownloaderFinish? DownloadFinishCallback { get; set; }
        public DownloadUpdate? DownloadUpdateCallback { get; set; }
        public DownloadError? DownloadErrorCallback { get; set; }
        public DownloadFileBegin? DownloadFileBeginCallback { get; set; }

        public void Combine(DownloaderOperation downloader) { }
        public void BeginDownload() { }
        public void PauseDownload() { }
        public void ResumeDownload() { }
        public void CancelDownload() { }
    }

    public sealed class ResourceDownloaderOperation : DownloaderOperation
    {
    }

    public abstract class HandleBase : IEnumerator, IDisposable
    {
        public EOperationStatus Status { get; protected set; } = EOperationStatus.Succeed;
        public string LastError { get; protected set; } = string.Empty;
        public float Progress { get; protected set; } = 1f;
        public bool IsDone => true;
        public bool IsValid => true;
        public Task Task => Task.CompletedTask;
        public object? Current => null;

        public void Release() { }
        public void Dispose() { }
        public bool MoveNext() => false;
        public void Reset() { }
    }

    public sealed class AssetHandle : HandleBase
    {
        public event Action<AssetHandle>? Completed;
        public UnityEngine.Object? AssetObject { get; set; }

        public void WaitForAsyncComplete()
        {
            Completed?.Invoke(this);
        }

        public TAsset? GetAssetObject<TAsset>() where TAsset : UnityEngine.Object
        {
            return AssetObject as TAsset;
        }

        public GameObject? InstantiateSync() => AssetObject as GameObject;
        public GameObject? InstantiateSync(Transform parent) => AssetObject as GameObject;
        public GameObject? InstantiateSync(Transform parent, bool worldPositionStays) => AssetObject as GameObject;
        public GameObject? InstantiateSync(Vector3 position, Quaternion rotation) => AssetObject as GameObject;
        public GameObject? InstantiateSync(Vector3 position, Quaternion rotation, Transform parent) => AssetObject as GameObject;

        public InstantiateOperation InstantiateAsync(bool actived = true) => new InstantiateOperation();
        public InstantiateOperation InstantiateAsync(Transform parent, bool actived = true) => new InstantiateOperation();
        public InstantiateOperation InstantiateAsync(Transform parent, bool worldPositionStays, bool actived = true) => new InstantiateOperation();
        public InstantiateOperation InstantiateAsync(Vector3 position, Quaternion rotation, bool actived = true) => new InstantiateOperation();
        public InstantiateOperation InstantiateAsync(Vector3 position, Quaternion rotation, Transform parent, bool actived = true) => new InstantiateOperation();
    }

    public class RawFileHandle : HandleBase
    {
        public event Action<RawFileHandle>? Completed;

        public void WaitForAsyncComplete()
        {
            Completed?.Invoke(this);
        }

        public byte[] GetRawFileData() => Array.Empty<byte>();
        public string GetRawFileText() => string.Empty;
        public string GetRawFilePath() => string.Empty;
    }

    public class SceneHandle : HandleBase
    {
        public event Action<SceneHandle>? Completed;
        public string SceneName { get; set; } = string.Empty;
        public Scene SceneObject { get; set; }

        public bool ActivateScene()
        {
            Completed?.Invoke(this);
            return true;
        }
        public bool UnSuspend() => true;
        public AsyncOperationBase UnloadAsync() => new UnloadUnusedAssetsOperation();
    }

    public class ResourcePackage
    {
        public readonly string PackageName;

        public ResourcePackage(string packageName)
        {
            PackageName = packageName;
        }

        public EOperationStatus InitializeStatus => EOperationStatus.Succeed;
        public bool PackageValid => true;
        public DestroyOperation DestroyAsync() => new DestroyOperation();

        public InitializationOperation InitializeAsync(InitializeParameters parameters) => new InitializationOperation();
        public RequestPackageVersionOperation RequestPackageVersionAsync(bool appendTimeTicks = true, int timeout = 60) => new StubRequestPackageVersionOperation();
        public UpdatePackageManifestOperation UpdatePackageManifestAsync(string packageVersion, int timeout = 60) => new UpdatePackageManifestOperation();
        public ResourceDownloaderOperation CreateResourceDownloader(int downloadingMaxNumber, int failedTryAgain) => new ResourceDownloaderOperation();
        public UnloadUnusedAssetsOperation UnloadUnusedAssetsAsync(int loopCount = 10) => new UnloadUnusedAssetsOperation();
        public UnloadAllAssetsOperation UnloadAllAssetsAsync() => new UnloadAllAssetsOperation();
        public ClearCacheFilesOperation ClearCacheFilesAsync(EFileClearMode clearMode, object? clearParam = null) => new ClearCacheFilesOperation();
        public string GetPackageVersion() => "1.0.0";
        public bool CheckLocationValid(string location) => true;

        public RawFileHandle LoadRawFileSync(string location) => new RawFileHandle();
        public RawFileHandle LoadRawFileAsync(string location, uint priority = 0) => new RawFileHandle();
        public AssetHandle LoadAssetSync<TObject>(string location) where TObject : UnityEngine.Object => new AssetHandle();
        public AssetHandle LoadAssetAsync<TObject>(string location, uint priority = 0) where TObject : UnityEngine.Object => new AssetHandle();
        public SceneHandle LoadSceneSync(string location, LoadSceneMode sceneMode = LoadSceneMode.Single, LocalPhysicsMode physicsMode = LocalPhysicsMode.None) => new SceneHandle();
        public SceneHandle LoadSceneAsync(string location, LoadSceneMode sceneMode = LoadSceneMode.Single, LocalPhysicsMode physicsMode = LocalPhysicsMode.None, bool suspendLoad = false, uint priority = 0) => new SceneHandle();
    }

    public static class YooAssets
    {
        private static readonly System.Collections.Generic.Dictionary<string, ResourcePackage> Packages =
            new System.Collections.Generic.Dictionary<string, ResourcePackage>(StringComparer.Ordinal);

        public static bool Initialized { get; private set; }

        public static void Initialize(object? logger = null)
        {
            Initialized = true;
        }

        public static void Destroy()
        {
            Packages.Clear();
            Initialized = false;
        }

        public static ResourcePackage CreatePackage(string packageName)
        {
            var package = new ResourcePackage(packageName);
            Packages[packageName] = package;
            return package;
        }

        public static ResourcePackage GetPackage(string packageName)
        {
            return Packages[packageName];
        }

        public static ResourcePackage? TryGetPackage(string packageName)
        {
            ResourcePackage? package;
            return Packages.TryGetValue(packageName, out package) ? package : null;
        }

        public static void SetDefaultPackage(ResourcePackage package)
        {
        }

        public static bool ContainsPackage(string packageName)
        {
            return Packages.ContainsKey(packageName);
        }
    }
}
