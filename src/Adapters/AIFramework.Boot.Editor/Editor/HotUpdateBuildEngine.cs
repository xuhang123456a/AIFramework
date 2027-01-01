#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using AIFramework.Boot.AOT;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using YooAsset;
using YooAsset.Editor;

namespace AIFramework.Boot.Editor
{
    /// <summary>
    /// 通用可复用的 HybridCLR + YooAsset 构建与补丁导出引擎（零框架 Demo 耦合）：
    /// 覆盖热更程序集配置、HybridCLR 安装/PrebuildCommand.GenerateAll、v2 母包锚点写入、
    /// <c>MissingMetadataChecker</c> 防漏裁校验、主包与独立按需分包构建、纯 AOT <c>BootScene</c> 出包与远端增量补丁导出。
    /// </summary>
    public static class HotUpdateBuildEngine
    {
        private const string InstallerTypeName = "HybridCLR.Installer.InstallerController";
        private const string MotherProfilePrefix = "MotherProfile-";
        private const string HotUpdatePatchPrefix = "HotUpdatePatch-";

        public static string ToHotUpdateTarget(BuildTarget target)
        {
            switch (target)
            {
                case BuildTarget.StandaloneWindows64:
                    return HotUpdateTarget.Windows64;
                case BuildTarget.Android:
                    return HotUpdateTarget.AndroidArm64;
                default:
                    throw new NotSupportedException("Unsupported hot-update BuildTarget: " + target);
            }
        }

        public static NamedBuildTarget ToNamedBuildTarget(BuildTarget target)
        {
            switch (target)
            {
                case BuildTarget.StandaloneWindows64:
                    return NamedBuildTarget.Standalone;
                case BuildTarget.Android:
                    return NamedBuildTarget.Android;
                default:
                    throw new NotSupportedException("Unsupported hot-update BuildTarget: " + target);
            }
        }

        public static void ConfigureHotUpdateAssemblies(IReadOnlyList<string> assemblies)
        {
            if (assemblies == null || assemblies.Count == 0)
            {
                throw new ArgumentException("Hot-update assembly list cannot be empty.", nameof(assemblies));
            }

            object settings = GetHybridClrSettings();
            Type type = settings.GetType();
            FieldInfo field = type.GetField("hotUpdateAssemblies")
                ?? throw new MissingFieldException(type.FullName, "hotUpdateAssemblies");
            var updated = new string[assemblies.Count];
            for (int i = 0; i < assemblies.Count; i++)
            {
                updated[i] = assemblies[i];
            }

            field.SetValue(settings, updated);
            type.GetMethod("Save", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null);
            Debug.Log("[AIFramework/Boot.Editor] Configured " + updated.Length + " HybridCLR hot-update assemblies.");
        }

        public static bool SetHybridClrEnabled(bool enabled)
        {
            object settings = GetHybridClrSettings();
            Type type = settings.GetType();
            FieldInfo field = type.GetField("enable")
                ?? throw new MissingFieldException(type.FullName, "enable");
            bool previous = (bool)field.GetValue(settings)!;
            if (previous != enabled)
            {
                field.SetValue(settings, enabled);
                type.GetMethod("Save", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null);
            }

            return previous;
        }

        public static void EnsureHybridClrInstalled()
        {
            Type installerType = FindType(InstallerTypeName)
                ?? throw new InvalidOperationException("HybridCLR InstallerController not loaded.");
            object installer = Activator.CreateInstance(installerType)!;
            bool installed = (bool)installerType.GetMethod("HasInstalledHybridCLR")!.Invoke(installer, null)!;
            if (!installed)
            {
                Debug.Log("[AIFramework/Boot.Editor] Installing HybridCLR into local project cache...");
                installerType.GetMethod("InstallDefaultHybridCLR")!.Invoke(installer, null);
                installed = (bool)installerType.GetMethod("HasInstalledHybridCLR")!.Invoke(installer, null)!;
                if (!installed)
                {
                    throw new InvalidOperationException("HybridCLR installation failed: HasInstalledHybridCLR is still false.");
                }
            }
        }

        public static void GenerateAll(BuildTarget target)
        {
            ToHotUpdateTarget(target);
            if (EditorUserBuildSettings.activeBuildTarget != target)
            {
                throw new InvalidOperationException(
                    "HybridCLR GenerateAll requires activeBuildTarget=" + target
                    + " (current=" + EditorUserBuildSettings.activeBuildTarget + ").");
            }

            EnsureHybridClrInstalled();
            InvokeStatic("HybridCLR.Commands.PrebuildCommand", "GenerateAll", Type.EmptyTypes, Array.Empty<object>());
        }

