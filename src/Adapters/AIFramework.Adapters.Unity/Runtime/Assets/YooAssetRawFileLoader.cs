#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AIFramework.Contracts.Ports;
using YooAsset;

namespace AIFramework.Adapters.Unity.Assets
{
    /// <summary>
    /// 基于 YooAsset 原生文件管线（RawFile）的字节资源与配置表加载器。
    /// 若包未就绪或指定键未打包进 YooAsset 清单，可配合 <see cref="FallbackBinaryTableLoader"/> /
    /// <see cref="FallbackAssetLoader"/> 自动回退到底层 <c>StreamingAssets</c> 通道。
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
            return package != null && package.PackageValid && package.CheckLocationValid(NormalizeLocation(key));
        }

        /// <inheritdoc />
        public byte[] LoadBytes(string key)
        {
            string location = NormalizeLocation(key);
            ResourcePackage package = RequireValidPackage();
            if (!package.CheckLocationValid(location))
            {
                throw new FileNotFoundException("YooAsset 原生文件不存在：" + location, location);
            }

            RawFileHandle handle = package.LoadRawFileSync(location);
            try
            {
                if (handle.Status != EOperationStatus.Succeed)
                {
                    throw new FileNotFoundException(
                        "YooAsset 原生文件读取失败 '" + location + "'：" + handle.LastError,
                        location);
                }

                return CopyBytes(handle.GetRawFileData());
            }
            finally
            {
                handle.Release();
            }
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
            string location = NormalizeLocation(key);
            ResourcePackage package = RequireValidPackage();
            if (!package.CheckLocationValid(location))
            {
                throw new FileNotFoundException("YooAsset 原生文件不存在：" + location, location);
            }

            RawFileHandle handle = package.LoadRawFileAsync(location);
            try
            {
                await handle.Task;
                cancellationToken.ThrowIfCancellationRequested();

                if (handle.Status != EOperationStatus.Succeed)
                {
                    throw new FileNotFoundException(
                        "YooAsset 原生文件异步读取失败 '" + location + "'：" + handle.LastError,
                        location);
                }

                return CopyBytes(handle.GetRawFileData());
            }
            finally
            {
                handle.Release();
            }
        }

        /// <inheritdoc />
        public byte[]? Load(string tableName)
        {
            string? location = TryResolveTableLocation(tableName);
            if (location == null)
            {
                return null;
            }

            ResourcePackage? package = YooAssets.TryGetPackage(_packageName);
            if (package == null || !package.PackageValid || !package.CheckLocationValid(location))
            {
                return null;
            }

            RawFileHandle handle = package.LoadRawFileSync(location);
            try
            {
                return handle.Status == EOperationStatus.Succeed
                    ? CopyBytes(handle.GetRawFileData())
                    : null;
            }
            finally
            {
                handle.Release();
            }
        }

        /// <inheritdoc />
        public async Task<byte[]?> LoadAsync(string tableName, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? location = TryResolveTableLocation(tableName);
            if (location == null)
            {
                return null;
            }

            ResourcePackage? package = YooAssets.TryGetPackage(_packageName);
            if (package == null || !package.PackageValid || !package.CheckLocationValid(location))
            {
                return null;
            }

            RawFileHandle handle = package.LoadRawFileAsync(location);
            try
            {
                await handle.Task;
                cancellationToken.ThrowIfCancellationRequested();
                return handle.Status == EOperationStatus.Succeed
                    ? CopyBytes(handle.GetRawFileData())
                    : null;
            }
            finally
            {
                handle.Release();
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

    /// <summary>组合加载器：优先从主加载器（YooAsset 热更包）读取，缺失时回退到随包备用加载器。</summary>
    public sealed class FallbackBinaryTableLoader : IBinaryTableLoader, IAsyncBinaryTableLoader
    {
        private readonly IBinaryTableLoader _primary;
        private readonly IBinaryTableLoader _fallback;

        public FallbackBinaryTableLoader(IBinaryTableLoader primary, IBinaryTableLoader fallback)
        {
            _primary = primary ?? throw new ArgumentNullException(nameof(primary));
            _fallback = fallback ?? throw new ArgumentNullException(nameof(fallback));
        }

        public byte[]? Load(string tableName)
        {
            return _primary.Load(tableName) ?? _fallback.Load(tableName);
        }

        public async Task<byte[]?> LoadAsync(string tableName, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            byte[]? data = _primary is IAsyncBinaryTableLoader asyncPrimary
                ? await asyncPrimary.LoadAsync(tableName, cancellationToken).ConfigureAwait(false)
                : _primary.Load(tableName);

            if (data != null)
            {
                return data;
            }

            return _fallback is IAsyncBinaryTableLoader asyncFallback
                ? await asyncFallback.LoadAsync(tableName, cancellationToken).ConfigureAwait(false)
                : _fallback.Load(tableName);
        }
    }

    /// <summary>组合异步字节资源加载器：优先走 YooAsset 原生文件，缺失回退本地 <c>StreamingAssets</c>。</summary>
    public sealed class FallbackAsyncAssetLoader : IAsyncAssetLoader
    {
        private readonly IAsyncAssetLoader _primary;
        private readonly IAsyncAssetLoader _fallback;

        public FallbackAsyncAssetLoader(IAsyncAssetLoader primary, IAsyncAssetLoader fallback)
        {
            _primary = primary ?? throw new ArgumentNullException(nameof(primary));
            _fallback = fallback ?? throw new ArgumentNullException(nameof(fallback));
        }

        public async Task<byte[]> LoadBytesAsync(string key, CancellationToken cancellationToken = default)
        {
            if (await _primary.ExistsAsync(key, cancellationToken).ConfigureAwait(false))
            {
                return await _primary.LoadBytesAsync(key, cancellationToken).ConfigureAwait(false);
            }

            return await _fallback.LoadBytesAsync(key, cancellationToken).ConfigureAwait(false);
        }

        public async Task<bool> ExistsAsync(string key, CancellationToken cancellationToken = default)
        {
            return await _primary.ExistsAsync(key, cancellationToken).ConfigureAwait(false)
                || await _fallback.ExistsAsync(key, cancellationToken).ConfigureAwait(false);
        }
    }
}
