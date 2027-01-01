using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AIFramework.Adapters.Unity.Assets;
using AIFramework.Adapters.Unity.Ui;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AIFramework.Tests.EditMode
{
    public sealed class WindowLifetimeTests
    {
        private sealed class DummyPanel : MonoBehaviour { }

        private sealed class Assets : IUnityAssetProvider, IDisposable
        {
            public readonly List<GameObject> Created = new List<GameObject>();
            public readonly List<Object> Released = new List<Object>();
            public Action OnRelease;
            public TaskCompletionSource<GameObject> Pending;
            public int ActiveHandleCount => Created.Count - Released.Count;
            public T TryLoad<T>(string key) where T : Object => throw new NotSupportedException();
            public Task<T> LoadAsync<T>(string key, CancellationToken cancellationToken = default)
                where T : Object => throw new NotSupportedException();
            public Task<GameObject> InstantiateAsync(string key, Transform parent = null,
                CancellationToken cancellationToken = default)
            {
                var go = new GameObject(key);
                go.AddComponent<DummyPanel>();
                Created.Add(go);
                return Pending?.Task ?? Task.FromResult(go);
            }

            public void Release(Object asset)
            {
                Released.Add(asset);
                var callback = OnRelease;
                OnRelease = null;
                callback?.Invoke();
            }

            public void Dispose()
            {
                foreach (var go in Created)
                    if (go != null) Object.DestroyImmediate(go);
            }
        }

        [Test]
        public async Task CloseAll_DiscardsPendingLoadButKeepsNextWindow()
        {
            using var assets = new Assets();
            using var windows = new UIManager(assets);
            var completion = new TaskCompletionSource<GameObject>();
            assets.Pending = completion;
            var late = windows.OpenAsync<DummyPanel>("old");
            windows.CloseAll();
            assets.Pending = null;
            var current = await windows.OpenAsync<DummyPanel>("new");
            completion.SetResult(assets.Created[0]);
            try
            {
                await late;
                Assert.Fail("已关闭批次的窗口重新入栈。");
            }
            catch (OperationCanceledException) { }
            Assert.AreEqual(1, windows.OpenCount);
            Assert.AreSame(assets.Created[0], assets.Released[0]);
            Assert.IsTrue(windows.Close(current));
            Assert.AreEqual(0, assets.ActiveHandleCount);
        }

        [Test]
        public async Task DestroyedParent_CannotReceiveLateWindow()
        {
            using var assets = new Assets();
            var root = new GameObject("root");
            using var windows = new UIManager(assets, root.transform);
            assets.Pending = new TaskCompletionSource<GameObject>();
            var late = windows.OpenAsync<DummyPanel>("late");
            Object.DestroyImmediate(root);
            assets.Pending.SetResult(assets.Created[0]);
            try
            {
                await late;
                Assert.Fail("父节点已销毁，窗口仍然打开。");
            }
            catch (OperationCanceledException) { }
            Assert.AreEqual(0, windows.OpenCount);
            Assert.AreEqual(0, assets.ActiveHandleCount);
        }

        [Test]
        public async Task CloseAll_DetachesStackBeforeReleaseCallbacks()
        {
            using var assets = new Assets();
            using var windows = new UIManager(assets);
            await windows.OpenAsync<DummyPanel>("first");
            await windows.OpenAsync<DummyPanel>("second");
            assets.OnRelease = () => windows.CloseTop();
            windows.CloseAll();
            CollectionAssert.AreEqual(new[] { assets.Created[1], assets.Created[0] }, assets.Released);
        }

        [Test]
        public async Task Dispose_AttemptsEveryReleaseEvenWhenFirstThrows()
        {
            using var assets = new Assets();
            using var windows = new UIManager(assets);
            await windows.OpenAsync<DummyPanel>("first");
            await windows.OpenAsync<DummyPanel>("second");
            assets.OnRelease = () => throw new InvalidOperationException("release");
            Assert.Throws<InvalidOperationException>(() => windows.Dispose());
            Assert.AreEqual(0, windows.OpenCount);
            Assert.AreEqual(0, assets.ActiveHandleCount);
        }
    }
}