        public static string GetMotherProfilePath(HotUpdateBuildProfile profile, BuildTarget target)
        {
            string projectRoot = GetProjectRoot();
            return Path.Combine(
                projectRoot,
                profile.BuildDirectoryName,
                MotherProfilePrefix + ToHotUpdateTarget(target) + ".json");
        }

        public static string GetPatchOutputDirectory(HotUpdateBuildProfile profile, BuildTarget target)
        {
            string projectRoot = GetProjectRoot();
            return Path.Combine(
                projectRoot,
                profile.BuildDirectoryName,
                HotUpdatePatchPrefix + ToHotUpdateTarget(target));
        }

        public static string GetMotherStrippedAotArchiveDirectory(
            HotUpdateBuildProfile profile,
            BuildTarget target,
            string motherId)
        {
            string projectRoot = GetProjectRoot();
            return Path.Combine(
                projectRoot,
                profile.BuildDirectoryName,
                "MotherArchive",
                ToHotUpdateTarget(target),
                motherId,
                "StrippedAOT");
        }

        public static string SaveMotherProfile(
            HotUpdateBuildProfile profile,
            BuildTarget target,
            HotUpdateBundleManifest manifest,
            string? strippedAotArchiveDir = null)
        {
            string path = GetMotherProfilePath(profile, target);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var data = new MotherBuildProfile
            {
                target = manifest.Target,
                motherId = manifest.MotherId,
                aotDigest = manifest.AotDigest,
                version = manifest.Version,
                strippedAotArchiveDir = strippedAotArchiveDir ?? string.Empty
            };
            File.WriteAllText(path, JsonUtility.ToJson(data, true));
            Debug.Log("[AIFramework/Boot.Editor] Mother profile saved -> " + Path.GetFullPath(path));
            return path;
        }

        public static MotherBuildProfile? ReadMotherProfile(HotUpdateBuildProfile profile, BuildTarget target)
        {
            string path = GetMotherProfilePath(profile, target);
            if (!File.Exists(path))
            {
                return null;
            }

            return JsonUtility.FromJson<MotherBuildProfile>(File.ReadAllText(path));
        }

        /// <summary>
        /// 构建单个 YooAsset 资源包（支持主包随包拷入 StreamingAssets 与按需分包纯输出）。
        /// </summary>
        public static string BuildYooAssetPackage(
            BuildTarget target,
            string packageName,
            string packageVersion,
            bool copyToStreamingAssets,
            EBuildinFileCopyOption? copyOptionOverride = null,
            string copyParams = "")
        {
            ToHotUpdateTarget(target);
            ValidatePackageVersion(packageVersion);

            EBuildinFileCopyOption copyOption = copyOptionOverride
                ?? (copyToStreamingAssets ? EBuildinFileCopyOption.ClearAndCopyAll : EBuildinFileCopyOption.None);

            var parameters = new ScriptableBuildParameters
            {
                BuildOutputRoot = AssetBundleBuilderHelper.GetDefaultBuildOutputRoot(),
                BuildinFileRoot = AssetBundleBuilderHelper.GetStreamingAssetsRoot(),
                BuildPipeline = EBuildPipeline.ScriptableBuildPipeline.ToString(),
                BuildBundleType = (int)EBuildBundleType.AssetBundle,
                BuildTarget = target,
                PackageName = packageName,
                PackageVersion = packageVersion,
                EnableSharePackRule = true,
                VerifyBuildingResult = true,
                FileNameStyle = EFileNameStyle.HashName,
                BuildinFileCopyOption = copyOption,
                BuildinFileCopyParams = copyParams ?? string.Empty,
                CompressOption = ECompressOption.LZ4,
                ClearBuildCacheFiles = false,
                UseAssetDependencyDB = true
            };

            string packageOutput = Path.Combine(
                parameters.BuildOutputRoot,
                target.ToString(),
                packageName,
                packageVersion);
            if (Directory.Exists(packageOutput))
            {
                Directory.Delete(packageOutput, recursive: true);
            }

            var pipeline = new ScriptableBuildPipeline();
            YooAsset.Editor.BuildResult result = pipeline.Run(parameters, false);
            if (!result.Success)
            {
                throw new InvalidOperationException(
                    "YooAsset package build failed (" + packageName + " v" + packageVersion + "): " + result.ErrorInfo);
            }

            Debug.Log("[AIFramework/Boot.Editor] Built YooAsset package '" + packageName + "' v" + packageVersion
                + " (copyToStreaming=" + copyOption + ") -> " + result.OutputPackageDirectory);
            return result.OutputPackageDirectory;
        }

