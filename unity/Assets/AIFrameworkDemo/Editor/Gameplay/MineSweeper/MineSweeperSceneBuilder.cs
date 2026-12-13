#nullable enable
using AIFramework.Adapters.Unity.Battle;
using AIFramework.Adapters.Unity.Ui;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace AIFramework.Demo.Editor
{
    /// <summary>
    /// 一键生成扫雷场景：
    /// <list type="bullet">
    /// <item>正交相机 + <see cref="AudioListener"/>（配合 <c>ScreenSpaceCamera</c> 让格子/扫雷粒子与 UI 正确穿插排序）；</item>
    /// <item>实例化原版 <c>MineSweeperGame.prefab</c> 并写回 14×14 / 45 雷 / 6 安全区默认玩法参数；</item>
    /// <item>装配 <see cref="MineSweeperAudioPlayer"/>（绑定全部 29 份原版音效）；</item>
    /// <item>搭建高排序 <see cref="MineSweeperHudOverlay"/>（右上角计时器、左上角重开/静音、结算明细与玩法说明弹窗）。</item>
    /// </list>
    /// </summary>
    public static class MineSweeperSceneBuilder
    {
        private const string SceneFolder = "Assets/AIFrameworkDemo/Scenes";
        private const string ScenePath = SceneFolder + "/MineSweeperScene.unity";

        private const string GamePrefabPath = "Assets/AIFrameworkDemo/MineSweeper/Prefabs/MineSweeperGame.prefab";
        private const string SoundsFolder = "Assets/AIFrameworkDemo/MineSweeper/Sounds/";
        private const string MikadoFontPath = "Assets/AIFrameworkDemo/MineSweeper/Deps2/Mikado Black SDF.asset";
        private const string MikadoBlacklineMatPath = "Assets/AIFrameworkDemo/MineSweeper/Deps2/default/Mikado Black SDF_blackline.mat";

        private const string TimerIconPath = "Assets/AIFrameworkDemo/MineSweeper/Deps/UI/Timer/time.png";
        private const string PanelFramePath = "Assets/AIFrameworkDemo/MineSweeper/Deps/UI/frame_item.png";
        private const string GreenButtonPath = "Assets/AIFrameworkDemo/MineSweeper/Deps/UI/Button/btn_lv.png";
        private const string BlueButtonPath = "Assets/AIFrameworkDemo/MineSweeper/Deps/UI/Button/btn_lan.png";
        private const string CloseButtonPath = "Assets/AIFrameworkDemo/MineSweeper/Deps/UI/Button/btn_close.png";

        private const float ReferenceWidth = 1080f;
        private const float ReferenceHeight = 1920f;

        /// <summary>生成扫雷场景并保存到 <c>Assets/AIFrameworkDemo/Scenes/MineSweeperScene.unity</c>。</summary>
        [MenuItem("AIFramework/创建扫雷场景", priority = 6)]
        public static void CreateMineSweeperScene()
        {
            GameObject? prefab = AssetDatabase.LoadAssetAtPath<GameObject>(GamePrefabPath);
            if (prefab == null)
            {
                Debug.LogError("[AIFramework] 找不到扫雷主预制体：" + GamePrefabPath);
                return;
            }

            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            EnsureFolder("Assets/AIFrameworkDemo");
            EnsureFolder(SceneFolder);

            Camera camera = CreateCamera();
            EnsureEventSystem();
            Canvas canvas = CreateCanvas(camera);

            var instantiated = PrefabUtility.InstantiatePrefab(prefab, canvas.transform) as GameObject;
            if (instantiated == null)
            {
                Debug.LogError("[AIFramework] 实例化扫雷预制体失败：" + GamePrefabPath);
                return;
            }

            GameObject instance = instantiated;
            instance.name = "MineSweeperGame";

            var rootRect = instance.GetComponent<RectTransform>();
            if (rootRect != null)
            {
                rootRect.anchorMin = Vector2.zero;
                rootRect.anchorMax = Vector2.one;
                rootRect.offsetMin = Vector2.zero;
                rootRect.offsetMax = Vector2.zero;
            }

            if (instance.GetComponent<SafeAreaFitter>() == null)
            {
                instance.AddComponent<SafeAreaFitter>();
            }

            ConfigureBootstrap(instance);
            CreateAudioPlayer();
            CreateHudOverlay(canvas);

            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.Refresh();

            Debug.Log("[AIFramework] 扫雷场景已生成：" + ScenePath);
        }

        private static void ConfigureBootstrap(GameObject gameInstance)
        {
            MineSweeperBootstrap? bootstrap = gameInstance.GetComponent<MineSweeperBootstrap>();
            if (bootstrap == null)
            {
                Debug.LogError("[AIFramework] MineSweeperGame.prefab 根节点缺少 MineSweeperBootstrap。");
                return;
            }

            var serialized = new SerializedObject(bootstrap);
            serialized.FindProperty("rows").intValue = 14;
            serialized.FindProperty("cols").intValue = 14;
            serialized.FindProperty("targetMines").intValue = 45;
            serialized.FindProperty("safeZoneSize").intValue = 6;
            serialized.FindProperty("seed").intValue = 0;
            serialized.FindProperty("energyThreshold").intValue = 20;
            serialized.FindProperty("guideType").intValue = 0;
            serialized.FindProperty("pasue").boolValue = false;
            serialized.FindProperty("test").boolValue = false;
            serialized.FindProperty("isReplay").boolValue = false;
            serialized.FindProperty("gamestatus").intValue = 0;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private static Camera CreateCamera()
        {
            var cameraGo = new GameObject("Main Camera");
            cameraGo.tag = "MainCamera";
            cameraGo.transform.position = new Vector3(0f, 0f, -10f);

            var camera = cameraGo.AddComponent<Camera>();
            camera.orthographic = true;
            camera.orthographicSize = 5f;
            camera.nearClipPlane = -50f;
            camera.farClipPlane = 100f;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.08f, 0.12f, 0.22f, 1f);

            cameraGo.AddComponent<AudioListener>();
            return camera;
        }

        private static void EnsureEventSystem()
        {
            var eventSystemGo = new GameObject("EventSystem");
            eventSystemGo.AddComponent<EventSystem>();
            eventSystemGo.AddComponent<StandaloneInputModule>();
        }

        private static Canvas CreateCanvas(Camera worldCamera)
        {
            var canvasGo = new GameObject("Canvas");
            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = worldCamera;
            canvas.planeDistance = 10f;
            canvas.sortingOrder = 0;
            canvas.additionalShaderChannels =
                AdditionalCanvasShaderChannels.TexCoord1
                | AdditionalCanvasShaderChannels.Normal
                | AdditionalCanvasShaderChannels.Tangent;

            var scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(ReferenceWidth, ReferenceHeight);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0f;

            canvasGo.AddComponent<GraphicRaycaster>();
            return canvas;
        }

        private static void CreateAudioPlayer()
        {
            var audioGo = new GameObject("MineSweeperAudio");
            var player = audioGo.AddComponent<MineSweeperAudioPlayer>();

            var serialized = new SerializedObject(player);
            BindClip(serialized, "bgmClip", "MS_bgm.ogg");
            BindClip(serialized, "clickPickClip", "MS_click_pick.ogg");
            BindClip(serialized, "clickCheckClip", "MS_click_check.ogg");
            BindClip(serialized, "clickChangeClip", "MS_click_change.ogg");
            BindClip(serialized, "signFlagClip", "MS_sign_flag.ogg");
            BindClip(serialized, "mineHitClip", "MS_mine_hit.ogg");

            BindClip(serialized, "openScore1Clip", "MS_open_score1.ogg");
            BindClip(serialized, "openScore2Clip", "MS_open_score2.ogg");
            BindClip(serialized, "openScore3Clip", "MS_open_score3.ogg");
            BindClip(serialized, "openScore4Clip", "MS_open_score4.ogg");

            BindClip(serialized, "propClickClip", "MS_prop_click.ogg");
            BindClip(serialized, "propGetClip", "MS_prop_get.ogg");
            BindClip(serialized, "propScanClip", "MS_prop_scan.ogg");
            BindClip(serialized, "propDetectClip", "MS_prop_detect.ogg");

            BindClip(serialized, "voiceGoodClip", "MS_voice_good.ogg");
            BindClip(serialized, "voiceGreatClip", "MS_voice_great.ogg");
            BindClip(serialized, "voiceAwesomeClip", "MS_voice_awesome.ogg");
            BindClip(serialized, "voiceExcellentClip", "MS_voice_excellent.ogg");

            BindClip(serialized, "timeHintClip", "MS_time_hint.ogg");
            BindClip(serialized, "countdownTickClip", "MineSweeper_countdown.ogg");
            BindClip(serialized, "countdownSecondClip", "mahjong_countdown_second.ogg");
            BindClip(serialized, "timeOutClip", "MS_time_out.ogg");
            BindClip(serialized, "allClearClip", "MS_all_clear.ogg");

            BindClip(serialized, "winScore1Clip", "MS_win_score1.ogg");
            BindClip(serialized, "winScore2Clip", "MS_win_score2.ogg");
            BindClip(serialized, "winScore3Clip", "MS_win_score3.ogg");
            BindClip(serialized, "winScore4Clip", "MS_win_score4.ogg");
            BindClip(serialized, "winScrollClip", "MS_win_scroll.ogg");
            BindClip(serialized, "winScrollEndClip", "MS_win_scroll_end.ogg");

            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void BindClip(SerializedObject serialized, string fieldName, string fileName)
        {
            string path = SoundsFolder + fileName;
            AudioClip? clip = AssetDatabase.LoadAssetAtPath<AudioClip>(path);
            if (clip == null)
            {
                Debug.LogError("[AIFramework] 缺少扫雷音效：" + path);
                return;
            }

            serialized.FindProperty(fieldName).objectReferenceValue = clip;
        }

        private static void CreateHudOverlay(Canvas parentCanvas)
        {
            TMP_FontAsset? font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(MikadoFontPath);
            Material? blacklineMat = AssetDatabase.LoadAssetAtPath<Material>(MikadoBlacklineMatPath);
            Sprite? timerIcon = AssetDatabase.LoadAssetAtPath<Sprite>(TimerIconPath);
            Sprite? panelFrame = AssetDatabase.LoadAssetAtPath<Sprite>(PanelFramePath);
            Sprite? greenBtnSprite = AssetDatabase.LoadAssetAtPath<Sprite>(GreenButtonPath);
            Sprite? blueBtnSprite = AssetDatabase.LoadAssetAtPath<Sprite>(BlueButtonPath);
            Sprite? closeSprite = AssetDatabase.LoadAssetAtPath<Sprite>(CloseButtonPath);

            RectTransform overlayRt = CreateUiObject("MineSweeperHudOverlay", parentCanvas.transform);
            StretchFull(overlayRt);
            overlayRt.gameObject.AddComponent<SafeAreaFitter>();

            var overlayCanvas = overlayRt.gameObject.AddComponent<Canvas>();
            overlayCanvas.overrideSorting = true;
            overlayCanvas.sortingOrder = 50;
            overlayCanvas.additionalShaderChannels =
                AdditionalCanvasShaderChannels.TexCoord1
                | AdditionalCanvasShaderChannels.Normal
                | AdditionalCanvasShaderChannels.Tangent;

            overlayRt.gameObject.AddComponent<GraphicRaycaster>();
            var overlay = overlayRt.gameObject.AddComponent<MineSweeperHudOverlay>();

            // 顶部对齐容器：挂 AdapterUIScale 与 MineSweeperGame/Top 保持同比例缩放，防止宽屏/高屏错位
            RectTransform topHudRoot = CreateUiObject("TopHudRoot", overlayRt);
            topHudRoot.anchorMin = new Vector2(0.5f, 1f);
            topHudRoot.anchorMax = new Vector2(0.5f, 1f);
            topHudRoot.pivot = new Vector2(0.5f, 1f);
            topHudRoot.anchoredPosition = Vector2.zero;
            topHudRoot.sizeDelta = new Vector2(ReferenceWidth, 320f);
            var topScale = topHudRoot.gameObject.AddComponent<AdapterUIScale>();
            topScale._rectTransform = parentCanvas.GetComponent<RectTransform>();

            // 1. 右上角倒计时框（与左侧 Mines (-347, -156) 左右对称，使用原版 234x67 红色胶囊底图）
            RectTransform timerBox = CreateUiObject("TimerBox", topHudRoot);
            timerBox.anchorMin = new Vector2(0.5f, 1f);
            timerBox.anchorMax = new Vector2(0.5f, 1f);
            timerBox.pivot = new Vector2(0.5f, 0.5f);
            timerBox.anchoredPosition = new Vector2(347f, -156f);
            timerBox.sizeDelta = new Vector2(234f, 67f);
            var timerBg = timerBox.gameObject.AddComponent<Image>();
            timerBg.sprite = timerIcon;
            timerBg.type = Image.Type.Simple;
            timerBg.color = Color.white;
            timerBg.preserveAspect = true;

            TextMeshProUGUI timerText = CreateTmpText("TimerText", timerBox, font, "03:00", 38f, Color.white);
            if (blacklineMat != null)
            {
                timerText.fontSharedMaterial = blacklineMat;
            }

            RectTransform timerTextRt = timerText.rectTransform;
            timerTextRt.anchorMin = Vector2.zero;
            timerTextRt.anchorMax = Vector2.one;
            timerTextRt.offsetMin = new Vector2(12f, 4f);
            timerTextRt.offsetMax = new Vector2(-12f, -2f);

            // 2. 左上角重开与静音按钮（避开 Mines / Score / Energy）
            Button restartBtn = CreateActionButton(
                "RestartButton", topHudRoot, font, blacklineMat, blueBtnSprite, "RESTART",
                new Vector2(0.5f, 1f), new Vector2(-405f, -52f), new Vector2(190f, 66f), 25f);

            Button muteBtn = CreateActionButton(
                "MuteButton", topHudRoot, font, blacklineMat, blueBtnSprite, "SFX: ON",
                new Vector2(0.5f, 1f), new Vector2(-205f, -52f), new Vector2(190f, 66f), 25f);
            TextMeshProUGUI muteLabel = muteBtn.GetComponentInChildren<TextMeshProUGUI>();

            // 3. 结算明细弹窗
            RectTransform settlePanel = CreateModalBackdrop("SettlePanel", overlayRt);
            RectTransform settleCard = CreateCard("SettleCard", settlePanel, panelFrame, new Vector2(780f, 880f));

            TextMeshProUGUI settleTitle = CreateTmpText("Title", settleCard, font, "ALL CLEAR!", 58f, new Color32(0xFF, 0xDF, 0x5E, 255));
            if (blacklineMat != null)
            {
                settleTitle.fontSharedMaterial = blacklineMat;
            }

            PlaceAnchored(settleTitle.rectTransform, new Vector2(0.5f, 1f), new Vector2(0f, -74f), new Vector2(680f, 80f));

            TextMeshProUGUI settleTotal = CreateTmpText("TotalScore", settleCard, font, "0", 72f, Color.white);
            if (blacklineMat != null)
            {
                settleTotal.fontSharedMaterial = blacklineMat;
            }

            PlaceAnchored(settleTotal.rectTransform, new Vector2(0.5f, 1f), new Vector2(0f, -166f), new Vector2(680f, 92f));

            TextMeshProUGUI baseRow = CreateBreakdownRow(settleCard, font, "Base Score", -270f, Color.white);
            TextMeshProUGUI completeRow = CreateBreakdownRow(settleCard, font, "Completion Bonus", -345f, new Color32(0x8D, 0xF5, 0x8A, 255));
            TextMeshProUGUI timeRow = CreateBreakdownRow(settleCard, font, "Time Bonus", -420f, new Color32(0x8D, 0xF5, 0x8A, 255));
            TextMeshProUGUI energyRow = CreateBreakdownRow(settleCard, font, "Energy Bonus", -495f, new Color32(0x8D, 0xF5, 0x8A, 255));
            TextMeshProUGUI unusedRow = CreateBreakdownRow(settleCard, font, "Unused Items", -570f, new Color32(0x8D, 0xF5, 0x8A, 255));
            TextMeshProUGUI penaltyRow = CreateBreakdownRow(settleCard, font, "Mine Penalty", -645f, new Color32(0xFF, 0x7A, 0x7A, 255));

            Button settleRestartBtn = CreateActionButton(
                "PlayAgainButton", settleCard, font, blacklineMat, greenBtnSprite, "PLAY AGAIN",
                new Vector2(0.5f, 0f), new Vector2(0f, 92f), new Vector2(380f, 102f), 38f);

            settlePanel.gameObject.SetActive(false);

            // 4. 玩法说明弹窗（由预制体自带 ? 按钮打开）
            RectTransform infoPanel = CreateModalBackdrop("InfoPanel", overlayRt);
            RectTransform infoCard = CreateCard("InfoCard", infoPanel, panelFrame, new Vector2(820f, 840f));

            TextMeshProUGUI infoTitle = CreateTmpText("InfoTitle", infoCard, font, "HOW TO PLAY", 50f, new Color32(0xFF, 0xDF, 0x5E, 255));
            if (blacklineMat != null)
            {
                infoTitle.fontSharedMaterial = blacklineMat;
            }

            PlaceAnchored(infoTitle.rectTransform, new Vector2(0.5f, 1f), new Vector2(0f, -68f), new Vector2(680f, 70f));

            const string rulesBody =
                "- Pure no-guess Minesweeper with a guaranteed safe start zone.\n\n" +
                "- Tap to Reveal / Flag depending on bottom Mode toggle.\n\n" +
                "- Long-press (0.5s) or Right-Click performs the opposite action.\n\n" +
                "- Tap an opened number once its mines are flagged/hit to Chord.\n\n" +
                "- Hitting a mine deducts score & clears Energy, without ending the run.\n\n" +
                "- Fill Energy to earn Scanner (cross) & Probe (auto-flag mine).";

            TextMeshProUGUI infoBody = CreateTmpText("InfoBody", infoCard, font, rulesBody, 29f, new Color(0.92f, 0.96f, 1f, 1f));
            infoBody.alignment = TextAlignmentOptions.TopLeft;
            infoBody.textWrappingMode = TextWrappingModes.Normal;
            RectTransform infoBodyRt = infoBody.rectTransform;
            infoBodyRt.anchorMin = new Vector2(0.5f, 0.5f);
            infoBodyRt.anchorMax = new Vector2(0.5f, 0.5f);
            infoBodyRt.anchoredPosition = new Vector2(0f, 10f);
            infoBodyRt.sizeDelta = new Vector2(700f, 520f);

            Button infoCloseBtn = CreateActionButton(
                "CloseInfoButton", infoCard, font, blacklineMat, greenBtnSprite, "GOT IT",
                new Vector2(0.5f, 0f), new Vector2(0f, 82f), new Vector2(320f, 92f), 34f);

            if (closeSprite != null)
            {
                RectTransform xRt = CreateUiObject("TopCloseIcon", infoCard);
                PlaceAnchored(xRt, new Vector2(1f, 1f), new Vector2(-42f, -42f), new Vector2(46f, 46f));
                var xImg = xRt.gameObject.AddComponent<Image>();
                xImg.sprite = closeSprite;
                xImg.preserveAspect = true;
                xImg.raycastTarget = false;
            }

            infoPanel.gameObject.SetActive(false);

            var serialized = new SerializedObject(overlay);
            serialized.FindProperty("timerText").objectReferenceValue = timerText;
            serialized.FindProperty("restartButton").objectReferenceValue = restartBtn;
            serialized.FindProperty("muteButton").objectReferenceValue = muteBtn;
            serialized.FindProperty("muteLabel").objectReferenceValue = muteLabel;

            serialized.FindProperty("settlePanel").objectReferenceValue = settlePanel.gameObject;
            serialized.FindProperty("settleTitleText").objectReferenceValue = settleTitle;
            serialized.FindProperty("settleTotalScoreText").objectReferenceValue = settleTotal;
            serialized.FindProperty("settleBaseScoreText").objectReferenceValue = baseRow;
            serialized.FindProperty("settleCompleteBonusText").objectReferenceValue = completeRow;
            serialized.FindProperty("settleTimeBonusText").objectReferenceValue = timeRow;
            serialized.FindProperty("settleEnergyBonusText").objectReferenceValue = energyRow;
            serialized.FindProperty("settleUnusedBonusText").objectReferenceValue = unusedRow;
            serialized.FindProperty("settlePenaltyText").objectReferenceValue = penaltyRow;
            serialized.FindProperty("settleRestartButton").objectReferenceValue = settleRestartBtn;

            serialized.FindProperty("infoPanel").objectReferenceValue = infoPanel.gameObject;
            serialized.FindProperty("infoCloseButton").objectReferenceValue = infoCloseBtn;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private static TextMeshProUGUI CreateBreakdownRow(
            RectTransform card,
            TMP_FontAsset? font,
            string title,
            float yOffset,
            Color valueColor)
        {
            RectTransform rowRt = CreateUiObject("Row_" + title.Replace(" ", string.Empty), card);
            PlaceAnchored(rowRt, new Vector2(0.5f, 1f), new Vector2(0f, yOffset), new Vector2(640f, 56f));

            TextMeshProUGUI labelTmp = CreateTmpText("Label", rowRt, font, title, 32f, new Color(0.84f, 0.9f, 1f, 1f));
            labelTmp.alignment = TextAlignmentOptions.Left;
            RectTransform lRt = labelTmp.rectTransform;
            lRt.anchorMin = new Vector2(0f, 0f);
            lRt.anchorMax = new Vector2(0.65f, 1f);
            lRt.offsetMin = Vector2.zero;
            lRt.offsetMax = Vector2.zero;

            TextMeshProUGUI valueTmp = CreateTmpText("Value", rowRt, font, "0", 34f, valueColor);
            valueTmp.alignment = TextAlignmentOptions.Right;
            RectTransform vRt = valueTmp.rectTransform;
            vRt.anchorMin = new Vector2(0.65f, 0f);
            vRt.anchorMax = new Vector2(1f, 1f);
            vRt.offsetMin = Vector2.zero;
            vRt.offsetMax = Vector2.zero;

            return valueTmp;
        }

        private static RectTransform CreateModalBackdrop(string name, Transform parent)
        {
            RectTransform rt = CreateUiObject(name, parent);
            StretchFull(rt);
            var img = rt.gameObject.AddComponent<Image>();
            img.color = new Color(0.02f, 0.04f, 0.09f, 0.78f);
            img.raycastTarget = true;
            return rt;
        }

        private static RectTransform CreateCard(string name, Transform parent, Sprite? frameSprite, Vector2 size)
        {
            RectTransform rt = CreateUiObject(name, parent);
            PlaceAnchored(rt, new Vector2(0.5f, 0.5f), Vector2.zero, size);
            var img = rt.gameObject.AddComponent<Image>();
            img.sprite = frameSprite;
            img.type = frameSprite != null ? Image.Type.Sliced : Image.Type.Simple;
            img.color = new Color(0.11f, 0.19f, 0.35f, 0.98f);
            return rt;
        }

        private static Button CreateActionButton(
            string name,
            Transform parent,
            TMP_FontAsset? font,
            Material? labelMaterial,
            Sprite? sprite,
            string label,
            Vector2 anchor,
            Vector2 pos,
            Vector2 size,
            float fontSize)
        {
            RectTransform rt = CreateUiObject(name, parent);
            PlaceAnchored(rt, anchor, pos, size);

            var img = rt.gameObject.AddComponent<Image>();
            img.sprite = sprite;
            img.type = Image.Type.Simple;
            img.color = Color.white;

            var btn = rt.gameObject.AddComponent<Button>();
            TextMeshProUGUI tmp = CreateTmpText("Label", rt, font, label, fontSize, Color.white);
            if (labelMaterial != null)
            {
                tmp.fontSharedMaterial = labelMaterial;
            }

            StretchFull(tmp.rectTransform);
            tmp.raycastTarget = false;
            return btn;
        }

        private static TextMeshProUGUI CreateTmpText(
            string name,
            Transform parent,
            TMP_FontAsset? font,
            string text,
            float fontSize,
            Color color)
        {
            RectTransform rt = CreateUiObject(name, parent);
            StretchFull(rt);
            var tmp = rt.gameObject.AddComponent<TextMeshProUGUI>();
            if (font != null)
            {
                tmp.font = font;
            }

            tmp.text = text;
            tmp.fontSize = fontSize;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.textWrappingMode = TextWrappingModes.NoWrap;
            tmp.color = color;
            tmp.raycastTarget = false;
            return tmp;
        }

        private static RectTransform CreateUiObject(string name, Transform parent)
        {
            var go = new GameObject(name);
            var rt = go.AddComponent<RectTransform>();
            rt.SetParent(parent, false);
            return rt;
        }

        private static void StretchFull(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        private static void PlaceAnchored(RectTransform rt, Vector2 anchor, Vector2 anchoredPos, Vector2 size)
        {
            rt.anchorMin = anchor;
            rt.anchorMax = anchor;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;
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
