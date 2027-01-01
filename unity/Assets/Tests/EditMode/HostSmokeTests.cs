using System.Collections.Generic;
using System.IO;
using AIFramework.Adapters.Unity;
using AIFramework.Adapters.Unity.Demo;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Localization;
using AIFramework.Contracts.Meta;
using AIFramework.Contracts.Services;
using AIFramework.Contracts.Numerics;
using AIFramework.Core.Save;
using AIFramework.Demo.Editor;
using AIFramework.Features.DailySignIn;
using AIFramework.Features.Gacha;
using AIFramework.Features.Localization;
using AIFramework.Features.Mail;
using AIFramework.Features.Quest;
using AIFramework.Features.SeasonPass;
using AIFramework.Features.Shop;
using AIFramework.Kernel.Realtime;
using NUnit.Framework;

namespace AIFramework.Tests.EditMode
{
    /// <summary>
    /// Unity 侧 EditMode 测试：在真实引擎环境里验证"装配 → 切片 → 内核"链路。
    /// <para>
    /// 这些用例跑在 <c>Unity -batchmode -runTests -testPlatform EditMode</c> 下，
    /// 覆盖的是纯 .NET 单测覆盖不到的部分：<c>StreamingAssets</c> 表加载、Unity 时间/随机端口、
    /// <c>persistentDataPath</c> 存档、以及 <c>Prefab/MonoBehaviour</c> 之外的真实运行环境。
    /// </para>
    /// </summary>
    public sealed class HostSmokeTests
    {
        private const string TestStorageDir = "aiframework-editmode-tests";

        private static AIFrameworkUnityHost CreateHost()
        {
            var host = AIFrameworkDemoCompositionRoot.CreateHost(new AIFrameworkHostOptions
            {
                StorageSubDirectory = TestStorageDir + System.Guid.NewGuid().ToString("N")
            });
            host.Initialize();
            return host;
        }

        [Test]
        public void GeneratedCatalog_InstallsBaselineAndCreatesIndependentPhases()
        {
            using AIFrameworkUnityHost host = CreateHost();
            foreach (GameplayCartridgeId id in new[]
                     {
                         GameplayCartridgeId.Turn,
                         GameplayCartridgeId.Realtime,
                         GameplayCartridgeId.MineSweeper
                     })
                Assert.IsTrue(host.Cartridges.IsRegistered(id), id.Value);
            Assert.IsTrue(host.Modules.IsInstalled("Feature.Gacha"));
            Assert.IsTrue(host.Modules.IsInstalled("Feature.Shop"));
            var first = UnityKernelFactory.CreateDefaultPhases();
            var second = UnityKernelFactory.CreateDefaultPhases();
            Assert.Greater(first.Count, 0);
            Assert.AreNotSame(first[0], second[0]);
        }

        [Test]
        public void Host_Initializes_AndLoadsAllSlices()
        {
            using AIFrameworkUnityHost host = CreateHost();

            Assert.IsTrue(host.IsInitialized, "宿主未完成装配。");
            Assert.IsTrue(host.SignInAvailable, "签到切片缺表：TbSignInReward.bin 应位于 StreamingAssets/AIFrameworkDemo/。");
            Assert.IsTrue(host.ShopAvailable, "商店切片缺表：TbShopItem.bin。");
            Assert.IsTrue(host.QuestAvailable, "任务切片缺表：TbQuest.bin。");
            Assert.IsTrue(host.MailAvailable, "邮件切片缺表：TbMail.bin。");
            Assert.IsNotNull(host.LobbySave, "大厅存档服务未装配。");
        }

