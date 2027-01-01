using System.Collections;
using AIFramework.Adapters.Unity.Ui;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace AIFramework.Tests.PlayMode
{
    /// <summary>
    /// 安全区与 UI 层级排序的运行时 PlayMode 验收（零 Demo 场景依赖，直接构造 Canvas + SafeAreaFitter + CanvasSortOrder）。
    /// </summary>
    public sealed class SafeAreaAndLayerTests
    {
        [UnityTest]
        public IEnumerator SafeAreaFitter_And_CanvasSortOrder_ApplyValidAnchorsAndHudOrder()
        {
            var canvasGo = new GameObject("TestHudCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasSortOrder));
            var safeAreaGo = new GameObject("SafeArea", typeof(RectTransform), typeof(SafeAreaFitter));
            safeAreaGo.transform.SetParent(canvasGo.transform, false);

            try
            {
                CanvasSortOrder sortOrder = canvasGo.GetComponent<CanvasSortOrder>();
                sortOrder.Apply();

                // 等 Awake/OnEnable/首帧 Update 跑完
                yield return null;
                yield return null;

                SafeAreaFitter fitter = safeAreaGo.GetComponent<SafeAreaFitter>();
                SafeAreaAnchors anchors = fitter.CurrentAnchors;
                Assert.That(anchors.MinX, Is.InRange(0f, 1f), "MinX 必须是 0..1 的归一化值。");
                Assert.That(anchors.MinY, Is.InRange(0f, 1f), "MinY 必须是 0..1 的归一化值。");
                Assert.That(anchors.MaxX, Is.InRange(0f, 1f), "MaxX 必须是 0..1 的归一化值。");
                Assert.That(anchors.MaxY, Is.InRange(0f, 1f), "MaxY 必须是 0..1 的归一化值。");
                Assert.LessOrEqual(anchors.MinX, anchors.MaxX, "左锚点不得越过右锚点。");
                Assert.LessOrEqual(anchors.MinY, anchors.MaxY, "下锚点不得越过上锚点。");

                Assert.AreEqual(200, (int)UiLayerKind.Hud, "UiLayerKind.Hud 必须为 200。");
                Assert.AreEqual(200, sortOrder.AppliedSortOrder, "HUD 层 sortingOrder 应为 200。");
            }
            finally
            {
                Object.Destroy(canvasGo);
            }
        }
    }
}
