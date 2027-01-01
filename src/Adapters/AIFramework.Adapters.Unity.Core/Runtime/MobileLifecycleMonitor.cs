#nullable enable
using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace AIFramework.Adapters.Unity
{
    /// <summary>
    /// 移动生命周期与持久化目录探针：记录前后台切换、焦点变化、系统低内存回调及持久化目录原子替换自检，
    /// 供真机尖峰验收与线上排障使用（零业务依赖）。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class MobileLifecycleMonitor : MonoBehaviour
    {
        private const string LogPrefix = "[AIFramework/Lifecycle] ";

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
            Debug.Log(LogPrefix + "PAUSE paused=" + paused);
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            Debug.Log(LogPrefix + "FOCUS focused=" + hasFocus);
        }

        private void HandleLowMemory()
        {
            Debug.LogWarning(LogPrefix + "LOW_MEMORY");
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