        [Test]
        public void SignIn_RetroactiveRewardRejected_PreservesCardInHostLedger()
        {
            using AIFrameworkUnityHost host = CreateHost();
            int reward = MetaItemIds.SignInRewardBase + 1;
            int cardBefore = host.Inventory.GetCount(9001);
            host.Bus.Send(new GrantItemCommand(9001, 1, 1));
            host.Bus.Send(new GrantItemCommand(reward, int.MaxValue - host.Inventory.GetCount(reward), 1));
            Assert.AreEqual(int.MaxValue, host.Inventory.GetCount(reward));
            host.Bus.Send(new RetroactiveSignInCommand(host.SignIn.TodayDayIndex));
            Assert.AreEqual(cardBefore + 1, host.Inventory.GetCount(9001));
            Assert.AreEqual(0, host.SignIn.Snapshot.ClaimedCount);
        }

        [Test]
        public void MinimalHost_DoesNotReadOrReplaceDemoLobbySave()
        {
            using var host = new AIFrameworkUnityHost(new AIFrameworkHostOptions
            {
                StorageSubDirectory = "minimal-" + System.Guid.NewGuid().ToString("N")
            });
            string key = new SaveService(host.Storage, "lobby").Key(0);
            byte[] unrelated = { 1, 2, 3, 4, 5 };
            host.Storage.Write(key, unrelated);
            try
            {
                host.Initialize();
                Assert.IsTrue(host.IsInitialized);
                Assert.IsNull(host.LobbySave);
                Assert.Throws<System.InvalidOperationException>(() =>
                    host.Bus.Query<InventoryQueryRequest, InventorySnapshot>(new InventoryQueryRequest(1)));
                Assert.Throws<System.InvalidOperationException>(() =>
                    host.Bus.Query<RedDotQueryRequest, RedDotSnapshot>(new RedDotQueryRequest(RedDotNodeIds.Mail)));
                CollectionAssert.AreEqual(unrelated, host.Storage.Read(key));
            }
            finally
            {
                host.Storage.Delete(key);
            }
        }

        [Test]
        public void SignIn_Claim_GrantsRewardIntoLedger()
        {
            using AIFrameworkUnityHost host = CreateHost();

            // 夹具第 1 天的奖励是 SignInRewardBase + 1（=1001），见 tools/fixtures。
            int rewardItemId = MetaItemIds.SignInRewardBase + 1;
            int before = host.Inventory.GetCount(rewardItemId);
            var presenter = new SignInPresenter(host.SignIn, host.SignInView);

            presenter.Refresh();
            Assert.AreEqual(7, host.SignInSlots.Count, "签到应渲染 7 格。");

            // 通过视图事件模拟"点领取"，走的是真实 Presenter → Handler → 总线链路。
            host.SignInView.SimulateClaimClicked();
            presenter.Refresh();

            int after = host.Inventory.GetCount(rewardItemId);
            Assert.Greater(after, before, "领取后道具数量没有增加。");

            presenter.Dispose();
        }

        [Test]
        public void Shop_Purchase_ConsumesGoldAndGrantsItem()
        {
            using AIFrameworkUnityHost host = CreateHost();

            var catalogQuery = new ShopCatalogQueryRequest();
            ShopCatalogSnapshot catalog = host.Bus.Query<ShopCatalogQueryRequest, ShopCatalogSnapshot>(in catalogQuery);
            Assert.Greater(catalog.Items.Count, 0, "商店目录为空。");

            ShopItemDef first = catalog.Items[0];
            int goldBefore = host.Inventory.GetCount(MetaItemIds.Gold);
            Assert.GreaterOrEqual(goldBefore, first.PriceCount, "演示初始金币应足够买第一件商品。");

            var buy = new BuyShopItemCommand(first.ItemId, 1);
            host.Bus.Send(in buy);

            Assert.AreEqual(goldBefore - first.PriceCount, host.Inventory.GetCount(MetaItemIds.Gold), "扣款金额不对。");
            Assert.AreEqual(1, host.Inventory.GetCount(first.ItemId), "商品未入账。");
        }

