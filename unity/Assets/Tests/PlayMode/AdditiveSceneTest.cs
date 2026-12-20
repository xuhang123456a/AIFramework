using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace AIFramework.Tests.PlayMode
{
    /// <summary>每个测试独占一份叠加场景。断言失败也等待卸载，避免下一个用例借用旧控制器。</summary>
    public abstract class AdditiveSceneTest
    {
        private string _ownedScene;

        protected IEnumerator LoadTestScene(string name)
        {
            Assert.IsFalse(SceneManager.GetSceneByName(name).isLoaded, name + " 已加载。");
            _ownedScene = name;
            var load = SceneManager.LoadSceneAsync(name, LoadSceneMode.Additive);
            Assert.IsNotNull(load, name + " 不在 Build Settings 中。");
            yield return load;
            Assert.IsTrue(SceneManager.GetSceneByName(name).isLoaded);
            Assert.AreEqual(1, Object.FindObjectsByType<EventSystem>(FindObjectsSortMode.None).Length,
                name + " 必须只有一个 EventSystem。");
        }

        [UnityTearDown]
        public IEnumerator UnloadTestScene()
        {
            if (_ownedScene == null) yield break;
            Scene scene = SceneManager.GetSceneByName(_ownedScene);
            _ownedScene = null;
            if (!scene.isLoaded) yield break;
            yield return SceneManager.UnloadSceneAsync(scene);
            Assert.IsFalse(scene.isLoaded, "测试场景没有卸载。");
        }
    }
}
