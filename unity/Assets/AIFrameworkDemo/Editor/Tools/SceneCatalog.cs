#nullable enable
using System;
using System.Collections.Generic;
using AIFramework.Adapters.Unity;
using AIFramework.Adapters.Unity.Battle;
using AIFramework.Adapters.Unity.Lobby;
using UnityEngine;

namespace AIFramework.Demo.Editor
{
    /// <summary>
    /// <b>演示场景的唯一事实来源</b>：场景名、资产路径、该场景的控制组件、是否需要 Canvas、
    /// 以及"怎么建它"的入口，全部只在这里写一次。
    /// <para>
    /// <b>为什么必须收敛</b>：在此之前同一份场景清单被抄了四遍——
    /// <list type="bullet">
    /// <item><c>GenerateAllScenes</c> 逐行调 <c>All</c> 里登记的每个 <c>XxxSceneBuilder.Create...</c>（条目数以数组为准）；</item>
    /// <item><c>SceneVerifier</c> 逐行 <c>new SceneExpectation(path, typeof(XxxController))</c>；</item>
    /// <item><c>BootSceneBuilder.AddScenesToBuildSettings</c> 逐行 <c>AddIfSceneExists(scenes, XxxPath)</c>；</item>
    /// <item><c>OneClickTools</c> 硬编码"场景数 ≥ 21"。</item>
    /// </list>
    /// 加一个玩法要改四处，漏一处就出现"生成了但没校验""校验了但没进构建清单"这类不对称状态，
    /// 而这类缺陷在生成脚本里是静默的：脚本照样打印"完成"。收敛成一张表后，
    /// 新增场景只需在 <see cref="All"/> 里加一条，四个消费方自动跟上。
    /// </para>
    /// <para>
    /// <b>为什么把建场景方法也放进来</b>：如果只收敛"清单"而建场景仍是一串手写调用，
    /// 那么"表里有这条、却没人建它"仍然可能发生。把 <see cref="SceneEntry.Build"/> 一并绑上，
    /// 表和执行就再也分不开了——想加场景就必须给它一个建法，否则编译不过。
    /// </para>
    /// <para>
    /// <b>顺序即语义</b>：<see cref="All"/> 的数组顺序同时决定 Build Settings 的索引顺序
    /// （<c>BootScene</c> 必须在 0，<c>SceneManager.LoadScene</c> 按索引启动才不会错）。
    /// 改动顺序前先想清楚这一点。
    /// </para>
    /// </summary>
    public static class SceneCatalog
    {
        /// <summary>场景资产所在目录（所有演示场景都在这里）。</summary>
        public const string SceneFolder = "Assets/AIFrameworkDemo/Scenes";

        /// <summary>
        /// 一条场景登记。<see cref="Build"/> 是该场景的生成入口，
        /// <see cref="ControllerType"/> 是装配校验时要求"场景里必须存在的组件"。
        /// </summary>
        public sealed class SceneEntry
        {
            /// <summary>登记一条场景。</summary>
            /// <param name="name">场景名（不含 <c>.unity</c>），必须与文件名一致——<c>LoadScene(名字)</c> 只认这个名字。</param>
            /// <param name="controllerType">该场景必须挂载的控制组件类型。</param>
            /// <param name="build">生成该场景的方法。</param>
            /// <param name="requiresCanvas">该场景是否必须带 Canvas（纯 3D 场景为 <c>false</c>）。</param>
            public SceneEntry(string name, Type controllerType, Action build, bool requiresCanvas = true)
            {
                if (name == null)
                {
                    throw new ArgumentNullException(nameof(name));
                }

                if (controllerType == null)
                {
                    throw new ArgumentNullException(nameof(controllerType));
                }

                if (build == null)
                {
                    throw new ArgumentNullException(nameof(build));
                }

                Name = name;
                ControllerType = controllerType;
                Build = build;
                RequiresCanvas = requiresCanvas;
            }

            /// <summary>场景名（不含后缀）。</summary>
            public string Name { get; }

            /// <summary>场景资产相对路径，例如 <c>Assets/AIFrameworkDemo/Scenes/LobbyScene.unity</c>。</summary>
            public string AssetPath
            {
                get { return SceneFolder + "/" + Name + ".unity"; }
            }

            /// <summary>该场景必须挂载的控制组件类型。</summary>
            public Type ControllerType { get; }

            /// <summary>生成该场景的方法。</summary>
            public Action Build { get; }

            /// <summary>是否要求场景里存在 Canvas。</summary>
            public bool RequiresCanvas { get; }
        }

