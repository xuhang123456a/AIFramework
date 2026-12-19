using System;
using System.IO;
using YooAsset.Editor;

namespace AIFramework.Demo.Editor
{
    /// <summary>按相对路径寻址。扫雷有同目录同名的动画和控制器，需要保留扩展名。</summary>
    public sealed class BusinessAddress : IAddressRule
    {
        public string GetAssetAddress(AddressRuleData data)
        {
            if (!data.AssetPath.StartsWith(data.CollectPath + "/", StringComparison.Ordinal)
                || data.AssetPath.Contains("/../") || data.AssetPath.Contains("/./"))
                throw new InvalidDataException("资源越过收集目录 " + data.AssetPath);

            string relative = data.AssetPath.Substring(data.CollectPath.Length + 1);
            switch (data.CollectPath)
            {
                case "Assets/BusinessTables": return "AIFrameworkDemo/" + Path.GetFileNameWithoutExtension(relative);
                case "Assets/AIFrameworkDemo/MineSweeper": return "MineSweeper/" + relative;
                case "Assets/AIFrameworkDemo/Prefabs": return "UI/" + Path.ChangeExtension(relative, null);
                case "Assets/Business": return Path.ChangeExtension(relative, null)!;
                default: throw new InvalidDataException("未知业务资源目录 " + data.CollectPath);
            }
        }
    }
}
