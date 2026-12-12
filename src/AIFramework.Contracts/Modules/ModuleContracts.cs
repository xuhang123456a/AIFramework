#nullable enable
using AIFramework.Contracts.Cqe;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Ports;

namespace AIFramework.Contracts.Modules
{
    /// <summary>
    /// 可插拔模块安装上下文：只暴露 <c>Contracts</c> 级接口，确保业务模块与外部扩展零逆向依赖。
    /// </summary>
    public interface IFrameworkModuleContext
    {
        ICqeBus Bus { get; }

        ITimeProvider Time { get; }

        IRandomSource Random { get; }

        ILogger Logger { get; }

        IBinaryTableLoader Tables { get; }

        IStoragePort Storage { get; }

        IAssetLoader Assets { get; }

        IAsyncAssetLoader AsyncAssets { get; }

        IGameplayCartridgeRegistry Cartridges { get; }
    }

    /// <summary>
    /// 框架可插拔模块接口：将新增切片或玩法包自包含地挂载到宿主，不再修改宿主源码。
    /// </summary>
    public interface IFrameworkModule
    {
        /// <summary>模块唯一名称。</summary>
        string Name { get; }

        /// <summary>是否为可选模块；可选模块在缺表或数据异常时记录错误并跳过，不阻断启动。</summary>
        bool IsOptional { get; }

        /// <summary>执行装配（注册 CQE 处理器、订阅事件、注册玩法卡带等）。</summary>
        void Install(IFrameworkModuleContext context);

        /// <summary>卸载并清理模块持有的订阅与资源。</summary>
        void Uninstall();
    }
}
