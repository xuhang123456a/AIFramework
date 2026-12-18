#nullable enable
using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HybridCLR;
using UnityEngine;
using UnityEngine.Networking;
using YooAsset;

namespace AIFramework.Boot.AOT
{
    /// <summary>
    /// HybridCLR 热更程序集加载与反射启动器：
    /// 1. 优先读命令行 <c>-aifw-hot-update-dir</c> 本地调试补丁；
    /// 2. 否则从 YooAsset 原生文件管线（失败回退 <c>StreamingAssets</c>）加载；
    /// 3. 注入全部裁剪后 AOT 元数据，再按拓扑序加载 6 个热更 DLL；
    /// 4. 最后反射调用 <c>AIFramework.Adapters.Unity.HotUpdateEntry.StartAsync</c> 移交控制权。
    /// </summary>
    public static class HybridClrAssemblyLoader
    {
        public static async Task LoadAndStartAsync(
            ResourcePackage? package,
            string packageName,
            string nextScene,
            bool useYooAsset,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string[] arguments = Environment.GetCommandLineArgs();
            if (Array.IndexOf(arguments, "-aifw-no-hot-update") >= 0)
            {
                Debug.Log("[HybridCLR] 检测到 -aifw-no-hot-update，跳过外部热更补丁加载。");
            }
            else
            {
#if ENABLE_IL2CPP && !UNITY_EDITOR
                await LoadIl2CppHotUpdateAssembliesAsync(package, arguments, cancellationToken);
#else
                await Task.CompletedTask;
#endif
            }

            Assembly adapterAssembly = FindLoadedAssembly("AIFramework.Adapters.Unity")
                ?? throw new InvalidOperationException("找不到已加载的 AIFramework.Adapters.Unity 程序集。");

            Type entryType = adapterAssembly.GetType(HotUpdatePackage.EntryTypeName, throwOnError: true)!;
            MethodInfo startMethod = entryType.GetMethod(
                HotUpdatePackage.EntryMethodName,
                BindingFlags.Public | BindingFlags.Static)
                ?? throw new MissingMethodException(HotUpdatePackage.EntryTypeName, HotUpdatePackage.EntryMethodName);

            object? result = startMethod.Invoke(null, new object?[]
            {
                packageName,
                nextScene,
                useYooAsset,
                cancellationToken
            });

            if (result is Task entryTask)
            {
                await entryTask;
            }
        }

#if ENABLE_IL2CPP && !UNITY_EDITOR
        private static async Task LoadIl2CppHotUpdateAssembliesAsync(
            ResourcePackage? package,
            string[] arguments,
            CancellationToken cancellationToken)
        {
            string? overrideDir = ResolveOverrideDirectory(arguments);
            string manifestJson = await ReadHotUpdateTextAsync(
                overrideDir,
                package,
                HotUpdatePackage.DirectoryName + "/" + HotUpdatePackage.ManifestFileName,
                cancellationToken);

            HotUpdateBundleManifest manifest = HotUpdatePackage.ParseManifest(manifestJson);

            for (int i = 0; i < manifest.AotAssemblies.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string aotName = manifest.AotAssemblies[i];
                string relativePath = HotUpdatePackage.DirectoryName + "/" + HotUpdatePackage.AotDirectoryName + "/" + aotName + ".bytes";
                byte[] metadata = await ReadHotUpdateBytesAsync(overrideDir, package, relativePath, cancellationToken);
                LoadImageErrorCode code = RuntimeApi.LoadMetadataForAOTAssembly(metadata, HomologousImageMode.SuperSet);
                if (code != LoadImageErrorCode.OK && code != LoadImageErrorCode.HOMOLOGOUS_ASSEMBLY_HAS_LOADED)
                {
                    throw new InvalidOperationException("AOT 元数据加载失败：" + aotName + " (" + code + ")");
                }
            }

            for (int i = 0; i < manifest.HotUpdateAssemblies.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                HotUpdateAssemblyEntry entry = manifest.HotUpdateAssemblies[i];
                if (FindLoadedAssembly(entry.Name) != null)
                {
                    continue;
                }

                string relativePath = HotUpdatePackage.DirectoryName + "/" + entry.FileName;
                byte[] dllBytes = await ReadHotUpdateBytesAsync(overrideDir, package, relativePath, cancellationToken);
                HotUpdatePackage.VerifyAssemblyBytes(dllBytes, entry.Sha256, entry.ByteLength, entry.Name);
                Assembly loaded = Assembly.Load(dllBytes);
                if (!string.Equals(loaded.GetName().Name, entry.Name, StringComparison.Ordinal))
                {
                    throw new InvalidDataException("加载后的热更程序集名称不匹配：" + loaded.GetName().Name);
                }
            }

            Debug.Log("[HybridCLR] 热更程序集加载完成 v" + manifest.Version + "（共 " + manifest.HotUpdateAssemblies.Count + " 个程序集）。");
        }