        [Test]
        public void Inventory_PersistsAcrossHostRestart_AndRefusesToOverwriteCorruptSave()
        {
            string storageDir = TestStorageDir + "-persist-" + System.Guid.NewGuid().ToString("N");
            using (var first = AIFrameworkDemoCompositionRoot.CreateHost(new AIFrameworkHostOptions
            {
                StorageSubDirectory = storageDir
            }))
            {
                first.Initialize();
                Assert.AreEqual(1000, first.Inventory.GetCount(MetaItemIds.Gold), "新档默认金币应为 1000。");
                var consume = new ConsumeItemCommand(MetaItemIds.Gold, 100, 0);
                first.Bus.Send(in consume);
                Assert.AreEqual(900, first.Inventory.GetCount(MetaItemIds.Gold));
            }

            using (var second = AIFrameworkDemoCompositionRoot.CreateHost(new AIFrameworkHostOptions
            {
                StorageSubDirectory = storageDir
            }))
            {
                second.Initialize();
                Assert.AreEqual(900, second.Inventory.GetCount(MetaItemIds.Gold), "重启后应恢复已提交余额。");
            }

            using (var broken = AIFrameworkDemoCompositionRoot.CreateHost(new AIFrameworkHostOptions
            {
                StorageSubDirectory = storageDir
            }))
            {
                var save = new SaveService(broken.Storage, "lobby");
                byte[] corrupt = { 1, 2, 3, 4, 5 };
                broken.Storage.Write(save.Key(0), corrupt);
                Assert.Throws<InvalidDataException>(() => broken.Initialize());
                CollectionAssert.AreEqual(corrupt, broken.Storage.Read(save.Key(0)), "坏档不得被覆盖。");
            }
        }

        [Test]
        public void Gacha_Draw_CommitsTransaction_AndPersistsAcrossRestart()
        {
            string storageDir = TestStorageDir + "-gacha-" + System.Guid.NewGuid().ToString("N");
            int itemId;
            using (var first = AIFrameworkDemoCompositionRoot.CreateHost(new AIFrameworkHostOptions
            {
                StorageSubDirectory = storageDir
            }))
            {
                first.Initialize();
                Assert.IsTrue(first.GachaAvailable, "抽卡切片未装配。");
                int goldBefore = first.Inventory.GetCount(MetaItemIds.Gold);
                Assert.AreEqual(1000, goldBefore);

                first.Bus.Send(new DrawGachaCommand(1));

                Assert.AreEqual(900, first.Inventory.GetCount(MetaItemIds.Gold));
                Assert.IsNotNull(first.Gacha.LastResult);
                itemId = first.Gacha.LastResult!.Items[0].ItemId;
                Assert.AreEqual(1, first.Inventory.GetCount(itemId));
            }

            using (var second = AIFrameworkDemoCompositionRoot.CreateHost(new AIFrameworkHostOptions
            {
                StorageSubDirectory = storageDir
            }))
            {
                second.Initialize();
                Assert.AreEqual(900, second.Inventory.GetCount(MetaItemIds.Gold));
                Assert.AreEqual(1, second.Inventory.GetCount(itemId));
            }
        }

        [Test]
        public void Quest_RejectedGrantKeepsClaimAndRedDotUntilSuccessfulRetry()
        {
            using AIFrameworkUnityHost host = CreateHost();
            QuestViewData First() => host.Bus.Query<QuestListQueryRequest, QuestListSnapshot>(
                new QuestListQueryRequest()).Quests[0];
            int Badges() => host.Bus.Query<RedDotQueryRequest, RedDotSnapshot>(
                new RedDotQueryRequest(RedDotNodeIds.Quest)).Count;
            var quest = First();
            for (int i = 0; i < quest.TargetCount; i++)
                host.PublishGameFinished(GameSessionId.None, GameplayCartridgeId.Turn, 1, true);
            int before = Badges();
            Assert.Greater(before, 0);
            int item = quest.RewardItemId;
            host.Bus.Send(new GrantItemCommand(item, int.MaxValue - host.Inventory.GetCount(item), 1));
            var claim = new ClaimQuestRewardCommand(quest.QuestId);
            host.Bus.Send(claim);
            Assert.IsFalse(First().Claimed);
            Assert.AreEqual(before, Badges());

            host.Bus.Send(new ConsumeItemCommand(item, quest.RewardCount, 1));
            host.Bus.Send(claim);
            host.Bus.Send(claim);
            Assert.IsTrue(First().Claimed);
            Assert.AreEqual(before - 1, Badges());
            Assert.AreEqual(int.MaxValue, host.Inventory.GetCount(item));
        }

