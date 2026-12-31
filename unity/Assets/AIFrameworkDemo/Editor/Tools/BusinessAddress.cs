using System;
using System.Collections.Generic;
using System.IO;
using YooAsset.Editor;

namespace AIFramework.Demo.Editor
{
    /// <summary>按相对路径寻址。扫雷有同目录同名的动画和控制器，需要保留扩展名。</summary>
    public sealed class BusinessAddress : IAddressRule
    {
        internal static void VerifyPublished(Dictionary<string, string> expected,
            Dictionary<string, string> published, IEnumerable<string> roots)
        {
            foreach (var entry in expected)
                if (!published.TryGetValue(entry.Key, out var actual) || actual != entry.Value)
                    throw new InvalidDataException("业务资源未按预期发布 " + entry.Key + " → " + entry.Value);

            // 仅检查本规则拥有的根目录，允许其他产品组独立发布。
            foreach (string path in published.Keys)
            {
                if (expected.ContainsKey(path)) continue;
                foreach (string root in roots)
                    if (path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("业务清单包含已移除或未声明的资源：" + path);
            }
        }

        internal static Dictionary<string, string> IndexByPath(IEnumerable<KeyValuePair<string, string>> entries)
        {
            var byPath = new Dictionary<string, string>(StringComparer.Ordinal);
            var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                if (string.IsNullOrWhiteSpace(entry.Value))
                    throw new InvalidDataException("业务资源地址为空：" + entry.Key);
                if (owners.TryGetValue(entry.Value, out var owner))
                    throw new InvalidDataException($"业务资源地址冲突 {entry.Value}：{owner} 与 {entry.Key}");
                owners.Add(entry.Value, entry.Key);
                byPath.Add(entry.Key, entry.Value);
            }
            return byPath;
        }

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
