#nullable enable
using AIFramework.Adapters.Unity.Assets;
using AIFramework.Core.Services;

namespace AIFramework.Adapters.Unity.Demo
{
    /// <summary>Demo 组合根：把内置演示卡带、诊断错误上报与 11 个 Demo 模块装进通用宿主。</summary>
    public static class AIFrameworkDemoCompositionRoot
    {
        public static AIFrameworkUnityHost CreateHost(AIFrameworkHostOptions? options = null)
        {
            var resolved = options ?? new AIFrameworkHostOptions();
            var time = new UnityTimeProvider();
            var logger = new UnityLogger();

            resolved.AssetRuntimeContext ??= UnityAssetRuntimeContext.ForEditorPreview();
            resolved.Correlation ??= new CorrelationContext();
            resolved.Diagnostics ??= new StructuredDiagnosticLogger(time, resolved.Correlation, logger);
            resolved.ErrorReporter = resolved.ErrorReporter ?? new ErrorReportAggregator(
                time,
                bus: null,
                uploader: new UnityErrorUploader(logger),
                correlation: resolved.Correlation,
                diagnostics: resolved.Diagnostics);

            var host = new AIFrameworkUnityHost(resolved);
            host.Factory.InstallBuiltInCartridges();
            host.InstallDemoBuiltInModules();
            return host;
        }
    }
}
