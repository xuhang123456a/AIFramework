#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using AIFramework.Adapters.Unity;
using AIFramework.Boot.AOT;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace AIFramework.Demo.Editor
{
    /// <summary>
    /// HybridCLR 的一键安装/自检入口。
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
    /// </summary>
    public static class HybridClrBootstrap
    {
        private const string PackageName = "com.code-philosophy.hybridclr";
        private const string PackageVersion = "v9.1.0";
        private const string InstallerTypeName = "HybridCLR.Installer.InstallerController";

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
            Debug.Log("[HybridCLR] 已保存热更程序集配置。生成元数据请使用 Windows IL2CPP 出包入口。");
        }

        /// <summary>更新 HybridCLR 实际读取的 ProjectSettings 单例。</summary>
        public static int ConfigureHotUpdateAssembly()
        {
            object settings = GetSettings();
            Type type = settings.GetType();
            FieldInfo assembliesField = type.GetField("hotUpdateAssemblies")!;
            var current = (string[]?)assembliesField.GetValue(settings) ?? Array.Empty<string>();
            if (!MatchesCanonicalOrder(current))
            {
                var updated = new string[HotUpdatePackage.HotUpdateAssemblies.Length];
                Array.Copy(HotUpdatePackage.HotUpdateAssemblies, updated, updated.Length);
                assembliesField.SetValue(settings, updated);
                type.GetMethod("Save", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null);
            }

            return 0;
        }

        private static bool MatchesCanonicalOrder(string[] actual)
        {
            if (actual.Length != HotUpdatePackage.HotUpdateAssemblies.Length)
            {
                return false;
            }

            for (int i = 0; i < actual.Length; i++)
            {
                if (!string.Equals(actual[i], HotUpdatePackage.HotUpdateAssemblies[i], StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        internal static bool SetBuildEnabled(bool enabled)
        {
            object settings = GetSettings();
            Type type = settings.GetType();
            FieldInfo field = type.GetField("enable")!;
            bool previous = (bool)field.GetValue(settings)!;
            if (previous != enabled)
            {
                field.SetValue(settings, enabled);
                type.GetMethod("Save", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null);
            }
            return previous;
        }

        internal static void GenerateWindowsPlayerFiles()
        {
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.StandaloneWindows64)
            {
                throw new InvalidOperationException("HybridCLR 构建要求当前构建目标为 Windows x64（batchmode 使用 -buildTarget Win64）。");
            }

            if (!IsInstalled() && InstallAndVerify() != 0)
            {
                throw new InvalidOperationException("HybridCLR 本地 IL2CPP 安装失败。");
            }

            InvokeCommand("HybridCLR.Commands.PrebuildCommand", "GenerateAll", Type.EmptyTypes, Array.Empty<object>());
        }

        [MenuItem("AIFramework/HybridCLR/导出 Windows 本地补丁", priority = 53)]
        public static void ExportWindowsPatch()
        {
            ConfigureHotUpdateAssembly();
            ScriptingImplementation previous = PlayerSettings.GetScriptingBackend(NamedBuildTarget.Standalone);
            try
            {
                PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, ScriptingImplementation.IL2CPP);
                InvokeCommand("HybridCLR.Commands.CompileDllCommand", "CompileDll",
                    new[] { typeof(BuildTarget), typeof(bool) }, new object[] { BuildTarget.StandaloneWindows64, false });
            }
            finally
            {
                PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, previous);
            }
            VerifyPatchAgainstPlayer();
            string destination = Path.Combine(Application.dataPath, "../Build/HotUpdatePatch");
            WriteWindowsBundle(destination, includeAotMetadata: File.Exists(GetAotReferencesPath()));
            Debug.Log("[HybridCLR] 本地补丁已导出 " + Path.GetFullPath(destination));
        }

        private static void VerifyPatchAgainstPlayer()
        {
            string stripped = GetTargetDirectory("GetAssembliesPostIl2CppStripDir");
            if (!File.Exists(Path.Combine(stripped, "mscorlib.dll")))
            {
                Debug.LogWarning("[HybridCLR] 未找到 Windows 母包裁剪程序集，无法检查补丁兼容性：" + stripped);
                return;
            }

            const string typeName = "HybridCLR.HotUpdate.MissingMetadataChecker";
            Type checkerType = FindType(typeName) ?? throw new TypeLoadException(typeName);
            // netstandard 是类型转发门面，Unity 裁剪目录只有实际实现程序集。
            var excluded = new List<string>(HotUpdatePackage.HotUpdateAssemblies) { "netstandard" };
            object checker = Activator.CreateInstance(checkerType, stripped, excluded)!;
            var available = new HashSet<string>(StringComparer.Ordinal);
            foreach (string dll in Directory.GetFiles(stripped, "*.dll"))
            {
                ReadMetadataTypes(dll, false, available);
            }
            MethodInfo check = checkerType.GetMethod("Check", new[] { typeof(string) })
                ?? throw new MissingMethodException(typeName, "Check");
            string source = GetTargetDirectory("GetHotUpdateDllsOutputDirByTarget");
            foreach (string name in HotUpdatePackage.HotUpdateAssemblies)
            {
                string path = Path.Combine(source, name + ".dll");
                ReadMetadataTypes(path, true, available);
                if (!(bool)check.Invoke(checker, new object[] { path })!)
                {
                    throw new InvalidDataException("补丁引用了母包缺失的 AOT 元数据：" + name
                        + "。请检查 Missing Type/Method/Field 日志，调整补丁或重打母包。");
                }
            }
            Debug.Log("[HybridCLR] 6 个热更程序集通过 AOT 元数据检查：" + stripped);
        }

        private static void ReadMetadataTypes(string path, bool references, HashSet<string> available)
        {
            Type moduleType = FindType("dnlib.DotNet.ModuleDefMD") ?? throw new TypeLoadException("dnlib.DotNet.ModuleDefMD");
            Type options = FindType("dnlib.DotNet.ModuleCreationOptions") ?? throw new TypeLoadException("dnlib.DotNet.ModuleCreationOptions");
            MethodInfo load = moduleType.GetMethod("Load", new[] { typeof(byte[]), options })!;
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
                    throw new InvalidDataException("Missing Type: " + name + " in " + path);
                }
            }
        }

        [MenuItem("AIFramework/HybridCLR/同步热更 DLL 到 YooAsset 目录", priority = 54)]
        public static void SyncHotUpdateDllsToYooAssetAssets()
        {
            string patchDir = Path.Combine(Application.dataPath, "../Build/HotUpdatePatch");
            if (!File.Exists(Path.Combine(patchDir, HotUpdatePackage.ManifestFileName)))
            {
                ExportWindowsPatch();
            }

            string targetDir = Path.Combine(Application.dataPath, "HotUpdateBytes");
            ResetHotUpdateBytesDirectory(targetDir);
            CopyDirectoryBytes(patchDir, targetDir);
            AssetDatabase.Refresh();
            Debug.Log("[HybridCLR] 已同步热更清单与 DLL 字节至 Assets/HotUpdateBytes。");
        }

        /// <summary>
        /// 导出完整的 YooAsset + HybridCLR 远端热更补丁包（不覆盖 <c>StreamingAssets</c>）：
        /// 1. 重新编译 6 个热更 DLL；
        /// 2. 同步热更字节到 <c>Assets/HotUpdateBytes</c>；
        /// 3. 按 <c>AIFW_PACKAGE_VERSION</c>（默认 <see cref="HotUpdateEntry.Version"/>）产出可直接挂 HTTP 的 YooAsset 补丁包。
        /// </summary>
        [MenuItem("AIFramework/HybridCLR/导出 YooAsset 热更补丁包", priority = 55)]
        public static void ExportYooAssetHotUpdatePatch()
        {
            ExportWindowsPatch();
            SyncHotUpdateDllsToYooAssetAssets();

            string version = YooAssetBuildPipeline.ResolvePackageVersion();
            if (!YooAssetBuildPipeline.BuildAllPackages(version, copyToStreamingAssets: false))
            {
                throw new InvalidOperationException("YooAsset 热更补丁包构建失败，版本号=" + version);
            }

            Debug.Log("[HybridCLR] YooAsset 热更补丁包导出完成 v" + version);
        }

        /// <summary>在 IL2CPP 出包前直接把已编译的热更 DLL 与 AOT 补充元数据写入 <c>Assets/HotUpdateBytes</c> 供 YooAsset 打进主包。</summary>
        internal static void SyncHotUpdateBytesToAssets(bool includeAotMetadata = true)
        {
            string targetDir = Path.Combine(Application.dataPath, "HotUpdateBytes");
            ResetHotUpdateBytesDirectory(targetDir);
            WriteWindowsBundle(targetDir, includeAotMetadata);
            AssetDatabase.Refresh();
            Debug.Log("[HybridCLR] 已直接同步本次构建的热更字节至 Assets/HotUpdateBytes。");
        }

        private static void ResetHotUpdateBytesDirectory(string targetDir)
        {
            if (Directory.Exists(targetDir))
            {
                Directory.Delete(targetDir, recursive: true);
            }

            Directory.CreateDirectory(targetDir);
        }

        internal static void WriteWindowsBundle(string destination, bool includeAotMetadata = true)
        {
            string sourceDir = GetTargetDirectory("GetHotUpdateDllsOutputDirByTarget");
            var payloads = new List<HotUpdateAssemblyPayload>(HotUpdatePackage.HotUpdateAssemblies.Length);
            for (int i = 0; i < HotUpdatePackage.HotUpdateAssemblies.Length; i++)
            {
                string assemblyName = HotUpdatePackage.HotUpdateAssemblies[i];
                string dllPath = Path.Combine(sourceDir, assemblyName + ".dll");
                if (!File.Exists(dllPath))
                {
                    throw new FileNotFoundException("找不到已编译的热更程序集：" + dllPath, dllPath);
                }

                payloads.Add(new HotUpdateAssemblyPayload(assemblyName, File.ReadAllBytes(dllPath)));
            }

            var aotAssemblies = new List<string>();
            if (includeAotMetadata)
            {
                string source = File.ReadAllText(GetAotReferencesPath());
                Match list = Regex.Match(source, @"PatchedAOTAssemblyList\s*=\s*new List<string>\s*\{([^}]*)\};");
                if (!list.Success)
                {
                    throw new InvalidDataException("无法读取 HybridCLR 生成的 AOT 程序集清单。");
                }

                string metadata = Path.Combine(destination, HotUpdatePackage.AotDirectoryName);
                Directory.CreateDirectory(metadata);
                string aotSourceDir = GetTargetDirectory("GetAssembliesPostIl2CppStripDir");
                foreach (Match match in Regex.Matches(list.Groups[1].Value, @"""([A-Za-z0-9_.-]+\.dll)"""))
                {
                    string name = match.Groups[1].Value;
                    File.Copy(Path.Combine(aotSourceDir, name), Path.Combine(metadata, name + ".bytes"), overwrite: true);
                    aotAssemblies.Add(name);
                }
            }

            HotUpdatePackage.WriteBundle(destination, HotUpdateEntry.Version, aotAssemblies, payloads);
        }

        private static string GetAotReferencesPath()
        {
            object settings = GetSettings();
            string references = (string)settings.GetType().GetField("outputAOTGenericReferenceFile")!.GetValue(settings)!;
            return Path.Combine(Application.dataPath, references);
        }

        private static void CopyDirectoryBytes(string sourceDir, string destinationDir)
        {
            Directory.CreateDirectory(destinationDir);
            string[] files = Directory.GetFiles(sourceDir);
            for (int i = 0; i < files.Length; i++)
            {
                string file = files[i];
                string name = Path.GetFileName(file);
                File.Copy(file, Path.Combine(destinationDir, name), overwrite: true);
            }

            string aotSrc = Path.Combine(sourceDir, HotUpdatePackage.AotDirectoryName);
            if (Directory.Exists(aotSrc))
            {
                string aotDst = Path.Combine(destinationDir, HotUpdatePackage.AotDirectoryName);
                Directory.CreateDirectory(aotDst);
                string[] aotFiles = Directory.GetFiles(aotSrc);
                for (int i = 0; i < aotFiles.Length; i++)
                {
                    string file = aotFiles[i];
                    File.Copy(file, Path.Combine(aotDst, Path.GetFileName(file)), overwrite: true);
                }
            }
        }

        private static string GetTargetDirectory(string method)
        {
            return (string)InvokeCommand("HybridCLR.SettingsUtil", method, new[] { typeof(BuildTarget) },
                new object[] { BuildTarget.StandaloneWindows64 })!;
        }

        private static object GetSettings()
        {
            Type settings = FindType("HybridCLR.Settings.HybridCLRSettings")
                ?? throw new InvalidOperationException("找不到 HybridCLRSettings，请检查 Unity Package Manager。");
            return settings.GetProperty("instance", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)!.GetValue(null)!;
        }

        private static object? InvokeCommand(string type, string method, Type[] signature, object[] arguments)
        {
            var command = FindType(type)?.GetMethod(method, signature)
                ?? throw new MissingMethodException(type, method);
            return command.Invoke(null, arguments);
        }

        private static bool IsInstalled()
        {
            Type installer = FindType(InstallerTypeName) ?? throw new InvalidOperationException("HybridCLR 安装器未加载。");
            return (bool)installer.GetMethod("HasInstalledHybridCLR")!.Invoke(Activator.CreateInstance(installer), null)!;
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
