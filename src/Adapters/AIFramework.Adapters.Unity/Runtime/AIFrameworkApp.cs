#nullable enable
using System;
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
        public static AIFrameworkUnityHost EnsureHost()
        {
            AIFrameworkApp? instance = s_instance;
            if (instance != null && !instance._isDisposed && instance._host != null)
            {
                return instance._host;
            }

            if (instance == null)
            {
                var root = new GameObject(RuntimeObjectName);
                DontDestroyOnLoad(root);
                instance = root.AddComponent<AIFrameworkApp>();
                s_instance = instance;
            }

            return instance.EnsureInitialized();
        }

        /// <summary>
        /// 显式关闭并销毁全局宿主（仅用于自动化测试隔离或整包重启）。
        /// </summary>
        public static void ShutdownForTests()
        {
            AIFrameworkApp? instance = s_instance;
            s_instance = null;
            if (instance == null)
            {
                return;
            }

            instance.DisposeHost();
            if (instance.gameObject != null)
            {
                Destroy(instance.gameObject);
            }
        }

        private AIFrameworkUnityHost EnsureInitialized()
        {
            if (_host != null && !_isDisposed)
            {
                return _host;
            }

            var host = new AIFrameworkUnityHost(new AIFrameworkHostOptions
            {
                ServiceRoot = transform
            });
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
            _isDisposed = false;
            return host;
        }

        private void Awake()
        {
            if (s_instance != null && s_instance != this)
            {
                Destroy(gameObject);
                return;
            }

            s_instance = this;
            DontDestroyOnLoad(gameObject);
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
        }
    }
}
