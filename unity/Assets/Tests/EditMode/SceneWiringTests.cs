using System;
using System.Collections.Generic;
using AIFramework.Boot.AOT;
using NUnit.Framework;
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
                            continue;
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
