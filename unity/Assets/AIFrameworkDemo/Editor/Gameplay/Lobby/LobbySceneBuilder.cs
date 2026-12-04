#nullable enable
using AIFramework.Adapters.Unity.Localization;
using AIFramework.Adapters.Unity.Lobby;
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
    /// 一键生成大厅场景：Canvas + 签到/商店/任务/邮件四个面板，并把控件引用喂给 HUD。
    /// <para>
    /// <b>为什么用脚本建场景而不是手写 <c>.unity</c> YAML</b>：手写 YAML 要拼 fileID/GUID，
    /// 错一个就整场景打不开，且 AI 无法可靠修改；脚本建场景可重复执行、结果确定，AI 只碰 C#。
    /// </para>
    /// <para>
    /// 生成后按 Play 即可：控制台会打印装配状态，点击按钮走真实切片链路（签到/商店/任务/邮件）。
    /// </para>
    /// </summary>
    public static class LobbySceneBuilder
    {
        private const string SceneFolder = "Assets/AIFrameworkDemo/Scenes";
        private const string ScenePath = SceneFolder + "/LobbyScene.unity";

        /// <summary>参考分辨率宽：UI 布局按这个宽度设计，运行时由 CanvasScaler 等比缩放。</summary>
        private const float ReferenceWidth = 1080f;

        /// <summary>参考分辨率高。</summary>
        private const float ReferenceHeight = 1920f;

        private const int LabelHeight = 28;
        private const int RowHeight = 34;
        private const int ListHeight = 150;

        [MenuItem("AIFramework/创建大厅场景", priority = 1)]
        public static void CreateLobbyScene()
        {
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            EnsureFolder("Assets/AIFrameworkDemo");
            EnsureFolder(SceneFolder);

            CreateCamera();
            EnsureEventSystem();

            Canvas canvas = CreateCanvas();

            // 层级：Canvas 排进 HUD(200) 层。layer 字段默认就是 UiLayerKind.Hud，这里不用再注入。
            // 其余 19 个场景接入 CanvasSortOrder 是机械改动（每个场景一行），本任务只验大厅，留给后续。
            canvas.gameObject.AddComponent<CanvasSortOrder>();

            // 安全区：层级从 "Canvas → LobbyRoot → 控件" 变成 "Canvas → SafeArea → LobbyRoot → 控件"。
            // SafeArea 先四向锚定铺满，运行时由 SafeAreaFitter 按 Screen.safeArea 把四条边收进来，
            // 刘海/挖孔/底部手势条只会压缩内容可用区，不会把控件顶到刘海底下。
            RectTransform safeArea = CreateContainer("SafeArea", canvas.transform);
            safeArea.anchorMin = Vector2.zero;
            safeArea.anchorMax = Vector2.one;
            safeArea.offsetMin = Vector2.zero;
            safeArea.offsetMax = Vector2.zero;
            safeArea.gameObject.AddComponent<SafeAreaFitter>();

            // 根容器挂到 SafeArea 下并铺满它：视觉留白交给布局组的 padding（像素单位、语义明确）。
            // 早期这里用 0.05..0.95 这种「画布百分比」边距，它既不知道刘海在哪（挡不住刘海），
            // 又会让留白随分辨率漂移——同样的 5% 在 1080p 是 54px、在 2K 是 108px。
            RectTransform root = CreateContainer("LobbyRoot", safeArea);
            root.anchorMin = Vector2.zero;
            root.anchorMax = Vector2.one;
            root.sizeDelta = Vector2.zero;
            root.offsetMin = Vector2.zero;
            root.offsetMax = Vector2.zero;

            var layout = root.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.spacing = 6f;
            layout.padding = new RectOffset(12, 12, 12, 12);
            layout.childAlignment = TextAnchor.UpperLeft;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            Text status = CreateLabel("Status", root, "装载中…");
            SetHeight(status.gameObject, LabelHeight);

            // 签到面板
            Text signInTitle = CreateLabel("SignInTitle", root, "签到");
            SetHeight(signInTitle.gameObject, LabelHeight);

            RectTransform signInGrid = CreateContainer("SignInGrid", root);
            SetHeight(signInGrid.gameObject, ListHeight);
            var gridLayout = signInGrid.gameObject.AddComponent<VerticalLayoutGroup>();
            gridLayout.spacing = 2f;
            gridLayout.childControlHeight = true;
            gridLayout.childForceExpandHeight = false;

            GameObject slotTemplate = CreateRowTemplate("SignInSlotTemplate", signInGrid, "第1天 未开");
            slotTemplate.SetActive(false);

            Button claimButton = CreateButton("ClaimButton", root, "领取今天");
            SetHeight(claimButton.gameObject, RowHeight);

            // 商店面板
            Text shopTitle = CreateLabel("ShopTitle", root, "商店");
            SetHeight(shopTitle.gameObject, LabelHeight);

            Text goldText = CreateLabel("GoldText", root, "金币 0");
            SetHeight(goldText.gameObject, LabelHeight);

            RectTransform shopList = CreateContainer("ShopList", root);
            SetHeight(shopList.gameObject, ListHeight);
            GameObject shopItemTemplate = CreateRowTemplate("ShopItemTemplate", shopList, "商品 0 · 0金");
            shopItemTemplate.SetActive(false);

            // 任务面板
            Text questTitle = CreateLabel("QuestTitle", root, "任务");
            SetHeight(questTitle.gameObject, LabelHeight);

            RectTransform questList = CreateContainer("QuestList", root);
            SetHeight(questList.gameObject, ListHeight);
            GameObject questItemTemplate = CreateRowTemplate("QuestItemTemplate", questList, "任务 0 0/1");
            questItemTemplate.SetActive(false);

            // 邮件面板
            Text mailTitle = CreateLabel("MailTitle", root, "邮件");
            SetHeight(mailTitle.gameObject, LabelHeight);

            RectTransform mailList = CreateContainer("MailList", root);
            SetHeight(mailList.gameObject, ListHeight);
            GameObject mailItemTemplate = CreateRowTemplate("MailItemTemplate", mailList, "邮件 0 附件 0×0");
            mailItemTemplate.SetActive(false);

            Button battleButton = CreateButton("BattleButton", root, "打一场（Realtime 内核）");
            SetHeight(battleButton.gameObject, RowHeight);

            Button cardBattleButton = CreateButton("CardBattleButton", root, "进入卡牌战斗场景");
            SetHeight(cardBattleButton.gameObject, RowHeight);

            Button match3Button = CreateButton("Match3Button", root, "进入三消场景");
            SetHeight(match3Button.gameObject, RowHeight);

            // 弹窗队列演示：三个不同优先级的弹窗入队，逐个关闭时按优先级出队（10 号最后）。
            Text popupStatus = CreateLabel("PopupStatus", root, "弹窗队列：0 个");
            SetHeight(popupStatus.gameObject, LabelHeight);
            Text popupTop = CreateLabel("PopupTop", root, "最近关闭：无");
            SetHeight(popupTop.gameObject, LabelHeight);
            Button pushButton = CreateButton("PopupPushButton", root, "推三个弹窗");
            SetHeight(pushButton.gameObject, RowHeight);
            Button closeButton = CreateButton("PopupCloseButton", root, "关掉一个");
            SetHeight(closeButton.gameObject, RowHeight);

            // 本地化演示：文案全部走 ILocalizationQuery，切语言时整条链路重查。
            Text languageText = CreateLabel("LanguageText", root, "语言：简体中文");
            SetHeight(languageText.gameObject, LabelHeight);
            Text playText = CreateLabel("LocalizedPlayText", root, "ui.play → 开始游戏");
            SetHeight(playText.gameObject, LabelHeight);
            Text fallbackText = CreateLabel("LocalizedFallbackText", root, "缺 key 回退：ui.missing");
            SetHeight(fallbackText.gameObject, LabelHeight);
            Button switchLanguageButton = CreateButton("SwitchLanguageButton", root, "切换语言");
            SetHeight(switchLanguageButton.gameObject, RowHeight);

            // 新手引导高亮条：标题 + 提示 + 高亮块（条件达成时点亮），点按钮上报"完成"。
            Text guideTitle = CreateLabel("GuideTitle", root, "引导：—");
            SetHeight(guideTitle.gameObject, LabelHeight);
            Text guideHint = CreateLabel("GuideHint", root, "—");
            SetHeight(guideHint.gameObject, LabelHeight);
            Image guideBadge = CreateBadge("GuideReachedBadge", root, new Color(1f, 0.85f, 0.2f, 0.85f));
            SetHeight(guideBadge.gameObject, LabelHeight);
            guideBadge.gameObject.SetActive(false);
            Button guideConfirmButton = CreateButton("GuideConfirmButton", root, "完成当前引导步");
            SetHeight(guideConfirmButton.gameObject, RowHeight);

            // 其余玩法场景统一用 SceneNavigator：不用往 LobbyController 里塞一堆字段，
            // 场景装配校验也会自动检查这些按钮的 targetScene/button 有没有漏注入。
            CreateSceneEntry(root, "ArenaButton", "进入竞技场场景", "ArenaScene");
            CreateSceneEntry(root, "TowerDefenseButton", "进入塔防场景", "TowerDefenseScene");
            CreateSceneEntry(root, "IdleButton", "进入放置场景", "IdleScene");
            CreateSceneEntry(root, "GachaButton", "进入抽卡场景", "GachaScene");
            CreateSceneEntry(root, "PuzzleButton", "进入解谜场景", "PuzzleScene");
            CreateSceneEntry(root, "TetrisButton", "进入俄罗斯方块场景", "TetrisScene");
            CreateSceneEntry(root, "AutoChessButton", "进入自走棋场景", "AutoChessScene");
            CreateSceneEntry(root, "RhythmButton", "进入音游场景", "RhythmScene");
            CreateSceneEntry(root, "BulletHellButton", "进入弹幕场景", "BulletHellScene");
            CreateSceneEntry(root, "RunnerButton", "进入跑酷场景", "RunnerScene");
            CreateSceneEntry(root, "PlatformerButton", "进入平台跳跃场景", "PlatformerScene");
            CreateSceneEntry(root, "RoguelikeButton", "进入肉鸽卡牌场景", "RoguelikeScene");
            CreateSceneEntry(root, "BoardGameButton", "进入棋类场景", "BoardGameScene");
            CreateSceneEntry(root, "TacticsButton", "进入战棋场景", "TacticsScene");
            CreateSceneEntry(root, "MergeButton", "进入合成场景", "MergeScene");
            CreateSceneEntry(root, "AsyncPvpButton", "进入异步PVP场景", "AsyncPvpScene");
            CreateSceneEntry(root, "TycoonButton", "进入模拟经营场景", "TycoonScene");
            CreateSceneEntry(root, "IdleRpgButton", "进入挂机 RPG 场景", "IdleRpgScene");
            CreateSceneEntry(root, "MonopolyButton", "进入大富翁场景", "MonopolyScene");
            CreateSceneEntry(root, "VisualNovelButton", "进入视觉小说场景", "VisualNovelScene");

            CreateOverlayLayer(canvas);

            // 控制器与四个皮肤
            var lobbyGo = new GameObject("Lobby");
            var controller = lobbyGo.AddComponent<LobbyController>();
            var signInHud = lobbyGo.AddComponent<SignInHud>();
            var shopHud = lobbyGo.AddComponent<ShopHud>();
            var questHud = lobbyGo.AddComponent<QuestHud>();
            var mailHud = lobbyGo.AddComponent<MailHud>();

            SetReference(controller, "signInHud", signInHud);
            SetReference(controller, "shopHud", shopHud);
            SetReference(controller, "questHud", questHud);
            SetReference(controller, "mailHud", mailHud);
            SetReference(controller, "battleButton", battleButton);
            SetReference(controller, "statusText", status);
            SetReference(controller, "cardBattleButton", cardBattleButton);
            SetReference(controller, "match3Button", match3Button);

            var popupHud = lobbyGo.AddComponent<AIFramework.Adapters.Unity.Lobby.PopupHud>();
            SetReference(popupHud, "statusText", popupStatus);
            SetReference(popupHud, "topText", popupTop);
            SetReference(popupHud, "pushButton", pushButton);
            SetReference(popupHud, "closeButton", closeButton);
            SetReference(controller, "popupHud", popupHud);

            var guideHighlightHud = lobbyGo.AddComponent<GuideHighlightHud>();
            SetReference(guideHighlightHud, "titleText", guideTitle);
            SetReference(guideHighlightHud, "hintText", guideHint);
            SetReference(guideHighlightHud, "highlightBadge", guideBadge);
            SetReference(controller, "guideHighlightHud", guideHighlightHud);

            var localizationHotSwitcher = lobbyGo.AddComponent<LocalizationHotSwitcher>();
            SetReference(controller, "localizationHotSwitcher", localizationHotSwitcher);
            var localizationHud = lobbyGo.AddComponent<AIFramework.Adapters.Unity.Lobby.LocalizationHud>();
            SetReference(localizationHud, "languageText", languageText);
            SetReference(localizationHud, "playText", playText);
            SetReference(localizationHud, "fallbackText", fallbackText);
            SetReference(localizationHud, "switchButton", switchLanguageButton);
            SetReference(controller, "localizationHud", localizationHud);

            SetReference(signInHud, "grid", signInGrid);
            SetReference(signInHud, "slotTemplate", slotTemplate);
            SetReference(signInHud, "claimButton", claimButton);

            SetReference(shopHud, "goldText", goldText);
            SetReference(shopHud, "list", shopList);
            SetReference(shopHud, "itemTemplate", shopItemTemplate);

            SetReference(questHud, "list", questList);
            SetReference(questHud, "itemTemplate", questItemTemplate);

            SetReference(mailHud, "list", mailList);
            SetReference(mailHud, "itemTemplate", mailItemTemplate);

            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.Refresh();

            Debug.Log("[AIFramework] 大厅场景已生成：" + ScenePath + "，按 Play 运行。");
        }

        private static void CreateCamera()
        {
            var cameraGo = new GameObject("Main Camera");
            cameraGo.transform.position = new Vector3(0f, 0f, -10f);
            cameraGo.AddComponent<Camera>();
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
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;

            // 分辨率自适应：UI 尺寸按「参考分辨率」而非物理像素走，同一套界面在 1080p 与 2K 上
            // 视觉占比才一致。matchWidthOrHeight = 0.5 让宽高各承担一半权重，
            // 竖屏手机（19.5:9）与平板（4:3）都不会出现某一维被压扁。
            var scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(ReferenceWidth, ReferenceHeight);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            canvasGo.AddComponent<GraphicRaycaster>();
            return canvas;
        }

        private static RectTransform CreateContainer(string name, Transform parent)
        {
            var go = new GameObject(name);
            var rect = go.AddComponent<RectTransform>();
            rect.SetParent(parent, false);
            return rect;
        }

        /// <summary>创建一块纯色底（高亮/遮挡块）：无文本，尺寸由调用方用 SetHeight 设定。</summary>
        private static Image CreateBadge(string name, Transform parent, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var image = go.GetComponent<Image>();
            image.color = color;
            return image;
        }
        private static Text CreateLabel(string name, Transform parent, string content)
        {
            var go = new GameObject(name);
            var rect = go.AddComponent<RectTransform>();
            rect.SetParent(parent, false);

            var text = go.AddComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.text = content;
            text.fontSize = 18;
            text.color = new Color(1f, 1f, 1f, 1f);
            text.alignment = TextAnchor.MiddleLeft;
            return text;
        }

        private static Button CreateButton(string name, Transform parent, string label)
        {
            var go = new GameObject(name);
            var rect = go.AddComponent<RectTransform>();
            rect.SetParent(parent, false);

            var image = go.AddComponent<Image>();
            image.color = new Color(0.2f, 0.35f, 0.6f, 1f);

            var button = go.AddComponent<Button>();

            var textGo = new GameObject("Label");
            var textRect = textGo.AddComponent<RectTransform>();
            textRect.SetParent(go.transform, false);
            var text = textGo.AddComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.text = label;
            text.fontSize = 16;
            text.alignment = TextAnchor.MiddleCenter;
            text.color = new Color(1f, 1f, 1f, 1f);

            return button;
        }

        /// <summary>
        /// 列表行模板：一行 = 背景图 + 按钮 + 居中文字（HUD 用 GetComponentInChildren 找它们）。
        /// 模板保持非激活状态，运行时由 HUD 复制并激活。
        /// </summary>
        private static GameObject CreateRowTemplate(string name, Transform parent, string label)
        {
            var go = new GameObject(name);
            var rect = go.AddComponent<RectTransform>();
            rect.SetParent(parent, false);

            var image = go.AddComponent<Image>();
            image.color = new Color(0.15f, 0.15f, 0.18f, 1f);

            go.AddComponent<Button>();

            // 文字必须是子物体：同一个 GameObject 上只能有一个 Graphic（Image 与 Text 都继承 Graphic），
            // 直接挂在根上 Unity 会报 "Can't add 'Text' ... because a 'Image' is already added"。
            AttachLabelChild(go.transform, label, TextAnchor.MiddleLeft);

            SetHeight(go, RowHeight);
            return go;
        }

        /// <summary>给容器挂一个撑满父级的文字子物体（Graphic 互斥规则要求文字单独成物体），返回该 Text 以便注入。</summary>
        private static Text AttachLabelChild(Transform parent, string label, TextAnchor alignment)
        {
            var textGo = new GameObject("Label");
            var textRect = textGo.AddComponent<RectTransform>();
            textRect.SetParent(parent, false);
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = Vector2.zero;
            textRect.offsetMax = Vector2.zero;

            var text = textGo.AddComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.text = label;
            text.fontSize = 16;
            text.alignment = alignment;
            text.color = new Color(0.9f, 0.9f, 0.9f, 1f);
            return text;
        }

        /// <summary>建一个"进入某场景"的按钮 + SceneNavigator（跳转逻辑复用，不写进 LobbyController）。</summary>
        private static void CreateSceneEntry(Transform parent, string name, string label, string targetScene)
        {
            Button button = CreateButton(name, parent, label);
            SetHeight(button.gameObject, RowHeight);

            var navGo = new GameObject(name + "Navigator");
            var navigator = navGo.AddComponent<AIFramework.Adapters.Unity.Scene.SceneNavigator>();
            SetString(navigator, "targetScene", targetScene);
            SetReference(navigator, "button", button);
        }

        /// <summary>
        /// 建 Toast / Loading 层：<c>Canvas → OverlayLayer → {Toast, Loading}</c>，
        /// 挂在 SafeArea <b>之外</b>，所以刘海/挖孔/手势条不会把轻提示挤走，全屏遮罩也是真的全屏。
        /// <para>
        /// <b>为什么不给 OverlayLayer 加嵌套 Canvas</b>：父 Canvas 上的 <see cref="CanvasSortOrder"/>
        /// 在 <c>Awake</c> 里会把所有子 Canvas 统一改成 <c>parentOrder + 1</c>（即 201），
        /// 与 OverlayLayer 自己想要的 Toast(500) 形成"谁先 Awake 谁生效"的竞态。
        /// 同一个 Canvas 内真正决定绘制先后的是<b>兄弟顺序</b>，所以 OverlayLayer 作为 Canvas 的
        /// 最后一个子节点就已经稳定压在 SafeArea 内容之上；<see cref="CanvasSortOrder"/> 仍然挂上并注入
        /// Toast 层，既记录层级意图，也给 PlayMode 验收留一个可断言的锚点。
        /// </para>
        /// <para>
        /// <b>Toast 与 Loading 的初始可见性都存成 inactive</b>：进场景时不该先闪一条空底条/一帧全黑。
        /// <see cref="ToastHud.Show"/> 会自行激活自己；<see cref="LoadingOverlay"/> 则只切它自己的 <c>root</c>。
        /// </para>
        /// </summary>
        private static void CreateOverlayLayer(Canvas canvas)
        {
            RectTransform overlayLayer = CreateContainer("OverlayLayer", canvas.transform);
            Stretch(overlayLayer);

            // 层级标记：Toast(500)，UI 层里只低于 Debug(900)。
            var overlaySort = overlayLayer.gameObject.AddComponent<CanvasSortOrder>();
            SetInt(overlaySort, "layer", (int)UiLayerKind.Toast);

            // Toast：半透明底挂在根上，文字必须是子物体（同一 GameObject 只能有一个 Graphic）。
            RectTransform toast = CreateContainer("Toast", overlayLayer);
            toast.anchorMin = new Vector2(0.15f, 0.72f);
            toast.anchorMax = new Vector2(0.85f, 0.82f);
            toast.offsetMin = Vector2.zero;
            toast.offsetMax = Vector2.zero;

            var toastBackdrop = toast.gameObject.AddComponent<Image>();
            toastBackdrop.color = new Color(0f, 0f, 0f, 0.65f);

            // 轻提示不该吃点击：底板与文字都关掉 raycast，否则它在显示的 2 秒里会挡住下面的按钮。
            toastBackdrop.raycastTarget = false;

            var toastHud = toast.gameObject.AddComponent<ToastHud>();
            Text toastText = AttachLabelChild(toast, "已装载完成", TextAnchor.MiddleCenter);
            toastText.raycastTarget = false;
            SetReference(toastHud, "messageText", toastText);
            toast.gameObject.SetActive(false);

            // Loading：组件常驻在 active 的 Loading 物体上，真正被开关的是它的 Root 底板。
            RectTransform loading = CreateContainer("Loading", overlayLayer);
            Stretch(loading);
            var loadingOverlay = loading.gameObject.AddComponent<LoadingOverlay>();

            RectTransform loadingRoot = CreateContainer("Root", loading);
            Stretch(loadingRoot);

            var loadingBackdrop = loadingRoot.gameObject.AddComponent<Image>();
            loadingBackdrop.color = new Color(0f, 0f, 0f, 0.55f);

            Text loadingText = AttachLabelChild(loadingRoot, "加载中…", TextAnchor.MiddleCenter);
            SetReference(loadingOverlay, "root", loadingRoot.gameObject);
            SetReference(loadingOverlay, "labelText", loadingText);

            // 与 LoadingOverlay.Awake 里的隐藏双保险：即使有人把场景手改成 active，运行时也不会闪黑。
            loadingRoot.gameObject.SetActive(false);

            // 演示器：Awake 找两个组件、Start 后自动演"提示 2 秒 → 加载 1 秒"。
            var overlayDemo = overlayLayer.gameObject.AddComponent<LobbyOverlayDemo>();
            SetReference(overlayDemo, "toastHud", toastHud);
            SetReference(overlayDemo, "loadingOverlay", loadingOverlay);
        }

        /// <summary>把 RectTransform 四向铺满父级（默认 offset 全 0，配合 0..1 锚点即全屏）。</summary>
        private static void Stretch(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
        }

        /// <summary>用 SerializedObject 给私有字符串字段赋值。</summary>
        private static void SetString(Object target, string fieldName, string value)
        {
            var serialized = new SerializedObject(target);
            serialized.FindProperty(fieldName).stringValue = value;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        /// <summary>用 SerializedObject 给私有整型/枚举字段赋值（枚举在序列化里就是 int）。</summary>
        private static void SetInt(Object target, string fieldName, int value)
        {
            var serialized = new SerializedObject(target);
            serialized.FindProperty(fieldName).intValue = value;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void SetHeight(GameObject target, float height)
        {
            var element = target.AddComponent<LayoutElement>();
            element.preferredHeight = height;
        }

        /// <summary>用 SerializedObject 给私有 <c>[SerializeField]</c> 字段赋值（不依赖字段可见性）。</summary>
        private static void SetReference(Object target, string fieldName, Object value)
        {
            var serialized = new SerializedObject(target);
            serialized.FindProperty(fieldName).objectReferenceValue = value;
            serialized.ApplyModifiedPropertiesWithoutUndo();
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
