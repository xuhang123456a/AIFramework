#nullable enable
using System;
using AIFramework.Adapters.Unity.Assets;
using AIFramework.Contracts.Services;
using AIFramework.Core.Services;

namespace AIFramework.Adapters.Unity.Demo
{
    /// <summary>Demo 组合根：把本地 Mock 平台服务、内置卡带与 11 个 Demo 模块装进通用宿主。</summary>
    public static class AIFrameworkDemoCompositionRoot
    {
        public static AIFrameworkUnityHost CreateHost(AIFrameworkHostOptions? options = null)
        {
            var resolved = options ?? new AIFrameworkHostOptions();
            var storage = new UnityStoragePort(resolved.StorageSubDirectory);
            var time = new UnityTimeProvider();
            var logger = new UnityLogger();

            resolved.AssetRuntimeContext ??= UnityAssetRuntimeContext.ForEditorPreview();
            resolved.Iap = resolved.Iap ?? new UnityIapService(storage: storage, storeId: "purchases");
            resolved.Ads = resolved.Ads ?? new UnityAdService(time, available: false);

            UnitySocialService social = resolved.Social
                ?? new UnitySocialService(new UnityStoragePort("social"), time, available: true);
            resolved.Social = social;
            resolved.Friends = resolved.Friends ?? new FriendService(social, time);

            UnityPushService push = resolved.Push
                ?? new UnityPushService(new UnityStoragePort("push"), time, available: true);
            resolved.Push = push;
            resolved.PushScheduler = resolved.PushScheduler ?? new PushScheduler(push, time, maxScheduled: 8);
            resolved.Account = resolved.Account ?? new AccountSessionManager(
                new UnityAccountService(storage, time, available: true),
                time);
            resolved.Correlation ??= new CorrelationContext();
            resolved.Diagnostics ??= new StructuredDiagnosticLogger(time, resolved.Correlation, logger);
            resolved.ErrorReporter = resolved.ErrorReporter ?? new ErrorReportAggregator(
                time,
                bus: null,
                uploader: new UnityErrorUploader(logger),
                correlation: resolved.Correlation,
                diagnostics: resolved.Diagnostics);
            resolved.Leaderboard = resolved.Leaderboard ?? new UnityLeaderboardService(
                new UnityStoragePort("leaderboard"),
                slotKey: "leaderboard_top",
                available: true);
            resolved.CloudSave = resolved.CloudSave ?? new UnityCloudSaveService(
                new UnityStoragePort("cloudsaves"),
                available: true);

            var host = new AIFrameworkUnityHost(resolved);
            host.Factory.InstallBuiltInCartridges();
            host.InstallDemoBuiltInModules();
            return host;
        }
    }
}