        /// <summary>加载或创建 YooAsset CollectorSetting 并交给产品回调配置主包与独立分包。</summary>
        public static AssetBundleCollectorSetting LoadOrCreateCollectorSetting(string assetPath)
        {
            AssetBundleCollectorSetting? setting = AssetDatabase.LoadAssetAtPath<AssetBundleCollectorSetting>(assetPath);
            if (setting == null)
            {
                string? dir = Path.GetDirectoryName(assetPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(Path.Combine(GetProjectRoot(), dir));
                    AssetDatabase.Refresh();
                }

                setting = ScriptableObject.CreateInstance<AssetBundleCollectorSetting>();
                AssetDatabase.CreateAsset(setting, assetPath);
            }

            return setting;
        }

        /// <summary>
        /// 完整构建纯 AOT <c>BootScene</c> 母包（IL2CPP + HybridCLR + YooAsset 主包 + 可选独立按需分包）。
        /// </summary>
        public static MotherPlayerBuildResult BuildMotherPlayer(
            HotUpdateBuildProfile profile,
            BuildTarget target,
            string version,
            string playerOutputPath,
            Action<AssetBundleCollectorSetting> configureCollectors,
            IReadOnlyList<SubpackageBuildSpec>? subpackages = null,
            string? explicitMotherId = null)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (configureCollectors == null) throw new ArgumentNullException(nameof(configureCollectors));
            ValidatePackageVersion(version);
            string hotUpdateTarget = ToHotUpdateTarget(target);
            NamedBuildTarget namedTarget = ToNamedBuildTarget(target);

            if (EditorUserBuildSettings.activeBuildTarget != target)
            {
                throw new InvalidOperationException(
                    "Mother build requires activeBuildTarget=" + target
                    + " (current=" + EditorUserBuildSettings.activeBuildTarget + ").");
            }

            string projectRoot = GetProjectRoot();
            string? outputDir = Path.GetDirectoryName(playerOutputPath);
            if (!string.IsNullOrEmpty(outputDir))
            {
                Directory.CreateDirectory(outputDir);
            }

            ConfigureHotUpdateAssemblies(profile.HotUpdateAssemblies);
            bool previousHybridEnabled = SetHybridClrEnabled(true);
            bool previousDevelopment = EditorUserBuildSettings.development;
            ScriptingImplementation previousBackend = PlayerSettings.GetScriptingBackend(namedTarget);
            bool previousBuildAppBundle = EditorUserBuildSettings.buildAppBundle;
            AndroidArchitecture previousArch = PlayerSettings.Android.targetArchitectures;
            InsecureHttpOption previousInsecureHttp = PlayerSettings.insecureHttpOption;
            string previousDefines = PlayerSettings.GetScriptingDefineSymbols(namedTarget);
            EditorBuildSettingsScene[] previousScenes = EditorBuildSettings.scenes;

            string hotUpdateBytesFullDir = ResolveAssetFullPath(projectRoot, profile.HotUpdateBytesAssetFolder);
            string streamingHotUpdateDir = Path.Combine(projectRoot, "Assets", "StreamingAssets", HotUpdatePackage.DirectoryName);
            bool stagedStreamingHotUpdate = false;