        [Test]
        public void Quest_Progresses_FromGameFinishedEvent()
        {
            using AIFrameworkUnityHost host = CreateHost();

            var before = new QuestListQueryRequest();
            QuestListSnapshot snapshot = host.Bus.Query<QuestListQueryRequest, QuestListSnapshot>(in before);
            Assert.Greater(snapshot.Quests.Count, 0, "任务表为空。");

            int progressBefore = snapshot.Quests[0].Progress;

            host.PublishGameFinished(
                GameSessionId.None,
                GameplayCartridgeId.Turn,
                1,
                isVictory: true);

            var after = new QuestListQueryRequest();
            QuestListSnapshot updated = host.Bus.Query<QuestListQueryRequest, QuestListSnapshot>(in after);
            Assert.AreEqual(progressBefore + 1, updated.Quests[0].Progress, "任务进度没有因战斗结束而推进。");
        }

        [Test]
        public void Mail_RejectedGrantCannotConsumeUnreadMailOrRedDot()
        {
            using AIFrameworkUnityHost host = CreateHost();
            MailViewData First() => host.Bus.Query<MailListQueryRequest, MailListSnapshot>(
                new MailListQueryRequest()).Mails[0];
            int Badges() => host.Bus.Query<RedDotQueryRequest, RedDotSnapshot>(
                new RedDotQueryRequest(RedDotNodeIds.Mail)).Count;
            var mail = First();
            int item = mail.RewardItemId;
            int before = Badges();
            Assert.Greater(before, 0);
            host.Bus.Send(new GrantItemCommand(item, int.MaxValue - host.Inventory.GetCount(item), 1));
            var claim = new ClaimMailCommand(mail.MailId);
            host.Bus.Send(claim);
            Assert.AreEqual(MailState.Unread, First().State);
            Assert.AreEqual(before, Badges());
            host.Bus.Send(new ConsumeItemCommand(item, mail.RewardCount, 1));
            host.Bus.Send(claim);
            Assert.AreEqual(MailState.Claimed, First().State);
            Assert.AreEqual(before - 1, Badges());
            Assert.AreEqual(int.MaxValue, host.Inventory.GetCount(item));
        }

