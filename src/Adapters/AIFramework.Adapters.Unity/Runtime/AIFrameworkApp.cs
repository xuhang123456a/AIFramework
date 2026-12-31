#nullable enable
using System;
using AIFramework.Adapters.Unity.Demo;
using UnityEngine;

namespace AIFramework.Adapters.Unity
{
    /// <summary>
    /// 跨场景常驻的 Unity 宿主容器（<c>DontDestroyOnLoad</c>）。
    /// <para>
    /// <b>职责边界</b>：
    /// <list type="bullet">
    /// <item>全局只维护一个已初始化的 <see cref="AIFrameworkUnityHost"/>，避免每次切场景都重复加载配置表、
    /// 重建 CQE 总线、打断 BGM 或丢失跨场景的局外结算链路。</item>
    /// <item>支持两条启动路径：从 <c>BootScene</c>/<see cref="HotUpdateEntry"/> 正常进入时提前预热；
    /// 在 Unity 编辑器里从任意玩法场景直接点 Play 时，由 <see cref="EnsureHost"/> 懒创建并初始化。</item>
    /// <item>各场景控制器只从 <see cref="EnsureHost"/> 借用宿主，切场景时只需释放本场景的局内会话与 UI 绑定，
    /// <b>严禁</b>在场景的 <c>OnDestroy</c> 里调用 <see cref="AIFrameworkUnityHost.Dispose"/>。</item>
    /// </list>
    /// </para>
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class AIFrameworkApp : MonoBehaviour
    {
        private const string RuntimeObjectName = "AIFramework.App";

        private static AIFrameworkApp? s_instance;
        private static Func<AIFrameworkHostOptions?, AIFrameworkUnityHost>? s_hostFactory;
        private static AIFrameworkUnityHost? s_ownedHost;
        private static AIFrameworkHostOptions? s_pendingOptions;
        private static bool s_minimalMode;

        private AIFrameworkUnityHost? _host;
        private bool _isDisposed;

        /// <summary>当前是否已存在存活的全局应用实例。</summary>
        public static bool HasInstance
        {
            get { return s_instance != null && !s_instance._isDisposed && s_instance._host != null; }
        }

        /// <summary>当前共享宿主；尚未初始化时返回 <c>null</c>（不会触发懒创建）。</summary>
        public static AIFrameworkUnityHost? CurrentHost
        {
            get
            {
                AIFrameworkApp? instance = s_instance;
                return instance != null && !instance._isDisposed ? instance._host : null;
            }
        }

        /// <summary>
        /// 获取已初始化的全局共享宿主；若尚未创建则自动挂一个 <c>DontDestroyOnLoad</c> 物体并初始化。
        /// </summary>
        public static AIFrameworkUnityHost EnsureMinimalHost(AIFrameworkHostOptions? options = null)
        {
            return EnsureHostCore(options, minimal: true);
        }

        /// <summary>
        /// 获取已初始化的全局 Demo 宿主；若尚未创建则自动挂一个 <c>DontDestroyOnLoad</c> 物体并初始化。
        /// </summary>
        public static AIFrameworkUnityHost EnsureHost(AIFrameworkHostOptions? options = null)
        {
            return EnsureHostCore(options, minimal: false);
        }

        /// <summary>替换默认 Demo 组合根工厂；传 <c>null</c> 恢复默认。</summary>
        public static void ConfigureHostFactory(Func<AIFrameworkHostOptions?, AIFrameworkUnityHost>? factory)
        {
            s_hostFactory = factory;
        }

        /// <summary>
        /// 显式关闭并销毁全局宿主（仅用于自动化测试隔离或整包重启）。
        /// </summary>
        public static void ShutdownForTests()
        {
            AIFrameworkApp? instance = s_instance;
            s_instance = null;
            s_pendingOptions = null;
            s_minimalMode = false;
            AIFrameworkUnityHost? owned = s_ownedHost;
            s_ownedHost = null;
            if (instance == null)
            {
                owned?.Dispose();
                return;
            }

            instance.DisposeHost();
            owned?.Dispose();
            if (instance.gameObject != null)
            {
                if (Application.isPlaying)
                {
                    Destroy(instance.gameObject);
                }
                else
                {
                    DestroyImmediate(instance.gameObject);
                }
            }
        }

        private static AIFrameworkUnityHost EnsureHostCore(AIFrameworkHostOptions? options, bool minimal)
        {
            AIFrameworkApp? instance = s_instance;
            if (instance != null && !instance._isDisposed && instance._host != null)
            {
                if (s_minimalMode != minimal)
                {
                    throw new InvalidOperationException(
                        "全局宿主已按不同模式启动，无法静默切换（当前 minimal=" + s_minimalMode + "，请求 minimal=" + minimal + "）。");
                }

                if (options?.AssetRuntimeContext != null)
                {
                    Assets.IUnityAssetRuntimeContext existing = instance._host.AssetRuntimeContext;
                    Assets.IUnityAssetRuntimeContext requested = options.AssetRuntimeContext;
                    if (existing.Backend != requested.Backend
                        || !string.Equals(existing.PackageName, requested.PackageName, StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException(
                            "全局宿主已按不同资源上下文启动，拒绝静默丢弃请求（当前=" + existing.Backend + "/" + existing.PackageName
                            + "，请求=" + requested.Backend + "/" + requested.PackageName + "）。");
                    }
                }

                return instance._host;
            }

            if (instance == null)
            {
                var root = new GameObject(RuntimeObjectName);
                if (Application.isPlaying)
                {
                    DontDestroyOnLoad(root);
                }

                instance = root.AddComponent<AIFrameworkApp>();
                s_instance = instance;
            }

            s_pendingOptions = options;
            s_minimalMode = minimal;
            return instance.EnsureInitialized();
        }

        private AIFrameworkUnityHost EnsureInitialized()
        {
            if (_host != null && !_isDisposed)
            {
                return _host;
            }

            AIFrameworkHostOptions options = s_pendingOptions ?? new AIFrameworkHostOptions();
            options.ServiceRoot ??= transform;
            AIFrameworkUnityHost host;
            if (s_minimalMode)
            {
                host = new AIFrameworkUnityHost(options);
            }
            else if (s_hostFactory != null)
            {
                host = s_hostFactory(options);
            }
            else
            {
                host = AIFrameworkDemoCompositionRoot.CreateHost(options);
            }
            try
            {
                host.Initialize();
            }
            catch
            {
                host.Dispose();
                throw;
            }
            _host = host;
            s_ownedHost = host;
            _isDisposed = false;
            return host;
        }

        private void Awake()
        {
            if (s_instance != null && s_instance != this)
            {
                if (Application.isPlaying)
                {
                    Destroy(gameObject);
                }
                else
                {
                    DestroyImmediate(gameObject);
                }

                return;
            }

            s_instance = this;
            if (Application.isPlaying)
            {
                DontDestroyOnLoad(gameObject);
            }
        }

        private void OnApplicationQuit()
        {
            DisposeHost();
        }

        private void OnDestroy()
        {
            DisposeHost();
            if (s_instance == this)
            {
                s_instance = null;
            }
        }

        private void DisposeHost()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            AIFrameworkUnityHost? host = _host;
            _host = null;
            if (host != null)
            {
                host.Dispose();
            }
            if (ReferenceEquals(s_ownedHost, host))
            {
                s_ownedHost = null;
            }
        }
    }
}
