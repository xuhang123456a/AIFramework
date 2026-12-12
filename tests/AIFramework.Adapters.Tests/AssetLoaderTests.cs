using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AIFramework.Adapters.Console;
using Xunit;

namespace AIFramework.Adapters.Tests
{
    /// <summary>
    /// <see cref="DirectoryAssetLoader"/> 契约验收：字节一致、缺失直接抛
    /// <see cref="FileNotFoundException"/>（禁止空数组兜底）、根目录缺失启动期就炸、越界键拒绝。
    /// </summary>
    [Collection("AdapterFileSystem")]
    public sealed class AssetLoaderTests : TempDirectoryTest
    {
        /// <summary>嵌套资源键，验证 <c>A/B/file.bin</c> 形态。</summary>
        private const string NestedKey = "A/B/file.bin";

        [Fact]
        public void LoadBytes_ReturnsExactFileContent()
        {
            byte[] content = { 7, 0, 255 };
            WriteAsset("hero.bin", content);
            var loader = new DirectoryAssetLoader(RootPath);

            byte[] actual = loader.LoadBytes("hero.bin");

            Assert.Equal(content, actual);
        }

        [Fact]
        public void LoadBytes_NestedKey_ReadsFromSubdirectory()
        {
            byte[] content = { 42 };
            WriteAsset(NestedKey, content);
            var loader = new DirectoryAssetLoader(RootPath);

            byte[] actual = loader.LoadBytes(NestedKey);

            Assert.Equal(content, actual);
        }

        [Fact]
        public void Exists_ExistingFile_ReturnsTrue()
        {
            WriteAsset(NestedKey, new byte[] { 1 });
            var loader = new DirectoryAssetLoader(RootPath);

            Assert.True(loader.Exists(NestedKey));
        }

        [Fact]
        public void Exists_MissingFile_ReturnsFalse()
        {
            var loader = new DirectoryAssetLoader(RootPath);

            Assert.False(loader.Exists(NestedKey));
        }

        [Fact]
        public void LoadBytes_MissingFile_ThrowsFileNotFoundException()
        {
            var loader = new DirectoryAssetLoader(RootPath);

            Assert.Throws<FileNotFoundException>(() => loader.LoadBytes(NestedKey));
        }

        [Fact]
        public void LoadBytes_DirectoryKey_ThrowsFileNotFoundException()
        {
            Directory.CreateDirectory(Path.Combine(RootPath, "A"));
            var loader = new DirectoryAssetLoader(RootPath);

            Assert.Throws<FileNotFoundException>(() => loader.LoadBytes("A"));
        }

        [Fact]
        public void Constructor_MissingRoot_ThrowsDirectoryNotFoundException()
        {
            string missing = Path.Combine(RootPath, "not-there");

            Assert.Throws<DirectoryNotFoundException>(() => new DirectoryAssetLoader(missing));
        }

        [Theory]
        [InlineData("../x.bin")]
        [InlineData("A/../../x.bin")]
        public void LoadBytes_TraversalKey_ThrowsArgumentException(string key)
        {
            WriteAsset(NestedKey, new byte[] { 1 });
            var loader = new DirectoryAssetLoader(RootPath);

            Assert.Throws<ArgumentException>(() => loader.LoadBytes(key));
        }

        [Fact]
        public void Exists_TraversalKey_ThrowsArgumentException()
        {
            var loader = new DirectoryAssetLoader(RootPath);

            Assert.Throws<ArgumentException>(() => loader.Exists("../x.bin"));
        }

        [Fact]
        public void LoadBytes_AbsoluteKey_ThrowsArgumentException()
        {
            var loader = new DirectoryAssetLoader(RootPath);

            Assert.Throws<ArgumentException>(() => loader.LoadBytes("/etc/passwd"));
        }

        [Fact]
        public async Task LoadBytesAsync_AndExistsAsync_ReturnsExpectedFileContent()
        {
            byte[] content = { 11, 22, 33, 44 };
            WriteAsset(NestedKey, content);
            var loader = new DirectoryAssetLoader(RootPath);

            Assert.True(await loader.ExistsAsync(NestedKey));
            Assert.False(await loader.ExistsAsync("missing/file.bin"));

            byte[] actual = await loader.LoadBytesAsync(NestedKey);
            Assert.Equal(content, actual);
        }

        [Fact]
        public async Task LoadBytesAsync_MissingOrTraversalOrCanceled_ThrowsExpectedExceptions()
        {
            var loader = new DirectoryAssetLoader(RootPath);

            await Assert.ThrowsAsync<FileNotFoundException>(() => loader.LoadBytesAsync(NestedKey));
            await Assert.ThrowsAsync<ArgumentException>(() => loader.LoadBytesAsync("../x.bin"));

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loader.LoadBytesAsync(NestedKey, cts.Token));
        }

        [Fact]
        public async Task BinaryTableLoader_LoadAsync_ReadsExistingReturnsNullWhenMissingAndRespectsCancellation()
        {
            byte[] tableBytes = { 1, 0, 0, 0, 99 };
            WriteAsset("TbDemo.bin", tableBytes);
            var loader = new DirectoryBinaryTableLoader(RootPath);

            Assert.Equal(tableBytes, await loader.LoadAsync("TbDemo"));
            Assert.Null(await loader.LoadAsync("TbMissing"));

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loader.LoadAsync("TbDemo", cts.Token));
        }

        /// <summary>把资源字节按相对键写进临时根目录（自动建中间目录）。</summary>
        private void WriteAsset(string relativeKey, byte[] content)
        {
            string fullPath = Path.Combine(RootPath, relativeKey.Replace('/', Path.DirectorySeparatorChar));
            string? directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllBytes(fullPath, content);
        }
    }
}