        [Test]
        public void DemoSeason_ExpiresAgainstHostClockWithoutExtendingOnQuery()
        {
            using AIFrameworkUnityHost host = CreateHost();
            SeasonPassSnapshot Snapshot() => host.Bus.Query<SeasonPassQueryRequest, SeasonPassSnapshot>(
                new SeasonPassQueryRequest());
            var active = Snapshot();
            Assert.IsFalse(active.IsExpired);
            host.Time.SetUtcOverride(host.Time.UtcNow.AddDays(8));
            host.Bus.Send(new ClaimSeasonRewardCommand(active.Items[0].Level, false));
            var expired = Snapshot();
            Assert.IsTrue(expired.IsExpired);
            Assert.AreEqual(0, expired.ClaimableCount);
            Assert.IsFalse(expired.Items[0].FreeClaimed);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SeasonPass_RejectedGrantLeavesTrackAvailable(bool paid)
        {
            using AIFrameworkUnityHost host = CreateHost();
            SeasonPassSnapshot Snapshot() => host.Bus.Query<SeasonPassQueryRequest, SeasonPassSnapshot>(
                new SeasonPassQueryRequest());
            if (paid) host.Bus.Send(new UnlockPaidTrackCommand());
            var row = Snapshot().Items[0];
            if (!row.Unlocked) host.Bus.Send(new AddSeasonXpCommand(row.RequiredXp));
            int item = paid ? row.PaidItemId : row.FreeItemId;
            Assert.Greater(item, 0);
            int before = Snapshot().ClaimableCount;
            Assert.Greater(before, 0);
            host.Bus.Send(new GrantItemCommand(item, int.MaxValue - host.Inventory.GetCount(item), 1));
            var claim = new ClaimSeasonRewardCommand(row.Level, paid);
            host.Bus.Send(claim);
            Assert.AreEqual(before, Snapshot().ClaimableCount);
            host.Bus.Send(new ConsumeItemCommand(item, paid ? row.PaidCount : row.FreeCount, 1));
            host.Bus.Send(claim);
            Assert.AreEqual(before - 1, Snapshot().ClaimableCount);
            Assert.AreEqual(int.MaxValue, host.Inventory.GetCount(item));
        }

        [Test]
        public void Mail_Inbox_LoadsFromSubTable()
        {
            using AIFrameworkUnityHost host = CreateHost();

            var query = new MailListQueryRequest();
            MailListSnapshot inbox = host.Bus.Query<MailListQueryRequest, MailListSnapshot>(in query);

            Assert.Greater(inbox.Mails.Count, 0, "邮件表为空。");
            Assert.AreEqual(MailState.Unread, inbox.Mails[0].State, "首封邮件应是未读状态。");
        }

        [Test]
        public void Localization_SwitchesLanguage_AndFallsBackToKey()
        {
            using AIFrameworkUnityHost host = CreateHost();

            Assert.IsTrue(host.LocalizationAvailable, "本地化切片缺表：TbLocalization.bin。");

            // 成就切片：TbAchievement.bin 必须装配成功（表缺失会被静默降级，这里要把它暴露出来）。
            Assert.IsTrue(host.AchievementAvailable, "成就切片缺表：TbAchievement.bin。");

            // 赛季通行证：TbSeasonPass.bin 必须装配成功（表缺失会被静默降级）。
            Assert.IsTrue(host.SeasonPassAvailable, "赛季通行证缺表：TbSeasonPass.bin。");

            // 新手引导：TbGuideStep.bin 必须装配成功。
            Assert.IsTrue(host.GuideAvailable, "新手引导缺表：TbGuideStep.bin。");

            // A/B 实验表必须装配成功；账号会话必须能静默登录（假后端）。
            Assert.IsTrue(host.ExperimentAvailable, "A/B 实验缺表：TbExperiment.bin。");
            Assert.IsTrue(host.Account.EnsureSignedIn().IsSuccess, "游客静默登录应成功。");
            Assert.IsNotNull(host.ToastPresenter, "Toast 表现层必须已装配。");

            // 限时礼包表必须装配；社交假后端要能赠送/领取（本地模拟）。
            Assert.IsTrue(host.LimitedOfferAvailable, "限时礼包缺表：TbLimitedOffer.bin。");

            // 语音字幕表必须装配；迁移服务必须可构造（游客档缺失时返回失败而不是抛）。
            Assert.IsTrue(host.VoiceOverAvailable, "语音字幕缺表：TbVoiceLine.bin。");
            Assert.IsNotNull(host.SaveMigration, "存档迁移服务必须已装配。");
            Assert.Greater(host.Friends.Social.GetFriends().Length, 0, "假社交后端应至少有 1 个好友。");

            // 推送：假后端能授权、登记 token、排一条每日提醒。
            Assert.AreEqual(PushPermissionState.Granted, host.Push.RequestPermission(), "假推送后端应直接授权。");
            Assert.AreEqual(PushRegisterResult.Success, host.PushScheduler.EnsureRegistered("editmode-token-1"), "推送 token 登记应成功。");
            Assert.IsTrue(host.PushScheduler.ScheduleDaily(1, "体力已满", "回来看看吧", 9, 0), "每日提醒应排期成功。");

            // 错误上报：聚合器必须在；上报一条后待发队列应为 1，flush 成功后清零。
            host.ErrorReporter.Report(ErrorReportLevel.Warning, "editmode.probe", "host smoke");
            Assert.AreEqual(1, host.ErrorReporter.PendingCount, "上报一条后待发队列应为 1。");
            Assert.IsTrue(host.ErrorReporter.TryFlush(), "假上报通道应能 flush 成功。");
            Assert.AreEqual(0, host.ErrorReporter.PendingCount, "flush 成功后待发队列应清空。");
            // 领取/赠送按 UTC 日落盘（同机器同一天重跑会 AlreadyClaimed），所以只断言后端可用，
            // 不断言"今天还能领"——那会变成与运行时段相关的 flaky 测试。
            Assert.IsTrue(host.Friends.Social.IsAvailable, "假社交后端应可用。");

            // 广告端口：未接真实 SDK 时必须如实不可用。
            Assert.IsFalse(host.Ads.IsAvailable, "广告端口未接 SDK，IsAvailable 必须是 false。");

            // IAP 端口：本地假商店无后端时如实不可用，有存储后端才可用。
            Assert.IsTrue(host.Iap.IsAvailable, "IAP 端口应接上本地假商店（有存储后端即可用）。");
            Assert.AreEqual(GameLanguage.ChineseSimplified, host.Localization.CurrentLanguage, "默认语言应是简体中文。");

            var play = new LocalizationQueryRequest("ui.play");
            LocalizedText chinese = host.Bus.Query<LocalizationQueryRequest, LocalizedText>(in play);
            Assert.IsTrue(chinese.Found, "ui.play 应在夹具表里。");
            Assert.AreEqual("开始游戏", chinese.Text);

            var switchCommand = new SetLanguageCommand(GameLanguage.English);
            host.Bus.Send(in switchCommand);
            Assert.AreEqual(GameLanguage.English, host.Localization.CurrentLanguage);

            LocalizedText english = host.Bus.Query<LocalizationQueryRequest, LocalizedText>(in play);
            Assert.AreEqual("Play", english.Text, "切到英文后 ui.play 应变英文。");

            const string MissingKey = "ui.not-exist"; // loccheck:ignore 故意缺 key 验证回退
            var missing = new LocalizationQueryRequest(MissingKey);
            LocalizedText fallback = host.Bus.Query<LocalizationQueryRequest, LocalizedText>(in missing);
            Assert.IsFalse(fallback.Found, "不存在的 key 应标记 Found=false。");
            Assert.AreEqual(MissingKey, fallback.Text, "缺 key 时文案回退成 key 本身。");
        }

        [Test]
        public void Realtime_Session_RunsToCompletion_AndProducesResult()
        {
            using AIFrameworkUnityHost host = CreateHost();

            var init = new GameplayInitData(1, 20261120, 2);
            IGameplaySession session = host.Sessions.Begin(GameplayCartridgeId.Realtime, in init);

            IRealtimeSandbox sandbox = host.Sessions.Current as IRealtimeSandbox;
            Assert.IsNotNull(sandbox, "Realtime 会话未实现 IRealtimeSandbox。");

            GameplayTagMask shield = GameplayTagMask.Empty.Add(GameplayTags.UnitShieldActive);
            sandbox.SpawnUnit(new Vec2(0f, 0f), 1f, 5, 100, shield);
            UnitHandle attacker = sandbox.SpawnUnit(new Vec2(0f, 3f), 1f, 1, 5, GameplayTagMask.Empty);
            sandbox.SpawnProjectile(attacker, new Vec2(0f, 1.4f), new Vec2(0f, -6f), 10, GameplayTagMask.Empty);

            int frames = 0;
            while (!session.IsFinished && frames < 1200)
            {
                session.Step(BattleWorld.DefaultFixedDeltaSeconds);
                frames++;
            }

            Assert.IsTrue(session.IsFinished, "Realtime 会话在 1200 帧内没有结束。");
            Assert.Greater(frames, 0, "一次 Step 都没执行。");

            GameplayResult result = host.Sessions.EndAndCollect();
            Assert.IsTrue(result.IsVictory, "该布场下应判定胜利。");

            // 护盾反射依赖真实 Collider（UnitySpatialQuery 走 Physics.OverlapSphereNonAlloc），
            // EditMode 测试里没有场景碰撞体，所以不断言 ReflectedCount——
            // 反射行为由 DemoScene 的 Play 验收负责，纯逻辑侧由 Adapters.Tests 的 MockSpatialWorld 覆盖。
        }

        [Test]
        public void MineSweeper_Session_HonorsReadAndInputPorts()
        {
            using AIFrameworkUnityHost host = CreateHost();

            var init = new GameplayInitData(1, 20261120, 0);
            IGameplaySession session = host.Sessions.Begin(GameplayCartridgeId.MineSweeper, in init);

            var view = session as Contracts.Gameplay.Turn.IMineSweeperReadView;
            var input = session as Contracts.Gameplay.Turn.IMineSweeperInput;
            Assert.IsNotNull(view, "MineSweeper 未实现 IMineSweeperReadView。");
            Assert.IsNotNull(input, "MineSweeper 未实现 IMineSweeperInput。");

            Assert.Greater(view.Rows, 0, "棋盘行数应大于 0。");
            Assert.Greater(view.Cols, 0, "棋盘列数应大于 0。");
            Assert.IsTrue(input.TryInitializeBoard(), "起手初始化盘面应成功。");
            Assert.Greater(view.RevealedSafeCount, 0, "起手后应有已翻开的安全格。");

            host.Sessions.Release();
        }
    }

