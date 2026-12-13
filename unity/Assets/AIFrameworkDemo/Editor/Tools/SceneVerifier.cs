#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using AIFramework.Adapters.Unity;
using AIFramework.Adapters.Unity.Battle;
using AIFramework.Adapters.Unity.Lobby;
using AIFramework.Adapters.Unity.Scene;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AIFramework.Demo.Editor
{
    /// <summary>
    /// 场景装配校验：确认每个生成的场景里**该挂的组件都在、该注入的引用都非空**。
    /// <para>
    /// <b>为什么需要它</b>：场景由编辑器脚本生成，字段通过 <c>SerializedObject</c> 注入；
    /// 只要字段名打错一个字母，Unity 不会报错，只会在运行时静默拿到 <c>null</c>，
    /// 表现为"按钮点了没反应"。形状级编译校验也查不出这种问题（它只编译代码）。
    /// 这里用反射读 <c>[SerializeField]</c> 私有字段，能在离屏 batchmode 里就把这类错误打出来。
    /// </para>
    /// <para>
    /// 用法：<c>Unity.exe -batchmode -quit -projectPath &lt;unity&gt; -executeMethod AIFramework.Demo.Editor.SceneVerifier.VerifyAll</c>；
    /// 校验失败会抛异常，使 Unity 以非 0 退出码结束（可用于 CI 与生成脚本的守门）。
    /// </para>
    /// </summary>
    public static class SceneVerifier
    {
        /// <summary>
        /// 校验全部场景；有任何问题都抛 <see cref="InvalidOperationException"/>。
        /// <para>
        /// <b>场景清单来自 <see cref="SceneCatalog.All"/></b>，不再本地维护一份：
        /// 这里要求"场景里必须挂哪个组件""要不要 Canvas"，
        /// 与生成清单、Build Settings 清单共用同一条登记，加场景时不会漏校验。
        /// </para>
        /// </summary>
        [MenuItem("AIFramework/校验场景装配", priority = 11)]
        public static void VerifyAll()
        {
            var failures = new List<string>();
            int sceneCount = 0;

            foreach (SceneCatalog.SceneEntry entry in SceneCatalog.All)
            {
                sceneCount++;

                if (!System.IO.File.Exists(entry.AssetPath))
                {
                    failures.Add(entry.AssetPath + "：场景文件不存在（先生成场景）");
                    continue;
                }

                Scene scene = EditorSceneManager.OpenScene(entry.AssetPath);
                VerifyScene(entry, scene, failures);
            }

            if (failures.Count > 0)
            {
                var message = new StringBuilder();
                message.Append("场景装配校验失败（").Append(failures.Count).Append(" 项）：");
                for (int i = 0; i < failures.Count; i++)
                {
                    message.Append('\n').Append("  - ").Append(failures[i]);
                }

                throw new InvalidOperationException(message.ToString());
            }

            Debug.Log("[AIFramework] 场景装配校验通过：" + sceneCount + " 个场景，组件与注入引用全部就位。");
        }

        private static void VerifyScene(SceneCatalog.SceneEntry entry, Scene scene, List<string> failures)
        {
            GameObject[] roots = scene.GetRootGameObjects();
            if (roots.Length == 0)
            {
                failures.Add(entry.AssetPath + "：场景为空");
                return;
            }

            var components = new List<MonoBehaviour>();
            for (int i = 0; i < roots.Length; i++)
            {
                components.AddRange(roots[i].GetComponentsInChildren<MonoBehaviour>(true));
            }

            bool found = false;
            for (int i = 0; i < components.Count; i++)
            {
                MonoBehaviour component = components[i];
                if (component == null)
                {
                    continue;
                }

                if (entry.ControllerType.IsInstanceOfType(component))
                {
                    found = true;
                }

                VerifySerializedReferences(entry.AssetPath, component, failures);
            }

            if (!found)
            {
                failures.Add(entry.AssetPath + "：缺少组件 " + entry.ControllerType.Name);
            }

            if (entry.RequiresCanvas)
            {
                // Canvas 继承 Component 而不是 MonoBehaviour，必须单独扫。
                var canvases = new List<Canvas>();
                for (int i = 0; i < roots.Length; i++)
                {
                    canvases.AddRange(roots[i].GetComponentsInChildren<Canvas>(true));
                }

                if (canvases.Count == 0)
                {
                    failures.Add(entry.AssetPath + "：UI 场景缺少 Canvas");
                }
            }
        }

        /// <summary>
        /// 用反射检查 <c>[SerializeField]</c> 私有字段：引用类型不得为空，字符串不得为空。
        /// 只检查对象引用与字符串——值类型（int/float/enum）有默认值，不算"漏注入"。
        /// </summary>
        private static void VerifySerializedReferences(string scenePath, MonoBehaviour component, List<string> failures)
        {
            Type type = component.GetType();
            FieldInfo[] fields = type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

            for (int i = 0; i < fields.Length; i++)
            {
                FieldInfo field = fields[i];
                bool serialized = field.IsPublic || field.GetCustomAttribute<SerializeField>() != null;
                if (!serialized)
                {
                    continue;
                }

                // 只看我们自己声明的字段：Unity 内置组件（Text/Image/Button/EventSystem…）的
                // m_FontData / m_Material / m_Sprite / m_Padding 等在正常场景里就允许为空，
                // 把它们算成"漏注入"只会淹没真正的错误。
                if (IsUnityDeclared(field))
                {
                    continue;
                }

                if (field.FieldType.IsValueType)
                {
                    continue;
                }

                // Unity 永不序列化 C# 委托（运行时回调钩子），不得当作"漏注入"。
                if (typeof(Delegate).IsAssignableFrom(field.FieldType))
                {
                    continue;
                }

                object? value = field.GetValue(component);
                string where = scenePath + " → " + GameObjectName(component) + "." + type.Name + "." + field.Name;

                if (field.FieldType == typeof(string))
                {
                    // 少数字符串字段"空"是合法配置而不是漏注入，按类型名+字段名显式豁免。
                    // 用豁免清单而不是放宽整条规则：规则仍然严格，豁免项一眼可审计。
                    if (!IsOptionalEmptyString(type, field) && string.IsNullOrEmpty((string?)value))
                    {
                        failures.Add(where + "：字符串为空");
                    }

                    continue;
                }

                // 数组/集合要按元素判空：Collider[] 本身不是 UnityEngine.Object，
                // 直接 as Object 会永远得到 null（这里踩过一次）。
                if (field.FieldType.IsArray)
                {
                    var array = value as Array;
                    if (array == null || array.Length == 0)
                    {
                        failures.Add(where + "：数组为空（未注入）");
                        continue;
                    }

                    bool hasNullElement = false;
                    for (int e = 0; e < array.Length; e++)
                    {
                        if (array.GetValue(e) as UnityEngine.Object == null)
                        {
                            hasNullElement = true;
                            break;
                        }
                    }

                    if (hasNullElement)
                    {
                        failures.Add(where + "：数组含空元素");
                    }

                    continue;
                }

                if (typeof(UnityEngine.Object).IsAssignableFrom(field.FieldType))
                {
                    var unityObject = value as UnityEngine.Object;
                    if (unityObject == null)
                    {
                        failures.Add(where + "：引用未注入（null）");
                    }
                }
                else if (value == null)
                {
                    failures.Add(where + "：引用未注入（null）");
                }
            }
        }

        /// <summary>
        /// 允许为空的字符串字段清单。
        /// <para>
        /// <b>为什么需要它</b>：旧规则把所有字符串一律判非空，但 YooAsset 的 CDN 地址在
        /// <c>OfflinePlayMode</c> 下本来就该留空——那不是漏注入，是正确配置。
        /// 把这类字段放进豁免清单，既保住"引用漏注入必须报错"，又不制造假阳性。
        /// </para>
        /// </summary>
        private static bool IsOptionalEmptyString(Type componentType, FieldInfo field)
        {
            if (componentType.Name != "BootController")
            {
                return false;
            }

            return field.Name == "packageName"
                || field.Name == "hostServerUrl"
                || field.Name == "fallbackHostServerUrl";
        }

        /// <summary>字段是否由 Unity 自己的程序集声明（UnityEngine / UnityEngine.UI 等）。</summary>
        private static bool IsUnityDeclared(FieldInfo field)
        {
            Type? declaring = field.DeclaringType;
            if (declaring == null)
            {
                return true;
            }

            if (declaring.Assembly == typeof(MonoBehaviour).Assembly)
            {
                return true;
            }

            string? ns = declaring.Namespace;
            return ns != null && (
                ns == "UnityEngine" || ns.StartsWith("UnityEngine.", StringComparison.Ordinal) ||
                ns == "TMPro" || ns.StartsWith("TMPro.", StringComparison.Ordinal));
        }

        private static string GameObjectName(MonoBehaviour component)
        {
            GameObject? go = component.gameObject;
            return go != null ? go.name : "(null)";
        }
    }
}
