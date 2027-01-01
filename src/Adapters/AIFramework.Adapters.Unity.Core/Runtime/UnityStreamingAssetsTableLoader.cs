#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using AIFramework.Contracts.Ports;

namespace AIFramework.Adapters.Unity
{
    /// <summary>
    /// StreamingAssets 子表加载器：把表名映射成 <c>&lt;relativeDirectory&gt;/&lt;tableName&gt;.bin</c> 再交给资源端口。
    /// <para>
    /// <b>缺表返回 <c>null</c> 而不是抛异常</b>：这是 <see cref="IBinaryTableLoader"/> 的契约——
    /// 缺表由切片显式判定失败，适配层既不能替它决定"用空表继续"，也不能自己造一张假表。
    /// </para>
    /// </summary>
    public sealed class UnityStreamingAssetsTableLoader : IBinaryTableLoader, IAsyncBinaryTableLoader
    {
        private const string TableFileExtension = ".bin";

        private readonly IAssetLoader _assets;
        private readonly IAsyncAssetLoader? _asyncAssets;
        private readonly string _relativeDirectory;

        public UnityStreamingAssetsTableLoader(IAssetLoader assets, string relativeDirectory)
            : this(assets, assets as IAsyncAssetLoader, relativeDirectory)
        {
        }

        public UnityStreamingAssetsTableLoader(
            IAssetLoader assets,
            IAsyncAssetLoader? asyncAssets,
            string relativeDirectory)
        {
            if (assets == null)
            {
                throw new ArgumentNullException(nameof(assets));
            }

            _assets = assets;
            _asyncAssets = asyncAssets ?? (assets as IAsyncAssetLoader);
            _relativeDirectory = relativeDirectory ?? string.Empty;
        }

        /// <inheritdoc />
        public byte[]? Load(string tableName)
        {
            if (tableName == null)
            {
                throw new ArgumentNullException(nameof(tableName));
            }

            string fileName = tableName + TableFileExtension;
            string key = _relativeDirectory.Length == 0
                ? fileName
                : _relativeDirectory + "/" + fileName;

            if (!_assets.Exists(key))
            {
                return null;
            }

            return _assets.LoadBytes(key);
        }

        /// <inheritdoc />
        public async Task<byte[]?> LoadAsync(string tableName, CancellationToken cancellationToken = default)
        {
            if (tableName == null)
            {
                throw new ArgumentNullException(nameof(tableName));
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (_asyncAssets == null)
            {
                return Load(tableName);
            }

            string fileName = tableName + TableFileExtension;
            string key = _relativeDirectory.Length == 0
                ? fileName
                : _relativeDirectory + "/" + fileName;

            if (!await _asyncAssets.ExistsAsync(key, cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            return await _asyncAssets.LoadBytesAsync(key, cancellationToken).ConfigureAwait(false);
        }
    }
}
