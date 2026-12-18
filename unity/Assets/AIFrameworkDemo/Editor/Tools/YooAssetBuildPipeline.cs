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
    /// <summary>
    /// 生成 YooAsset 收集规则并按模块构建资源包。
    /// <para>
    /// <b>为什么用代码生成配置而不是手写 .asset</b>：<c>AssetBundleCollectorSetting</c> 是
    /// ScriptableObject，手写 YAML 极易漏字段/错 GUID；而 AGENTS.md 也禁止 AI 直接编辑
    /// 序列化资源。这里用 <c>CreateInstance</c> + <c>AssetDatabase</c> 生成，
    /// 配置的真相在代码里、可复跑、可 code review。
    /// </para>
    /// <para>
    /// <b>分包策略：按模块，UI 单独一个包</b>。这样改 UI 只需重发 ui 包，
    /// 不必连带重发场景与其它模块——正是"UI 随便热更"的分发前提。
    /// </para>
    /// </summary>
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

        /// <summary>包名：UI 包。prefab 与贴图，独立热更。</summary>
        public const string UiPackageName = "UiPackage";

        private const string SceneFolder = "Assets/AIFrameworkDemo/Scenes";
        private const string BootSceneFileName = "BootScene.unity";
        private const string PrefabFolder = "Assets/AIFrameworkDemo/Prefabs";
        private const string HotUpdateBytesFolder = "Assets/HotUpdateBytes";

        /// <summary>生成（或覆盖）收集规则配置。返回配置资产。</summary>
        public static AssetBundleCollectorSetting CreateOrUpdateCollectorSetting()
        {
            EnsureFolder(PrefabFolder);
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

            setting.ClearAll();
            setting.UniqueBundleName = true;
            setting.ShowPackageView = true;

            // ── 统一主包 DefaultPackage（启用可寻址，按文件名寻址） ─────────
            // 运行时 BootController / YooAssetPatchPipeline / UnityAssetRuntime 统一初始化并查询 DefaultPackage；
            // 启用 EnableAddressable 后，AddressByFileName 才生效（例如 "LobbyScene"、"hotupdate-manifest"、"AIFramework.Core.dll"）。
            var mainPackage = new AssetBundleCollectorPackage
            {
                PackageName = MainPackageName,
                PackageDesc = "主包：热更场景、UI 预制体与 HybridCLR 热更字节",
                EnableAddressable = true,
                SupportExtensionless = true,
                IncludeAssetGUID = false,
                AutoCollectShaders = false
            };

            // 1. 热更场景组：排除 AOT 唯一内置的 BootScene.unity，其余场景逐个成包便于单卡带增量热更
            AssetBundleCollectorGroup sceneGroup = CreateHotUpdateSceneGroup();
            if (sceneGroup.Collectors.Count > 0)
            {
                mainPackage.Groups.Add(sceneGroup);
            }

            // 2. UI 预制体组：每个 prefab 单独成包，改一个界面只需重下它自己（空目录时跳过避免空收集器告警）
            if (FolderHasAssets(PrefabFolder, "t:Prefab"))
            {
                mainPackage.Groups.Add(CreateGroup(
                    "UI", "UI 预制体与界面资源", "ui",
                    new List<string> { PrefabFolder }, packSeparately: true, filterRule: nameof(CollectPrefab)));
            }

            // 3. HybridCLR 热更字节组：收集 Assets/HotUpdateBytes 下的 hotupdate-manifest.json、*.dll.bytes 与 AOT/*.dll.bytes
            // 在 ScriptableBuildPipeline 下它们以 TextAsset 打包，兼容 EditorSimulate / Offline / Host / WebGL 全模式。
            if (AssetDatabase.IsValidFolder(HotUpdateBytesFolder) && FolderHasAssets(HotUpdateBytesFolder, "t:TextAsset"))
            {
                mainPackage.Groups.Add(CreateGroup(
                    "HotUpdate", "HybridCLR 热更程序集与 AOT 补充元数据", "hotupdate",
                    new List<string> { HotUpdateBytesFolder }, packSeparately: false, filterRule: nameof(CollectAll)));
            }

            setting.Packages.Add(mainPackage);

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

        /// <summary>batchmode 入口：生成配置 + 构建全部包。退出码 0 表示成功。</summary>
        public static int BuildFromCommandLine()
        {
            try
            {
                bool ok = BuildAllPackages(AIFramework.Adapters.Unity.HotUpdateEntry.Version);
                Debug.Log(ok ? "[YooAsset] 全部资源包构建完成" : "[YooAsset] 有资源包构建失败");
                return ok ? 0 : 2;
            }
            catch (Exception exception)
            {
                Debug.LogError("[YooAsset] 构建异常：" + exception);
                return 3;
            }
        }

        [MenuItem("AIFramework/资源/生成收集规则并构建全部包", priority = 60)]
        public static void BuildFromMenu()
        {
            bool ok = BuildAllPackages(AIFramework.Adapters.Unity.HotUpdateEntry.Version);
            EditorUtility.DisplayDialog(
                "YooAsset",
                ok ? "全部资源包构建完成，已拷入 StreamingAssets。" : "有资源包构建失败，详见 Console。",
                "好");
        }

        /// <summary>
        /// 构建全部资源包并拷进 <c>StreamingAssets</c>（首包内容随之包发布）。
        /// <para>
        /// <b>为什么必须拷进 StreamingAssets</b>：Player 里 <c>OfflinePlayMode</c> 读的是
        /// <c>StreamingAssets/yoo/&lt;Package&gt;/</c>；不拷就会出现实测过的
        /// <c>BuildinCatalog.bytes 404</c>，启动直接卡在资源初始化。
        /// </para>
        /// </summary>
        public static bool BuildAllPackages(string packageVersion)
        {
            AssetBundleCollectorSetting setting = CreateOrUpdateCollectorSetting();

            bool allOk = true;
            foreach (AssetBundleCollectorPackage package in setting.Packages)
            {
                if (!HasAnyAsset(package))
                {
                    Debug.LogWarning("[YooAsset] 跳过空包 " + package.PackageName
                        + "（收集路径下没有可打包资源）");
                    continue;
                }

                allOk &= BuildOnePackage(package.PackageName, packageVersion);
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

        /// <summary>构建单个包。返回是否成功。</summary>
        public static bool BuildOnePackage(string packageName, string packageVersion)
        {
            var buildParameters = new ScriptableBuildParameters
            {
                BuildOutputRoot = AssetBundleBuilderHelper.GetDefaultBuildOutputRoot(),
                BuildinFileRoot = AssetBundleBuilderHelper.GetStreamingAssetsRoot(),
                BuildPipeline = EBuildPipeline.ScriptableBuildPipeline.ToString(),
                BuildBundleType = (int)EBuildBundleType.AssetBundle,
                BuildTarget = EditorUserBuildSettings.activeBuildTarget,
                PackageName = packageName,
                PackageVersion = string.IsNullOrWhiteSpace(packageVersion) ? "0.1.0" : packageVersion,
                EnableSharePackRule = true,
                VerifyBuildingResult = true,
                FileNameStyle = EFileNameStyle.HashName,
                // 必须让 YooAsset 自己产出并拷贝首包文件：
                // Player 的 OfflinePlayMode 要读 StreamingAssets/yoo/<Package>/BuildinCatalog.bytes，
                // 设为 None 时这个文件根本不会生成，实测表现就是启动 404。
                BuildinFileCopyOption = EBuildinFileCopyOption.ClearAndCopyAll,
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
                UnityEditor.EditorUserBuildSettings.activeBuildTarget.ToString(),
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

            // 首包文件由 YooAsset 自己按 BuildinFileCopyOption 拷进 StreamingAssets，
            // 这里不再手工拷贝：手抄一遍会与它的目录布局（BuildinCatalog.bytes + 哈希 bundle）冲突。
            Debug.Log("[YooAsset] 构建成功 " + packageName + " → " + result.OutputPackageDirectory);
            return true;
        }
    }
}
