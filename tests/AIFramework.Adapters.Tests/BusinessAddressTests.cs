using System.Collections.Generic;
using System.IO;
using AIFramework.Demo.Editor;
using Xunit;
using YooAsset.Editor;

namespace AIFramework.Adapters.Tests
{
    public sealed class BusinessAddressTests
    {
        [Theory]
        [InlineData(null)]
        [InlineData("UI/Wrong")]
        public void MissingOrRenamedManifestEntry_IsRejected(string? address)
        {
            const string path = "Assets/Business/UI/Shop.prefab";
            var expected = new Dictionary<string, string> { [path] = "UI/Shop" };
            var published = new Dictionary<string, string>();
            if (address != null) published.Add(path, address);
            Assert.Throws<InvalidDataException>(() =>
                BusinessAddress.VerifyPublished(expected, published, new[] { "Assets/Business" }));
        }

        [Fact]
        public void RemovedModule_CannotLeaveAssetsInOwnedRoots()
        {
            var expected = new Dictionary<string, string>();
            var published = new Dictionary<string, string> { ["Assets/BusinessExtra/A.asset"] = "A" };
            var roots = new[] { "Assets/Business" };
            BusinessAddress.VerifyPublished(expected, published, roots);
            const string stale = "Assets/Business/Retired/A.asset";
            published.Add(stale, "Retired/A");
            var error = Assert.Throws<InvalidDataException>(() =>
                BusinessAddress.VerifyPublished(expected, published, roots));
            Assert.Contains(stale, error.Message);
        }

        [Theory]
        [InlineData("Assets/Business", "UI/Shop.prefab", "Assets/AIFrameworkDemo/Prefabs", "Shop.prefab")]
        [InlineData("Assets/Business", "UI/Shop.prefab", "Assets/Business", "ui/shop.asset")]
        [InlineData("Assets/BusinessTables", "A/Tb.bin.bytes", "Assets/BusinessTables", "B/Tb.bin.bytes")]
        public void AddressCollision_ReportsBothOwners(string rootA, string fileA, string rootB, string fileB)
        {
            string a = rootA + "/" + fileA;
            string b = rootB + "/" + fileB;
            var entries = new Dictionary<string, string> { [a] = Address(rootA, a), [b] = Address(rootB, b) };
            var error = Assert.Throws<InvalidDataException>(() => BusinessAddress.IndexByPath(entries));
            Assert.Contains(a, error.Message);
            Assert.Contains(b, error.Message);
        }

        [Fact]
        public void SameStemWithRetainedExtensions_HasIndependentAddresses()
        {
            const string root = "Assets/AIFrameworkDemo/MineSweeper";
            const string a = root + "/A.anim";
            const string b = root + "/A.controller";
            var entries = new Dictionary<string, string> { [a] = Address(root, a), [b] = Address(root, b) };
            Assert.Equal(2, BusinessAddress.IndexByPath(entries).Count);
        }

        [Theory]
        [InlineData("Business", "Audio/1001.wav", "Audio/1001")]
        [InlineData("Business", "Vfx/999.prefab", "Vfx/999")]
        [InlineData("Business", "UI/Shop/Buy.prefab", "UI/Shop/Buy")]
        [InlineData("Business", "UI/Mail/Buy.prefab", "UI/Mail/Buy")]
        [InlineData("BusinessTables", "TbArenaWave.bin.bytes", "AIFrameworkDemo/TbArenaWave.bin")]
        [InlineData("AIFrameworkDemo/Prefabs", "Shop.prefab", "UI/Shop")]
        [InlineData("AIFrameworkDemo/MineSweeper", "Deps/A.anim", "MineSweeper/Deps/A.anim")]
        [InlineData("AIFrameworkDemo/MineSweeper", "Deps/A.controller", "MineSweeper/Deps/A.controller")]
        public void CollectorAddressesMatchRuntimeKeys(string root, string asset, string expected)
        {
            Assert.Equal(expected, Address("Assets/" + root, "Assets/" + root + "/" + asset));
        }

        [Theory]
        [InlineData("Assets/Business", "Assets/BusinessTables/TbArenaWave.bin.bytes")]
        [InlineData("Assets/Business", "Assets/Business/../Editor/secret.asset")]
        [InlineData("Assets/AIFrameworkDemo/Scenes", "Assets/AIFrameworkDemo/Scenes/BootScene.unity")]
        public void RejectsUnownedPaths(string root, string asset)
        {
            Assert.Throws<InvalidDataException>(() => Address(root, asset));
        }

        private static string Address(string root, string asset)
            => new BusinessAddress().GetAssetAddress(new AddressRuleData { CollectPath = root, AssetPath = asset });
    }
}