        /// <summary>
        /// 全部演示场景，<b>顺序即 Build Settings 索引顺序</b>。
        /// <para>
        /// 新增玩法场景时：先写 <c>XxxSceneBuilder</c>，再在这里加一条，
        /// 生成清单、装配校验、Build Settings、一键工具的计数会同时生效，不需要改别处。
        /// </para>
        /// </summary>
        public static readonly SceneEntry[] All =
        {
            // 启动场景必须排第一：Build Settings 索引 0 是"按 Play 后自动加载"的那个，且只挂纯 AOT 组件。
            new SceneEntry("BootScene", typeof(AIFramework.Boot.AOT.BootController), BootSceneBuilder.CreateBootScene, requiresCanvas: false),
            new SceneEntry("LobbyScene", typeof(LobbyController), LobbySceneBuilder.CreateLobbyScene),
            new SceneEntry("CardBattleScene", typeof(CardBattleController), CardBattleSceneBuilder.CreateCardBattleScene),
            new SceneEntry("Match3Scene", typeof(Match3Controller), Match3SceneBuilder.CreateMatch3Scene),
            new SceneEntry("TowerDefenseScene", typeof(TowerDefenseController), TowerDefenseSceneBuilder.CreateTowerDefenseScene),
            new SceneEntry("ArenaScene", typeof(ArenaController), ArenaSceneBuilder.CreateArenaScene),
            new SceneEntry("IdleScene", typeof(IdlePanelController), IdleSceneBuilder.CreateIdleScene),
            new SceneEntry("GachaScene", typeof(GachaPanelController), GachaSceneBuilder.CreateGachaScene),
            new SceneEntry("PuzzleScene", typeof(PuzzleController), PuzzleSceneBuilder.CreatePuzzleScene),
            new SceneEntry("MineSweeperScene", typeof(MineSweeperBootstrap), MineSweeperSceneBuilder.CreateMineSweeperScene),
            new SceneEntry("TetrisScene", typeof(TetrisController), TetrisSceneBuilder.CreateTetrisScene),
            new SceneEntry("AutoChessScene", typeof(AutoChessController), AutoChessSceneBuilder.CreateAutoChessScene),
            new SceneEntry("RhythmScene", typeof(RhythmController), RhythmSceneBuilder.CreateRhythmScene),
            new SceneEntry("BulletHellScene", typeof(BulletHellController), BulletHellSceneBuilder.CreateBulletHellScene),
            new SceneEntry("RunnerScene", typeof(RunnerController), RunnerSceneBuilder.CreateRunnerScene),
            new SceneEntry("PlatformerScene", typeof(PlatformerController), PlatformerSceneBuilder.CreatePlatformerScene),
            new SceneEntry("RoguelikeScene", typeof(RoguelikeController), RoguelikeSceneBuilder.CreateRoguelikeScene),
            new SceneEntry("BoardGameScene", typeof(BoardGameController), BoardGameSceneBuilder.CreateBoardGameScene),
            new SceneEntry("TacticsScene", typeof(TacticsController), TacticsSceneBuilder.CreateTacticsScene),
            new SceneEntry("MergeScene", typeof(MergePanelController), MergeSceneBuilder.CreateMergeScene),
            new SceneEntry("AsyncPvpScene", typeof(AsyncPvpPanelController), AsyncPvpSceneBuilder.CreateAsyncPvpScene),
            new SceneEntry("TycoonScene", typeof(TycoonPanelController), TycoonSceneBuilder.CreateTycoonScene),
            new SceneEntry("IdleRpgScene", typeof(IdleRpgPanelController), IdleRpgSceneBuilder.CreateIdleRpgScene),

            // DemoScene 是 Realtime 最小演示 + 调试 HUD，不参与启动链路，
            // 但它必须排在 Monopoly / VisualNovel 之前：Build Settings 的索引顺序已被
            // HostSmokeTests.BuildSettings_ContainsAllDemoScenes_InOrder 固化，
            // 这里的数组顺序就是那条测试的期望值。调整顺序时两处要一起改，否则真机会红。
            new SceneEntry("DemoScene", typeof(AIFrameworkBehaviour), DemoSceneBuilder.CreateDemoScene),

            new SceneEntry("MonopolyScene", typeof(MonopolyController), MonopolySceneBuilder.CreateMonopolyScene),
            new SceneEntry("VisualNovelScene", typeof(VisualNovelController), VisualNovelSceneBuilder.CreateVisualNovelScene),
        };

        /// <summary>场景总数（供"至少这么多场景"这类健康检查引用，避免再把数字写死在别处）。</summary>
        public static int Count
        {
            get { return All.Length; }
        }

        /// <summary>按场景名查登记；找不到返回 <c>null</c>（调用方自己决定是抛还是降级）。</summary>
        /// <param name="name">场景名（不含后缀）。</param>
        /// <returns>登记项，未登记时为 <c>null</c>。</returns>
        public static SceneEntry? Find(string name)
        {
            if (name == null)
            {
                return null;
            }

            for (int i = 0; i < All.Length; i++)
            {
                if (string.Equals(All[i].Name, name, StringComparison.Ordinal))
                {
                    return All[i];
                }
            }

            return null;
        }

        /// <summary>按 Build Settings 索引取登记项；越界抛异常（索引语义必须明确，不能静默返回 null）。</summary>
        /// <param name="index">索引，<c>0..Count-1</c>。</param>
        /// <returns>登记项。</returns>
        /// <exception cref="ArgumentOutOfRangeException">索引越界。</exception>
        public static SceneEntry At(int index)
        {
            if (index < 0 || index >= All.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(index), "场景索引越界：" + index);
            }

            return All[index];
        }

        /// <summary>按顺序执行全部场景的生成方法。</summary>
        /// <param name="log">每建完一个场景的回调；传 <c>null</c> 表示不报告。</param>
        public static void BuildAll(Action<string>? log = null)
        {
            for (int i = 0; i < All.Length; i++)
            {
                SceneEntry entry = All[i];
                entry.Build();
                if (log != null)
                {
                    log(entry.Name);
                }
            }
        }
    }
}
