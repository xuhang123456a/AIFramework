using System.IO;
using AIFramework.Demo.Editor;
using Xunit;
using YooAsset.Editor;

namespace AIFramework.Adapters.Tests
{
    public sealed class BusinessAddressTests
    {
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
