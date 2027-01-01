#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using AIFramework.Contracts.Meta;
using AIFramework.Contracts.Modules;
using AIFramework.Contracts.Ui;
using AIFramework.Core.Meta;
using AIFramework.Core.Modules;
using AIFramework.Core.Save;
using AIFramework.Core.Ui;
using AIFramework.Features.Achievement;
using AIFramework.Features.DailySignIn;
using AIFramework.Features.Experiment;
using AIFramework.Features.Gacha;
using AIFramework.Features.Guide;
using AIFramework.Features.Inventory;
using AIFramework.Features.LimitedOffer;
using AIFramework.Features.Localization;
using AIFramework.Features.Mail;
using AIFramework.Features.Quest;
using AIFramework.Features.SeasonPass;
using AIFramework.Features.Shop;
using AIFramework.Features.VoiceOver;

namespace AIFramework.Adapters.Unity
{
    /// <summary>
    /// <see cref="AIFrameworkUnityHost"/> 的局外业务切片与模块装配分部：
    /// 统一承接内置 Feature 切片的 <see cref="OptionalFeatureModule{TFeature}"/> 注册、缺表降级与只读访问入口。
    /// </summary>
    public sealed partial class AIFrameworkUnityHost
    {
        private readonly InventoryHandler _inventory;
        private readonly RedDotTree _redDots;
        private readonly PopupQueue _popups;
        private readonly NullSignInView _signInView;
        private bool _demoModulesInstalled;

        private ShopHandler? _shop;
        private QuestHandler? _quests;
        private AchievementHandler? _achievements;
        private SeasonPassHandler? _seasonPass;
        private GachaHandler? _gacha;
        private GuideHandler? _guide;
        private MailHandler? _mails;
        private LocalizationHandler? _localization;
        private LimitedOfferHandler? _limitedOffers;
        private VoiceOverHandler? _voiceOver;
        private ExperimentHandler? _experiment;
        private SaveService? _lobbySave;
        private SignInHandler? _signIn;
        private SignInPresenter? _presenter;
        private bool _busWired;

        /// <summary>示例背包。仅 Demo 组合根自动接入大厅存档并注册消息。</summary>
        public InventoryHandler Inventory { get { return _inventory; } }

        /// <summary>弹窗队列端口（UI 表现层用；业务切片只发"要弹哪个"，不关心栈与动效）。</summary>
        public IPopupQueue Popups { get { return _popups; } }

        /// <summary>红点树。仅 Demo 组合根自动注册消息。</summary>
        public RedDotTree RedDots { get { return _redDots; } }

        /// <summary>Demo 大厅存档服务。最小宿主不创建该服务。</summary>
        public SaveService? LobbySave { get { return _lobbySave; } }

        /// <summary>显式安装 11 个 Demo 模块；通用宿主构造与 Initialize 不会自动调用。</summary>
        internal void InstallDemoBuiltInModules()
        {
            if (_demoModulesInstalled)
            {
                return;
            }

            _demoModulesInstalled = true;
            RegisterBuiltInFeatureModules();
        }

        /// <summary>签到切片是否可用（子表存在且校验通过）。</summary>
        public bool SignInAvailable { get { return _signIn != null; } }

        /// <summary>签到切片处理器；未装配成功时访问抛 <see cref="InvalidOperationException"/>。</summary>
        public SignInHandler SignIn
        {
            get { return RequireModule(_signIn, "签到切片尚未装配成功，请先检查子表与 Initialize 的日志。"); }
        }

        /// <summary>签到 UI 大脑；每次 <c>Refresh()</c> 会重组 7 格并推到视图。</summary>
        public SignInPresenter SignInPresenter
        {
            get { return RequireModule(_presenter, "签到切片尚未装配成功，Presenter 不存在。"); }
        }

        /// <summary>签到视图（无头实现）；<see cref="NullSignInView.LastRendered"/> 是最近一次渲染的快照。</summary>
        public NullSignInView SignInView { get { return _signInView; } }

        /// <summary>最近一次签到的 7 格展示数据；从未渲染过时为空列表。</summary>
        public IReadOnlyList<SignInSlotViewData> SignInSlots { get { return _signInView.LastRendered; } }

        /// <summary>抽卡切片是否装配成功（表缺失时降级为 false，不影响启动）。</summary>
        public bool GachaAvailable { get { return _gacha != null; } }

        /// <summary>抽卡切片查询入口；未装配时抛 <see cref="InvalidOperationException"/>。</summary>
        public GachaHandler Gacha
        {
            get { return RequireModule(_gacha, "抽卡切片尚未装配成功（TbGachaPool.bin 缺失或损坏）。"); }
        }

        /// <summary>新手引导是否装配成功（表缺失时降级为 false，不影响启动）。</summary>
        public bool GuideAvailable { get { return _guide != null; } }

