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
        private const string PrefabFolder = "Assets/AIFrameworkDemo/Prefabs";
        private const string BuildinRoot = "Assets/StreamingAssets";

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

            // ── 主包：全部场景 ───────────────────────────────────────────
            var mainPackage = new AssetBundleCollectorPackage
            {
                PackageName = MainPackageName,
                PackageDesc = "主包：演示场景与随包资源",
                EnableAddressable = false,
                IncludeAssetGUID = false,
                AutoCollectShaders = false
            };
            mainPackage.Groups.Add(CreateGroup(
                "Scenes", "全部游戏场景", "scenes",
                new List<string> { SceneFolder }, packSeparately: false));

            // ── UI 包：prefab 与贴图 ─────────────────────────────────────
            var uiPackage = new AssetBundleCollectorPackage
            {
                PackageName = UiPackageName,
                PackageDesc = "UI 包：prefab/贴图，独立热更",
                EnableAddressable = false,
                IncludeAssetGUID = false,
                AutoCollectShaders = false
            };
            uiPackage.Groups.Add(CreateGroup(
                "UI", "UI 预制体与界面资源", "ui",
                new List<string> { PrefabFolder }, packSeparately: true));

            setting.Packages.Add(mainPackage);
            setting.Packages.Add(uiPackage);

            EditorUtility.SetDirty(setting);
            AssetDatabase.SaveAssets();

            return setting;
        }

        /// <summary>
        /// 建一个收集组。
        /// </summary>
        /// <param name="packSeparately">
        /// UI 传 <c>true</c>：每个 prefab 单独成包，改一个 prefab 只需重下它自己；
        /// 场景传 <c>false</c>：按目录成包，避免把 25 个场景拆成 25 个下载单元。
        /// </param>
        private static AssetBundleCollectorGroup CreateGroup(
            string name, string desc, string tag, IReadOnlyList<string> folders, bool packSeparately)
        {
            var group = new AssetBundleCollectorGroup
            {
                GroupName = name,
                GroupDesc = desc,
                AssetTags = tag
            };

            string packRule = packSeparately ? nameof(PackSeparately) : nameof(PackDirectory);

            // UI 包只收 prefab：用 CollectPrefab 而不是 CollectAll，
            // 免得目录里混进 .cs/.meta 之类的东西被打成资源。
            string filterRule = packSeparately ? nameof(CollectPrefab) : nameof(CollectAll);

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
                bool ok = BuildAllPackages("0.1.0");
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
            bool ok = BuildAllPackages("0.1.0");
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
                // 空包不算失败：UI 包在 prefab 还没迁过来时必然是空的，
                // 而 YooAsset 对空包直接抛 ErrorCode202。这里跳过并留一条明确的提示，
                // 免得"UI 还没做"被当成"构建坏了"。
                if (!HasAnyAsset(package))
                {
                    Debug.LogWarning("[YooAsset] 跳过空包 " + package.PackageName
                        + "（收集路径下没有可打包资源；UI 迁移完成后会自动参与构建）");
                    continue;
                }

                allOk &= BuildOnePackage(package.PackageName, packageVersion);
            }

            return allOk;
        }

        /// <summary>检查这个包的收集器是否真的能收到至少一个资源。</summary>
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

                    if (!AssetDatabase.IsValidFolder(collector.CollectPath))
                    {
                        continue;
                    }

                    string[] guids = AssetDatabase.FindAssets("t:Object", new[] { collector.CollectPath });
                    if (guids.Length > 0)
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
