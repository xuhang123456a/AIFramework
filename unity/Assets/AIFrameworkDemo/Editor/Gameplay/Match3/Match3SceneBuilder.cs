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
    /// 一键生成三消场景：背景 + 状态行 + 进度条 + 棋盘（<c>GridLayoutGroup</c>）+ 连击组 + 评级横幅
    /// + 洗牌按钮 + 返回大厅按钮 + 结算横幅，并把控件引用全部注入 <see cref="Match3Controller"/> 与
    /// <see cref="Match3Hud"/>。
    /// <para>
    /// <b>为什么不手写 <c>.unity</c> YAML</b>：手写要拼 fileID/GUID，错一个整场景打不开，AI 也无法可靠改；
    /// 脚本建场景可重复执行、结果确定，AI 只碰 C#。
    /// </para>
    /// <para>
    /// <b>与内核的分工</b>：这里只搭"能看能点"的壳，不含任何三消规则——相邻、三连、覆冰、死局、评级
    /// 全部由内核判定，场景脚本只负责把控件引用喂给皮肤。
    /// </para>
    /// <para>
    /// <b>为什么美术资源在编辑器里用 <c>AssetDatabase</c> 而不是 <c>Resources.Load</c></b>：生成场景时
    /// 是编辑器上下文，<c>LoadAssetAtPath</c> 能拿到"这份 .png 上的 Sprite 子资产"并把它作为**资产引用**
    /// 序列化进场景；若改成运行时 <c>Resources.Load</c>，场景里存的就是空引用，一开 Play 才现查表。
    /// 皮肤运行时仍走 <c>Resources.Load</c>（它要按颜色 ID 动态取图），两条路径互不冲突。
    /// </para>
    /// </summary>
    public static class Match3SceneBuilder
    {
        private const string SceneFolder = "Assets/AIFrameworkDemo/Scenes";
        private const string ScenePath = SceneFolder + "/Match3Scene.unity";

        /// <summary>参考分辨率宽：UI 布局按这个宽度设计，运行时由 CanvasScaler 等比缩放。</summary>
        private const float ReferenceWidth = 1080f;

        /// <summary>参考分辨率高。</summary>
        private const float ReferenceHeight = 1920f;

        /// <summary>美术目录，按玩法名取（与运行时 <c>Match3/</c> 的 Resources 前缀一一对应）。</summary>
        private const string ArtFolder = "Assets/Resources/Match3";

        /// <summary>返回大厅的目标场景名（必须与 Build Settings 里的文件名一致，不带后缀）。</summary>
        private const string LobbySceneName = "LobbyScene";

        /// <summary>棋盘列数（同时是 <c>GridLayoutGroup.constraintCount</c>）。</summary>
        private const int BoardColumns = 8;

        /// <summary>棋盘行数。</summary>
        private const int BoardRows = 8;

        /// <summary>单元格边长（像素）：宝石原图 120×120，缩到 64 刚好在 556px 宽的棋盘里排下 8 列。</summary>
        private const float CellSize = 64f;

        /// <summary>单元格间距（像素）。</summary>
        private const float CellSpacing = 4f;

        /// <summary>棋盘内边距（像素）。</summary>
        private const int BoardPadding = 8;

        /// <summary>状态行高度。</summary>
        private const float StatusHeight = 32f;

        /// <summary>进度条行高度（<c>bar_bg</c> 是 886×93，缩到 40 高仍有足够辨识度）。</summary>
        private const float ProgressHeight = 40f;

        /// <summary>按钮高度（像素）。</summary>
        private const float ButtonHeight = 38f;

        /// <summary>连击组尺寸（<c>digit_*</c> 是 91×125，按 0.6 缩放后约 55×75）。</summary>
        private const float ComboHeight = 76f;

        /// <summary>评级横幅高度（原图最高 604×87，缩到 70 高不会溢出常见宽度）。</summary>
        private const float RatingHeight = 70f;

        /// <summary>结算横幅尺寸（<c>finish</c> 是 660×221）。</summary>
        private const float ResultWidth = 420f;

        /// <summary>结算横幅高度。</summary>
        private const float ResultHeight = 141f;

        /// <summary>状态行字号。</summary>
        private const int StatusFontSize = 18;

        /// <summary>按钮文字字号。</summary>
        private const int ButtonFontSize = 16;

        /// <summary>默认关卡 ID（与控制器默认值一致）。</summary>
        private const int DefaultLevelId = 1;

        /// <summary>默认随机种子（与其它玩法场景保持一致）。</summary>
        private const int DefaultRandomSeed = 20261120;

        /// <summary>默认出步间隔（秒），与 <c>Match3Controller.stepSeconds</c> 默认值一致。</summary>
        private const float DefaultStepSeconds = 0.25f;

        /// <summary>评级横幅默认停留时长（秒），与 <c>Match3Hud.ratingShowSeconds</c> 默认值一致。</summary>
        private const float DefaultRatingSeconds = 1.2f;

        /// <summary>生成三消场景并保存到 <c>Assets/AIFrameworkDemo/Scenes/Match3Scene.unity</c>。</summary>
        [MenuItem("AIFramework/创建三消场景", priority = 5)]
        public static void CreateMatch3Scene()
        {
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            EnsureFolder("Assets/AIFrameworkDemo");
            EnsureFolder(SceneFolder);

            CreateCamera();
            EnsureEventSystem();

            Canvas canvas = CreateCanvas();

            // 背景铺满整屏、不参与射线：它只是视觉底，不该挡住格子点击。
            CreateBackground(canvas.transform);


            // SafeArea 先四向铺满，运行时由 SafeAreaFitter 按 Screen.safeArea 把四条边收进来：
            // 刘海/挖孔/底部手势条只会压缩内容可用区，不会把控件顶到刘海底下。
            // 这是唯一正确的安全区做法——硬编码百分比边距不知道刘海在哪，挡不住它。
            RectTransform safeArea = CreateContainer("SafeArea", canvas.transform);
            safeArea.anchorMin = Vector2.zero;
            safeArea.anchorMax = Vector2.one;
            safeArea.offsetMin = Vector2.zero;
            safeArea.offsetMax = Vector2.zero;
            safeArea.gameObject.AddComponent<SafeAreaFitter>();

            RectTransform root = CreateContainer("Match3Root", safeArea);
            // 铺满 SafeArea：视觉留白交给布局组的 padding（像素单位、语义明确），
            // 不再用「画布 5%」这种随分辨率漂移、且与刘海无关的比例边距。
            root.anchorMin = Vector2.zero;
            root.anchorMax = Vector2.one;
            root.sizeDelta = Vector2.zero;
            root.offsetMin = Vector2.zero;
            root.offsetMax = Vector2.zero;
            var layout = root.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.spacing = 8f;
            layout.padding = new RectOffset(12, 12, 12, 12);
            layout.childAlignment = TextAnchor.UpperCenter;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            Text status = CreateLabel("Status", root, "等待内核…");
            SetHeight(status.gameObject, StatusHeight);

            Image progressFill = CreateProgressBar(root);

            RectTransform board = CreateBoard(root);
            GameObject cellTemplate = CreateCellTemplate(board);
            cellTemplate.SetActive(false);

            Button shuffleButton = CreateButton("ShuffleButton", root, "洗牌");
            SetHeight(shuffleButton.gameObject, ButtonHeight);

            Button backButton = CreateButton("BackToLobbyButton", root, "返回大厅");
            SetHeight(backButton.gameObject, ButtonHeight);

            // 连击 / 评级 / 结算都是"浮在棋盘上的一次性提示"，因此挂在独立的 Overlay 上而不是塞进
            // VerticalLayoutGroup：否则它们即使隐藏也会占掉一整行高度，把棋盘挤小。
            RectTransform overlay = CreateOverlay(canvas.transform);
            Image comboDigit = CreateComboDigit(overlay);
            Image comboLabel = CreateComboLabel(overlay);
            Image ratingBanner = CreateRatingBanner(overlay);
            Image resultBanner = CreateResultBanner(overlay);

            var match3Go = new GameObject("Match3");
            var controller = match3Go.AddComponent<Match3Controller>();
            var hud = match3Go.AddComponent<Match3Hud>();

            SetReference(controller, "hud", hud);
            SetInt(controller, "levelId", DefaultLevelId);
            SetInt(controller, "randomSeed", DefaultRandomSeed);
            SetFloat(controller, "stepSeconds", DefaultStepSeconds);

            SetReference(hud, "statusText", status);
            SetReference(hud, "boardRoot", board);
            SetReference(hud, "cellTemplate", cellTemplate);
            SetReference(hud, "progressFill", progressFill);
            SetReference(hud, "comboDigit", comboDigit);
            SetReference(hud, "comboLabel", comboLabel);
            SetReference(hud, "ratingBanner", ratingBanner);
            SetReference(hud, "resultBanner", resultBanner);
            SetReference(hud, "shuffleButton", shuffleButton);
            SetFloat(hud, "ratingShowSeconds", DefaultRatingSeconds);

            // 返回大厅：SceneNavigator 统一处理"同场景不重载 / 场景缺失不崩"。
            var navGo = new GameObject("SceneNavigator");
            var navigator = navGo.AddComponent<AIFramework.Adapters.Unity.Scene.SceneNavigator>();
            SetString(navigator, "targetScene", LobbySceneName);
            SetReference(navigator, "button", backButton);

            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.Refresh();

            Debug.Log("[AIFramework] 三消场景已生成：" + ScenePath + "，按 Play 运行（点两格交换，死局可洗牌）。");
        }

        /// <summary>棋盘像素高：行数×格子 + 行间距 + 上下内边距。</summary>
        private static float BoardPixelHeight()
        {
            return (BoardRows * CellSize) + ((BoardRows - 1) * CellSpacing) + (BoardPadding * 2f);
        }

        /// <summary>棋盘像素宽：列数×格子 + 列间距 + 左右内边距。</summary>
        private static float BoardPixelWidth()
        {
            return (BoardColumns * CellSize) + ((BoardColumns - 1) * CellSpacing) + (BoardPadding * 2f);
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

            // 分辨率自适应：UI 尺寸按「参考分辨率」而非物理像素走，同一套界面在 1080p 与 2K 上
            // 视觉占比才一致。matchWidthOrHeight = 0.5 让宽高各承担一半权重，
            // 竖屏手机（19.5:9）与平板（4:3）都不会出现某一维被压扁。
            var scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(ReferenceWidth, ReferenceHeight);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvasGo.AddComponent<GraphicRaycaster>();
            return canvas;
        }

        /// <summary>
        /// 全屏背景：用 <c>Match3/board</c>（紫色网格）铺满，压暗并降低不透明度。
        /// <b>为什么用棋盘底图而不是纯色</b>：这张图本身就是为三消做的网格底纹，铺满后视觉上把整个
        /// 界面收成"一块棋盘"；压暗是为了不跟 64 个宝石抢注意力。
        /// </summary>
        private static void CreateBackground(Transform parent)
        {
            Image image = CreateImage("Background", parent, LoadSprite("board"), new Color(0.35f, 0.32f, 0.48f, 1f));
            image.raycastTarget = false;

            RectTransform rect = image.rectTransform;
            Stretch(rect);
        }

        /// <summary>
        /// 进度条：<c>bar_bg</c> 作底，其下挂一个左锚定的 <c>bar_fill_1</c> 作填充。
        /// <b>为什么填充图要 <c>preserveAspect = false</c></b>：它必须随进度横向拉伸，
        /// 保持宽高比会让它要么溢出、要么在低进度时缩成一条竖线。
        /// </summary>
        /// <returns>填充图（交给皮肤按 <c>ProgressPermille</c> 改 <c>anchorMax.x</c>）。</returns>
        private static Image CreateProgressBar(RectTransform parent)
        {
            RectTransform row = CreateContainer("ProgressBar", parent);
            SetHeight(row.gameObject, ProgressHeight);

            Image background = CreateImage("BarBg", row, LoadSprite("bar_bg"), Color.white);
            background.preserveAspect = false;
            background.raycastTarget = false;
            Stretch(background.rectTransform);

            Image fill = CreateImage("BarFill", background.rectTransform, LoadSprite("bar_fill_1"), Color.white);
            fill.preserveAspect = false;
            fill.raycastTarget = false;

            RectTransform fillRect = fill.rectTransform;
            // 左锚点 + 右边界按进度伸缩（皮肤只改 anchorMax.x）；纵向留 12% 边距，
            // 免得填充图的圆角被容器上下边缘切掉。
            fillRect.anchorMin = new Vector2(0f, 0.12f);
            fillRect.anchorMax = new Vector2(1f, 0.88f);
            fillRect.offsetMin = Vector2.zero;
            fillRect.offsetMax = Vector2.zero;

            return fill;
        }

        /// <summary>
        /// 棋盘容器 + <c>GridLayoutGroup</c>。
        /// <para>
        /// <b><c>startCorner</c> 必须是 <c>LowerLeft</c></b>：契约里 <c>y = 0</c> 是<b>最底行</b>，
        /// 而 <c>GridLayoutGroup</c> 按子物体顺序填格；从左上角起填会让 y=0 画在顶部，
        /// 表现为"重力方向反了、宝石往上掉"。
        /// </para>
        /// </summary>
        private static RectTransform CreateBoard(RectTransform parent)
        {
            RectTransform board = CreateContainer("Board", parent);
            SetPreferredSize(board.gameObject, BoardPixelWidth(), BoardPixelHeight());

            var grid = board.gameObject.AddComponent<GridLayoutGroup>();
            grid.cellSize = new Vector2(CellSize, CellSize);
            grid.spacing = new Vector2(CellSpacing, CellSpacing);
            grid.padding = new RectOffset(BoardPadding, BoardPadding, BoardPadding, BoardPadding);
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = BoardColumns;
            grid.childAlignment = TextAnchor.UpperLeft;
            grid.startCorner = GridLayoutGroup.Corner.LowerLeft;
            grid.startAxis = GridLayoutGroup.Axis.Horizontal;

            return board;
        }

        /// <summary>
        /// 格子模板：<c>Image</c>（宝石层，皮肤换 sprite）+ <c>Button</c>（皮肤绑点击）
        /// + 名为 <c>Ice</c> 的铺满子图（覆冰层）。
        /// <para>
        /// <b>为什么冰是子图而不是同一张图换 tint</b>：冰是<b>格子</b>的属性、宝石是<b>格值</b>的属性，
        /// 两者生命周期不同（宝石会下落，冰钉在原位）；合在一张图上必然出现"宝石下落把冰带走"的观感错误。
        /// </para>
        /// <para>
        /// <b>为什么冰层 <c>raycastTarget = false</c></b>：它铺满整格、盖在宝石之上，若参与射线检测，
        /// 每次点击都会先命中它；关掉后射线直接落到格子的 <c>Image</c> 上，由 <c>Button</c> 接住。
        /// </para>
        /// </summary>
        private static GameObject CreateCellTemplate(RectTransform parent)
        {
            var go = new GameObject("CellTemplate");
            var rect = go.AddComponent<RectTransform>();
            rect.SetParent(parent, false);

            var image = go.AddComponent<Image>();
            // 空位（gemId == 0）时皮肤会把整个格子隐藏，这里的底色只在"宝石图缺失"时作为兜底可见。
            image.color = Color.white;
            image.preserveAspect = true;

            go.AddComponent<Button>();

            Image ice = CreateImage("Ice", go.transform, LoadSprite("ice"), new Color(1f, 1f, 1f, 0.5f));
            ice.raycastTarget = false;
            Stretch(ice.rectTransform);

            return go;
        }

        /// <summary>全屏 Overlay：只承载浮动提示，不参与布局组，因此隐藏时不会占用任何高度。</summary>
        private static RectTransform CreateOverlay(Transform parent)
        {
            RectTransform overlay = CreateContainer("Overlay", parent);
            Stretch(overlay);
            return overlay;
        }

        /// <summary>
        /// 连击数字：单个 <c>Image</c> 槽位，皮肤按 <c>CascadeDepth</c> 换 <c>digit_N</c>。
        /// <b>为什么只留一个槽位</b>：美术只提供 <c>digit_0..digit_6</c>，连击数超过 6 一律按 6 显示，
        /// 因此永远是一位数；多摆几个空 Image 只会多几次布局与绘制。
        /// </summary>
        private static Image CreateComboDigit(RectTransform parent)
        {
            Image image = CreateImage("ComboDigit", parent, LoadSprite("digit_2"), Color.white);
            image.preserveAspect = true;
            image.raycastTarget = false;
            image.enabled = false;

            RectTransform rect = image.rectTransform;
            AnchorCenter(rect, new Vector2(0f, 150f), new Vector2(ComboHeight * 0.73f, ComboHeight));

            return image;
        }

        /// <summary>连击文字横幅（<c>label_combo</c>），放在数字左侧，两者一起显隐。</summary>
        private static Image CreateComboLabel(RectTransform parent)
        {
            Image image = CreateImage("ComboLabel", parent, LoadSprite("label_combo"), Color.white);
            image.preserveAspect = true;
            image.raycastTarget = false;
            image.enabled = false;

            RectTransform rect = image.rectTransform;
            // 206×68 的原图，按 0.42 缩到约 87×29。
            AnchorCenter(rect, new Vector2(-95f, 150f), new Vector2(87f, 29f));

            return image;
        }

        /// <summary>评级横幅（<c>rate_*</c>），皮肤在评级变化时切图并短暂显示。</summary>
        private static Image CreateRatingBanner(RectTransform parent)
        {
            Image image = CreateImage("RatingBanner", parent, LoadSprite("rate_good"), Color.white);
            image.preserveAspect = true;
            image.raycastTarget = false;
            image.enabled = false;

            RectTransform rect = image.rectTransform;
            AnchorCenter(rect, new Vector2(0f, 250f), new Vector2(320f, RatingHeight));

            return image;
        }

        /// <summary>结算横幅（<c>finish</c>），只在 <c>ShowResult</c> 里出现一次。</summary>
        private static Image CreateResultBanner(RectTransform parent)
        {
            Image image = CreateImage("ResultBanner", parent, LoadSprite("finish"), Color.white);
            image.preserveAspect = true;
            image.raycastTarget = false;
            image.enabled = false;

            RectTransform rect = image.rectTransform;
            AnchorCenter(rect, Vector2.zero, new Vector2(ResultWidth, ResultHeight));

            return image;
        }

        private static RectTransform CreateContainer(string name, Transform parent)
        {
            var go = new GameObject(name);
            var rect = go.AddComponent<RectTransform>();
            rect.SetParent(parent, false);
            return rect;
        }

        /// <summary>
        /// 建一个 <c>Image</c> 控件。<paramref name="sprite"/> 为 <c>null</c>（美术缺失）时只记一条警告，
        /// 不抛异常：场景仍要能生成，否则一张图漏拷就会让整条生成链路红掉。
        /// </summary>
        private static Image CreateImage(string name, Transform parent, Sprite? sprite, Color color)
        {
            var go = new GameObject(name);
            var rect = go.AddComponent<RectTransform>();
            rect.SetParent(parent, false);

            var image = go.AddComponent<Image>();
            image.sprite = sprite;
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
            text.fontSize = StatusFontSize;
            text.color = new Color(1f, 1f, 1f, 1f);
            text.alignment = TextAnchor.MiddleCenter;
            return text;
        }

        /// <summary>建一个带文字标签的按钮。<b>文字必须是子物体</b>：同一物体上只能有一个 <c>Graphic</c>。</summary>
        private static Button CreateButton(string name, Transform parent, string label)
        {
            var go = new GameObject(name);
            var rect = go.AddComponent<RectTransform>();
            rect.SetParent(parent, false);

            var image = go.AddComponent<Image>();
            image.color = new Color(0.22f, 0.3f, 0.45f, 1f);

            var button = go.AddComponent<Button>();

            var textGo = new GameObject("Label");
            var textRect = textGo.AddComponent<RectTransform>();
            textRect.SetParent(go.transform, false);
            var text = textGo.AddComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.text = label;
            text.fontSize = ButtonFontSize;
            text.alignment = TextAnchor.MiddleCenter;
            text.color = new Color(1f, 1f, 1f, 1f);

            return button;
        }

        /// <summary>把矩形拉满父级（锚点 0~1、偏移清零、<c>sizeDelta</c> 归零）。</summary>
        private static void Stretch(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            rect.sizeDelta = Vector2.zero;
        }

        /// <summary>
        /// 把矩形锚在父级中心，并按 <paramref name="offset"/> 平移。
        /// <b>为什么浮层不用布局组</b>：它们要的是"叠在棋盘正中偏上"的绝对位置，
        /// 走布局组就得为每个提示写 <c>LayoutElement</c> 并在显隐之间反复触发重排。
        /// </summary>
        private static void AnchorCenter(RectTransform rect, Vector2 offset, Vector2 size)
        {
            rect.anchorMin = new Vector2(0.5f, 0.5f);
            rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = offset;
            rect.sizeDelta = size;
        }

        /// <summary>
        /// 按名字取 <c>Assets/Resources/Match3/&lt;name&gt;.png</c> 上的 <c>Sprite</c> 子资产。
        /// 找不到时返回 <c>null</c> 并记一条 <b>Warning</b>（不是 Error）：真机冒烟测试把 Error 当失败，
        /// 而"美术漏拷"属于可降级问题，不该把整条生成链路判死。
        /// </summary>
        private static Sprite? LoadSprite(string name)
        {
            string path = ArtFolder + "/" + name + ".png";
            var sprite = AssetDatabase.LoadAssetAtPath<Sprite>(path);
            if (sprite == null)
            {
                Debug.LogWarning("[AIFramework] 找不到方块精灵：" + path + "（该控件将退化为纯色块）");
            }

            return sprite;
        }

        private static void SetHeight(GameObject target, float height)
        {
            var element = target.AddComponent<LayoutElement>();
            element.preferredHeight = height;
        }

        /// <summary>一次挂好 <c>LayoutElement</c> 并同时设首选宽高（同一物体只能有一个 LayoutElement）。</summary>
        private static void SetPreferredSize(GameObject target, float width, float height)
        {
            var element = target.AddComponent<LayoutElement>();
            element.preferredWidth = width;
            element.preferredHeight = height;
        }

        /// <summary>用 SerializedObject 给私有字符串字段赋值。</summary>
        private static void SetString(Object target, string fieldName, string value)
        {
            var serialized = new SerializedObject(target);
            serialized.FindProperty(fieldName).stringValue = value;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        /// <summary>用 SerializedObject 给私有 <c>[SerializeField]</c> 引用字段赋值（不依赖字段可见性）。</summary>
        private static void SetReference(Object target, string fieldName, Object value)
        {
            var serialized = new SerializedObject(target);
            serialized.FindProperty(fieldName).objectReferenceValue = value;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        /// <summary>设置一个 <c>int</c> 型 <c>[SerializeField]</c> 字段。</summary>
        private static void SetInt(Object target, string fieldName, int value)
        {
            var serialized = new SerializedObject(target);
            serialized.FindProperty(fieldName).intValue = value;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        /// <summary>设置一个 <c>float</c> 型 <c>[SerializeField]</c> 字段。</summary>
        private static void SetFloat(Object target, string fieldName, float value)
        {
            var serialized = new SerializedObject(target);
            serialized.FindProperty(fieldName).floatValue = value;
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
