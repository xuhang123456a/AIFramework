#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using AIFramework.Contracts.Cqe;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Modules;
using AIFramework.Contracts.Ports;

namespace AIFramework.Core.Modules
{
    /// <summary>
    /// 默认模块上下文实现（供宿主装配层构造）。
    /// </summary>
    public sealed class FrameworkModuleContext : IFrameworkModuleContext
    {
        public FrameworkModuleContext(
            ICqeBus bus,
            ITimeProvider time,
            IRandomSource random,
            ILogger logger,
            IBinaryTableLoader tables,
            IStoragePort storage,
            IAssetLoader assets,
            IAsyncAssetLoader asyncAssets,
            IGameplayCartridgeRegistry cartridges)
        {
            Bus = bus ?? throw new ArgumentNullException(nameof(bus));
            Time = time ?? throw new ArgumentNullException(nameof(time));
            Random = random ?? throw new ArgumentNullException(nameof(random));
            Logger = logger ?? throw new ArgumentNullException(nameof(logger));
            Tables = tables ?? throw new ArgumentNullException(nameof(tables));
            Storage = storage ?? throw new ArgumentNullException(nameof(storage));
            Assets = assets ?? throw new ArgumentNullException(nameof(assets));
            AsyncAssets = asyncAssets ?? throw new ArgumentNullException(nameof(asyncAssets));
            Cartridges = cartridges ?? throw new ArgumentNullException(nameof(cartridges));
        }

        public ICqeBus Bus { get; }

        public ITimeProvider Time { get; }

        public IRandomSource Random { get; }

        public ILogger Logger { get; }

        public IBinaryTableLoader Tables { get; }

        public IStoragePort Storage { get; }

        public IAssetLoader Assets { get; }

        public IAsyncAssetLoader AsyncAssets { get; }

        public IGameplayCartridgeRegistry Cartridges { get; }
    }

    /// <summary>
    /// 可插拔模块宿主：管理模块注册、按模块幂等安装（可选模块容错降级）与逆序卸载。
    /// </summary>
    public sealed class FrameworkModuleHost
    {
        private readonly List<IFrameworkModule> _modules = new List<IFrameworkModule>();
        private readonly Dictionary<string, IFrameworkModule> _byName =
            new Dictionary<string, IFrameworkModule>(StringComparer.Ordinal);
        private readonly HashSet<string> _installed = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _failed = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<IFrameworkModule> _installedOrder = new List<IFrameworkModule>();

        /// <summary>已注册模块总数。</summary>
        public int Count
        {
            get { return _modules.Count; }
        }

        /// <summary>已成功安装的模块总数。</summary>
        public int InstalledCount
        {
            get { return _installedOrder.Count; }
        }

        /// <summary>注册一个模块；同名模块重复注册抛 <see cref="InvalidOperationException"/>。</summary>
        public void Register(IFrameworkModule module)
        {
            if (module == null)
            {
                throw new ArgumentNullException(nameof(module));
            }

            if (string.IsNullOrWhiteSpace(module.Name))
            {
                throw new ArgumentException("模块名称不能为空。", nameof(module));
            }

            if (_byName.ContainsKey(module.Name))
            {
                throw new InvalidOperationException("模块重复注册：" + module.Name + "。");
            }

            _modules.Add(module);
            _byName.Add(module.Name, module);
        }

        /// <summary>幂等安装全部已注册模块；已安装模块不重复调用 <see cref="IFrameworkModule.Install"/>。</summary>
        public void InstallAll(IFrameworkModuleContext context)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            for (int i = 0; i < _modules.Count; i++)
            {
                IFrameworkModule module = _modules[i];
                if (_installed.Contains(module.Name))
                {
                    continue;
                }

                try
                {
                    module.Install(context);
                    _installed.Add(module.Name);
                    _failed.Remove(module.Name);
                    _installedOrder.Add(module);
                }
                catch (Exception exception) when (module.IsOptional && IsRecoverableOptionalFailure(exception))
                {
                    _failed.Add(module.Name);
                    context.Logger.Error(
                        "可选模块 '" + module.Name + "' 装配失败，已跳过：" + exception.Message);
                }
            }
        }

        /// <summary>判断指定名称的模块是否已安装成功。</summary>
        public bool IsInstalled(string name)
        {
            return !string.IsNullOrEmpty(name) && _installed.Contains(name);
        }

        /// <summary>判断指定可选模块是否在最近一次安装中失败跳过。</summary>
        public bool IsFailed(string name)
        {
            return !string.IsNullOrEmpty(name) && _failed.Contains(name);
        }

        /// <summary>按类型查询已注册（或已安装）的模块实例。</summary>
        public bool TryGet<TModule>(out TModule? module)
            where TModule : class, IFrameworkModule
        {
            for (int i = 0; i < _modules.Count; i++)
            {
                if (_modules[i] is TModule typed)
                {
                    module = typed;
                    return true;
                }
            }

            module = null;
            return false;
        }

        /// <summary>按安装顺序逆序卸载全部已安装模块。</summary>
        public void UninstallAll()
        {
            for (int i = _installedOrder.Count - 1; i >= 0; i--)
            {
                IFrameworkModule module = _installedOrder[i];
                try
                {
                    module.Uninstall();
                }
                finally
                {
                    _installed.Remove(module.Name);
                }
            }

            _installedOrder.Clear();
        }

        private static bool IsRecoverableOptionalFailure(Exception exception)
        {
            return exception is InvalidOperationException
                || exception is InvalidDataException
                || exception is IOException
                || exception is ArgumentException;
        }
    }
}
