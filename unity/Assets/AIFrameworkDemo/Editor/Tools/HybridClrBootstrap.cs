#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using AIFramework.Boot.AOT;
using AIFramework.Boot.Editor;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace AIFramework.Demo.Editor
{
    /// <summary>
    /// HybridCLR 的一键安装/自检入口，以及显式多平台（Windows64 / AndroidArm64）的母包与补丁导出入口。
    /// <para>
    /// <b>为什么用反射而不是直接引用 HybridCLR.Editor</b>：本工程在"没装 HybridCLR"的状态下也必须能编译
    /// （纯逻辑闸门与形状校验都跑在这台机器上）。如果直接 <c>using HybridCLR.Installer;</c>，
    /// 一旦包没解析整个工程就编不过，等于用热更框架把主工程当人质。这里只按类型名字符串探测，
    /// 包不在时给出明确提示而不是编译错误。
    /// </para>
    /// <para>
    /// v9 起 HybridCLR 采用**工程内** il2cpp（<c>Library/HybridCLR/LocalIl2CppData-&lt;Platform&gt;</c>），
    /// 不再改写 Unity 安装目录，因此装/卸都是可逆的工程级操作。
    /// </para>
    /// <para>
    /// 所有平台差异都经 <see cref="ToHotUpdateTarget"/> / <see cref="ToNamedBuildTarget"/> 显式映射；
    /// 脚本内不再写死 Windows64 或 <c>NamedBuildTarget.Standalone</c>，也不在补丁编译路径里读取
    /// 编辑器当前活动平台（<c>EditorUserBuildSettings.activeBuildTarget</c>）。
    /// </para>
    /// </summary>
    public static class HybridClrBootstrap
    {
        private const string PackageName = "com.code-philosophy.hybridclr";
        private const string PackageVersion = "v9.1.0";
        private const string InstallerTypeName = "HybridCLR.Installer.InstallerController";

        private const string BuildDirectoryName = "Build";
        private const string MotherProfilePrefix = "MotherProfile-";
        private const string HotUpdatePatchPrefix = "HotUpdatePatch-";
        private const string HotUpdateBytesDirectoryName = "HotUpdateBytes";
        private const string MotherIdEnvName = "AIFW_MOTHER_ID";
        private const string AotDigestEnvName = "AIFW_AOT_DIGEST";

        [MenuItem("AIFramework/HybridCLR/安装并自检", priority = 50)]
        public static void InstallAndVerifyFromMenu()
        {
            int exitCode = InstallAndVerify();
            if (exitCode == 0)
            {
                EditorUtility.DisplayDialog("HybridCLR", "安装与自检通过，详见 Console。", "好");
            }
            else
            {
                EditorUtility.DisplayDialog("HybridCLR", "安装或自检失败（退出码 " + exitCode + "），详见 Console。", "好");
            }
        }

        [MenuItem("AIFramework/HybridCLR/只做自检（不安装）", priority = 51)]
        public static void VerifyOnlyFromMenu()
        {
            int exitCode = VerifyOnly();
            Debug.Log("[HybridCLR] 自检退出码=" + exitCode);
        }

        [MenuItem("AIFramework/HybridCLR/配置热更程序集", priority = 52)]
        public static void ConfigureHotUpdateFromMenu()
        {
            ConfigureHotUpdateAssembly();
            Debug.Log("[HybridCLR] 已保存热更程序集配置。生成元数据请使用 Windows64 / Android IL2CPP 母包出包入口。");
        }

        /// <summary>更新 HybridCLR 实际读取的 ProjectSettings 单例（委托 <see cref="HotUpdateBuildEngine"/>）。</summary>
        public static int ConfigureHotUpdateAssembly()
        {
            HotUpdateBuildEngine.ConfigureHotUpdateAssemblies(HotUpdatePackage.HotUpdateAssemblies);
            return 0;
        }

        internal static bool SetBuildEnabled(bool enabled)
        {
            return HotUpdateBuildEngine.SetHybridClrEnabled(enabled);
        }

        // ------------------------------------------------------------------ 平台映射

        /// <summary>把 Unity 构建目标映射为 HotUpdatePackage 协议中的平台标识。</summary>
        public static string ToHotUpdateTarget(BuildTarget target)
        {
            return HotUpdateBuildEngine.ToHotUpdateTarget(target);
        }

        /// <summary>把 Unity 构建目标映射为 PlayerSettings 使用的 NamedBuildTarget。</summary>
        public static NamedBuildTarget ToNamedBuildTarget(BuildTarget target)
        {
            return HotUpdateBuildEngine.ToNamedBuildTarget(target);
        }

        // ------------------------------------------------------------------ 母包前置生成

        /// <summary>
        /// 在指定目标上生成 HybridCLR 全部前置产物（编译热更 DLL、生成 AOT 裁剪元数据与补充元数据）。
        /// </summary>
        public static void GeneratePlayerFiles(BuildTarget target)
        {
            HotUpdateBuildEngine.GenerateAll(target);
        }

        // ------------------------------------------------------------------ 母包锚点与档案

        /// <summary>
        /// 为母包生成锚点清单（v2）：写入 6 个热更 DLL、全部 AOT 补充元数据与 <c>hotupdate-manifest.json</c>，
        /// 并绑定母包 ID 与 AOT 摘要。返回写出的清单。
        /// </summary>
        public static HotUpdateBundleManifest WriteMotherAnchorBundle(BuildTarget target, string destination, string version)
        {
            string hotUpdateTarget = ToHotUpdateTarget(target);
            string resolvedVersion = YooAssetBuildPipeline.ResolvePackageVersion(version);
            List<HotUpdateAssemblyPayload> payloads = ReadHotUpdatePayloads(target);
            List<AotAssemblyPayload> aotPayloads = ReadAotPayloads(target);
            string? explicitMotherId = Environment.GetEnvironmentVariable(MotherIdEnvName);
            if (string.IsNullOrWhiteSpace(explicitMotherId))
            {
                explicitMotherId = null;
            }

            ResetHotUpdateBytesDirectory(destination);
            HotUpdateBundleManifest manifest = HotUpdatePackage.WriteMotherAnchor(
                destination,
                hotUpdateTarget,
                resolvedVersion,
                aotPayloads,
                payloads,
                explicitMotherId);
            Debug.Log("[HybridCLR] 母包锚点已写入 target=" + manifest.Target
                + " motherId=" + manifest.MotherId
                + " aotDigest=" + manifest.AotDigest
                + " version=" + manifest.Version
                + " → " + Path.GetFullPath(destination));
            return manifest;
        }

        /// <summary>母包档案路径：<c>Build/MotherProfile-&lt;HotUpdateTarget&gt;.json</c>（后续补丁构建读取并绑定母包）。</summary>
        public static string GetMotherProfilePath(BuildTarget target)
        {
            return Path.Combine(GetBuildDirectory(), MotherProfilePrefix + ToHotUpdateTarget(target) + ".json");
        }

        /// <summary>把母包档案写入 <c>Build/MotherProfile-&lt;HotUpdateTarget&gt;.json</c>。</summary>
        public static string SaveMotherProfile(BuildTarget target, HotUpdateBundleManifest manifest)
        {
            string path = GetMotherProfilePath(target);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var profile = new MotherProfile
            {
                target = manifest.Target,
                motherId = manifest.MotherId,
                aotDigest = manifest.AotDigest,
                version = manifest.Version
            };
            File.WriteAllText(path, JsonUtility.ToJson(profile, true));
            Debug.Log("[HybridCLR] 母包档案已保存 → " + Path.GetFullPath(path));
            return path;
        }

        /// <summary>读取母包档案；不存在返回 <c>null</c>。</summary>
        internal static MotherProfile? ReadMotherProfile(BuildTarget target)
        {
            string path = GetMotherProfilePath(target);
            if (!File.Exists(path))
            {
                return null;
            }

            return JsonUtility.FromJson<MotherProfile>(File.ReadAllText(path));
        }

        /// <summary>母包档案数据（JSON 序列化用）。</summary>
        [Serializable]
        public sealed class MotherProfile
        {
            public string target = string.Empty;
            public string motherId = string.Empty;
            public string aotDigest = string.Empty;
            public string version = string.Empty;
        }

        /// <summary>把母包锚点（清单 + 6 个 DLL + AOT 字节）写入 <c>Assets/HotUpdateBytes</c> 并刷新资源库。</summary>
        public static HotUpdateBundleManifest SyncMotherHotUpdateBytesToAssets(BuildTarget target, string version)
        {
            string hotUpdateTarget = ToHotUpdateTarget(target);
            string resolvedVersion = YooAssetBuildPipeline.ResolvePackageVersion(version);
            List<HotUpdateAssemblyPayload> payloads = ReadHotUpdatePayloads(target);
            List<AotAssemblyPayload> aotPayloads = ReadAotPayloads(target);
            string? explicitMotherId = Environment.GetEnvironmentVariable(MotherIdEnvName);
            if (string.IsNullOrWhiteSpace(explicitMotherId))
            {
                explicitMotherId = null;
            }

            string targetDir = Path.Combine(Application.dataPath, HotUpdateBytesDirectoryName);
            ResetHotUpdateBytesDirectory(targetDir);
            HotUpdateBundleManifest manifest = HotUpdatePackage.WriteMotherAnchor(
                targetDir,
                hotUpdateTarget,
                resolvedVersion,
                aotPayloads,
                payloads,
                explicitMotherId);
            AssetDatabase.Refresh();
            Debug.Log("[HybridCLR] 已同步母包热更字节至 Assets/HotUpdateBytes target=" + manifest.Target
                + " motherId=" + manifest.MotherId + " version=" + manifest.Version);
            return manifest;
        }

        // ------------------------------------------------------------------ 补丁导出

        [MenuItem("AIFramework/HybridCLR/导出 Windows64 本地补丁", priority = 53)]
        public static void ExportWindowsPatch()
        {
            HotUpdateBundleManifest manifest = ExportPatch(BuildTarget.StandaloneWindows64);
            Debug.Log("[HybridCLR] 本地补丁已导出 target=" + manifest.Target + " motherId=" + manifest.MotherId
                + " version=" + manifest.Version + " → " + Path.GetFullPath(GetPatchDirectory(BuildTarget.StandaloneWindows64)));
        }

        [MenuItem("AIFramework/HybridCLR/导出 Android 本地补丁", priority = 54)]
        public static void ExportAndroidPatch()
        {
            HotUpdateBundleManifest manifest = ExportPatch(BuildTarget.Android);
            Debug.Log("[HybridCLR] 本地补丁已导出 target=" + manifest.Target + " motherId=" + manifest.MotherId
                + " version=" + manifest.Version + " → " + Path.GetFullPath(GetPatchDirectory(BuildTarget.Android)));
        }

        [MenuItem("AIFramework/HybridCLR/导出 Windows64 YooAsset 热更补丁包", priority = 55)]
        public static void ExportWindowsYooPatch()
        {
            HotUpdateBundleManifest manifest = ExportYooAssetHotUpdatePatch(BuildTarget.StandaloneWindows64);
            Debug.Log("[HybridCLR] YooAsset 热更补丁包导出完成 target=" + manifest.Target
                + " v" + manifest.Version + " motherId=" + manifest.MotherId);
        }

        [MenuItem("AIFramework/HybridCLR/导出 Android YooAsset 热更补丁包", priority = 56)]
        public static void ExportAndroidYooPatch()
        {
            HotUpdateBundleManifest manifest = ExportYooAssetHotUpdatePatch(BuildTarget.Android);
            Debug.Log("[HybridCLR] YooAsset 热更补丁包导出完成 target=" + manifest.Target
                + " v" + manifest.Version + " motherId=" + manifest.MotherId);
        }

        /// <summary>batchmode 无参入口：按 <c>AIFW_BUILD_TARGET</c> 路由到 Windows64 / Android 的 YooAsset 补丁导出。</summary>
        public static void ExportYooAssetHotUpdatePatch()
        {
            BuildTarget target = YooAssetBuildPipeline.ResolveBuildTarget();
            HotUpdateBundleManifest manifest = ExportYooAssetHotUpdatePatch(target);
            Debug.Log("[HybridCLR] YooAsset 热更补丁包导出完成 target=" + manifest.Target
                + " v" + manifest.Version + " motherId=" + manifest.MotherId);
        }

        /// <summary>补丁输出目录：<c>Build/HotUpdatePatch-&lt;HotUpdateTarget&gt;</c>。</summary>
        public static string GetPatchDirectory(BuildTarget target)
        {
            return Path.Combine(GetBuildDirectory(), HotUpdatePatchPrefix + ToHotUpdateTarget(target));
        }

        /// <summary>
        /// 导出目标平台的本地补丁：读取母包档案（或环境变量 <c>AIFW_MOTHER_ID</c> + <c>AIFW_AOT_DIGEST</c>），
        /// 按目标平台编译 6 个热更 DLL、校验 AOT 兼容性，并写出 v2 补丁清单（不含母包 AOT 元数据）。
        /// </summary>
        public static HotUpdateBundleManifest ExportPatch(BuildTarget target, string? packageVersion = null)
        {
            string hotUpdateTarget = ToHotUpdateTarget(target);
            NamedBuildTarget namedTarget = ToNamedBuildTarget(target);
            string resolvedVersion = YooAssetBuildPipeline.ResolvePackageVersion(packageVersion);
            string motherId;
            string aotDigest = string.Empty;

            MotherProfile? profile = ReadMotherProfile(target);
            if (profile != null)
            {
                if (!string.IsNullOrWhiteSpace(profile.target)
                    && !string.Equals(profile.target.Trim(), hotUpdateTarget, StringComparison.Ordinal))
                {
                    throw new InvalidDataException(
                        "母包档案目标平台不匹配：期望 '" + hotUpdateTarget + "'，实际 '" + profile.target + "'。");
                }

                if (!string.IsNullOrWhiteSpace(profile.version)
                    && string.Equals(profile.version.Trim(), resolvedVersion, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        "热更补丁版本号不能与母包内置版本相同（'" + resolvedVersion + "'），请分配新版本号（-PackageVersion / AIFW_PACKAGE_VERSION）。");
                }

                motherId = profile.motherId;
            }
            else
            {
                motherId = (Environment.GetEnvironmentVariable(MotherIdEnvName) ?? string.Empty).Trim();
            }

            if (string.IsNullOrWhiteSpace(motherId))
            {
                throw new InvalidOperationException(
                    "找不到目标平台 " + hotUpdateTarget + " 的母包档案：" + GetMotherProfilePath(target)
                    + "。请先构建该目标平台的 IL2CPP 母包，或设置环境变量 AIFW_MOTHER_ID。");
            }

            aotDigest = (profile?.aotDigest ?? string.Empty).Trim();
            if (aotDigest.Length == 0)
            {
                aotDigest = (Environment.GetEnvironmentVariable(AotDigestEnvName) ?? string.Empty).Trim();
            }

            if (aotDigest.Length == 0)
            {
                throw new InvalidOperationException(
                    "找不到目标平台 " + hotUpdateTarget + " 的 AOT 摘要：母包档案缺少 aotDigest 且未设置环境变量 "
                    + AotDigestEnvName + "。请先构建该目标平台的 IL2CPP 母包。");
            }

            ConfigureHotUpdateAssembly();
            ScriptingImplementation previous = PlayerSettings.GetScriptingBackend(namedTarget);
            try
            {
                PlayerSettings.SetScriptingBackend(namedTarget, ScriptingImplementation.IL2CPP);
                InvokeCommand("HybridCLR.Commands.CompileDllCommand", "CompileDll",
                    new[] { typeof(BuildTarget), typeof(bool) }, new object[] { target, false });
            }
            finally
            {
                PlayerSettings.SetScriptingBackend(namedTarget, previous);
            }

            VerifyPatchAgainstPlayer(target);

            List<HotUpdateAssemblyPayload> payloads = ReadHotUpdatePayloads(target);
            string patchDir = GetPatchDirectory(target);
            ResetHotUpdateBytesDirectory(patchDir);
            HotUpdateBundleManifest manifest = HotUpdatePackage.WritePatchBundle(
                patchDir,
                hotUpdateTarget,
                motherId,
                resolvedVersion,
                aotDigest,
                payloads);
            Debug.Log("[HybridCLR] 补丁已写入 target=" + manifest.Target + " motherId=" + manifest.MotherId
                + " version=" + manifest.Version + " → " + Path.GetFullPath(patchDir));
            return manifest;
        }

        /// <summary>
        /// 导出完整的 YooAsset + HybridCLR 远端热更补丁包（不覆盖 <c>StreamingAssets</c>）：
        /// 1. 按目标平台重新编译 6 个热更 DLL 并写出 v2 补丁清单；
        /// 2. 同步补丁（仅 6 个 DLL + 清单，不含母包 AOT）到 <c>Assets/HotUpdateBytes</c>；
        /// 3. 按目标平台与 <c>AIFW_PACKAGE_VERSION</c> 产出可直接挂 HTTP 的 YooAsset 补丁包。
        /// </summary>
        public static HotUpdateBundleManifest ExportYooAssetHotUpdatePatch(BuildTarget target, string? packageVersion = null)
        {
            ToHotUpdateTarget(target);
            string resolvedVersion = YooAssetBuildPipeline.ResolvePackageVersion(packageVersion);
            HotUpdateBundleManifest manifest = ExportPatch(target, resolvedVersion);
            SyncPatchToHotUpdateBytes(manifest);

            if (!YooAssetBuildPipeline.BuildAllPackages(target, resolvedVersion, copyToStreamingAssets: false))
            {
                throw new InvalidOperationException(
                    "YooAsset 热更补丁包构建失败 target=" + target + "，版本号=" + resolvedVersion);
            }

            return manifest;
        }

        /// <summary>把补丁目录（6 个 DLL + 清单，不含 AOT）同步到 <c>Assets/HotUpdateBytes</c>。</summary>
        private static void SyncPatchToHotUpdateBytes(HotUpdateBundleManifest manifest)
        {
            string patchDir = GetPatchDirectory(ToBuildTarget(manifest.Target));
            string targetDir = Path.Combine(Application.dataPath, HotUpdateBytesDirectoryName);
            ResetHotUpdateBytesDirectory(targetDir);

            string manifestSource = Path.Combine(patchDir, HotUpdatePackage.ManifestFileName);
            if (!File.Exists(manifestSource))
            {
                throw new FileNotFoundException("补丁目录缺少清单：" + manifestSource, manifestSource);
            }

            File.Copy(manifestSource, Path.Combine(targetDir, HotUpdatePackage.ManifestFileName), overwrite: true);
            for (int i = 0; i < manifest.HotUpdateAssemblies.Count; i++)
            {
                string fileName = manifest.HotUpdateAssemblies[i].FileName;
                string source = Path.Combine(patchDir, fileName);
                if (!File.Exists(source))
                {
                    throw new FileNotFoundException("补丁目录缺少热更程序集：" + source, source);
                }

                File.Copy(source, Path.Combine(targetDir, fileName), overwrite: true);
            }

            AssetDatabase.Refresh();
            Debug.Log("[HybridCLR] 已同步补丁热更字节至 Assets/HotUpdateBytes target=" + manifest.Target
                + " version=" + manifest.Version);
        }

        private static BuildTarget ToBuildTarget(string hotUpdateTarget)
        {
            if (string.Equals(hotUpdateTarget, HotUpdateTarget.Windows64, StringComparison.Ordinal))
            {
                return BuildTarget.StandaloneWindows64;
            }

            if (string.Equals(hotUpdateTarget, HotUpdateTarget.AndroidArm64, StringComparison.Ordinal))
            {
                return BuildTarget.Android;
            }

            throw new NotSupportedException("未知的 HotUpdateTarget：" + hotUpdateTarget);
        }

        // ------------------------------------------------------------------ 字节读取与校验

        private static List<HotUpdateAssemblyPayload> ReadHotUpdatePayloads(BuildTarget target)
        {
            return HotUpdateBuildEngine.ReadHotUpdatePayloads(target, HotUpdatePackage.HotUpdateAssemblies);
        }

        private static List<AotAssemblyPayload> ReadAotPayloads(BuildTarget target)
        {
            return HotUpdateBuildEngine.ReadAotPayloads(target);
        }

        private static void VerifyPatchAgainstPlayer(BuildTarget target)
        {
            HotUpdateBuildEngine.VerifyPatchAotCompatibility(target, HotUpdatePackage.HotUpdateAssemblies);
        }

        private static void ResetHotUpdateBytesDirectory(string targetDir)
        {
            if (Directory.Exists(targetDir))
            {
                Directory.Delete(targetDir, recursive: true);
            }

            Directory.CreateDirectory(targetDir);
        }

        private static string GetBuildDirectory()
        {
            string projectRoot = Directory.GetParent(Application.dataPath)!.FullName;
            return Path.Combine(projectRoot, BuildDirectoryName);
        }

        private static object? InvokeCommand(string type, string method, Type[] signature, object[] arguments)
        {
            var command = FindType(type)?.GetMethod(method, signature)
                ?? throw new MissingMethodException(type, method);
            return command.Invoke(null, arguments);
        }

        /// <summary>供 batchmode 调用：打印诊断 → 安装（幂等）→ 再自检。返回 0 表示通过。</summary>
        public static int InstallAndVerify()
        {
            Debug.Log("[HybridCLR] unity=" + Application.unityVersion + " package=" + PackageName + "@" + PackageVersion);

            Type? controllerType = FindType(InstallerTypeName);
            if (controllerType == null)
            {
                Debug.LogError("[HybridCLR] 找不到 " + InstallerTypeName
                    + "：包没解析成功。检查 unity/Packages/manifest.json 里的 " + PackageName
                    + " 是否指向 " + PackageVersion + "，以及 Package Manager 是否报错。");
                return 2;
            }

            object controller = Activator.CreateInstance(controllerType)!;
            Log(controllerType, controller, "MajorVersion");
            Log(controllerType, controller, "PackageVersion");
            Log(controllerType, controller, "HybridclrLocalVersion");
            Log(controllerType, controller, "InstalledLibil2cppVersion");

            try
            {
                controllerType.GetMethod("InstallDefaultHybridCLR")?.Invoke(controller, null);
                Debug.Log("[HybridCLR] InstallDefaultHybridCLR 调用完成（幂等，已安装时会跳过）");
            }
            catch (Exception ex)
            {
                Debug.LogError("[HybridCLR] 安装失败：" + (ex.InnerException ?? ex));
                return 3;
            }

            return VerifyOnly();
        }

        /// <summary>只自检：包是否解析、是否已安装、本地 il2cpp 目录是否就位。返回 0 表示通过。</summary>
        public static int VerifyOnly()
        {
            Type? controllerType = FindType(InstallerTypeName);
            if (controllerType == null)
            {
                Debug.LogError("[HybridCLR] 自检失败：包未解析（" + InstallerTypeName + " 不存在）。");
                return 2;
            }

            object controller = Activator.CreateInstance(controllerType)!;
            bool installed = (bool)(controllerType.GetMethod("HasInstalledHybridCLR")?.Invoke(controller, null) ?? false);
            string localIl2Cpp = (string)(controllerType.GetProperty("InstalledLibil2cppVersion")?.GetValue(controller) ?? string.Empty);

            string projectRoot = Directory.GetParent(Application.dataPath)!.FullName;
            string localDir = Path.Combine(projectRoot, "Library/HybridCLR");
            bool localIl2CppExists = Directory.Exists(localDir);

            Debug.Log("[HybridCLR] installed=" + installed + " installedLibil2cpp=" + localIl2Cpp
                + " localCache=" + localIl2CppExists + " path=" + localDir);

            if (!installed || !localIl2CppExists)
            {
                Debug.LogError("[HybridCLR] 自检失败：installed=" + installed + " localCache=" + localIl2CppExists);
                return 4;
            }

            Debug.Log("[HybridCLR] 安装状态自检通过。程序集配置与 IL2CPP 构建见 Doc/05_资源与热更新规范.md。");
            return 0;
        }

        private static Type? FindType(string fullName)
        {
            Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                Type? type = assemblies[i].GetType(fullName, throwOnError: false);
                if (type != null)
                {
                    return type;
                }
            }

            return null;
        }

        private static void Log(Type controllerType, object controller, string propertyName)
        {
            PropertyInfo? property = controllerType.GetProperty(propertyName);
            if (property != null)
            {
                Debug.Log("[HybridCLR] " + propertyName + "=" + property.GetValue(controller));
            }
        }
    }
}
