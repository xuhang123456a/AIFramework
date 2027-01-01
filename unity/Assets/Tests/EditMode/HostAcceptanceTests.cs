using System;
using System.Collections.Generic;
using AIFramework.Adapters.Unity;
using AIFramework.Adapters.Unity.Assets;
using NUnit.Framework;
using UnityEngine;

namespace AIFramework.Tests.EditMode
{
    /// <summary>
    /// 通用资源运行上下文与租约账本（<see cref="UnityAssetRuntimeContext"/> / <see cref="AssetScope"/> / <see cref="AssetLease"/>）EditMode 验收。
    /// </summary>
    public sealed class HostAcceptanceTests
    {
        [Test]
        public void AssetRuntimeContext_TwoInstancesDoNotShareStaticState()
        {
            IUnityAssetRuntimeContext editor = UnityAssetRuntimeContext.ForEditorPreview();
            IUnityAssetRuntimeContext yoo = UnityAssetRuntimeContext.ForYooAsset("CustomPkg");

            Assert.AreEqual(UnityAssetBackend.EditorPreview, editor.Backend);
            Assert.AreEqual("DefaultPackage", editor.PackageName);
            Assert.AreEqual(UnityAssetBackend.YooAsset, yoo.Backend);
            Assert.AreEqual("CustomPkg", yoo.PackageName);
            Assert.AreNotSame(editor, yoo);

            IUnitySceneLoader editorScenes = editor.CreateSceneLoader();
            IUnitySceneLoader yooScenes = yoo.CreateSceneLoader();
            Assert.AreEqual(UnityAssetBackend.EditorPreview, editorScenes.Backend);
            Assert.AreEqual(UnityAssetBackend.YooAsset, yooScenes.Backend);
            Assert.AreNotSame(editorScenes, yooScenes);

            Assert.IsInstanceOf<UnityAssetLoader>(editor.CreateAssetLoader());
            Assert.AreEqual(UnityAssetBackend.EditorPreview, editor.Backend);
            Assert.AreEqual("DefaultPackage", editor.PackageName);
            Assert.AreEqual(UnityAssetBackend.YooAsset, yoo.Backend);
            Assert.AreEqual("CustomPkg", yoo.PackageName);

            IUnityAssetProvider provider = editor.CreateUnityAssetProvider();
            Assert.IsNotNull(provider);
            var canceled = provider.InstantiateAsync("../invalid", null, new System.Threading.CancellationToken(true));
            Assert.IsTrue(canceled.IsCanceled, "取消应先于资源查找。");
            var invalid = provider.InstantiateAsync("../invalid");
            Assert.IsTrue(invalid.IsFaulted);
            Assert.IsInstanceOf<ArgumentException>(invalid.Exception!.InnerException);
            Assert.AreEqual(0, provider.ActiveHandleCount);

            Assert.Throws<InvalidOperationException>(() => yoo.CreateUnityAssetProvider());
            Assert.Throws<InvalidOperationException>(() => yoo.CreateAssetLoader());

            IUnityAssetRuntimeContext editorAgain = UnityAssetRuntimeContext.ForEditorPreview();
            Assert.AreEqual(UnityAssetBackend.EditorPreview, editorAgain.Backend);
            Assert.AreNotSame(editor, editorAgain);

            Assert.IsFalse(yooScenes.LoadSync("NoSuchScene"), "Yoo 包无效时 LoadSync 应返回 false。");
            Assert.Throws<ArgumentException>(() => UnityAssetRuntimeContext.ForYooAsset("  "));
            Assert.AreEqual("TrimmedPkg", UnityAssetRuntimeContext.ForYooAsset(" TrimmedPkg ").PackageName);
        }

        private static Texture2D CreateDummyAsset(string name)
        {
            var tex = new Texture2D(2, 2);
            tex.name = name;
            return tex;
        }

        [Test]
        public void AssetScope_SameAssetRetainedTwice_TracksIndependentLeases()
        {
            using var scope = new AssetScope();
            var asset = CreateDummyAsset("scope-test");
            int releaseCount = 0;

            try
            {
                AssetLease first = scope.Retain(asset, () => releaseCount++);
                AssetLease second = scope.Retain(asset, () => releaseCount++);

                Assert.AreEqual(2, scope.ActiveHandleCount);
                Assert.IsTrue(first.IsActive);
                Assert.IsTrue(second.IsActive);
                Assert.AreNotEqual(first.Id, second.Id);
                Assert.AreSame(scope, first.Scope);
                Assert.AreSame(asset, first.Asset);

                first.Dispose();
                Assert.AreEqual(1, scope.ActiveHandleCount);
                Assert.IsFalse(first.IsActive);
                Assert.IsTrue(second.IsActive);
                Assert.AreEqual(1, releaseCount);

                second.Dispose();
                Assert.AreEqual(0, scope.ActiveHandleCount);
                Assert.IsFalse(second.IsActive);
                Assert.AreEqual(2, releaseCount);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(asset);
            }
        }