            try
            {
                EditorUserBuildSettings.development = false;
                PlayerSettings.SetScriptingBackend(namedTarget, ScriptingImplementation.IL2CPP);
                if (profile.AllowBootDebugArgs)
                {
                    PlayerSettings.SetScriptingDefineSymbols(namedTarget, AddDefineSymbol(previousDefines, "AIFW_ALLOW_BOOT_DEBUG_ARGS"));
                }
                else
                {
                    PlayerSettings.SetScriptingDefineSymbols(namedTarget, RemoveDefineSymbol(previousDefines, "AIFW_ALLOW_BOOT_DEBUG_ARGS"));
                }

                if (target == BuildTarget.Android)
                {
                    EditorUserBuildSettings.buildAppBundle = false;
                    PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
                    if (profile.AllowCleartextHttp)
                    {
                        PlayerSettings.insecureHttpOption = InsecureHttpOption.AlwaysAllowed;
                    }
                }

                // 1. HybridCLR 生成热更 DLL + AOT 泛型补充元数据 + link.xml
                GenerateAll(target);

                // 2. 写出 v2 母包锚点到 Assets/HotUpdateBytes，归档本母包不可变裁剪 AOT 快照并保存母包档案
                List<HotUpdateAssemblyPayload> hotPayloads = ReadHotUpdatePayloads(target, profile.HotUpdateAssemblies);
                List<AotAssemblyPayload> aotPayloads = ReadAotPayloads(target);
                ResetDirectory(hotUpdateBytesFullDir);
                HotUpdateBundleManifest manifest = HotUpdatePackage.WriteMotherAnchor(
                    hotUpdateBytesFullDir,
                    hotUpdateTarget,
                    version,
                    aotPayloads,
                    hotPayloads,
                    explicitMotherId: explicitMotherId,
                    expectedHotUpdateAssemblies: profile.HotUpdateAssemblies);
                string? motherSigningKeyPath = !string.IsNullOrWhiteSpace(profile.SigningKeyJsonPath)
                    ? profile.SigningKeyJsonPath!.Trim()
                    : Environment.GetEnvironmentVariable("AIFW_PATCH_SIGNING_KEY_PATH");
                if (!string.IsNullOrWhiteSpace(motherSigningKeyPath) && File.Exists(motherSigningKeyPath))
                {
                    HotUpdateSigningKeyPair keyPair = HotUpdateSigningKeyPair.FromJson(File.ReadAllText(motherSigningKeyPath));
                    HotUpdateSignature.WriteSignatureFile(hotUpdateBytesFullDir, keyPair);
                }
                string strippedAotArchiveDir = ArchiveMotherStrippedAot(profile, target, manifest.MotherId);
                AssetDatabase.Refresh();
                string motherProfilePath = SaveMotherProfile(profile, target, manifest, strippedAotArchiveDir);

                // 3. 配置并构建主包 + 全部独立按需分包
                AssetBundleCollectorSetting collectorSetting = LoadOrCreateCollectorSetting(profile.CollectorSettingPath);
                configureCollectors(collectorSetting);
                EditorUtility.SetDirty(collectorSetting);
                AssetDatabase.SaveAssets();

                BuildYooAssetPackage(target, profile.MainPackageName, version, copyToStreamingAssets: true);
                if (subpackages != null)
                {
                    for (int i = 0; i < subpackages.Count; i++)
                    {
                        SubpackageBuildSpec sub = subpackages[i];
                        BuildYooAssetPackage(
                            target,
                            sub.PackageName,
                            version,
                            sub.CopyToStreamingAssets,
                            sub.CopyOptionOverride,
                            sub.CopyParams);
                    }
                }

                // 4. 暂存 StreamingAssets/HotUpdate 母包锚点并构建纯 AOT BootScene 母包
                ResetDirectory(streamingHotUpdateDir);
                CopyDirectory(hotUpdateBytesFullDir, streamingHotUpdateDir);
                stagedStreamingHotUpdate = true;

                EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(profile.BootScenePath, true) };
                var options = new BuildPlayerOptions
                {
                    scenes = new[] { profile.BootScenePath },
                    locationPathName = playerOutputPath,
                    target = target,
                    options = BuildOptions.None
                };

                UnityEditor.Build.Reporting.BuildReport report = BuildPipeline.BuildPlayer(options);
                if (report.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded)
                {
                    throw new InvalidOperationException(
                        "Mother player build failed: " + report.summary.result
                        + " (errors=" + report.summary.totalErrors + ").");
                }

