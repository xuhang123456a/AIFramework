#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using YooAsset;
using YooAsset.Editor;

namespace AIFramework.Demo.Editor
{
    /// <summary>所有业务资源与热更代码共用一个版本清单，按目录或单个场景增量下载。</summary>
    public static class YooAssetBuildPipeline
    {
        /// <summary>
        /// 收集规则资产路径（YooAsset 全工程唯一一份）。
        /// <para>
        /// 放在 <c>Assets/AIFrameworkDemo/</c> 下而不是 Assets 根：本仓的 Assets 根只放
        /// 真正跨模块的资产，工程级配置一律收进 Demo 目录，便于随工程一起被找到。
        /// </para>
        /// </summary>
        private const string CollectorSettingPath = "Assets/AIFrameworkDemo/AssetBundleCollectorSetting.asset";

        /// <summary>
        /// 包名：主包。场景与随包数据。
        /// <para>
        /// <b>为什么必须叫 DefaultPackage</b>：运行时 <c>BootController.packageName</c> 的默认值来自
        /// <c>HotUpdatePackage.DefaultPackageName = "DefaultPackage"</c>。构建时用别的名字，
        /// 包会打出来、但 Player 去 <c>StreamingAssets/yoo/DefaultPackage/</c> 找不到清单——
        /// 实测表现就是 <c>BuildinCatalog.bytes 404</c>。两边必须同名。
        /// </para>
        /// </summary>
        public const string MainPackageName = "DefaultPackage";

        private const string SceneFolder = "Assets/AIFrameworkDemo/Scenes";
        private const string BootSceneFileName = "BootScene.unity";
        private const string PrefabFolder = "Assets/AIFrameworkDemo/Prefabs";
        private const string HotUpdateBytesFolder = "Assets/HotUpdateBytes";

        /// <summary>生成（或覆盖）收集规则配置。返回配置资产。</summary>
        public static AssetBundleCollectorSetting CreateOrUpdateCollectorSetting()
        {
            EnsureFolder(SceneFolder);

            AssetBundleCollectorSetting? existing =
                AssetDatabase.LoadAssetAtPath<AssetBundleCollectorSetting>(CollectorSettingPath);

            AssetBundleCollectorSetting setting;
            if (existing == null)
            {
                setting = ScriptableObject.CreateInstance<AssetBundleCollectorSetting>();
                AssetDatabase.CreateAsset(setting, CollectorSettingPath);
            }
            else
            {
                setting = existing;
            }

            setting.UniqueBundleName = true;
            setting.ShowPackageView = true;
            var mainPackage = setting.Packages.Find(p => p.PackageName == MainPackageName);
            if (mainPackage == null)
            {
                mainPackage = new AssetBundleCollectorPackage { PackageName = MainPackageName };
                setting.Packages.Add(mainPackage);
            }

            // 仅接管框架定义的组，保留项目扩展包与自定义组。
            mainPackage.EnableAddressable = true;
            // 同目录下同名的 .anim 与 .controller 不应再注册相同的无扩展名物理路径。
            mainPackage.SupportExtensionless = false;
            mainPackage.PackageDesc = "业务场景、资源、配置与热更代码";
            mainPackage.Groups.RemoveAll(g => g.GroupName == "Scenes" || g.GroupName == "UI"
                || g.GroupName == "Business" || g.GroupName == "Tables" || g.GroupName == "HotUpdate");
            StageTables();

            // 1. 热更场景组：排除 AOT 唯一内置的 BootScene.unity，其余场景逐个成包便于单卡带增量热更
            AssetBundleCollectorGroup sceneGroup = CreateHotUpdateSceneGroup();
            if (sceneGroup.Collectors.Count > 0)
            {
                mainPackage.Groups.Add(sceneGroup);
            }

            var folders = new List<string> { "Assets/Business", "Assets/AIFrameworkDemo/MineSweeper" };
            if (Directory.Exists(PrefabFolder) && Directory.GetFiles(PrefabFolder, "*.prefab", SearchOption.AllDirectories).Length > 0)
                folders.Add(PrefabFolder);
            var business = CreateGroup("Business", "音频、UI、特效与玩法依赖", "business",
                folders, packSeparately: false, filterRule: nameof(CollectAll));
            foreach (var collector in business.Collectors)
                collector.AddressRuleName = nameof(BusinessAddress);
            mainPackage.Groups.Add(business);

            var tables = CreateGroup("Tables", "Luban 配置表", "tables",
                new List<string> { TableFolder }, packSeparately: true, filterRule: nameof(CollectAll));
            tables.Collectors[0].AddressRuleName = nameof(BusinessAddress);
            mainPackage.Groups.Add(tables);

            // 3. HybridCLR 热更字节组：收集 Assets/HotUpdateBytes 下的 hotupdate-manifest.json、*.dll.bytes 与 AOT/*.dll.bytes
            // 在 ScriptableBuildPipeline 下它们以 TextAsset 打包，兼容 EditorSimulate / Offline / Host / WebGL 全模式。
            if (AssetDatabase.IsValidFolder(HotUpdateBytesFolder) && FolderHasAssets(HotUpdateBytesFolder, "t:TextAsset"))
            {
                mainPackage.Groups.Add(CreateGroup(
                    "HotUpdate", "HybridCLR 热更程序集与 AOT 补充元数据", "hotupdate",
                    new List<string> { HotUpdateBytesFolder }, packSeparately: false, filterRule: nameof(CollectAll)));
            }

            EditorUtility.SetDirty(setting);
            AssetDatabase.SaveAssets();

            return setting;
        }

