#nullable enable
using AIFramework.Adapters.Unity.Battle;
using AIFramework.Adapters.Unity.Ui;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace AIFramework.Demo.Editor
{
    /// <summary>
    /// 一键生成扫雷场景：<b>直接实例化原版 <c>MineSweeperGame.prefab</c></b>，
    /// 不再用代码手搭界面。
    /// <para>
    /// <b>为什么改成实例化原版预制体</b>：手搭的界面与原版差异极大——原版是
    /// 「Top 栏（雷数/分数/能量）+ Scroll View 里的 grid_bg 棋盘 + Botttom（模式切换）」
    /// 三段结构，棋盘还支持拖拽缩放；而手搭版本把这三段压成了一条竖排布局，
    /// 观感与操作全都不对。要"一模一样"，唯一正确的做法就是用原版预制体。
    /// </para>
    /// <para>
    /// <b>为什么预制体里的脚本引用能直接生效</b>：<c>GameUIManager.cs</c> 与
    /// <c>MineSweeperBootstrap.cs</c> 的 <c>.meta</c> 被写成与原版相同的 GUID，
    /// 预制体按 GUID 找脚本，因此序列化的字段绑定（雷数/分数/能量/棋盘容器…）会自动接上，
    /// 不需要本脚本再逐个 <c>SerializedObject.FindProperty</c> 赋值。
    /// </para>
    /// <para>
    /// <b>为什么还要建 Camera / EventSystem / Canvas</b>：预制体本身只是界面内容，
    /// 不含渲染与事件系统；场景必须提供这些才能点击与显示。
    /// </para>
    /// </summary>
    public static class MineSweeperSceneBuilder
    {
        private const string SceneFolder = "Assets/AIFrameworkDemo/Scenes";
        private const string ScenePath = SceneFolder + "/MineSweeperScene.unity";

        /// <summary>原版玩法主预制体路径。</summary>
        private const string GamePrefabPath = "Assets/AIFrameworkDemo/MineSweeper/Prefabs/MineSweeperGame.prefab";

        /// <summary>参考分辨率宽（与原版一致：竖屏 1080×1920）。</summary>
        private const float ReferenceWidth = 1080f;

        /// <summary>参考分辨率高。</summary>
        private const float ReferenceHeight = 1920f;

        /// <summary>生成扫雷场景并保存到 <c>Assets/AIFrameworkDemo/Scenes/MineSweeperScene.unity</c>。</summary>
        [MenuItem("AIFramework/创建扫雷场景", priority = 6)]
        public static void CreateMineSweeperScene()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(GamePrefabPath);
            if (prefab == null)
            {
                Debug.LogError("[AIFramework] 找不到扫雷主预制体：" + GamePrefabPath);
                return;
            }

            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            EnsureFolder("Assets/AIFrameworkDemo");
            EnsureFolder(SceneFolder);

            CreateCamera();
            EnsureEventSystem();
            Canvas canvas = CreateCanvas();

            // 实例化原版预制体到 Canvas 下：界面结构、图片、动画挂点全部来自原版。
            var instantiated = PrefabUtility.InstantiatePrefab(prefab, canvas.transform) as GameObject;
            if (instantiated == null)
            {
                Debug.LogError("[AIFramework] 实例化扫雷预制体失败：" + GamePrefabPath);
                return;
            }

            GameObject instance = instantiated;
            instance.name = "MineSweeperGame";

            // 铺满屏幕：原版预制体根节点本来就是 0~1 拉伸的，这里只是确保 anchor 正确。
            var rootRect = instance.GetComponent<RectTransform>();
            if (rootRect != null)
            {
                rootRect.anchorMin = Vector2.zero;
                rootRect.anchorMax = Vector2.one;
                rootRect.offsetMin = Vector2.zero;
                rootRect.offsetMax = Vector2.zero;
            }

            // 安全区适配：刘海/挖孔不遮挡顶部栏与底部模式切换。
            var safeArea = instance.GetComponent<SafeAreaFitter>();
            if (safeArea == null)
            {
                instance.AddComponent<SafeAreaFitter>();
            }

            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.Refresh();

            Debug.Log("[AIFramework] 扫雷场景已生成：" + ScenePath
                + "，按 Play 运行（界面为原版预制体 MineSweeperGame）。");
        }

        private static void CreateCamera()
        {
            var cameraGo = new GameObject("Main Camera");
            cameraGo.transform.position = new Vector3(0f, 0f, -10f);
            var camera = cameraGo.AddComponent<Camera>();
            camera.orthographic = true;
        }

        private static void EnsureEventSystem()
        {
            var eventSystemGo = new GameObject("EventSystem");
            eventSystemGo.AddComponent<EventSystem>();
            eventSystemGo.AddComponent<StandaloneInputModule>();
        }

        private static Canvas CreateCanvas()
        {
            var canvasGo = new GameObject("Canvas");
            var canvas = canvasGo.AddComponent<Canvas>();

            // 分辨率自适应：与原版 1080×1920 竖屏基准一致，matchWidthOrHeight 0.5 兼顾平板与长屏。
            var scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(ReferenceWidth, ReferenceHeight);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvasGo.AddComponent<GraphicRaycaster>();
            return canvas;
        }

        private static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path))
            {
                return;
            }

            string parent = System.IO.Path.GetDirectoryName(path) ?? "Assets";
            parent = parent.Replace('\\', '/');
            string leaf = System.IO.Path.GetFileName(path);
            if (!AssetDatabase.IsValidFolder(parent))
            {
                EnsureFolder(parent);
            }

            AssetDatabase.CreateFolder(parent, leaf);
        }
    }
}
