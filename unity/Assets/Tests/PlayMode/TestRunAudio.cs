using NUnit.Framework.Interfaces;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestRunner;

[assembly: TestRunCallback(typeof(AIFramework.Tests.PlayMode.TestRunAudio))]

namespace AIFramework.Tests.PlayMode
{
    /// <summary>测试宿主空场景在用例之间仍会跑帧。加载业务场景后只使用该场景自己的监听器。</summary>
    public sealed class TestRunAudio : ITestRunCallback
    {
        private AudioListener _listener;
        private Scene _runner;

        public void RunStarted(ITest testsToRun)
        {
            if (!Application.isPlaying) return;
            _runner = SceneManager.GetActiveScene();
            _listener = new GameObject("TestRunnerAudio").AddComponent<AudioListener>();
            SceneManager.sceneLoaded += OnLoaded;
            SceneManager.sceneUnloaded += OnUnloaded;
        }

        private void OnLoaded(Scene scene, LoadSceneMode mode)
        {
            if (_listener != null && scene != _runner) _listener.enabled = false;
        }

        private void OnUnloaded(Scene scene)
        {
            if (_listener == null) return;
            for (int i = 0; i < SceneManager.sceneCount; ++i)
            {
                Scene remaining = SceneManager.GetSceneAt(i);
                if (remaining != scene && remaining != _runner && remaining.isLoaded) return;
            }
            _listener.enabled = true;
        }

        public void RunFinished(ITestResult testResults)
        {
            SceneManager.sceneLoaded -= OnLoaded;
            SceneManager.sceneUnloaded -= OnUnloaded;
            if (_listener != null) Object.Destroy(_listener.gameObject);
        }

        public void TestStarted(ITest test) { }
        public void TestFinished(ITestResult result) { }
    }
}