    /// <summary>场景资产守卫：Build Settings 必须按启动顺序包含全部演示场景。</summary>
    public sealed class SceneAssetTests
    {
        /// <summary>
        /// 期望场景清单<b>直接取 <see cref="SceneCatalog.All"/></b>，不再本地抄一份。
        /// <para>
        /// 早期这里手写了 25 条路径，与生成清单、校验清单、Build Settings 清单互为第 4、5 份副本；
        /// 加场景时只改一处，这条测试就会因为"数量对不上/顺序对不上"而红，
        /// 但它红的原因是"副本过期"，不是"真的有问题"——假阳性。
        /// 改成读同一张表后，这条测试守住的是真正该守的东西：
        /// <b>Build Settings 的实际写入结果与登记表一致且顺序不变</b>。
        /// </para>
        /// </summary>
        private static string[] ExpectedScenes
        {
            get
            {
                var paths = new string[SceneCatalog.All.Length];
                for (int i = 0; i < SceneCatalog.All.Length; i++)
                {
                    paths[i] = SceneCatalog.All[i].AssetPath;
                }

                return paths;
            }
        }

        [Test]
        public void BuildSettings_ContainsAllDemoScenes_InOrder()
        {
            var paths = new List<string>();
            UnityEditor.EditorBuildSettingsScene[] scenes = UnityEditor.EditorBuildSettings.scenes;
            for (int i = 0; i < scenes.Length; i++)
            {
                if (scenes[i].enabled)
                {
                    paths.Add(scenes[i].path);
                }
            }

            Assert.GreaterOrEqual(paths.Count, ExpectedScenes.Length, "Build Settings 场景数不足。");

            for (int i = 0; i < ExpectedScenes.Length; i++)
            {
                Assert.AreEqual(ExpectedScenes[i], paths[i], "Build Settings[" + i + "] 不符合预期启动顺序。");
            }
        }

        [Test]
        public void SceneFiles_Exist()
        {
            string[] expected = ExpectedScenes;
            for (int i = 0; i < expected.Length; i++)
            {
                Assert.IsTrue(
                    System.IO.File.Exists(expected[i]),
                    "场景文件缺失：" + expected[i] + "（执行 pwsh unity/tools/generate-scenes.ps1）");
            }
        }
    }
}