        private static string? ResolveOverrideDirectory(string[] arguments)
        {
            int index = Array.IndexOf(arguments, "-aifw-hot-update-dir");
            if (index >= 0 && index + 1 < arguments.Length && !string.IsNullOrWhiteSpace(arguments[index + 1]))
            {
                return Path.GetFullPath(arguments[index + 1]);
            }

            return null;
        }

        private static async Task<string> ReadHotUpdateTextAsync(
            string? overrideDir,
            ResourcePackage? package,
            string relativePath,
            CancellationToken cancellationToken)
        {
            byte[] bytes = await ReadHotUpdateBytesAsync(overrideDir, package, relativePath, cancellationToken);
            return Encoding.UTF8.GetString(bytes);
        }

        private static async Task<byte[]> ReadHotUpdateBytesAsync(
            string? overrideDir,
            ResourcePackage? package,
            string relativePath,
            CancellationToken cancellationToken)
        {
            if (overrideDir != null)
            {
                string fileName = relativePath.StartsWith(HotUpdatePackage.DirectoryName + "/", StringComparison.Ordinal)
                    ? relativePath.Substring(HotUpdatePackage.DirectoryName.Length + 1)
                    : relativePath;
                string overridePath = Path.Combine(overrideDir, fileName.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(overridePath))
                {
                    return File.ReadAllBytes(overridePath);
                }
            }

            if (package != null && package.PackageValid)
            {
                byte[]? yooBytes = await TryLoadFromYooAssetAsync(package, relativePath, cancellationToken);
                if (yooBytes != null && yooBytes.Length > 0)
                {
                    return yooBytes;
                }
            }

            string streamingPath = Path.Combine(
                Application.streamingAssetsPath,
                relativePath.Replace('/', Path.DirectorySeparatorChar));

            if (streamingPath.Contains("://", StringComparison.Ordinal))
            {
                using (UnityWebRequest request = UnityWebRequest.Get(streamingPath))
                {
                    var op = request.SendWebRequest();
                    var tcs = new TaskCompletionSource<byte[]>();
                    op.completed += _ =>
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            tcs.TrySetCanceled();
                            return;
                        }

                        if (request.result != UnityWebRequest.Result.Success)
                        {
                            tcs.TrySetException(new FileNotFoundException(
                                "无法读取热更文件 " + relativePath + "：" + request.error, streamingPath));
                            return;
                        }

                        tcs.TrySetResult(request.downloadHandler?.data ?? Array.Empty<byte>());
                    };

                    return await tcs.Task;
                }
            }

            if (!File.Exists(streamingPath))
            {
                throw new FileNotFoundException("找不到热更文件：" + streamingPath, streamingPath);
            }

            return File.ReadAllBytes(streamingPath);
        }

        private static async Task<byte[]?> TryLoadFromYooAssetAsync(
            ResourcePackage package,
            string relativePath,
            CancellationToken cancellationToken)
        {
            string? location = ResolveYooAssetLocation(package, relativePath);
            if (location == null)
            {
                return null;
            }

            // DefaultPackage 使用 ScriptableBuildPipeline（AssetBundle），.json / .bytes 以 TextAsset 打包；
            // 若调用方使用 RawFileBuildPipeline，则自动回退到 LoadRawFileAsync。
            AssetHandle assetHandle = package.LoadAssetAsync<TextAsset>(location);
            try
            {
                await assetHandle.Task;
                cancellationToken.ThrowIfCancellationRequested();
                if (assetHandle.Status == EOperationStatus.Succeed)
                {
                    TextAsset? textAsset = assetHandle.GetAssetObject<TextAsset>();
                    if (textAsset != null && textAsset.bytes != null && textAsset.bytes.Length > 0)
                    {
                        return textAsset.bytes;
                    }
                }
            }
            finally
            {
                assetHandle.Release();
            }

            RawFileHandle rawHandle = package.LoadRawFileAsync(location);
            try
            {
                await rawHandle.Task;
                cancellationToken.ThrowIfCancellationRequested();
                if (rawHandle.Status == EOperationStatus.Succeed)
                {
                    byte[] data = rawHandle.GetRawFileData();
                    if (data != null && data.Length > 0)
                    {
                        return data;
                    }
                }
            }
            finally
            {
                rawHandle.Release();
            }

            return null;
        }

        private static string? ResolveYooAssetLocation(ResourcePackage package, string relativePath)
        {
            string shortAddress = Path.GetFileNameWithoutExtension(relativePath);
            if (!string.IsNullOrEmpty(shortAddress) && package.CheckLocationValid(shortAddress))
            {
                return shortAddress;
            }

            if (package.CheckLocationValid(relativePath))
            {
                return relativePath;
            }

            return null;
        }
#endif

        private static Assembly? FindLoadedAssembly(string assemblyName)
        {
            Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                if (string.Equals(assemblies[i].GetName().Name, assemblyName, StringComparison.Ordinal))
                {
                    return assemblies[i];
                }
            }

            return null;
        }
    }
}
