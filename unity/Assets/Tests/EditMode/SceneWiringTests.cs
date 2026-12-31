using System;
using System.Collections.Generic;
using AIFramework.Boot.AOT;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace AIFramework.Tests.EditMode
{
    /// <summary>
    /// 启动场景纯净守卫：确认 <c>BootScene</c> 只挂纯 AOT 的 <see cref="BootController"/>，
    /// 绝不静态挂载任何热更程序集（<c>AIFramework.Adapters.Unity</c> 等）中的组件。
    /// </summary>
    public sealed class SceneWiringTests
    {
        [Test]
        public void BusinessPrefabs_HaveNoMissingScriptsOrBrokenObjectReferences()
        {
            string[] roots = Array.FindAll(new[]
            {
                "Assets/Business", "Assets/AIFrameworkDemo/Prefabs", "Assets/AIFrameworkDemo/MineSweeper"
            }, AssetDatabase.IsValidFolder);
            Assert.IsNotEmpty(roots);
            string[] guids = AssetDatabase.FindAssets("t:Prefab", roots);
            Assert.IsNotEmpty(guids, "未找到业务预制体，不能视为引用检查通过。");
            var failures = new List<string>();
            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                Assert.IsNotNull(prefab, path);
                foreach (Transform node in prefab.GetComponentsInChildren<Transform>(true))
                {
                    string location = path + " / " + AnimationUtility.CalculateTransformPath(node, prefab.transform);
                    foreach (Component component in node.GetComponents<Component>())
                    {
                        if (component == null)
                        {
                            failures.Add(location + " Missing Script");
                            continue;
                        }

                        using var serialized = new SerializedObject(component);
                        using var property = serialized.GetIterator();
                        // SerializeReference 可形成环，同一宿主的引用 ID 只展开一次。
                        HashSet<long> visited = null;
                        bool descend = true;
                        while (property.Next(descend))
                        {
                            descend = property.propertyType != SerializedPropertyType.ManagedReference ||
                                (visited ??= new HashSet<long>()).Add(property.managedReferenceId);
                            if (property.propertyType == SerializedPropertyType.ObjectReference &&
                                property.objectReferenceValue == null && property.objectReferenceInstanceIDValue != 0)
                                failures.Add(location + " " + component.GetType().Name + "." + property.propertyPath);
                        }
                    }
                }
            }
            Assert.IsEmpty(failures, string.Join("\n", failures));
        }

        [Test]
        public void BootScene_ContainsPureAotBootControllerOnly()
        {
            UnityEngine.SceneManagement.Scene scene = EditorSceneManager.OpenScene(
                "Assets/AIFrameworkDemo/Scenes/BootScene.unity",
                OpenSceneMode.Additive);

            try
            {
                GameObject[] roots = scene.GetRootGameObjects();
                bool foundBootController = false;
                for (int i = 0; i < roots.Length; i++)
                {
                    MonoBehaviour[] behaviours = roots[i].GetComponentsInChildren<MonoBehaviour>(true);
                    for (int k = 0; k < behaviours.Length; k++)
                    {
                        MonoBehaviour behaviour = behaviours[k];
                        if (behaviour == null)
                        {
                            Assert.Fail("BootScene 存在丢失脚本，根节点：" + roots[i].name);
                        }

                        if (behaviour is BootController)
                        {
                            foundBootController = true;
                        }

                        string assemblyName = behaviour.GetType().Assembly.GetName().Name ?? string.Empty;
                        Assert.IsFalse(
                            Array.IndexOf(HotUpdatePackage.HotUpdateAssemblies, assemblyName) >= 0,
                            "BootScene 不能静态挂载热更程序集组件：" + behaviour.GetType().FullName + " (" + assemblyName + ")。");
                    }
                }

                Assert.IsTrue(foundBootController, "BootScene 缺少纯 AOT 组件 BootController（请重新生成场景）。");
            }
            finally
            {
                EditorSceneManager.CloseScene(scene, true);
            }
        }
    }
}