        /// <summary>新手引导查询入口；未装配时抛 <see cref="InvalidOperationException"/>。</summary>
        public GuideHandler Guide
        {
            get { return RequireModule(_guide, "新手引导尚未装配成功（TbGuideStep.bin 缺失或损坏）。"); }
        }

        /// <summary>赛季通行证是否装配成功（表缺失时降级为 false，不影响启动）。</summary>
        public bool SeasonPassAvailable { get { return _seasonPass != null; } }

        /// <summary>赛季通行证查询入口；未装配时抛 <see cref="InvalidOperationException"/>。</summary>
        public SeasonPassHandler SeasonPass
        {
            get { return RequireModule(_seasonPass, "赛季通行证尚未装配成功（TbSeasonPass.bin 缺失或损坏）。"); }
        }

        /// <summary>成就切片是否装配成功（表缺失时降级为 false，不影响启动）。</summary>
        public bool AchievementAvailable { get { return _achievements != null; } }

        /// <summary>成就查询入口；未装配时抛 <see cref="InvalidOperationException"/>。</summary>
        public AchievementHandler Achievements
        {
            get { return RequireModule(_achievements, "成就切片尚未装配成功（TbAchievement.bin 缺失或损坏）。"); }
        }

        /// <summary>语音字幕是否装配成功（表缺失时降级为 false）。</summary>
        public bool VoiceOverAvailable { get { return _voiceOver != null; } }

        /// <summary>语音字幕入口；未装配时抛 <see cref="InvalidOperationException"/>。</summary>
        public VoiceOverHandler VoiceOver
        {
            get { return RequireModule(_voiceOver, "语音字幕尚未装配成功（TbVoiceLine.bin 缺失或损坏）。"); }
        }

        /// <summary>限时礼包是否装配成功（表缺失时降级为 false）。</summary>
        public bool LimitedOfferAvailable { get { return _limitedOffers != null; } }

        /// <summary>限时礼包查询入口；未装配时抛 <see cref="InvalidOperationException"/>。</summary>
        public LimitedOfferHandler LimitedOffers
        {
            get { return RequireModule(_limitedOffers, "限时礼包尚未装配成功（TbLimitedOffer.bin 缺失或损坏）。"); }
        }

        /// <summary>A/B 实验是否装配成功（表缺失时降级为 false）。</summary>
        public bool ExperimentAvailable { get { return _experiment != null; } }

        /// <summary>A/B 实验查询入口；未装配时抛 <see cref="InvalidOperationException"/>。</summary>
        public ExperimentHandler Experiment
        {
            get { return RequireModule(_experiment, "A/B 实验尚未装配成功（TbExperiment.bin 缺失或损坏）。"); }
        }

        /// <summary>商店是否可用。</summary>
        public bool ShopAvailable { get { return _shop != null; } }

        /// <summary>商店切片；<see cref="ShopAvailable"/> 为 false 时访问会抛异常。</summary>
        public ShopHandler Shop
        {
            get { return RequireModule(_shop, "商店切片尚未装配成功（子表缺失？）。"); }
        }

        /// <summary>任务是否可用。</summary>
        public bool QuestAvailable { get { return _quests != null; } }

        /// <summary>任务切片；<see cref="QuestAvailable"/> 为 false 时访问会抛异常。</summary>
        public QuestHandler Quests
        {
            get { return RequireModule(_quests, "任务切片尚未装配成功（子表缺失？）。"); }
        }

        /// <summary>邮件是否可用。</summary>
        public bool MailAvailable { get { return _mails != null; } }

        /// <summary>邮件切片；<see cref="MailAvailable"/> 为 false 时访问会抛异常。</summary>
        public MailHandler Mails
        {
            get { return RequireModule(_mails, "邮件切片尚未装配成功（子表缺失？）。"); }
        }

        /// <summary>本地化子表是否装配成功。</summary>
        public bool LocalizationAvailable { get { return _localization != null; } }

        /// <summary>本地化切片；<see cref="LocalizationAvailable"/> 为 false 时访问会抛异常。</summary>
        public LocalizationHandler Localization
        {
            get { return RequireModule(_localization, "本地化切片未装配（TbLocalization.bin 缺失）。请先跑 tools/fixtures 生成夹具。"); }
        }

        private static T RequireModule<T>(T? current, string errorMessage)
            where T : class
        {
            if (current == null)
            {
                throw new InvalidOperationException(errorMessage);
            }

            return current;
        }

        private void WireInventory()
        {
            if (_busWired)
            {
                return;
            }

            _lobbySave = new SaveService(_storage, "lobby");
            var checkpoint = new InventoryCheckpoint(_storage, _lobbySave);
            var items = checkpoint.Load(out var receipts);
            _inventory.RestoreOnce(items, receipts, checkpoint.Save);
            _inventory.Register(_bus);
            _redDots.Register(_bus);

            _busWired = true;
        }