        private static AssetBundleCollectorGroup CreateHotUpdateSceneGroup()
        {
            var group = new AssetBundleCollectorGroup
            {
                GroupName = "Scenes",
                GroupDesc = "全部热更游戏场景（排除 AOT 内置 BootScene）",
                AssetTags = "scenes"
            };

            string[] guids = AssetDatabase.FindAssets("t:Scene", new[] { SceneFolder });
            var scenePaths = new List<string>(guids.Length);
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                if (string.IsNullOrWhiteSpace(path))
                {
                    continue;
                }

                if (string.Equals(Path.GetFileName(path), BootSceneFileName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                scenePaths.Add(path.Replace('\\', '/'));
            }

            scenePaths.Sort(StringComparer.Ordinal);
            for (int i = 0; i < scenePaths.Count; i++)
            {
                group.Collectors.Add(new AssetBundleCollector
                {
                    CollectPath = scenePaths[i],
                    AddressRuleName = nameof(AddressByFileName),
                    PackRuleName = nameof(PackSeparately),
                    FilterRuleName = nameof(CollectAll),
                    AssetTags = "scenes"
                });
            }

            return group;
        }

        /// <summary>建一个目录收集组。</summary>
        private static AssetBundleCollectorGroup CreateGroup(
            string name,
            string desc,
            string tag,
            IReadOnlyList<string> folders,
            bool packSeparately,
            string filterRule)
        {
            var group = new AssetBundleCollectorGroup
            {
                GroupName = name,
                GroupDesc = desc,
                AssetTags = tag
            };

            string packRule = packSeparately ? nameof(PackSeparately) : nameof(PackDirectory);

            foreach (string folder in folders)
            {
                group.Collectors.Add(new AssetBundleCollector
                {
                    CollectPath = folder,
                    AddressRuleName = nameof(AddressByFileName),
                    PackRuleName = packRule,
                    FilterRuleName = filterRule,
                    AssetTags = tag
                });
            }

            return group;
        }

        private static bool FolderHasAssets(string assetFolder, string searchFilter)
        {
            if (!AssetDatabase.IsValidFolder(assetFolder))
            {
                return false;
            }

            string[] guids = AssetDatabase.FindAssets(searchFilter, new[] { assetFolder });
            return guids.Length > 0;
        }

        /// <summary>确保目录存在（YooAsset 收集路径不存在会报配置错误）。</summary>
        private static void EnsureFolder(string assetFolder)
        {
            if (AssetDatabase.IsValidFolder(assetFolder))
            {
                return;
            }

            string parent = Path.GetDirectoryName(assetFolder)!.Replace('\\', '/');
            string leaf = Path.GetFileName(assetFolder);
            if (!AssetDatabase.IsValidFolder(parent))
            {
                EnsureFolder(parent);
            }

            AssetDatabase.CreateFolder(parent, leaf);
        }

        private const string TableFolder = "Assets/BusinessTables";

        // 保留 Console 与 Unity 共用的导表源。只在打包或编辑器模拟时生成 Unity 可导入的 TextAsset。
        private static void StageTables()
        {
            const string source = "Assets/StreamingAssets/AIFrameworkDemo";
            // 构建期间 BuildPlayer 会临时移走裸 .bin（避免随 StreamingAssets 原样进包），
            // 此时直接复用已暂存的 TextAsset 副本；若从未暂存过再报错。
            if (!Directory.Exists(source))
            {
                if (Directory.Exists(TableFolder) && Directory.GetFiles(TableFolder, "*.bin.bytes").Length > 0)
                {
                    return;
                }

                throw new InvalidOperationException("未找到 Luban 表目录，请先运行 tools/export-tables.ps1。");
            }

            string[] files = Directory.GetFiles(source, "*.bin");
            if (files.Length == 0)
            {
                if (Directory.Exists(TableFolder) && Directory.GetFiles(TableFolder, "*.bin.bytes").Length > 0)
                {
                    return;
                }

                throw new InvalidOperationException("未找到 Luban 表，请先运行 tools/export-tables.ps1。");
            }
            EnsureFolder(TableFolder);
            var expected = new HashSet<string>(StringComparer.Ordinal);
            bool changed = false;
            foreach (string file in files)
            {
                string target = TableFolder + "/" + Path.GetFileName(file) + ".bytes";
                expected.Add(target);
                byte[] data = File.ReadAllBytes(file);
                if (data.Length == 0)
                    throw new InvalidDataException("空配置表 " + file);
                if (File.Exists(target) && System.Linq.Enumerable.SequenceEqual(data, File.ReadAllBytes(target)))
                    continue;
                File.WriteAllBytes(target, data);
                changed = true;
            }
            foreach (string stale in Directory.GetFiles(TableFolder, "*.bin.bytes"))
            {
                string path = stale.Replace('\\', '/');
                if (!expected.Contains(path))
                {
                    AssetDatabase.DeleteAsset(path);
                    if (File.Exists(path))
                        throw new IOException("无法清理过期配置表 " + path);
                }
            }
            if (changed)
                AssetDatabase.Refresh();
        }

#if UNITY_EDITOR
        [InitializeOnLoadMethod]
        private static void PrepareEditorSimulation()
        {
            if (!Application.isBatchMode)
                EditorApplication.playModeStateChanged += state =>
                {
                    if (state == PlayModeStateChange.ExitingEditMode)
                        EnsureCollectorSetting();
                };
        }
#endif

        public static AssetBundleCollectorSetting EnsureCollectorSetting() => CreateOrUpdateCollectorSetting();

        /// <summary>解析资源包版本号：显式参数 → 环境变量 <c>AIFW_PACKAGE_VERSION</c> → <c>HotUpdateEntry.Version</c>。</summary>
        public static string ResolvePackageVersion(string? explicitVersion = null)
        {
            if (!string.IsNullOrWhiteSpace(explicitVersion))
            {
                return explicitVersion!.Trim();
            }

            string? envVersion = Environment.GetEnvironmentVariable("AIFW_PACKAGE_VERSION");
            if (!string.IsNullOrWhiteSpace(envVersion))
            {
                return envVersion.Trim();
            }

            return AIFramework.Adapters.Unity.HotUpdateEntry.Version;
        }

        public static int BuildFromCommandLine()
        {
            try
            {
                BuildTarget target = ResolveBuildTarget();
                bool ok = BuildAllPackages(target, ResolvePackageVersion());
                Debug.Log(ok
                    ? "[YooAsset] 全部资源包构建完成 target=" + target
                    : "[YooAsset] 有资源包构建失败 target=" + target);
                return ok ? 0 : 2;
            }
            catch (Exception exception)
            {
                Debug.LogError("[YooAsset] 构建异常：" + exception);
                return 3;
            }
        }

        [MenuItem("AIFramework/资源/构建全部资源包 (Windows64)", priority = 60)]
        public static void BuildFromMenuWindows()
        {
            BuildFromMenu(BuildTarget.StandaloneWindows64);
        }

        [MenuItem("AIFramework/资源/构建全部资源包 (Android)", priority = 61)]
        public static void BuildFromMenuAndroid()
        {
            BuildFromMenu(BuildTarget.Android);
        }

        private static void BuildFromMenu(BuildTarget target)
        {
            bool ok = BuildAllPackages(target, ResolvePackageVersion());
            EditorUtility.DisplayDialog(
                "YooAsset",
                ok
                    ? "全部资源包构建完成（" + target + "），已拷入 StreamingAssets。"
                    : "有资源包构建失败（" + target + "），详见 Console。",
                "好");
        }

        [MenuItem("AIFramework/资源/重置默认收集规则", priority = 62)]
        public static void ResetCollectorSettingFromMenu()
        {
            CreateOrUpdateCollectorSetting();
            EditorUtility.DisplayDialog(
                "YooAsset",
                "已按默认模板重置 AssetBundleCollectorSetting.asset（开启可寻址、排除 BootScene）。",
                "好");
        }

        /// <summary>
        /// 解析构建目标平台：显式参数 → 环境变量 <c>AIFW_BUILD_TARGET</c>。
        /// 只接受 <c>Windows64</c>/<c>Win64</c>/<c>StandaloneWindows64</c> → <see cref="BuildTarget.StandaloneWindows64"/>，
        /// 以及 <c>Android</c>/<c>AndroidArm64</c> → <see cref="BuildTarget.Android"/>；
        /// 缺失或未知值直接抛 <see cref="ArgumentException"/>，绝不回退到编辑器当前活动平台。
        /// </summary>
        public static BuildTarget ResolveBuildTarget(string? explicitTarget = null)
        {
            string? raw = !string.IsNullOrWhiteSpace(explicitTarget)
                ? explicitTarget
                : Environment.GetEnvironmentVariable("AIFW_BUILD_TARGET");
            string value = (raw ?? string.Empty).Trim();

            if (value.Length == 0)
            {
                throw new ArgumentException(
                    "缺少构建目标平台：请传显式参数 target，或设置环境变量 AIFW_BUILD_TARGET（Windows64 / Android）。",
                    nameof(explicitTarget));
            }

            switch (value.ToLowerInvariant())
            {
                case "windows64":
                case "win64":
                case "standalonewindows64":
                    return BuildTarget.StandaloneWindows64;
                case "android":
                case "androidarm64":
                    return BuildTarget.Android;
                default:
                    throw new ArgumentException(
                        "未知的构建目标平台 '" + value + "'：仅支持 Windows64（Win64 / StandaloneWindows64）或 Android（AndroidArm64）。",
                        nameof(explicitTarget));
            }
        }

        /// <summary>校验并归一化显式构建目标，只允许 Windows64 与 Android。</summary>
        public static BuildTarget NormalizeBuildTarget(BuildTarget buildTarget)
        {
            if (buildTarget != BuildTarget.StandaloneWindows64 && buildTarget != BuildTarget.Android)
            {
                throw new NotSupportedException("不支持的构建目标平台：" + buildTarget + "（仅支持 StandaloneWindows64 与 Android）。");
            }

            return buildTarget;
        }

        /// <summary>
        /// 构建全部资源包；<paramref name="copyToStreamingAssets"/> 为 <c>true</c> 时同步拷进 <c>StreamingAssets</c>（首包内容随包发布），
        /// 增量热更补丁构建传 <c>false</c> 以免污染母包 <c>StreamingAssets</c>。
        /// </summary>
        public static bool BuildAllPackages(BuildTarget buildTarget, string? packageVersion = null, bool copyToStreamingAssets = true)
        {
            NormalizeBuildTarget(buildTarget);
            AssetBundleCollectorSetting setting = EnsureCollectorSetting();
            string resolvedVersion = ResolvePackageVersion(packageVersion);

            bool allOk = true;
            foreach (AssetBundleCollectorPackage package in setting.Packages)
            {
                if (!HasAnyAsset(package))
                {
                    Debug.LogWarning("[YooAsset] 跳过空包 " + package.PackageName
                        + "（收集路径下没有可打包资源）");
                    continue;
                }

                allOk &= BuildOnePackage(buildTarget, package.PackageName, resolvedVersion, copyToStreamingAssets);
            }

            return allOk;
        }

        /// <summary>检查这个包的收集器是否真的能收到至少一个资源（兼容目录和单文件收集器）。</summary>
        private static bool HasAnyAsset(AssetBundleCollectorPackage package)
        {
            foreach (AssetBundleCollectorGroup group in package.Groups)
            {
                foreach (AssetBundleCollector collector in group.Collectors)
                {
                    if (string.IsNullOrWhiteSpace(collector.CollectPath))
                    {
                        continue;
                    }

                    if (AssetDatabase.IsValidFolder(collector.CollectPath))
                    {
                        string[] guids = AssetDatabase.FindAssets("t:Object", new[] { collector.CollectPath });
                        if (guids.Length > 0)
                        {
                            return true;
                        }
                    }
                    else if (!string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(collector.CollectPath)))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

#if UNITY_EDITOR
        // YooAsset 会警告并跳过无法导入的资源。对照实际文件和发布清单，防止缺包仍报告成功。
        [Serializable]
        private sealed class Manifest
        {
            public Entry[] AssetList = Array.Empty<Entry>();
        }

        [Serializable]
        private sealed class Entry
        {
            public string AssetPath = "";
            public string Address = "";
        }

        private static void ValidateBusinessManifest(string manifestPath, Dictionary<string, string> expected)
        {
            var manifest = JsonUtility.FromJson<Manifest>(File.ReadAllText(manifestPath));
            var published = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Entry entry in manifest.AssetList)
                published.Add(entry.AssetPath, entry.Address);

            BusinessAddress.VerifyPublished(expected, published, BusinessRoots);
            Debug.Log("[YooAsset] 业务清单校验通过，共 " + expected.Count + " 项。");
        }

        private static readonly string[] BusinessRoots = { "Assets/Business", "Assets/AIFrameworkDemo/MineSweeper",
            PrefabFolder, TableFolder, SceneFolder, HotUpdateBytesFolder };

        private static IEnumerable<KeyValuePair<string, string>> BusinessEntries()
        {
            var rule = new BusinessAddress();
            foreach (string root in BusinessRoots)
            {
                if ((root == PrefabFolder || root == HotUpdateBytesFolder) && !Directory.Exists(root))
                    continue;
                foreach (string file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                {
                    string path = file.Replace('\\', '/');
                    string name = Path.GetFileName(path);
                    if (name.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) || name.StartsWith(".", StringComparison.Ordinal))
                        continue;
                    bool scene = root == SceneFolder;
                    if (scene && (name == BootSceneFileName || !name.EndsWith(".unity", StringComparison.OrdinalIgnoreCase)))
                        continue;
                    string address = scene || root == HotUpdateBytesFolder ? Path.GetFileNameWithoutExtension(path)
                        : rule.GetAssetAddress(new AddressRuleData { CollectPath = root, AssetPath = path });
                    yield return new KeyValuePair<string, string>(path, address);
                }
            }
        }
#endif

        /// <summary>构建单个包（显式目标平台）。返回是否成功。</summary>
        public static bool BuildOnePackage(BuildTarget buildTarget, string packageName, string packageVersion, bool copyToStreamingAssets = true)
        {
            NormalizeBuildTarget(buildTarget);
            string resolvedVersion = ResolvePackageVersion(packageVersion);
            // 版本号参与输出目录清理，只允许单级版本标识。
            if (!System.Text.RegularExpressions.Regex.IsMatch(resolvedVersion, @"\A[a-zA-Z0-9][a-zA-Z0-9._+-]*\z")
                || resolvedVersion.EndsWith(".", StringComparison.Ordinal)
                || string.Equals(resolvedVersion, "OutputCache", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("无效的 YooAsset 版本号：" + resolvedVersion, nameof(packageVersion));
            }
#if UNITY_EDITOR
            var expected = packageName == MainPackageName ? BusinessAddress.IndexByPath(BusinessEntries()) : null;
#endif
            var buildParameters = new ScriptableBuildParameters
            {
                BuildOutputRoot = AssetBundleBuilderHelper.GetDefaultBuildOutputRoot(),
                BuildinFileRoot = AssetBundleBuilderHelper.GetStreamingAssetsRoot(),
                BuildPipeline = EBuildPipeline.ScriptableBuildPipeline.ToString(),
                BuildBundleType = (int)EBuildBundleType.AssetBundle,
                BuildTarget = buildTarget,
                PackageName = packageName,
                PackageVersion = resolvedVersion,
                EnableSharePackRule = true,
                VerifyBuildingResult = true,
                FileNameStyle = EFileNameStyle.HashName,
                BuildinFileCopyOption = copyToStreamingAssets
                    ? EBuildinFileCopyOption.ClearAndCopyAll
                    : EBuildinFileCopyOption.None,
                BuildinFileCopyParams = string.Empty,
                CompressOption = ECompressOption.LZ4,
                ClearBuildCacheFiles = false,
                UseAssetDependencyDB = true
            };

            var pipeline = new ScriptableBuildPipeline();

            // YooAsset 拒绝往已存在的输出目录里构建（ErrorCode115），
            // 而同一版本号重跑是极常见的动作（改了代码再出一版）。先清掉本次目标目录。
            string packageOutput = Path.Combine(
                buildParameters.BuildOutputRoot,
                buildTarget.ToString(),
                packageName,
                buildParameters.PackageVersion);
            if (Directory.Exists(packageOutput))
            {
                Directory.Delete(packageOutput, recursive: true);
            }

            BuildResult result = pipeline.Run(buildParameters, false);
            if (!result.Success)
            {
                Debug.LogError("[YooAsset] 构建失败 " + packageName + "：" + result.ErrorInfo);
                return false;
            }

#if UNITY_EDITOR
            if (expected != null)
                ValidateBusinessManifest(Path.Combine(result.OutputPackageDirectory, packageName + "_" + resolvedVersion + ".json"), expected);
#endif
            // 首包文件由 YooAsset 自己按 BuildinFileCopyOption 拷进 StreamingAssets，
            // 这里不再手工拷贝：手抄一遍会与它的目录布局（BuildinCatalog.bytes + 哈希 bundle）冲突。
            Debug.Log("[YooAsset] 构建成功 " + packageName + " target=" + buildTarget + " → " + result.OutputPackageDirectory);
            return true;
        }
    }
}
