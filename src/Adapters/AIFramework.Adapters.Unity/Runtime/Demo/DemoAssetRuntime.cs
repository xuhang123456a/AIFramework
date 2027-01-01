#nullable enable
using System.Collections.Generic;
using AIFramework.Adapters.Unity.Assets;

namespace AIFramework.Adapters.Unity.Demo
{
    /// <summary>AIFrameworkDemo 专用的默认资源运行上下文（将 Demo 路径约定保留在 Demo 层而非基础底座）。</summary>
    public static class DemoAssetRuntime
    {
        public const string DemoTablePrefix = "AIFrameworkDemo";

        private static readonly string[] DemoSearchRoots = { "Assets/Business", "Assets/AIFrameworkDemo" };

        private static readonly IReadOnlyDictionary<string, string> DemoPrefixAliases =
            new Dictionary<string, string>
            {
                ["UI/"] = "Assets/AIFrameworkDemo/Prefabs/"
            };

        public static UnityAssetRuntimeContext ForEditorPreview()
        {
            return UnityAssetRuntimeContext.ForEditorPreview(DemoSearchRoots, DemoPrefixAliases);
        }

        public static UnityAssetRuntimeContext ForYooAsset(string packageName)
        {
            return UnityAssetRuntimeContext.ForYooAsset(packageName, DemoTablePrefix);
        }
    }
}
