#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AIFramework.Contracts.Ports;
using UnityEngine;
using YooAsset;

namespace AIFramework.Adapters.Unity.Assets
{
    /// <summary>
    /// 基于 YooAsset 的字节资源与配置表加载器：
    /// 优先按 <see cref="TextAsset"/> 读取（兼容 <c>ScriptableBuildPipeline</c> 主包），
    /// 失败时回退 <c>RawFile</c>（兼容 <c>RawFileBuildPipeline</c>）；若包未就绪或键未收录，
    /// </summary>
    public sealed class YooAssetRawFileLoader : IAssetLoader, IAsyncAssetLoader, IBinaryTableLoader, IAsyncBinaryTableLoader
    {
        private readonly string _packageName;
        private readonly string _tablePrefix;

        public YooAssetRawFileLoader(string packageName = "DefaultPackage", string tablePrefix = "AIFrameworkDemo")
        {
            if (string.IsNullOrWhiteSpace(packageName))
            {
                throw new ArgumentException("YooAsset 包名不能为空。", nameof(packageName));
            }

            _packageName = packageName.Trim();
            _tablePrefix = string.IsNullOrWhiteSpace(tablePrefix) ? string.Empty : tablePrefix.Trim().Trim('/');
        }

        /// <inheritdoc />
        public bool Exists(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                return false;
            }

            ResourcePackage? package = YooAssets.TryGetPackage(_packageName);
            return package != null && package.PackageValid && ResolveLocation(package, NormalizeLocation(key)) != null;
        }

        /// <inheritdoc />
        public byte[] LoadBytes(string key)
        {
            string normalized = NormalizeLocation(key);
            ResourcePackage package = RequireValidPackage();
            string? location = ResolveLocation(package, normalized);
            if (location == null)
            {
                throw new FileNotFoundException("YooAsset 字节资源不存在：" + normalized, normalized);
            }

            byte[]? bytes = TryLoadBytesSync(package, location);
            if (bytes == null)
            {
                throw new FileNotFoundException("YooAsset 字节资源读取失败：" + location, location);
            }

            return bytes;
        }

        /// <inheritdoc />
        public Task<bool> ExistsAsync(string key, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Exists(key));
        }

        /// <inheritdoc />
        public async Task<byte[]> LoadBytesAsync(string key, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string normalized = NormalizeLocation(key);
            ResourcePackage package = RequireValidPackage();
            string? location = ResolveLocation(package, normalized);
            if (location == null)
            {
                throw new FileNotFoundException("YooAsset 字节资源不存在：" + normalized, normalized);
            }

            byte[]? bytes = await TryLoadBytesAsync(package, location, cancellationToken);
            if (bytes == null)
            {
                throw new FileNotFoundException("YooAsset 字节资源异步读取失败：" + location, location);
            }

            return bytes;
        }

        /// <inheritdoc />
        public byte[]? Load(string tableName)
        {
            string? normalized = TryResolveTableLocation(tableName);
            if (normalized == null)
            {
                return null;
            }

            ResourcePackage? package = YooAssets.TryGetPackage(_packageName);
            if (package == null || !package.PackageValid)
            {
                return null;
            }

            string? location = ResolveLocation(package, normalized);
            return location == null ? null : TryLoadBytesSync(package, location);
        }

        /// <inheritdoc />
        public async Task<byte[]?> LoadAsync(string tableName, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? normalized = TryResolveTableLocation(tableName);
            if (normalized == null)
            {
                return null;
            }

            ResourcePackage? package = YooAssets.TryGetPackage(_packageName);
            if (package == null || !package.PackageValid)
            {
                return null;
            }

            string? location = ResolveLocation(package, normalized);
            return location == null ? null : await TryLoadBytesAsync(package, location, cancellationToken);
        }

        private static string? ResolveLocation(ResourcePackage package, string normalized)
        {
            if (package.CheckLocationValid(normalized))
            {
                return normalized;
            }

            return null;
        }

        private static byte[]? TryLoadBytesSync(ResourcePackage package, string location)
        {
            AssetHandle assetHandle = package.LoadAssetSync<TextAsset>(location);
            try
            {
                if (assetHandle.Status == EOperationStatus.Succeed)
                {
                    TextAsset? textAsset = assetHandle.GetAssetObject<TextAsset>();
                    if (textAsset != null)
                    {
                        return CopyBytes(textAsset.bytes);
                    }
                }
            }
            finally
            {
                assetHandle.Release();
            }

            RawFileHandle rawHandle = package.LoadRawFileSync(location);
            try
            {
                return rawHandle.Status == EOperationStatus.Succeed
                    ? CopyBytes(rawHandle.GetRawFileData())
                    : null;
            }
            finally
            {
                rawHandle.Release();
            }
        }

        private static async Task<byte[]?> TryLoadBytesAsync(
            ResourcePackage package,
            string location,
            CancellationToken cancellationToken)
        {
            AssetHandle assetHandle = package.LoadAssetAsync<TextAsset>(location);
            try
            {
                await assetHandle.Task;
                cancellationToken.ThrowIfCancellationRequested();
                if (assetHandle.Status == EOperationStatus.Succeed)
                {
                    TextAsset? textAsset = assetHandle.GetAssetObject<TextAsset>();
                    if (textAsset != null)
                    {
                        return CopyBytes(textAsset.bytes);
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
                return rawHandle.Status == EOperationStatus.Succeed
                    ? CopyBytes(rawHandle.GetRawFileData())
                    : null;
            }
            finally
            {
                rawHandle.Release();
            }
        }

        private string? TryResolveTableLocation(string tableName)
        {
            if (string.IsNullOrWhiteSpace(tableName))
            {
                return null;
            }

            string fileName = tableName.Trim() + ".bin";
            return _tablePrefix.Length == 0 ? fileName : _tablePrefix + "/" + fileName;
        }

        private ResourcePackage RequireValidPackage()
        {
            ResourcePackage? package = YooAssets.TryGetPackage(_packageName);
            if (package == null || !package.PackageValid)
            {
                throw new InvalidOperationException("YooAsset 资源包 '" + _packageName + "' 尚未初始化或无效。");
            }

            return package;
        }

        private static byte[] CopyBytes(byte[]? source)
        {
            if (source == null || source.Length == 0)
            {
                return Array.Empty<byte>();
            }

            var copy = new byte[source.Length];
            Buffer.BlockCopy(source, 0, copy, 0, source.Length);
            return copy;
        }

        private static string NormalizeLocation(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException("资源键不能为空。", nameof(key));
            }

            string normalized = key.Replace('\\', '/').Trim();
            if (normalized.StartsWith("/", StringComparison.Ordinal)
                || Path.IsPathRooted(normalized)
                || normalized.Contains("..", StringComparison.Ordinal))
            {
                throw new ArgumentException("资源键包含非法路径段：" + key + "。", nameof(key));
            }

            return normalized;
        }
    }
}