        [Test]
        public void AssetScope_DisposeLeaseTwice_IsIdempotent()
        {
            using var scope = new AssetScope();
            var asset = CreateDummyAsset("scope-idempotent");
            int releaseCount = 0;

            try
            {
                AssetLease lease = scope.Retain(asset, () => releaseCount++);
                lease.Dispose();
                lease.Dispose();
                lease.Dispose();

                Assert.AreEqual(1, releaseCount);
                Assert.AreEqual(0, scope.ActiveHandleCount);
                Assert.IsFalse(lease.IsActive);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(asset);
            }

            default(AssetLease).Dispose();
            Assert.IsFalse(default(AssetLease).IsActive);
        }

        [Test]
        public void AssetScope_ReleaseAll_ReleasesInReverseOrder_AndIsIdempotent()
        {
            using var scope = new AssetScope();
            var assets = new[]
            {
                CreateDummyAsset("scope-order-1"),
                CreateDummyAsset("scope-order-2"),
                CreateDummyAsset("scope-order-3")
            };
            var released = new List<int>();

            try
            {
                AssetLease a = scope.Retain(assets[0], () => released.Add(1));
                AssetLease b = scope.Retain(assets[1], () => released.Add(2));
                AssetLease c = scope.Retain(assets[2], () => released.Add(3));
                Assert.AreEqual(3, scope.ActiveHandleCount);

                scope.ReleaseAll();

                CollectionAssert.AreEqual(new[] { 3, 2, 1 }, released);
                Assert.AreEqual(0, scope.ActiveHandleCount);
                Assert.IsFalse(a.IsActive);
                Assert.IsFalse(b.IsActive);
                Assert.IsFalse(c.IsActive);

                a.Dispose();
                b.Dispose();
                c.Dispose();
                scope.ReleaseAll();
                CollectionAssert.AreEqual(new[] { 3, 2, 1 }, released);
            }
            finally
            {
                for (int i = 0; i < assets.Length; i++)
                {
                    UnityEngine.Object.DestroyImmediate(assets[i]);
                }
            }
        }

        [Test]
        public void AssetScope_RetainAfterDispose_ThrowsObjectDisposedException()
        {
            var scope = new AssetScope();
            var asset = CreateDummyAsset("scope-disposed");
            try
            {
                AssetLease lease = scope.Retain(asset, () => { });
                Assert.AreEqual(1, scope.ActiveHandleCount);
                Assert.IsFalse(scope.IsDisposed);

                scope.Dispose();

                Assert.IsTrue(scope.IsDisposed);
                Assert.AreEqual(0, scope.ActiveHandleCount);
                Assert.IsFalse(lease.IsActive);
                Assert.Throws<ObjectDisposedException>(() => scope.Retain(asset, () => { }));

                scope.Dispose();
                Assert.IsTrue(scope.IsDisposed);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(asset);
            }
        }

        [Test]
        public void AssetScope_ReleaseThrowing_DoesNotBlockRemainingReleases()
        {
            using var scope = new AssetScope();
            var assets = new[]
            {
                CreateDummyAsset("scope-throw-1"),
                CreateDummyAsset("scope-throw-2"),
                CreateDummyAsset("scope-throw-3")
            };
            var released = new List<int>();

            try
            {
                scope.Retain(assets[0], () => released.Add(1));
                scope.Retain(assets[1], () =>
                {
                    released.Add(2);
                    throw new InvalidOperationException("boom");
                });
                scope.Retain(assets[2], () => released.Add(3));
                Assert.AreEqual(3, scope.ActiveHandleCount);

                Assert.DoesNotThrow(() => scope.ReleaseAll());

                CollectionAssert.AreEqual(new[] { 3, 2, 1 }, released);
                Assert.AreEqual(0, scope.ActiveHandleCount);
                Assert.IsFalse(scope.IsDisposed);
            }
            finally
            {
                for (int i = 0; i < assets.Length; i++)
                {
                    UnityEngine.Object.DestroyImmediate(assets[i]);
                }
            }

            var scope2 = new AssetScope();
            var a = CreateDummyAsset("scope-throw-dispose-1");
            var b = CreateDummyAsset("scope-throw-dispose-2");
            int firstReleased = 0;
            try
            {
                scope2.Retain(a, () => firstReleased++);
                scope2.Retain(b, () => throw new InvalidOperationException("boom on dispose"));
                Assert.DoesNotThrow(() => scope2.Dispose());
                Assert.IsTrue(scope2.IsDisposed);
                Assert.AreEqual(0, scope2.ActiveHandleCount);
                Assert.AreEqual(1, firstReleased);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(a);
                UnityEngine.Object.DestroyImmediate(b);
            }
        }

        [Test]
        public void AssetScope_RetainNullArguments_ThrowsArgumentNullException()
        {
            using var scope = new AssetScope();
            var asset = CreateDummyAsset("scope-null");
            try
            {
                Assert.Throws<ArgumentNullException>(() => scope.Retain(null, () => { }));
                Assert.Throws<ArgumentNullException>(() => scope.Retain(asset, null));
                Assert.AreEqual(0, scope.ActiveHandleCount);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(asset);
            }
        }
    }
}
