#nullable enable
#if ENABLE_IL2CPP && UNITY_STANDALONE_WIN && !UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using HybridCLR;
using UnityEngine;
#endif

namespace AIFramework.Adapters.Unity.Scene
{
    internal static class HotUpdatePlayer
    {
#if ENABLE_IL2CPP && UNITY_STANDALONE_WIN && !UNITY_EDITOR
        private static bool _started;
#endif

        public static void Start()
        {
#if ENABLE_IL2CPP && UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if (_started) { return; }
            _started = true;

            string[] arguments = Environment.GetCommandLineArgs();
            if (Array.IndexOf(arguments, "-aifw-no-hot-update") >= 0)
            {
                Debug.Log("[HybridCLR] 已跳过热更，使用母包启动。");
                return;
            }

            try
            {
                string bundled = Path.Combine(Application.streamingAssetsPath, HotUpdatePackage.DirectoryName);
                byte[] assembly = ReadSelectedPackage(arguments, bundled);
                LoadAotMetadata(bundled);

                Assembly loaded = Assembly.Load(assembly);
                if (loaded.GetName().Name != HotUpdatePackage.AssemblyName)
                {
                    throw new InvalidDataException("热更程序集名不匹配。");
                }

                Type entry = loaded.GetType("AIFramework.HotUpdate.HotUpdateInfo", throwOnError: true)!;
                if (entry.GetMethod("SelfCheck", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, null) is not true)
                {
                    throw new InvalidDataException("热更入口自检失败。");
                }

                string version = (string?)entry.GetMethod("Describe", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, null)
                    ?? throw new InvalidDataException("热更入口缺少版本说明。");
                Debug.Log("[HybridCLR] 启动成功 " + version);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[HybridCLR] 热更启动失败，继续启动母包。" + (ex.InnerException ?? ex));
            }
#endif
        }

#if ENABLE_IL2CPP && UNITY_STANDALONE_WIN && !UNITY_EDITOR
        private static byte[] ReadSelectedPackage(string[] arguments, string bundled)
        {
            int index = Array.IndexOf(arguments, "-aifw-hot-update-dir");
            if (index >= 0)
            {
                try
                {
                    if (index + 1 == arguments.Length)
                    {
                        throw new ArgumentException("-aifw-hot-update-dir 缺少目录。");
                    }

                    return HotUpdatePackage.Read(arguments[index + 1]);
                }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is ArgumentException || ex is UnauthorizedAccessException)
                {
                    Debug.LogWarning("[HybridCLR] 本地补丁不可用，改用随包版本。" + ex.Message);
                }
            }

            return HotUpdatePackage.Read(bundled);
        }

        private static void LoadAotMetadata(string bundled)
        {
            foreach (string name in File.ReadAllLines(Path.Combine(bundled, HotUpdatePackage.MetadataList)))
            {
                if (Path.GetFileName(name) != name || !name.EndsWith(".dll", StringComparison.Ordinal))
                {
                    throw new InvalidDataException("AOT 元数据清单中的程序集名无效：" + name);
                }

                byte[] metadata = File.ReadAllBytes(Path.Combine(bundled, "AOT", name + ".bytes"));
                var result = RuntimeApi.LoadMetadataForAOTAssembly(metadata, HomologousImageMode.SuperSet);
                if (result != LoadImageErrorCode.OK)
                {
                    throw new InvalidOperationException("AOT 元数据加载失败 " + name + " (" + result + ")");
                }
            }
        }
#endif
    }
}
