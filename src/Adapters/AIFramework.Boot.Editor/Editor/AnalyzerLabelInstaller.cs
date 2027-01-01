#nullable enable
using System;
using UnityEditor;
using UnityEngine;

namespace AIFramework.Boot.Editor
{
    /// <summary>
    /// 自动给 <c>Assets/Plugins/Analyzers/</c> 下的分析器 DLL 打 <c>RoslynAnalyzer</c> 标签。
    /// 放在可复用编辑器包 <c>AIFramework.Boot.Editor</c> 中，外部产品通过 UPM 引入后即自动生效，
    /// 避免在 Unity 中漏打标签导致 AIF001~AIF004 静默失效。
    /// </summary>
    public static class AnalyzerLabelInstaller
    {
        private const string AnalyzerFolder = "Assets/Plugins/Analyzers";
        private const string RoslynLabel = "RoslynAnalyzer";

        [InitializeOnLoadMethod]
        public static void EnsureLabels()
        {
            if (!AssetDatabase.IsValidFolder(AnalyzerFolder))
            {
                return;
            }

            string[] guids = AssetDatabase.FindAssets(string.Empty, new[] { AnalyzerFolder });
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                if (!path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                UnityEngine.Object? asset = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path);
                if (asset == null)
                {
                    continue;
                }

                string[] labels = AssetDatabase.GetLabels(asset);
                if (Array.IndexOf(labels, RoslynLabel) >= 0)
                {
                    continue;
                }

                var next = new string[labels.Length + 1];
                Array.Copy(labels, next, labels.Length);
                next[labels.Length] = RoslynLabel;
                AssetDatabase.SetLabels(asset, next);
                Debug.Log("[AIFramework] 已为 " + path + " 打上 RoslynAnalyzer 标签。");
            }
        }
    }
}
