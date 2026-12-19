#nullable enable
using System;
using System.IO;
using AIFramework.Boot.AOT;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace AIFramework.Demo.Editor
{
    /// <summary>
    /// 一键出包：Windows 独立包只包含 BootScene，业务场景由 YooAsset 加载。
    /// <para>
    /// <b>为什么放在编辑器脚本里</b>：<c>BuildPipeline.BuildPlayer</c> 只能在编辑器进程内调用；
    /// batchmode 下用 <c>-executeMethod</c> 指向本方法即可在 CI / 命令行出包。
    /// 出包目标是"能启动的冒烟包"，不做渠道/资源分包（那些属于发行流水线）。
    /// </para>
    /// </summary>
    public static class BuildPlayer
    {
        private const string OutputDirectory = "Build/Windows";

        /// <summary>batchmode 入口：构建 Windows 独立包。</summary>
        [MenuItem("AIFramework/构建 Windows 冒烟包", priority = 30)]
        public static void BuildWindows()
        {
            BuildWindows(string.Equals(Environment.GetEnvironmentVariable("AIFW_IL2CPP"), "1", StringComparison.Ordinal));
        }

        [MenuItem("AIFramework/HybridCLR/构建 Windows IL2CPP 包", priority = 54)]
        public static void BuildWindowsIl2Cpp()
        {
            BuildWindows(useIl2cpp: true);
        }

        private static void BuildWindows(bool useIl2cpp)
        {
            string[] scenes = CollectEnabledScenes();
            if (scenes.Length == 0)
            {
                throw new InvalidOperationException("Build Settings 未启用 BootScene，无法出包。");
            }

            string projectRoot = Directory.GetParent(Application.dataPath)!.FullName;

            if (useIl2cpp)
            {
                HybridClrBootstrap.ConfigureHotUpdateAssembly();
            }

            bool previousHybrid = HybridClrBootstrap.SetBuildEnabled(useIl2cpp);
            bool previousDevelopment = EditorUserBuildSettings.development;
            ScriptingImplementation previousBackend = PlayerSettings.GetScriptingBackend(NamedBuildTarget.Standalone);
#if UNITY_EDITOR_WIN
            bool previousCreateSolution = UnityEditor.WindowsStandalone.UserBuildSettings.createSolution;
#endif
            try
            {
                EditorUserBuildSettings.development = false;
                PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone,
                    useIl2cpp ? ScriptingImplementation.IL2CPP : ScriptingImplementation.Mono2x);
#if UNITY_EDITOR_WIN
                UnityEditor.WindowsStandalone.UserBuildSettings.createSolution = false;
#endif
                BuildWindowsPlayer(projectRoot, scenes, useIl2cpp);
            }
            finally
            {
#if UNITY_EDITOR_WIN
                UnityEditor.WindowsStandalone.UserBuildSettings.createSolution = previousCreateSolution;
#endif
                EditorUserBuildSettings.development = previousDevelopment;
                PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, previousBackend);
                HybridClrBootstrap.SetBuildEnabled(previousHybrid);
            }
        }

        private static void BuildWindowsPlayer(string projectRoot, string[] scenes, bool useIl2cpp)
        {
            Debug.Log("[Build] scriptingBackend=" + (useIl2cpp ? "IL2CPP" : "Mono"));

            if (useIl2cpp)
            {
                // 正确顺序：先由 HybridCLR 生成 AOT 裁剪元数据并编译 6 个热更 DLL，
                // 再同步到 Assets/HotUpdateBytes，最后由 YooAsset 把热更场景与热更字节一并打进 DefaultPackage。
                HybridClrBootstrap.GenerateWindowsPlayerFiles();
                HybridClrBootstrap.SyncHotUpdateBytesToAssets(includeAotMetadata: true);
            }

            // 资源包必须在 BuildPipeline.BuildPlayer 之前构建并拷入 StreamingAssets：
            // Player 的 OfflinePlayMode 只认 StreamingAssets/yoo/<Package>/。
            if (!YooAssetBuildPipeline.BuildAllPackages(YooAssetBuildPipeline.ResolvePackageVersion()))
            {
                throw new InvalidOperationException("YooAsset 资源包构建失败，已中止出包（避免产出资源 404 的包）。");
            }

            string outputDir = useIl2cpp ? OutputDirectory + "-IL2CPP" : OutputDirectory;
            string outputPath = Path.Combine(projectRoot, outputDir, "AIFramework.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

            var options = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = outputPath,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.None,
            };

            Debug.Log("[Build] 开始出包 → " + outputPath + "（场景数 " + scenes.Length + "）");

            BuildReport report = BuildPipeline.BuildPlayer(options);
            BuildSummary summary = report.summary;

            if (summary.result == BuildResult.Succeeded)
            {
                string streamingAssets = Path.Combine(Path.GetDirectoryName(outputPath)!, "AIFramework_Data", "StreamingAssets");
                // 只清理成品内 Unity 自动复制的导表源，离线版本已经在 YooAsset 内置包里。
                string rawTables = Path.Combine(streamingAssets, "AIFrameworkDemo");
                if (Directory.Exists(rawTables))
                    foreach (string file in Directory.GetFiles(rawTables, "*.bin"))
                        File.Delete(file);
                if (useIl2cpp)
                {
                    HybridClrBootstrap.WriteWindowsBundle(Path.Combine(streamingAssets, HotUpdatePackage.DirectoryName));
                }

                Debug.Log("[Build] 出包成功：" + summary.totalSize + " 字节，耗时 " + summary.totalTime
                    + "，场景数 " + scenes.Length);
                return;
            }

            Debug.LogError("[Build] 出包失败：" + summary.result + "，错误数 " + summary.totalErrors);
            throw new InvalidOperationException("BuildPlayer 失败：" + summary.result);
        }

        private static string[] CollectEnabledScenes()
        {
            EditorBuildSettingsScene[] scenes = EditorBuildSettings.scenes;
            var enabled = new System.Collections.Generic.List<string>(scenes.Length);
            for (int i = 0; i < scenes.Length; i++)
            {
                if (!scenes[i].enabled || !File.Exists(scenes[i].path))
                {
                    continue;
                }

                if (!string.Equals(Path.GetFileName(scenes[i].path), "BootScene.unity", StringComparison.Ordinal))
                {
                    continue;
                }

                enabled.Add(scenes[i].path);
            }

            return enabled.ToArray();
        }
    }
}
