#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using AIFramework.Boot.AOT;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace AIFramework.Demo.Editor
{
    /// <summary>
    /// 显式多平台一键出包：Windows64（Mono 冒烟 / IL2CPP 母包）与 Android ARM64 IL2CPP 母包。
    /// 独立包只包含 BootScene，业务场景与热更字节由 YooAsset 加载。
    /// <para>
    /// <b>为什么放在编辑器脚本里</b>：<c>BuildPipeline.BuildPlayer</c> 只能在编辑器进程内调用；
    /// batchmode 下用 <c>-executeMethod</c> 指向本方法即可在 CI / 命令行出包。
    /// 出包目标是"能启动的冒烟/母包"，不做渠道/资源分包（那些属于发行流水线）。
    /// </para>
    /// <para>
    /// <b>StreamingAssets 预处理顺序（Windows 与 Android 统一）</b>：所有临时文件都在
    /// <c>BuildPipeline.BuildPlayer</c> 之前落位，并在 <c>finally</c> 中无条件还原/清理：
    /// 裸 <c>.bin</c> 表临时移出工程（成品里只从 YooAsset 内置包读表）；IL2CPP 母包的
    /// <c>Assets/StreamingAssets/HotUpdate</c> 只在出包瞬间存在，避免污染源工程。
    /// </para>
    /// </summary>
    public static class BuildPlayer
    {
        private const string WindowsMonoOutputDirectory = "Build/Windows";
        private const string WindowsIl2CppOutputDirectory = "Build/Windows-IL2CPP";
        private const string AndroidIl2CppOutputDirectory = "Build/Android-IL2CPP";

        private const string WindowsExecutableName = "AIFramework.exe";
        private const string AndroidPackageName = "AIFramework.apk";

        private const string RawTableFolder = "Assets/StreamingAssets/AIFrameworkDemo";
        private const string StreamingAssetsFolder = "Assets/StreamingAssets";
        private const string HotUpdateDirectoryName = "HotUpdate";
        private const string MotherMetaFileName = "mother-meta.json";

        /// <summary>batchmode 入口：构建 Windows64 Mono 冒烟包（显式 <see cref="BuildTarget.StandaloneWindows64"/>）。</summary>
        [MenuItem("AIFramework/构建 Windows 冒烟包", priority = 30)]
        public static void BuildWindows()
        {
            BuildPlayerPackage(BuildTarget.StandaloneWindows64, useIl2cpp: false);
        }

        /// <summary>Windows64 IL2CPP + HybridCLR + YooAsset 母包。</summary>
        [MenuItem("AIFramework/HybridCLR/构建 Windows IL2CPP 包", priority = 54)]
        public static void BuildWindowsIl2Cpp()
        {
            BuildPlayerPackage(BuildTarget.StandaloneWindows64, useIl2cpp: true);
        }

        /// <summary>Android ARM64 IL2CPP + HybridCLR + YooAsset APK 母包。</summary>
        [MenuItem("AIFramework/HybridCLR/构建 Android IL2CPP 包", priority = 55)]
        public static void BuildAndroidIl2Cpp()
        {
            BuildPlayerPackage(BuildTarget.Android, useIl2cpp: true);
        }

        private static void BuildPlayerPackage(BuildTarget target, bool useIl2cpp)
        {
            string[] scenes = CollectEnabledScenes();
            if (scenes.Length == 0)
            {
                throw new InvalidOperationException("Build Settings 未启用 BootScene，无法出包。");
            }

            if (useIl2cpp && target == BuildTarget.Android
                && EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
            {
                throw new InvalidOperationException(
                    "Android IL2CPP 出包要求当前活动构建目标为 Android（当前为 "
                    + EditorUserBuildSettings.activeBuildTarget + "）。batchmode 请传 -buildTarget Android。");
            }

            string projectRoot = Directory.GetParent(Application.dataPath)!.FullName;
            NamedBuildTarget namedTarget = HybridClrBootstrap.ToNamedBuildTarget(target);

            if (useIl2cpp)
            {
                HybridClrBootstrap.ConfigureHotUpdateAssembly();
            }

            bool previousHybrid = HybridClrBootstrap.SetBuildEnabled(useIl2cpp);
            bool previousDevelopment = EditorUserBuildSettings.development;
            ScriptingImplementation previousBackend = PlayerSettings.GetScriptingBackend(namedTarget);
            bool previousBuildAppBundle = EditorUserBuildSettings.buildAppBundle;
            AndroidArchitecture previousAndroidArchitectures = PlayerSettings.Android.targetArchitectures;
            InsecureHttpOption previousInsecureHttp = PlayerSettings.insecureHttpOption;
            bool allowCleartext = string.Equals(
                Environment.GetEnvironmentVariable("AIFW_ALLOW_CLEARTEXT_HTTP"),
                "1",
                StringComparison.Ordinal);
#if UNITY_EDITOR_WIN
            bool previousCreateSolution = UnityEditor.WindowsStandalone.UserBuildSettings.createSolution;
#endif
            try
            {
                EditorUserBuildSettings.development = false;
                PlayerSettings.SetScriptingBackend(namedTarget,
                    useIl2cpp ? ScriptingImplementation.IL2CPP : ScriptingImplementation.Mono2x);
                if (target == BuildTarget.Android)
                {
                    // Android 母包固定 ARM64 + APK（非 AAB），与 HotUpdateTarget.AndroidArm64 对齐。
                    PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
                    EditorUserBuildSettings.buildAppBundle = false;
                    if (allowCleartext)
                    {
                        PlayerSettings.insecureHttpOption = InsecureHttpOption.AlwaysAllowed;
                        Debug.Log("[Build] Android 本地回环尖峰已临时启用 InsecureHttpOption.AlwaysAllowed（出包后恢复）。");
                    }
                }
#if UNITY_EDITOR_WIN
                if (target == BuildTarget.StandaloneWindows64)
                {
                    UnityEditor.WindowsStandalone.UserBuildSettings.createSolution = false;
                }
#endif
                BuildPlayerPackageCore(projectRoot, target, namedTarget, scenes, useIl2cpp);
            }
            finally
            {
#if UNITY_EDITOR_WIN
                if (target == BuildTarget.StandaloneWindows64)
                {
                    UnityEditor.WindowsStandalone.UserBuildSettings.createSolution = previousCreateSolution;
                }
#endif
                if (target == BuildTarget.Android)
                {
                    PlayerSettings.insecureHttpOption = previousInsecureHttp;
                    EditorUserBuildSettings.buildAppBundle = previousBuildAppBundle;
                    PlayerSettings.Android.targetArchitectures = previousAndroidArchitectures;
                }

                EditorUserBuildSettings.development = previousDevelopment;
                PlayerSettings.SetScriptingBackend(namedTarget, previousBackend);
                HybridClrBootstrap.SetBuildEnabled(previousHybrid);
            }
        }

        private static void BuildPlayerPackageCore(
            string projectRoot,
            BuildTarget target,
            NamedBuildTarget namedTarget,
            string[] scenes,
            bool useIl2cpp)
        {
            Debug.Log("[Build] 开始出包 target=" + target + " scriptingBackend=" + (useIl2cpp ? "IL2CPP" : "Mono")
                + " namedTarget=" + namedTarget);

            string version = YooAssetBuildPipeline.ResolvePackageVersion();
            string outputPath = ResolveOutputPath(projectRoot, target, useIl2cpp);
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

            var movedRawTables = new List<(string Original, string Backup)>();
            string? rawTableStagingDirectory = null;
            string streamingHotUpdateDirectory = Path.Combine(projectRoot, StreamingAssetsFolder, HotUpdateDirectoryName);
            HotUpdateBundleManifest? manifest = null;

            try
            {
                // 1. IL2CPP 母包：生成 AOT/热更 → 同步字节到 Assets/HotUpdateBytes → 保存母包档案。
                if (useIl2cpp)
                {
                    HybridClrBootstrap.GeneratePlayerFiles(target);
                    manifest = HybridClrBootstrap.SyncMotherHotUpdateBytesToAssets(target, version);
                    HybridClrBootstrap.SaveMotherProfile(target, manifest);
                }

                // 2. 资源包（含 Tables 与 HotUpdate 组）必须在移出裸表和调用 BuildPlayer 之前构建并拷入 StreamingAssets/yoo。
                if (!YooAssetBuildPipeline.BuildAllPackages(target, version, copyToStreamingAssets: true))
                {
                    throw new InvalidOperationException(
                        "YooAsset 资源包构建失败 target=" + target + "，已中止出包（避免产出资源 404 的包）。");
                }

                // 3. 紧邻 BuildPlayer 前把裸 .bin 表临时移出工程：Windows 成品与 Android APK 都不再包含原始表文件（已打进 YooAsset 内置包）。
                rawTableStagingDirectory = MoveRawTablesOut(projectRoot, movedRawTables);

                // 4. 仅 IL2CPP 母包暂存 StreamingAssets/HotUpdate；若原本已有该目录则完整移至独立临时备份并在内层 finally 精确还原。
                string? hotUpdateBackupRoot = null;
                bool stagedHotUpdate = false;
                try
                {
                    if (useIl2cpp)
                    {
                        if (Directory.Exists(streamingHotUpdateDirectory) || File.Exists(streamingHotUpdateDirectory + ".meta"))
                        {
                            hotUpdateBackupRoot = Path.Combine(
                                Path.GetTempPath(),
                                "aifw-hotupdate-backup-" + Guid.NewGuid().ToString("N"));
                            Directory.CreateDirectory(hotUpdateBackupRoot);
                            if (Directory.Exists(streamingHotUpdateDirectory))
                            {
                                Directory.Move(streamingHotUpdateDirectory, Path.Combine(hotUpdateBackupRoot, HotUpdateDirectoryName));
                            }

                            string existingMeta = streamingHotUpdateDirectory + ".meta";
                            if (File.Exists(existingMeta))
                            {
                                File.Move(existingMeta, Path.Combine(hotUpdateBackupRoot, HotUpdateDirectoryName + ".meta"));
                            }
                        }

                        string hotUpdateBytesDir = Path.Combine(projectRoot, "Assets", "HotUpdateBytes");
                        CopyDirectory(hotUpdateBytesDir, streamingHotUpdateDirectory);
                        stagedHotUpdate = true;
                    }

                    var options = new BuildPlayerOptions
                    {
                        scenes = scenes,
                        locationPathName = outputPath,
                        target = target,
                        options = BuildOptions.None,
                    };

                    Debug.Log("[Build] 调用 BuildPlayer → " + outputPath + "（场景数 " + scenes.Length + "）");
                    BuildReport report = BuildPipeline.BuildPlayer(options);
                    BuildSummary summary = report.summary;
                    if (summary.result != BuildResult.Succeeded)
                    {
                        Debug.LogError("[Build] 出包失败：" + summary.result + "，错误数 " + summary.totalErrors);
                        throw new InvalidOperationException("BuildPlayer 失败：" + summary.result);
                    }

                    if (useIl2cpp && manifest != null)
                    {
                        WriteMotherMeta(outputPath, manifest, summary);
                    }

                    Debug.Log("[Build] 出包成功：" + summary.totalSize + " 字节，耗时 " + summary.totalTime
                        + "，场景数 " + scenes.Length);
                }
                finally
                {
                    if (stagedHotUpdate)
                    {
                        if (Directory.Exists(streamingHotUpdateDirectory))
                        {
                            Directory.Delete(streamingHotUpdateDirectory, recursive: true);
                        }

                        DeleteIfExists(streamingHotUpdateDirectory + ".meta");
                    }

                    if (hotUpdateBackupRoot != null && Directory.Exists(hotUpdateBackupRoot))
                    {
                        string backedDir = Path.Combine(hotUpdateBackupRoot, HotUpdateDirectoryName);
                        if (Directory.Exists(backedDir))
                        {
                            Directory.Move(backedDir, streamingHotUpdateDirectory);
                        }

                        string backedMeta = Path.Combine(hotUpdateBackupRoot, HotUpdateDirectoryName + ".meta");
                        if (File.Exists(backedMeta))
                        {
                            File.Move(backedMeta, streamingHotUpdateDirectory + ".meta");
                        }

                        Directory.Delete(hotUpdateBackupRoot, recursive: true);
                    }
                }
            }
            finally
            {
                // 外层独立 finally 保证即使热更暂存清理异常，也必定还原裸 .bin 表。
                RestoreRawTables(movedRawTables, rawTableStagingDirectory);
                AssetDatabase.Refresh();
            }
        }

        private static string ResolveOutputPath(string projectRoot, BuildTarget target, bool useIl2cpp)
        {
            if (target == BuildTarget.StandaloneWindows64)
            {
                return Path.Combine(projectRoot,
                    useIl2cpp ? WindowsIl2CppOutputDirectory : WindowsMonoOutputDirectory,
                    WindowsExecutableName);
            }

            if (target == BuildTarget.Android)
            {
                return Path.Combine(projectRoot, AndroidIl2CppOutputDirectory, AndroidPackageName);
            }

            throw new NotSupportedException("不支持的出包目标：" + target);
        }

        /// <summary>把 <c>Assets/StreamingAssets/AIFrameworkDemo/*.bin</c> 及其 <c>.meta</c> 移到工程外的临时目录，返回临时目录。</summary>
        private static string? MoveRawTablesOut(string projectRoot, List<(string Original, string Backup)> moved)
        {
            string rawTableDirectory = Path.Combine(projectRoot, RawTableFolder);
            if (!Directory.Exists(rawTableDirectory))
            {
                return null;
            }

            string[] binFiles = Directory.GetFiles(rawTableDirectory, "*.bin", SearchOption.TopDirectoryOnly);
            if (binFiles.Length == 0)
            {
                return null;
            }

            string staging = Path.Combine(Path.GetTempPath(), "aifw-build-tables-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            foreach (string binFile in binFiles)
            {
                string backupBin = Path.Combine(staging, Path.GetFileName(binFile));
                File.Move(binFile, backupBin);
                moved.Add((binFile, backupBin));

                string metaFile = binFile + ".meta";
                if (File.Exists(metaFile))
                {
                    string backupMeta = Path.Combine(staging, Path.GetFileName(metaFile));
                    File.Move(metaFile, backupMeta);
                    moved.Add((metaFile, backupMeta));
                }
            }

            Debug.Log("[Build] 已将 " + binFiles.Length + " 个裸 .bin 配置表临时移出 StreamingAssets，出包后还原。");
            return staging;
        }

        private static void RestoreRawTables(List<(string Original, string Backup)> moved, string? staging)
        {
            for (int i = 0; i < moved.Count; i++)
            {
                (string original, string backup) = moved[i];
                if (File.Exists(backup))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(original)!);
                    if (File.Exists(original))
                    {
                        File.Delete(original);
                    }

                    File.Move(backup, original);
                }
            }

            moved.Clear();
            if (staging != null && Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }
        }

        private static void CopyDirectory(string sourceDir, string destinationDir)
        {
            if (!Directory.Exists(sourceDir))
            {
                throw new DirectoryNotFoundException("找不到热更字节目录：" + sourceDir);
            }

            Directory.CreateDirectory(destinationDir);
            foreach (string directory in Directory.GetDirectories(sourceDir, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.Combine(destinationDir, Path.GetRelativePath(sourceDir, directory)));
            }

            foreach (string file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                string destination = Path.Combine(destinationDir, Path.GetRelativePath(sourceDir, file));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination, overwrite: true);
            }
        }

        private static void DeleteIfExists(string path)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        private static void WriteMotherMeta(string outputPath, HotUpdateBundleManifest manifest, BuildSummary summary)
        {
            string artifactSha256 = ComputeFileSha256(outputPath);
            var meta = new MotherMeta
            {
                target = manifest.Target,
                motherId = manifest.MotherId,
                aotDigest = manifest.AotDigest,
                version = manifest.Version,
                artifactPath = outputPath.Replace('\\', '/'),
                artifactSha256 = artifactSha256,
                totalSize = (long)summary.totalSize
            };
            string metaPath = Path.Combine(Path.GetDirectoryName(outputPath)!, MotherMetaFileName);
            File.WriteAllText(metaPath, JsonUtility.ToJson(meta, true));
            Debug.Log("[Build] 出包成功 target=" + manifest.Target
                + " motherId=" + manifest.MotherId
                + " aotDigest=" + manifest.AotDigest
                + " version=" + manifest.Version
                + " artifactSha256=" + artifactSha256
                + " meta=" + metaPath);
        }

        private static string ComputeFileSha256(string path)
        {
            using (SHA256 sha256 = SHA256.Create())
            using (FileStream stream = File.OpenRead(path))
            {
                byte[] hash = sha256.ComputeHash(stream);
                var builder = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                {
                    builder.Append(hash[i].ToString("x2"));
                }

                return builder.ToString();
            }
        }

        private static string[] CollectEnabledScenes()
        {
            EditorBuildSettingsScene[] scenes = EditorBuildSettings.scenes;
            var enabled = new List<string>(scenes.Length);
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

        /// <summary>母包成品元数据（写在输出目录的 mother-meta.json）。</summary>
        [Serializable]
        public sealed class MotherMeta
        {
            public string target = string.Empty;
            public string motherId = string.Empty;
            public string aotDigest = string.Empty;
            public string version = string.Empty;
            public string artifactPath = string.Empty;
            public string artifactSha256 = string.Empty;
            public long totalSize;
        }
    }
}
