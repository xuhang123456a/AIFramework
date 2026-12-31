using AIFramework.Adapters.Unity.Assets;
using NUnit.Framework;
using UnityEngine;

namespace AIFramework.Tests.PlayMode
{
    public sealed class PoolOwnershipTests
    {
        private GameObject _prefab;

        [SetUp]
        public void SetUp() => _prefab = new GameObject("PoolOwnershipTest");

        [TearDown]
        public void TearDown() => Object.Destroy(_prefab);

        [Test]
        public void GameObjectPool_DuplicateReturnCannotLeaseOneInstanceTwice()
        {
            using var pool = new GameObjectPool(_prefab);
            var item = pool.Rent();
            pool.Return(item);
            pool.Return(item);
            Assert.AreEqual(1, pool.AvailableCount);
            var first = pool.Rent();
            var second = pool.Rent();
            pool.Return(first);
            pool.Return(second);
            Assert.AreNotSame(first, second);
        }

        [Test]
        public void ComponentPool_CallbackFailureDoesNotLeaveAnOrphanedLease()
        {
            using var brokenRent = new ComponentPool<Transform>(_prefab.transform,
                onRent: _ => throw new System.InvalidOperationException());
            Assert.Throws<System.InvalidOperationException>(() => brokenRent.Rent());
            Assert.AreEqual(0, brokenRent.ActiveCount);
            using var brokenReturn = new ComponentPool<Transform>(_prefab.transform,
                onReturn: _ => throw new System.InvalidOperationException());
            var item = brokenReturn.Rent();
            Assert.Throws<System.InvalidOperationException>(() => brokenReturn.Return(item));
            Assert.AreEqual(0, brokenReturn.ActiveCount);
            Assert.AreEqual(0, brokenReturn.AvailableCount);
            Assert.DoesNotThrow(() => brokenReturn.Return(item));
        }

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator GameObjectPool_DestroyedAndLateReturnsDrainOnlyOwnedItems()
        {
            using var pool = new GameObjectPool(_prefab);
            var gone = pool.Rent();
            var late = pool.Rent();
            Object.Destroy(gone);
            yield return null;
            pool.Return(gone);
            Assert.AreEqual(1, pool.ActiveCount);
            pool.Dispose();
            pool.Return(_prefab);
            pool.Return(late);
            yield return null;
            Assert.IsTrue(late == null);
            Assert.IsTrue(_prefab != null);
            Assert.AreEqual(0, pool.ActiveCount);
        }

        [Test]
        public void ComponentPool_ForeignAndRepeatedReturnsCannotRunCallbacks()
        {
            int callbacks = 0;
            using var pool = new ComponentPool<Transform>(_prefab.transform, onReturn: _ => callbacks++);
            using var other = new ComponentPool<Transform>(_prefab.transform);
            var own = pool.Rent();
            var foreign = other.Rent();
            try
            {
                pool.Return(foreign);
                Assert.IsTrue(foreign.gameObject.activeSelf);
                Assert.AreEqual(1, pool.ActiveCount);
                pool.Return(own);
                pool.Return(own);
                Assert.AreEqual(1, callbacks);
                Assert.AreEqual(1, pool.AvailableCount);
            }
            finally
            {
                pool.Return(own);
                other.Return(foreign);
            }
        }
    }
}
