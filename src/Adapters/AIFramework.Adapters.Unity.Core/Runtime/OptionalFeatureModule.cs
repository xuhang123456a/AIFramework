#nullable enable
using System;
using AIFramework.Contracts.Modules;

namespace AIFramework.Adapters.Unity
{
    /// <summary>
    /// 可选业务切片的标准 <see cref="IFrameworkModule"/> 适配器：
    /// 将单一切片的构造、总线注册与缺失降级统一收口到 <see cref="AIFramework.Core.Modules.FrameworkModuleHost"/>，
    /// 消除宿主类里的重复 <c>try/catch</c> 样板代码。
    /// </summary>
    /// <typeparam name="THandler">切片处理器类型。</typeparam>
    public sealed class OptionalFeatureModule<THandler> : IFrameworkModule
        where THandler : class
    {
        private readonly Func<IFrameworkModuleContext, THandler> _install;
        private readonly Action<THandler>? _onInstalled;
        private readonly Action<THandler>? _uninstall;
        private THandler? _instance;

        /// <summary>构造可选切片模块。</summary>
        public OptionalFeatureModule(
            string name,
            Func<IFrameworkModuleContext, THandler> install,
            Action<THandler>? onInstalled = null,
            Action<THandler>? uninstall = null)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("Module name cannot be empty.", nameof(name));
            }

            Name = name.Trim();
            _install = install ?? throw new ArgumentNullException(nameof(install));
            _onInstalled = onInstalled;
            _uninstall = uninstall;
        }

        /// <inheritdoc />
        public string Name { get; }

        /// <inheritdoc />
        public bool IsOptional
        {
            get { return true; }
        }

        /// <summary>已装配的切片实例；缺表降级或未安装时为 <c>null</c>。</summary>
        public THandler? Instance
        {
            get { return _instance; }
        }

        /// <inheritdoc />
        public void Install(IFrameworkModuleContext context)
        {
            if (_instance != null)
            {
                return;
            }

            THandler created = _install(context);
            _instance = created;
            try
            {
                _onInstalled?.Invoke(created);
            }
            catch (Exception error)
            {
                _instance = null;
                try
                {
                    _uninstall?.Invoke(created);
                }
                catch (Exception cleanupError)
                {
                    error.Data["OptionalFeatureModule.CleanupFailure"] = cleanupError;
                }

                throw;
            }
        }

        /// <inheritdoc />
        public void Uninstall()
        {
            THandler? current = _instance;
            _instance = null;
            if (current != null)
            {
                _uninstall?.Invoke(current);
            }
        }
    }
}