                Debug.Log("[AIFramework/Boot.Editor] Mother player built: motherId=" + manifest.MotherId
                    + " version=" + manifest.Version
                    + " size=" + report.summary.totalSize + " B -> " + playerOutputPath);
                return new MotherPlayerBuildResult(manifest, playerOutputPath, motherProfilePath, report.summary.totalSize);
            }
            finally
            {
                if (stagedStreamingHotUpdate)
                {
                    if (Directory.Exists(streamingHotUpdateDir))
                    {
                        Directory.Delete(streamingHotUpdateDir, recursive: true);
                    }

                    string meta = streamingHotUpdateDir + ".meta";
                    if (File.Exists(meta)) File.Delete(meta);
                }

                EditorBuildSettings.scenes = previousScenes;
                EditorUserBuildSettings.development = previousDevelopment;
                PlayerSettings.SetScriptingDefineSymbols(namedTarget, previousDefines);
                PlayerSettings.SetScriptingBackend(namedTarget, previousBackend);
                if (target == BuildTarget.Android)
                {
                    PlayerSettings.insecureHttpOption = previousInsecureHttp;
                    EditorUserBuildSettings.buildAppBundle = previousBuildAppBundle;
                    PlayerSettings.Android.targetArchitectures = previousArch;
                }

                SetHybridClrEnabled(previousHybridEnabled);
            }
        }

        /// <summary>
        /// 导出增量远端热更补丁（不修改 <c>StreamingAssets</c>）：
        /// 读取母包档案 → 编译热更 DLL → <c>MissingMetadataChecker</c> AOT 兼容校验 → 写出 v2 补丁清单 → 构建 YooAsset 远端补丁包。
        /// </summary>
        public static HotUpdateBundleManifest ExportYooAssetPatch(
            HotUpdateBuildProfile profile,
            BuildTarget target,
            string patchVersion,
            Action<AssetBundleCollectorSetting> configureCollectors,
            IReadOnlyList<string>? extraYooPackages = null,
            string? explicitMotherId = null,
            string? explicitAotDigest = null)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (configureCollectors == null) throw new ArgumentNullException(nameof(configureCollectors));
            ValidatePackageVersion(patchVersion);
            string hotUpdateTarget = ToHotUpdateTarget(target);
            NamedBuildTarget namedTarget = ToNamedBuildTarget(target);

            MotherBuildProfile? mother = ReadMotherProfile(profile, target);
            string motherId = !string.IsNullOrWhiteSpace(explicitMotherId)
                ? explicitMotherId!.Trim()
                : (mother?.motherId ?? string.Empty).Trim();
            string aotDigest = !string.IsNullOrWhiteSpace(explicitAotDigest)
                ? explicitAotDigest!.Trim()
                : (mother?.aotDigest ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(motherId) || string.IsNullOrWhiteSpace(aotDigest))
            {
                throw new InvalidOperationException(
                    "Mother build profile missing for " + hotUpdateTarget
                    + " (" + GetMotherProfilePath(profile, target) + "). Build mother player first.");
            }

            if (mother != null && string.Equals(mother.version.Trim(), patchVersion.Trim(), StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "Patch version '" + patchVersion + "' must differ from mother version '" + mother.version + "'.");
            }

            ConfigureHotUpdateAssemblies(profile.HotUpdateAssemblies);
            ScriptingImplementation previousBackend = PlayerSettings.GetScriptingBackend(namedTarget);
            try
            {
                PlayerSettings.SetScriptingBackend(namedTarget, ScriptingImplementation.IL2CPP);
                InvokeStatic(
                    "HybridCLR.Commands.CompileDllCommand",
                    "CompileDll",
                    new[] { typeof(BuildTarget), typeof(bool) },
                    new object[] { target, false });
            }
            finally
            {
                PlayerSettings.SetScriptingBackend(namedTarget, previousBackend);
            }

            string? archivedStrippedDir = ResolveArchivedStrippedAotDirectory(profile, target, motherId, mother);
            VerifyPatchAotCompatibility(target, profile.HotUpdateAssemblies, archivedStrippedDir);

            List<HotUpdateAssemblyPayload> payloads = ReadHotUpdatePayloads(target, profile.HotUpdateAssemblies);
            string patchDir = GetPatchOutputDirectory(profile, target);
            ResetDirectory(patchDir);
            HotUpdateBundleManifest manifest = HotUpdatePackage.WritePatchBundle(
                patchDir,
                hotUpdateTarget,
                motherId,
                patchVersion,
                aotDigest,
                payloads,
                expectedHotUpdateAssemblies: profile.HotUpdateAssemblies);

            string? signingKeyPath = !string.IsNullOrWhiteSpace(profile.SigningKeyJsonPath)
                ? profile.SigningKeyJsonPath!.Trim()
                : Environment.GetEnvironmentVariable("AIFW_PATCH_SIGNING_KEY_PATH");
            string? signatureFilePath = null;
            if (!string.IsNullOrWhiteSpace(signingKeyPath))
            {
                if (!File.Exists(signingKeyPath))
                {
                    throw new FileNotFoundException("找不到发布者补丁签名私钥文件：" + signingKeyPath, signingKeyPath);
                }

                HotUpdateSigningKeyPair keyPair = HotUpdateSigningKeyPair.FromJson(File.ReadAllText(signingKeyPath));
                signatureFilePath = HotUpdateSignature.WriteSignatureFile(patchDir, keyPair);
                Debug.Log("[AIFramework/Boot.Editor] Signed patch manifest with keyId=" + keyPair.KeyId + " -> " + signatureFilePath);
            }

            string projectRoot = GetProjectRoot();
            string hotUpdateBytesFullDir = ResolveAssetFullPath(projectRoot, profile.HotUpdateBytesAssetFolder);
            ResetDirectory(hotUpdateBytesFullDir);
            File.Copy(
                Path.Combine(patchDir, HotUpdatePackage.ManifestFileName),
                Path.Combine(hotUpdateBytesFullDir, HotUpdatePackage.ManifestFileName),
                overwrite: true);
            if (!string.IsNullOrEmpty(signatureFilePath))
            {
                File.Copy(
                    signatureFilePath!,
                    Path.Combine(hotUpdateBytesFullDir, HotUpdateSignature.SignatureFileName),
                    overwrite: true);
            }
            for (int i = 0; i < manifest.HotUpdateAssemblies.Count; i++)
            {
                string fileName = manifest.HotUpdateAssemblies[i].FileName;
                File.Copy(
                    Path.Combine(patchDir, fileName),
                    Path.Combine(hotUpdateBytesFullDir, fileName),
                    overwrite: true);
            }

            AssetDatabase.Refresh();

            AssetBundleCollectorSetting collectorSetting = LoadOrCreateCollectorSetting(profile.CollectorSettingPath);
            configureCollectors(collectorSetting);
            EditorUtility.SetDirty(collectorSetting);
            AssetDatabase.SaveAssets();

            BuildYooAssetPackage(target, profile.MainPackageName, patchVersion, copyToStreamingAssets: false);
            if (extraYooPackages != null)
            {
                for (int i = 0; i < extraYooPackages.Count; i++)
                {
                    BuildYooAssetPackage(target, extraYooPackages[i], patchVersion, copyToStreamingAssets: false);
                }
            }

            Debug.Log("[AIFramework/Boot.Editor] Exported YooAsset patch v" + patchVersion
                + " target=" + hotUpdateTarget + " motherId=" + motherId);
            return manifest;
        }

        /// <summary>
        /// 校验热更 DLL 不引用母包裁剪后缺失的 AOT 类型/方法元数据（fail-closed）：
        /// 优先使用目标母包归档的不可变裁剪快照目录；目录缺失或不含 <c>mscorlib.dll</c> 时直接抛错阻断导出。
        /// </summary>
        public static void VerifyPatchAotCompatibility(
            BuildTarget target,
            IReadOnlyList<string> assemblies,
            string? strippedAotDirOverride = null)
        {
            string strippedDir = !string.IsNullOrWhiteSpace(strippedAotDirOverride)
                ? strippedAotDirOverride!.Trim()
                : GetHybridClrDirectory("GetAssembliesPostIl2CppStripDir", target);
            if (!File.Exists(Path.Combine(strippedDir, "mscorlib.dll")))
            {
                throw new DirectoryNotFoundException(
                    "[AIFramework/Boot.Editor] Stripped AOT directory missing or incomplete (fail-closed, cannot skip MissingMetadataChecker): "
                    + strippedDir);
            }

            const string checkerTypeName = "HybridCLR.HotUpdate.MissingMetadataChecker";
            Type checkerType = FindType(checkerTypeName) ?? throw new TypeLoadException(checkerTypeName);
            var excluded = new List<string>(assemblies) { "netstandard" };
            object checker = Activator.CreateInstance(checkerType, strippedDir, excluded)!;
            var available = new HashSet<string>(StringComparer.Ordinal);
            foreach (string strippedDll in Directory.GetFiles(strippedDir, "*.dll"))
            {
                ReadNetstandardMetadataTypes(strippedDll, references: false, available);
            }

            MethodInfo checkMethod = checkerType.GetMethod("Check", new[] { typeof(string) })
                ?? throw new MissingMethodException(checkerTypeName, "Check");

            string hotDllDir = GetHybridClrDirectory("GetHotUpdateDllsOutputDirByTarget", target);
            for (int i = 0; i < assemblies.Count; i++)
            {
                string dllPath = Path.Combine(hotDllDir, assemblies[i] + ".dll");
                if (!File.Exists(dllPath))
                {
                    throw new FileNotFoundException("Missing compiled hot-update DLL: " + dllPath, dllPath);
                }

                ReadNetstandardMetadataTypes(dllPath, references: true, available);
                bool ok = (bool)checkMethod.Invoke(checker, new object[] { dllPath })!;
                if (!ok)
                {
                    throw new InvalidDataException(
                        "Patch assembly '" + assemblies[i] + "' references AOT metadata missing from stripped mother assemblies. Rebuild mother player or remove unsupported generic/API usage.");
                }
            }

            Debug.Log("[AIFramework/Boot.Editor] MissingMetadataChecker passed for " + assemblies.Count + " hot-update assemblies.");
        }

        private static void ReadNetstandardMetadataTypes(string path, bool references, HashSet<string> available)
        {
            Type? moduleType = FindType("dnlib.DotNet.ModuleDefMD");
            Type? optionsType = FindType("dnlib.DotNet.ModuleCreationOptions");
            if (moduleType == null || optionsType == null)
            {
                return;
            }

            MethodInfo load = moduleType.GetMethod("Load", new[] { typeof(byte[]), optionsType })!;
            using var module = (IDisposable)load.Invoke(null, new object?[] { File.ReadAllBytes(path), null })!;
            string method = references ? "GetTypeRefs" : "GetTypes";
            var types = (System.Collections.IEnumerable)moduleType.GetMethod(method, Type.EmptyTypes)!.Invoke(module, null)!;
            foreach (object type in types)
            {
                string name = type.ToString()!;
                if (!references)
                {
                    available.Add(name);
                    continue;
                }

                object? assembly = type.GetType().GetProperty("DefinitionAssembly")!.GetValue(type);
                if (assembly?.ToString()?.StartsWith("netstandard,", StringComparison.Ordinal) == true
                    && !available.Contains(name))
                {
                    throw new InvalidDataException("Missing netstandard AOT Type: " + name + " in " + path);
                }
            }
        }

        public static List<HotUpdateAssemblyPayload> ReadHotUpdatePayloads(BuildTarget target, IReadOnlyList<string> assemblies)
        {
            string sourceDir = GetHybridClrDirectory("GetHotUpdateDllsOutputDirByTarget", target);
            var payloads = new List<HotUpdateAssemblyPayload>(assemblies.Count);
            for (int i = 0; i < assemblies.Count; i++)
            {
                string name = assemblies[i];
                string dllPath = Path.Combine(sourceDir, name + ".dll");
                if (!File.Exists(dllPath))
                {
                    throw new FileNotFoundException("Missing compiled hot-update DLL: " + dllPath, dllPath);
                }

                payloads.Add(new HotUpdateAssemblyPayload(name, File.ReadAllBytes(dllPath)));
            }

            return payloads;
        }

        public static List<AotAssemblyPayload> ReadAotPayloads(BuildTarget target)
        {
            object settings = GetHybridClrSettings();
            string relPath = (string)settings.GetType().GetField("outputAOTGenericReferenceFile")!.GetValue(settings)!;
            string refFilePath = Path.Combine(Application.dataPath, relPath);
            if (!File.Exists(refFilePath))
            {
                throw new FileNotFoundException("Missing HybridCLR AOTGenericReferences.cs: " + refFilePath, refFilePath);
            }

            string source = File.ReadAllText(refFilePath);
            Match list = Regex.Match(source, @"PatchedAOTAssemblyList\s*=\s*new List<string>\s*\{([^}]*)\};");
            if (!list.Success)
            {
                throw new InvalidDataException("Cannot parse PatchedAOTAssemblyList from: " + refFilePath);
            }

            string strippedDir = GetHybridClrDirectory("GetAssembliesPostIl2CppStripDir", target);
            var payloads = new List<AotAssemblyPayload>();
            foreach (Match match in Regex.Matches(list.Groups[1].Value, @"""([A-Za-z0-9_.-]+\.dll)"""))
            {
                string fileName = match.Groups[1].Value;
                string dllPath = Path.Combine(strippedDir, fileName);
                if (!File.Exists(dllPath))
                {
                    throw new FileNotFoundException("Missing stripped AOT DLL: " + dllPath, dllPath);
                }

                payloads.Add(new AotAssemblyPayload(fileName, File.ReadAllBytes(dllPath)));
            }

            if (payloads.Count == 0)
            {
                throw new InvalidDataException("PatchedAOTAssemblyList is empty in: " + refFilePath);
            }

            return payloads;
        }

        private static void ValidatePackageVersion(string version)
        {
            if (string.IsNullOrWhiteSpace(version)
                || !Regex.IsMatch(version.Trim(), @"\A[a-zA-Z0-9][a-zA-Z0-9._+-]*\z")
                || version.EndsWith(".", StringComparison.Ordinal)
                || string.Equals(version, "OutputCache", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Invalid YooAsset package version: " + version, nameof(version));
            }
        }

        private static string GetProjectRoot()
        {
            return Directory.GetParent(Application.dataPath)?.FullName
                ?? throw new InvalidOperationException("Unity project root could not be located.");
        }

        private static string ResolveAssetFullPath(string projectRoot, string assetFolder)
        {
            string clean = assetFolder.Replace('\\', '/').TrimStart('/');
            return Path.Combine(projectRoot, clean.Replace('/', Path.DirectorySeparatorChar));
        }

        private static string GetHybridClrDirectory(string methodName, BuildTarget target)
        {
            return (string)InvokeStatic(
                "HybridCLR.SettingsUtil",
                methodName,
                new[] { typeof(BuildTarget) },
                new object[] { target })!;
        }

        private static object GetHybridClrSettings()
        {
            Type type = FindType("HybridCLR.Settings.HybridCLRSettings")
                ?? throw new InvalidOperationException("HybridCLRSettings not found; verify com.code-philosophy.hybridclr package.");
            return type.GetProperty("instance", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)!.GetValue(null)!;
        }

        private static object? InvokeStatic(string typeName, string methodName, Type[] signature, object[] args)
        {
            Type type = FindType(typeName) ?? throw new TypeLoadException("Type not found: " + typeName);
            MethodInfo method = type.GetMethod(methodName, signature)
                ?? throw new MissingMethodException(typeName, methodName);
            return method.Invoke(null, args);
        }

        private static Type? FindType(string fullName)
        {
            Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                Type? type = assemblies[i].GetType(fullName, throwOnError: false);
                if (type != null) return type;
            }

            return null;
        }

        private static void ResetDirectory(string path)
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }

            Directory.CreateDirectory(path);
        }

        private static string ArchiveMotherStrippedAot(
            HotUpdateBuildProfile profile,
            BuildTarget target,
            string motherId)
        {
            string sourceDir = GetHybridClrDirectory("GetAssembliesPostIl2CppStripDir", target);
            if (!File.Exists(Path.Combine(sourceDir, "mscorlib.dll")))
            {
                throw new DirectoryNotFoundException(
                    "[AIFramework/Boot.Editor] Cannot archive mother stripped AOT snapshot; missing mscorlib.dll in: " + sourceDir);
            }

            string archiveDir = GetMotherStrippedAotArchiveDirectory(profile, target, motherId);
            ResetDirectory(archiveDir);
            CopyDirectory(sourceDir, archiveDir);
            Debug.Log("[AIFramework/Boot.Editor] Archived immutable stripped AOT snapshot -> " + Path.GetFullPath(archiveDir));
            return archiveDir;
        }

        private static string ResolveArchivedStrippedAotDirectory(
            HotUpdateBuildProfile profile,
            BuildTarget target,
            string motherId,
            MotherBuildProfile? mother)
        {
            if (mother != null
                && !string.IsNullOrWhiteSpace(mother.strippedAotArchiveDir)
                && File.Exists(Path.Combine(mother.strippedAotArchiveDir, "mscorlib.dll")))
            {
                return mother.strippedAotArchiveDir;
            }

            string canonicalArchive = GetMotherStrippedAotArchiveDirectory(profile, target, motherId);
            if (File.Exists(Path.Combine(canonicalArchive, "mscorlib.dll")))
            {
                return canonicalArchive;
            }

            // 兼容旧母包档案首次升级：若当前 HybridCLR 目录存在则使用（缺少 mscorlib.dll 仍由 VerifyPatchAotCompatibility fail-closed 阻断）。
            return GetHybridClrDirectory("GetAssembliesPostIl2CppStripDir", target);
        }

        private static string AddDefineSymbol(string defines, string symbol)
        {
            var list = SplitDefines(defines);
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], symbol, StringComparison.Ordinal))
                {
                    return string.Join(";", list);
                }
            }

            list.Add(symbol);
            return string.Join(";", list);
        }

        private static string RemoveDefineSymbol(string defines, string symbol)
        {
            var list = SplitDefines(defines);
            list.RemoveAll(s => string.Equals(s, symbol, StringComparison.Ordinal));
            return string.Join(";", list);
        }

        private static List<string> SplitDefines(string defines)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(defines))
            {
                return result;
            }

            string[] parts = defines.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string trimmed = parts[i].Trim();
                if (trimmed.Length > 0)
                {
                    result.Add(trimmed);
                }
            }

            return result;
        }

        private static void CopyDirectory(string sourceDir, string destinationDir)
        {
            Directory.CreateDirectory(destinationDir);
            foreach (string file in Directory.GetFiles(sourceDir))
            {
                if (file.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;
                File.Copy(file, Path.Combine(destinationDir, Path.GetFileName(file)), overwrite: true);
            }

            foreach (string dir in Directory.GetDirectories(sourceDir))
            {
                CopyDirectory(dir, Path.Combine(destinationDir, Path.GetFileName(dir)));
            }
        }
    }
}