        private void RegisterExperimentModule()
        {
            _modules.Register(new OptionalFeatureModule<ExperimentHandler>(
                "Feature.Experiment",
                ctx => { var h = new ExperimentHandler(ctx.Bus, ctx.Tables); h.Register(ctx.Bus); return h; },
                h => _experiment = h,
                _ => _experiment = null));
        }

        private void RegisterVoiceOverModule()
        {
            _modules.Register(new OptionalFeatureModule<VoiceOverHandler>(
                "Feature.VoiceOver",
                ctx => { var h = new VoiceOverHandler(ctx.Bus, ctx.Tables); h.Register(ctx.Bus); return h; },
                h => _voiceOver = h,
                _ => _voiceOver = null));
        }

        private void RegisterLimitedOfferModule()
        {
            _modules.Register(new OptionalFeatureModule<LimitedOfferHandler>(
                "Feature.LimitedOffer",
                ctx => { var h = new LimitedOfferHandler(ctx.Bus, ctx.Time, ctx.Tables); h.Register(ctx.Bus); return h; },
                h => _limitedOffers = h,
                _ => _limitedOffers = null));
        }

        private void RegisterShopModule()
        {
            _modules.Register(new OptionalFeatureModule<ShopHandler>(
                "Feature.Shop",
                ctx => { var h = new ShopHandler(ctx.Bus, ctx.Tables); h.Register(ctx.Bus); return h; },
                h => _shop = h,
                _ => _shop = null));
        }

        private void RegisterQuestModule()
        {
            _modules.Register(new OptionalFeatureModule<QuestHandler>(
                "Feature.Quest",
                ctx => { var h = new QuestHandler(ctx.Bus, ctx.Tables, _inventory); h.Register(ctx.Bus); return h; },
                h => _quests = h,
                _ => _quests = null));
        }

        private void RegisterAchievementModule()
        {
            _modules.Register(new OptionalFeatureModule<AchievementHandler>(
                "Feature.Achievement",
                ctx => { var h = new AchievementHandler(ctx.Bus, ctx.Tables); h.Register(ctx.Bus); return h; },
                h => _achievements = h,
                _ => _achievements = null));
        }

        private void RegisterSeasonPassModule()
        {
            _modules.Register(new OptionalFeatureModule<SeasonPassHandler>(
                "Feature.SeasonPass",
                ctx =>
                {
                    long seasonEndUnix = new DateTimeOffset(ctx.Time.UtcNow.AddDays(7)).ToUnixTimeSeconds();
                    var h = new SeasonPassHandler(ctx.Bus, ctx.Time, ctx.Tables, seasonEndUnix, _inventory);
                    h.Register(ctx.Bus);
                    return h;
                },
                h => _seasonPass = h,
                _ => _seasonPass = null));
        }

        private void RegisterGuideModule()
        {
            _modules.Register(new OptionalFeatureModule<GuideHandler>(
                "Feature.Guide",
                ctx => { var h = new GuideHandler(ctx.Bus, ctx.Tables); h.Register(ctx.Bus); return h; },
                h => _guide = h,
                _ => _guide = null));
        }

        private void RegisterMailModule()
        {
            _modules.Register(new OptionalFeatureModule<MailHandler>(
                "Feature.Mail",
                ctx => { var h = new MailHandler(ctx.Bus, ctx.Time, ctx.Tables, _inventory); h.Register(ctx.Bus); h.SeedRedDot(ctx.Bus); return h; },
                h => _mails = h,
                _ => _mails = null));
        }

        private void RegisterGachaModule()
        {
            _modules.Register(new OptionalFeatureModule<GachaHandler>(
                "Feature.Gacha",
                ctx => { var h = new GachaHandler(ctx.Bus, _random, ctx.Tables, _inventory); h.Register(ctx.Bus); return h; },
                h => _gacha = h,
                _ => _gacha = null));
        }

        private void RegisterLocalizationModule()
        {
            _modules.Register(new OptionalFeatureModule<LocalizationHandler>(
                "Feature.Localization",
                ctx => { var h = new LocalizationHandler(ctx.Bus, ctx.Tables); h.Register(ctx.Bus); return h; },
                h => _localization = h,
                _ => _localization = null));
        }

        private void TryWireSignIn()
        {
            if (_signIn != null)
            {
                return;
            }

            try
            {
                var signIn = new SignInHandler(_bus, _time, _tableLoader, _inventory);
                signIn.Register(_bus);
                _presenter = new SignInPresenter(signIn, _signInView);
                _signIn = signIn;
            }
            catch (Exception exception) when (exception is InvalidOperationException
                || exception is InvalidDataException
                || exception is IOException
                || exception is ArgumentException)
            {
                _signIn = null;
                _presenter = null;
                _logger.Error("签到切片装配失败（子表缺失或损坏），已跳过：" + exception.Message);
            }
        }

        private void DisposeSignInPresenter()
        {
            SignInPresenter? presenter = _presenter;
            if (presenter != null)
            {
                presenter.Dispose();
                _presenter = null;
            }
        }
    }
}
