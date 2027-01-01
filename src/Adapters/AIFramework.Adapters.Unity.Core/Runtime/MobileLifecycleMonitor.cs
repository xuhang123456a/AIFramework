#nullable enable
using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace AIFramework.Adapters.Unity
{
    /// <summary>
    /// 移动生命周期与持久化目录探针：记录并分发前后台切换、焦点变化、系统低内存回调及持久化目录原子替换自检，
    /// 供业务层监听退后台存档/暂停、低内存释放缓存及真机排障使用（零业务依赖）。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class MobileLifecycleMonitor : MonoBehaviour
    {
        private const string LogPrefix = "[AIFramework/Lifecycle] ";

        [SerializeField] private bool autoUnloadUnusedAssetsOnLowMemory = true;

        /// <summary>应用切入后台（true）或恢复前台（false）时触发；单订阅者异常隔离不影响其余监听。</summary>
        public event Action<bool>? ApplicationPaused;

        /// <summary>应用获得焦点（true）或失去焦点（false）时触发。</summary>
        public event Action<bool>? ApplicationFocused;

        /// <summary>系统发出低内存警告时触发。</summary>
        public event Action? LowMemoryWarning;

        /// <summary>收到低内存警告时是否在运行态自动触发 <see cref="Resources.UnloadUnusedAssets"/>。</summary>
        public bool AutoUnloadUnusedAssetsOnLowMemory
        {
            get { return autoUnloadUnusedAssetsOnLowMemory; }
            set { autoUnloadUnusedAssetsOnLowMemory = value; }
        }

        /// <summary>最近一次前后台暂停状态；尚未收到回调时为 <c>null</c>。</summary>
        public bool? LastPausedState { get; private set; }

        /// <summary>最近一次焦点状态；尚未收到回调时为 <c>null</c>。</summary>
        public bool? LastFocusState { get; private set; }

        /// <summary>本次进程生命周期内累计收到的低内存警告次数。</summary>
        public int LowMemoryCount { get; private set; }

        private void OnEnable()
        {
            Application.lowMemory += HandleLowMemory;
        }

        private void OnDisable()
        {
            Application.lowMemory -= HandleLowMemory;
        }

        private void OnApplicationPause(bool paused)
        {
            NotifyApplicationPause(paused);
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            NotifyApplicationFocus(hasFocus);
        }

        private void HandleLowMemory()
        {
            NotifyLowMemory();
        }

        /// <summary>分发前后台暂停状态（由 Unity 生命周期调用，也可在自动化测试中直接触发）。</summary>
        public void NotifyApplicationPause(bool paused)
        {
            LastPausedState = paused;
            Debug.Log(LogPrefix + "PAUSE paused=" + paused);
            InvokeBoolSafely(ApplicationPaused, paused);
        }

        /// <summary>分发应用焦点状态（由 Unity 生命周期调用，也可在自动化测试中直接触发）。</summary>
        public void NotifyApplicationFocus(bool hasFocus)
        {
            LastFocusState = hasFocus;
            Debug.Log(LogPrefix + "FOCUS focused=" + hasFocus);
            InvokeBoolSafely(ApplicationFocused, hasFocus);
        }

        /// <summary>分发低内存警告，并按配置尝试卸载未使用资源。</summary>
        public void NotifyLowMemory()
        {
            LowMemoryCount++;
            Debug.LogWarning(LogPrefix + "LOW_MEMORY count=" + LowMemoryCount);
            InvokeActionSafely(LowMemoryWarning);
            if (autoUnloadUnusedAssetsOnLowMemory && Application.isPlaying)
            {
                Resources.UnloadUnusedAssets();
            }
        }

        private static void InvokeBoolSafely(Action<bool>? handlers, bool value)
        {
            if (handlers == null)
            {
                return;
            }

            Delegate[] list = handlers.GetInvocationList();
            for (int i = 0; i < list.Length; i++)
            {
                try
                {
                    ((Action<bool>)list[i]).Invoke(value);
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                }
            }
        }

        private static void InvokeActionSafely(Action? handlers)
        {
            if (handlers == null)
            {
                return;
            }

            Delegate[] list = handlers.GetInvocationList();
            for (int i = 0; i < list.Length; i++)
            {
                try
                {
                    ((Action)list[i]).Invoke();
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                }
            }
        }

        /// <summary>校验持久化目录读写、原子替换与清理权限（覆盖 Android 外部/内部私有目录行为，不残留文件或空目录）。</summary>
        public static bool RunStoragePermissionProbe()
        {
            string root = Application.persistentDataPath;
            if (string.IsNullOrWhiteSpace(root))
            {
                Debug.LogWarning(LogPrefix + "STORAGE_PROBE ok=False reason=EmptyPersistentDataPath");
                return false;
            }

            string probeDir = Path.Combine(root, "aifw-probe");
            string fileA = Path.Combine(probeDir, "probe-a.txt");
            string fileB = Path.Combine(probeDir, "probe-b.txt");
            string backup = Path.Combine(probeDir, "probe.bak");
            bool ok = false;
            try
            {
                Directory.CreateDirectory(probeDir);
                File.WriteAllText(fileA, "v1", Encoding.UTF8);
                File.WriteAllText(fileB, "v2", Encoding.UTF8);
                File.Replace(fileB, fileA, backup);
                string content = File.ReadAllText(fileA, Encoding.UTF8);
                string bakContent = File.ReadAllText(backup, Encoding.UTF8);
                ok = string.Equals(content, "v2", StringComparison.Ordinal)
                    && string.Equals(bakContent, "v1", StringComparison.Ordinal);

                Debug.Log(LogPrefix + "STORAGE_PROBE ok=" + ok + " dir=aifw-probe");
                return ok;
            }
            catch (Exception ex)
            {
                Debug.LogError(LogPrefix + "STORAGE_PROBE ok=False dir=aifw-probe err=" + ex.GetType().Name + ":" + ex.Message);
                return false;
            }
            finally
            {
                TryDeleteFile(fileA);
                TryDeleteFile(fileB);
                TryDeleteFile(backup);
                TryDeleteEmptyDirectory(probeDir);
            }
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception)
            {
                // 清理失败不覆盖主结果
            }
        }

        private static void TryDeleteEmptyDirectory(string path)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: false);
                }
            }
            catch (Exception)
            {
                // 目录非空或清理失败时静默忽略，避免掩盖主结果
            }
        }
    }
}
