#nullable enable
using System;
using System.Collections.Generic;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Gameplay.Turn;
using UnityEngine;
using UnityEngine.UI;

namespace AIFramework.Adapters.Unity.Battle
{
    /// <summary>
    /// 三消棋盘的 uGUI 皮肤：宝石贴图 + 覆冰叠层 + 进度条 + 连击数字 + 评级横幅 + 死局提示。
    /// <para>
    /// <b>本类不含任何规则</b>：能不能消、消几层冰、是否死局、评级给几级，全部由内核判定；
    /// 皮肤只做两件事——把只读数据翻成控件状态、把玩家点位翻成 <c>(x, y)</c> 事件。
    /// 一旦在这里写"相邻才能换""三连才消"，就会出现两套规则各自演化后行为分叉。
    /// </para>
    /// <para>
    /// <b>为什么格子必须池化且组件一次性缓存</b>：<see cref="Render"/> 每 0.25 秒刷一次全盘，
    /// 8×8 就是每次 64 次 <c>Instantiate</c>/<c>Destroy</c> 与 64 次 <c>GetComponent</c>；
    /// 池子按"宽×高"一次建够，之后只改 <c>sprite</c>/<c>color</c>/<c>enabled</c>，实例生命周期与组件查找都不进渲染路径。
    /// </para>
    /// <para>
    /// <b>为什么点击回调只绑一次</b>：格子下标在池里永远不变，<c>(x, y)</c> 由下标除以当前宽高反推即可；
    /// 每次 <see cref="Render"/> 重绑会为 64 个格子各分配一个闭包，一秒四次就是每秒 256 个短命对象。
    /// </para>
    /// <para>
    /// <b>为什么所有字段都要能容忍未注入</b>：场景由 <c>Match3SceneBuilder</c> 用 <c>SerializedObject</c> 注入，
    /// 字段名写错一个字母 Unity 不会报错，只会在运行时静默拿到 <c>null</c>；若皮肤不做空判，
    /// 一个漏配就会让真机冒烟测试（SceneSmokeTests 把任何 Error/Exception 当失败）直接变红，
    /// 而且报的是"空引用"而不是"哪个控件没配"，排查成本极高。缺件时静默降级，只丢观感不丢可玩性。
    /// </para>
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class Match3Hud : MonoBehaviour
    {
        /// <summary>没有任何内核快照时显示的文字。</summary>
        private const string WaitingText = "等待内核…";

        /// <summary>状态行里的分隔符（与其它玩法场景保持一致）。</summary>
        private const string Separator = " · ";

        /// <summary>
        /// Resources 里的美术目录前缀，<b>按玩法名取</b>：<c>unity/Assets/Resources/Match3/</c>。
        /// <para>
        /// 目录名必须与玩法名一致（<c>Match3</c>），不能沿用美术来源工程里的 <c>Blocks</c>——
        /// 那是"素材包里这一坨图叫啥"，不是"本框架里这套玩法叫啥"。
        /// 对外可见的路径若与玩法对不上，找资源时就得先知道"Blocks 就是三消"，纯属人为负担。
        /// </para>
        /// </summary>
        private const string SpriteRoot = "Match3/";

        /// <summary>宝石图 key 前缀，后接颜色 ID：<c>Match3/gz1</c> .. <c>Match3/gz7</c>。</summary>
        private const string GemSpritePrefix = SpriteRoot + "gz";

        /// <summary>覆冰图 key。</summary>
        private const string IceSpriteKey = SpriteRoot + "ice";

        /// <summary>连击文字横幅（Combo!）key。</summary>
        private const string ComboLabelKey = SpriteRoot + "label_combo";

        /// <summary>连击数字图 key 前缀，后接 <c>0..6</c>。</summary>
        private const string DigitSpritePrefix = SpriteRoot + "digit_";

        /// <summary>进度条填充图 key 前缀，后接 <c>1..6</c>（六档色阶）。</summary>
        private const string BarFillPrefix = SpriteRoot + "bar_fill_";

        /// <summary>结算横幅 key。</summary>
        private const string FinishSpriteKey = SpriteRoot + "finish";

        /// <summary>评级横幅 key 前缀，后接评级名（<c>good</c>/<c>great</c>/…）。</summary>
        private const string RatingSpritePrefix = SpriteRoot + "rate_";

        /// <summary>美术只提供了 <c>digit_0..digit_6</c> 七张数字，连击数超过 6 一律按 6 显示。</summary>
        private const int MaxDigitValue = 6;

        /// <summary>评级横幅的兜底展示时长（秒）：字段被改成 0/负数时用它，避免"刚出现就消失"。</summary>
        private const float FallbackRatingSeconds = 1.2f;

        /// <summary>覆冰最低不透明度（1 层冰的观感）。</summary>
        private const float IceBaseAlpha = 0.28f;

        /// <summary>每多一层冰增加的不透明度。</summary>
        private const float IceAlphaStep = 0.16f;

        /// <summary>覆冰不透明度上限：再厚也不该把宝石完全遮住，玩家要能看见底下是什么颜色。</summary>
        private const float IceMaxAlpha = 0.85f;

        /// <summary>
        /// 美术资源缺失时的宝石兜底色（ID 1..5 依次对应，超出按 5 取模回绕）。
        /// <b>只在 <see cref="Resources.Load{T}(string)"/> 返回 <c>null</c> 时使用</b>：
        /// 资源漏拷不该表现成"棋盘一片空白"，退化成纯色块至少还能玩。
        /// </summary>
        private static readonly Color[] FallbackGemColors = new Color[]
        {
            new Color(0.90f, 0.25f, 0.25f, 1f),
            new Color(0.30f, 0.80f, 0.35f, 1f),
            new Color(0.25f, 0.55f, 0.95f, 1f),
            new Color(0.95f, 0.82f, 0.20f, 1f),
            new Color(0.70f, 0.35f, 0.90f, 1f)
        };

        /// <summary>格子被点击（参数为棋盘坐标 x, y）；交换语义由控制器决定。</summary>
        public event Action<int, int>? OnCellClicked;

        /// <summary>洗牌按钮被点击；是否真的能洗由内核的 <see cref="IMatch3Input.TryShuffle"/> 决定。</summary>
        public event Action? OnShuffleClicked;

        /// <summary>状态行：分数 / 目标 / 步数（死局与消解中在此追加提示）。</summary>
        [SerializeField] private Text statusText = null!;

        /// <summary>棋盘格容器（场景里挂 <c>GridLayoutGroup</c> 排版，本类只管往里塞格子）。</summary>
        [SerializeField] private Transform boardRoot = null!;

        /// <summary>格子模板（未激活，内含 底板 Image + Button，以及 Gem / Ice 两个铺满子图）。</summary>
        [SerializeField] private GameObject cellTemplate = null!;

        /// <summary>进度条填充图（锚点左对齐 + 右边界按进度伸缩）。</summary>
        [SerializeField] private Image progressFill = null!;

        /// <summary>连击数字图（<c>digit_N</c>，只占一个槽位，理由见 <see cref="RenderCombo"/>）。</summary>
        [SerializeField] private Image comboDigit = null!;

        /// <summary>连击文字横幅（<c>label_combo</c>）。</summary>
        [SerializeField] private Image comboLabel = null!;

        /// <summary>评级横幅（<c>rate_*</c>，评级变化时短暂出现）。</summary>
        [SerializeField] private Image ratingBanner = null!;

        /// <summary>结算横幅（<c>finish</c>，只在 <see cref="ShowResult"/> 里出现一次）。</summary>
        [SerializeField] private Image resultBanner = null!;

        /// <summary>洗牌按钮；只有内核判定死局时才可点。</summary>
        [SerializeField] private Button shuffleButton = null!;

        /// <summary>评级横幅停留时长（秒）。</summary>
        [SerializeField] private float ratingShowSeconds = FallbackRatingSeconds;

        /// <summary>格子池：下标 = <c>y * 宽 + x</c>（与 <c>GridLayoutGroup</c> 的行优先顺序一致），只增不减。</summary>
        private readonly List<CellSlot> _cells = new List<CellSlot>();

        /// <summary>已加载的具名精灵缓存（含"加载失败 = null"的负缓存，避免每帧重复打 Resources）。</summary>
        private readonly Dictionary<string, Sprite?> _namedSprites = new Dictionary<string, Sprite?>();

        /// <summary>宝石精灵缓存：键是颜色 ID，不是格值——同一颜色的格子共用同一张 Sprite。</summary>
        private readonly Dictionary<int, Sprite?> _gemSprites = new Dictionary<int, Sprite?>();

        /// <summary>上次画盘时的 <see cref="IMatch3ReadView.BoardRevision"/>；版本没变就整盘跳过。</summary>
        private int _boardRevision;

        /// <summary>是否已经有版本基准（首帧必须画一次，不能拿 0 当"没变"）。</summary>
        private bool _hasBoardRevision;

        /// <summary>上次画盘时的列数（尺寸变了必须重排，否则下标 → 坐标的映射会错位）。</summary>
        private int _boardWidth;

        /// <summary>上次画盘时的行数。</summary>
        private int _boardHeight;

        /// <summary>当前进度条填充档位（1..6），只在跨档时换图。</summary>
        private int _fillIndex;

        /// <summary>上次处理的评级；与 <see cref="IMatch3ReadView.LastRating"/> 相同时不重放横幅。</summary>
        private Match3Rating _rating;

        /// <summary>评级横幅剩余停留时间（秒）；&lt;= 0 表示已隐藏。</summary>
        private float _ratingCountdown;

        /// <summary>是否已拿到过内核快照（为 <c>false</c> 时状态行显示"等待内核…"）。</summary>
        private bool _hasSnapshot;

        /// <summary>本局是否已出结果；为 true 后整盘与洗牌按钮都不可点。</summary>
        private bool _finished;

        /// <summary>最近一次渲染出的状态行文本（脏检查基准，避免每帧重写 Text 触发重建）。</summary>
        private string _statusLine = string.Empty;

        /// <summary>结算文案（"胜利"/"失败"）；空串表示还没结算。</summary>
        private string _outcome = string.Empty;

        private int _score;
        private int _targetScore;
        private int _movesLeft;
        private bool _resolving;
        private bool _deadlocked;

        /// <summary>
        /// 洗牌按钮只在 <c>Start</c> 里订阅一次。<b>为什么是 <c>Start</c></b>：Unity 保证它在首帧任何
        /// <c>Update</c> 之前跑完，此时按钮已经反序列化完成；而放 <c>Awake</c> 会与控制器建宿主的时机抢顺序。
        /// </summary>
        private void Start()
        {
            if (shuffleButton == null)
            {
                return;
            }

            shuffleButton.onClick.AddListener(RaiseShuffleClicked);

            // 只有"还没拿到过快照"时才强制置灰：控制器在 Awake 里已经 Render 过一次，
            // 那时若已是死局，可点状态是渲染算出来的，Start 再无条件置灰就会把它抹掉。
            if (!_hasSnapshot)
            {
                shuffleButton.interactable = false;
            }
        }

        /// <summary>退订按钮（与 <see cref="Start"/> 严格配对，避免场景重载后一次点击触发两次）。</summary>
        private void OnDestroy()
        {
            if (shuffleButton != null)
            {
                shuffleButton.onClick.RemoveListener(RaiseShuffleClicked);
            }
        }

        /// <summary>
        /// 评级横幅的自动隐藏。<b>刻意不用协程</b>（宪法禁止业务逻辑挂协程）：一个倒计时字段足够，
        /// 且 <see cref="Render"/> 是按 0.25 秒的节奏被调的，撑不起秒级动画，必须靠每帧推进。
        /// </summary>
        private void Update()
        {
            if (_ratingCountdown <= 0f)
            {
                return;
            }

            _ratingCountdown -= Time.deltaTime;
            if (_ratingCountdown > 0f)
            {
                return;
            }

            _ratingCountdown = 0f;
            Image? banner = ratingBanner;
            if (banner != null && banner.enabled)
            {
                banner.enabled = false;
            }
        }

        /// <summary>
        /// 按只读视图刷新。视图为 <c>null</c>（内核尚未接好）时原样返回，不抛异常也不清屏，
        /// 避免"装配没到位"看起来像"棋盘炸了"。
        /// <para>
        /// <b>脏检查分两层</b>：格值只跟 <see cref="IMatch3ReadView.BoardRevision"/> 走（版本没变就整盘跳过，
        /// 逐格比对 64 个颜色反而比重画更贵）；状态行与进度条则每次都刷——它们表达的是"局面总览"，
        /// 不该被棋盘版本的粒度绑死。
        /// </para>
        /// </summary>
        /// <param name="view">内核提供的只读视图。</param>
        public void Render(IMatch3ReadView? view)
        {
            if (view == null)
            {
                return;
            }

            int width = view.Width;
            int height = view.Height;
            if (width <= 0 || height <= 0)
            {
                return;
            }

            int revision = view.BoardRevision;
            if (!_hasBoardRevision || revision != _boardRevision || width != _boardWidth || height != _boardHeight)
            {
                _hasBoardRevision = true;
                _boardRevision = revision;
                _boardWidth = width;
                _boardHeight = height;

                EnsureCells(width * height);
                RenderBoard(view, width, height);
            }

            // 连击与评级<b>不受棋盘版本门控</b>：它们表达的是"这一手打得多漂亮"，
            // 而版本号只承诺"格值变了"。两者解耦后，即便内核某天只更新评级不刷棋盘，
            // 横幅也不会漏放；代价只是每帧几次整数比较。
            RenderCombo(view);
            RenderRating(view);

            _hasSnapshot = true;
            _score = view.Score;
            _targetScore = view.TargetScore;
            _movesLeft = view.MovesLeft;
            _resolving = view.IsResolving;
            _deadlocked = !view.IsResolving && view.AvailableMoveCount == 0;

            RenderProgress(view);
            RenderShuffleButton();
            RebuildStatus();
        }

        /// <summary>
        /// 显示结算：在当前状态行后追加"胜利/失败"，挂出结算横幅并锁死整盘。
        /// 重复调用只追加一次（控制器理论上只调一次，但场景重载/手点面板时不该出现两行后缀）。
        /// </summary>
        /// <param name="result">出门结算报告。</param>
        public void ShowResult(GameplayResult result)
        {
            if (_finished)
            {
                return;
            }

            _finished = true;
            _outcome = result.IsVictory ? "胜利" : "失败";
            RebuildStatus();

            Image? banner = resultBanner;
            if (banner != null)
            {
                Sprite? sprite = NamedSprite(FinishSpriteKey);
                if (sprite != null)
                {
                    banner.sprite = sprite;
                    banner.enabled = true;
                }
            }

            if (shuffleButton != null)
            {
                shuffleButton.interactable = false;
            }

            for (int i = 0; i < _cells.Count; i++)
            {
                Button? button = _cells[i].Button;
                if (button != null)
                {
                    button.interactable = false;
                }
            }
        }

        /// <summary>
        /// 把格子池补到 <paramref name="needed"/> 个（只增不减，多出来的在 <see cref="RenderBoard"/> 里隐藏）。
        /// 组件引用在建池时取一次，渲染路径不再 <c>GetComponent</c>。
        /// </summary>
        /// <param name="needed">本次棋盘需要的格子数（宽×高）。</param>
        private void EnsureCells(int needed)
        {
            if (boardRoot == null || cellTemplate == null)
            {
                return;
            }

            while (_cells.Count < needed)
            {
                int index = _cells.Count;

                GameObject root = Instantiate(cellTemplate, boardRoot);
                root.name = "Cell_" + index;

                // 模板是非激活的，实例同样是非激活的；<c>GridLayoutGroup</c> 不排未激活子物体，
                // 这里先激活再由下面的渲染按格值决定显隐（否则棋盘会一直空着）。
                root.SetActive(true);

                _cells.Add(CreateSlot(root, index));
            }
        }

        /// <summary>
        /// 把一个格子实例的两层图与按钮缓存成 <see cref="CellSlot"/>，并<b>一次性</b>绑定点击回调。
        /// <para>
        /// <b>宝石层就是格子自身的 <c>Image</c></b>（<c>GridLayoutGroup</c> 接管的是格子的
        /// <see cref="RectTransform"/>，把宝石放在根上能直接吃到 cellSize 排版，不必再同步一次子图尺寸）；
        /// <b>覆冰层是名为 <c>Ice</c> 的子图</b>，铺满父级、叠在宝石之上。
        /// </para>
        /// <para>
        /// <b>为什么缺 <c>Ice</c> 子图不报错</b>：早期模板（纯色块时代）没有这层子图；
        /// 找不到就当作"本场景不显示覆冰"，只丢观感不丢可玩性，也不会因为场景是旧的而空引用。
        /// </para>
        /// </summary>
        /// <param name="root">格子实例。</param>
        /// <param name="index">格子池下标（点击时用它反推坐标）。</param>
        /// <returns>该格子的引用集合。</returns>
        private CellSlot CreateSlot(GameObject root, int index)
        {
            Image? gem = root.GetComponent<Image>();

            Transform? iceTransform = root.transform.Find("Ice");
            Image? ice = iceTransform != null ? iceTransform.GetComponent<Image>() : null;

            Button? button = root.GetComponent<Button>();
            if (button != null)
            {
                button.onClick.AddListener(() => RaiseCellClicked(index));
            }

            return new CellSlot(root, gem, ice, button);
        }

        /// <summary>
        /// 画整盘：每格只改"换哪张图 / 叠不叠冰 / 能不能点"，不碰实例生命周期。
        /// <paramref name="width"/> 与 <paramref name="height"/> 由调用方传入，避免每格再读一次视图属性。
        /// <para>
        /// <b>空位绝不能 <c>SetActive(false)</c></b>：<see cref="UnityEngine.UI.GridLayoutGroup"/>
        /// 排版时只统计**激活**的直接子物体，隐藏一格会让它后面的所有格子整体前移，
        /// 表现为"消掉一格，整行往左塌"。空位改成"格子留着、只把宝石图关掉"（见 <see cref="RenderGem"/>），
        /// 布局元素数恒等于 宽×高，格子位置才不会漂。
        /// </para>
        /// </summary>
        private void RenderBoard(IMatch3ReadView view, int width, int height)
        {
            int needed = width * height;

            for (int i = 0; i < _cells.Count; i++)
            {
                CellSlot cell = _cells[i];

                if (i >= needed)
                {
                    // 棋盘变小（换关/换尺寸）时多出来的格子必须隐藏：它们在布局组的子物体序列之外，
                    // 留着会按 FixedColumnCount 继续往下排，凭空多出几行。
                    if (cell.Root.activeSelf)
                    {
                        cell.Root.SetActive(false);
                    }

                    continue;
                }

                if (!cell.Root.activeSelf)
                {
                    cell.Root.SetActive(true);
                }

                int x = i % width;
                int y = i / width;
                int gem = view.GetGem(x, y);
                int ice = view.GetIceLayers(x, y);

                bool hasGem = gem != 0;

                RenderGem(cell, gem, hasGem);
                RenderIce(cell, ice);

                if (cell.Button != null)
                {
                    // 空格不可点：内核会拒绝与空位交换，皮肤提前禁掉可以少一次无效往返。
                    cell.Button.interactable = !_finished && hasGem;
                }
            }
        }

        /// <summary>
        /// 画一格的宝石层。空位（<c>gemId == 0</c>）的处理是<b>关掉这一层的 <c>Image</c> 组件</b>，
        /// 而不是 <c>SetActive(false)</c> 掉整个格子——后者会破坏
        /// <see cref="UnityEngine.UI.GridLayoutGroup"/> 的排版序列（它只排激活子物体，
        /// 隐藏一格会让后面所有格子整体前移，表现为"消掉一格，整行往左塌"）。
        /// 关组件只影响绘制、不影响布局，正是"格子还在、只是没画东西"的语义。
        /// </summary>
        private void RenderGem(CellSlot cell, int gem, bool hasGem)
        {
            Image? image = cell.Gem;
            if (image == null)
            {
                return;
            }

            if (!hasGem)
            {
                if (image.enabled)
                {
                    image.enabled = false;
                }

                return;
            }

            if (!image.enabled)
            {
                image.enabled = true;
            }

            Sprite? sprite = GemSprite(gem);
            if (image.sprite != sprite)
            {
                image.sprite = sprite;
            }

            // 有贴图时一律纯白（贴图自带颜色）；只有美术缺失才退回纯色块，棋盘永远不会"看不见"。
            image.color = sprite != null ? Color.white : GemFallbackColor(gem);
        }

        /// <summary>
        /// 画一格的覆冰层：层数越多越不透明。
        /// <b>为什么冰是独立一层而不是给宝石换 tint</b>：冰是格子的属性，宝石被消掉/下落后
        /// 冰仍然钉在原位，两者生命周期不同，混在同一张图上必然出现"宝石下落把冰带走"的观感错误。
        /// </summary>
        private void RenderIce(CellSlot cell, int layers)
        {
            Image? image = cell.Ice;
            if (image == null)
            {
                return;
            }

            bool visible = layers > 0;
            if (image.enabled != visible)
            {
                image.enabled = visible;
            }

            if (!visible)
            {
                return;
            }

            Sprite? sprite = NamedSprite(IceSpriteKey);
            if (image.sprite != sprite)
            {
                image.sprite = sprite;
            }

            image.color = new Color(1f, 1f, 1f, IceAlpha(layers));
        }

        /// <summary>
        /// 进度条：<b>用 <see cref="RectTransform.anchorMax"/> 的 x 分量表达比例，不用 <c>sizeDelta</c></b>。
        /// <para>
        /// 理由：进度条必须随父容器宽度自适应（不同分辨率/不同 DPI 下条的像素宽完全不同）。
        /// <c>anchorMax</c> 是"比例锚定"，改它不需要知道父宽；<c>sizeDelta</c> 是绝对像素，
        /// 父容器一换就得重新按新宽度算一次比例，还得在尺寸变化时补刷新。
        /// 另外锚点方案下填充图左边缘天然钉在容器左边缘，不必再维护 <c>offsetMin</c>。
        /// </para>
        /// </summary>
        private void RenderProgress(IMatch3ReadView view)
        {
            int permille = view.ProgressPermille;
            if (permille < 0)
            {
                permille = 0;
            }
            else if (permille > 1000)
            {
                permille = 1000;
            }

            Image? fill = progressFill;
            if (fill == null)
            {
                return;
            }

            RectTransform rect = fill.rectTransform;
            float ratio = permille / 1000f;
            Vector2 anchorMax = rect.anchorMax;
            if (anchorMax.x != ratio)
            {
                rect.anchorMax = new Vector2(ratio, anchorMax.y);
            }

            int index = FillIndexFor(permille);
            if (index == _fillIndex)
            {
                return;
            }

            _fillIndex = index;
            fill.sprite = NamedSprite(BarFillPrefix + index);
        }

        /// <summary>
        /// 连击提示：<see cref="IMatch3ReadView.CascadeDepth"/> 到 2 级以上才显示。
        /// <para>
        /// <b>为什么只留一个数字槽位</b>：美术只提供了 <c>digit_0..digit_6</c> 七张图，
        /// 连击数一旦超过 6 就按 6 显示，因此永远是一位数；多摆几个空 Image 只会多几次布局与绘制。
        /// </para>
        /// </summary>
        private void RenderCombo(IMatch3ReadView view)
        {
            int cascade = view.CascadeDepth;
            bool show = cascade >= 2;

            Image? digit = comboDigit;
            if (digit != null)
            {
                if (digit.enabled != show)
                {
                    digit.enabled = show;
                }

                if (show)
                {
                    int value = cascade > MaxDigitValue ? MaxDigitValue : cascade;
                    Sprite? sprite = NamedSprite(DigitSpritePrefix + value);
                    if (digit.sprite != sprite)
                    {
                        digit.sprite = sprite;
                    }
                }
            }

            Image? label = comboLabel;
            if (label != null && label.enabled != show)
            {
                label.enabled = show;
            }
        }

        /// <summary>
        /// 评级横幅：只在 <see cref="IMatch3ReadView.LastRating"/> 真变化时切图并重新计时。
        /// <b>为什么要判变化</b>：内核会把上一手的评级一直挂着，若不判变化，玩家每 0.25 秒就会
        /// 看到横幅被重新计时一次，等于永远不消失。
        /// </summary>
        private void RenderRating(IMatch3ReadView view)
        {
            Match3Rating rating = view.LastRating;
            if (rating == _rating)
            {
                return;
            }

            _rating = rating;

            Image? banner = ratingBanner;
            if (banner == null)
            {
                return;
            }

            Sprite? sprite = rating == Match3Rating.None ? null : NamedSprite(RatingSpriteKey(rating));
            if (sprite == null)
            {
                banner.enabled = false;
                _ratingCountdown = 0f;
                return;
            }

            banner.sprite = sprite;
            banner.enabled = true;
            _ratingCountdown = ratingShowSeconds > 0f ? ratingShowSeconds : FallbackRatingSeconds;
        }

        /// <summary>洗牌按钮只在"死局且未结算"时可点（其余情况点它必然被内核拒绝，禁掉比点了没反应更清楚）。</summary>
        private void RenderShuffleButton()
        {
            Button? button = shuffleButton;
            if (button == null)
            {
                return;
            }

            bool interactable = !_finished && _deadlocked;
            if (button.interactable != interactable)
            {
                button.interactable = interactable;
            }
        }

        /// <summary>
        /// 重组状态行。<b>唯一写 <see cref="statusText"/> 的地方</b>：集中在一处才能保证
        /// "文本变化才写控件"这条脏检查不会被某条分支绕过（<c>Text.text</c> 赋值会触发整段重建）。
        /// </summary>
        private void RebuildStatus()
        {
            string line;
            if (!_hasSnapshot)
            {
                line = WaitingText;
            }
            else
            {
                line = "分数 " + _score + "/目标 " + _targetScore + Separator + "步数 " + _movesLeft;

                if (_resolving)
                {
                    line = line + Separator + "消解中";
                }
                else if (_deadlocked)
                {
                    line = line + Separator + "死局 · 可洗牌";
                }
            }

            if (_outcome.Length > 0)
            {
                line = line + Separator + _outcome;
            }

            if (line == _statusLine)
            {
                return;
            }

            _statusLine = line;
            if (statusText != null)
            {
                statusText.text = line;
            }
        }

        /// <summary>把"点了第 index 格"翻译成棋盘坐标；坐标随棋盘尺寸变化，因此点击时才现算。</summary>
        private void RaiseCellClicked(int index)
        {
            if (_finished)
            {
                return;
            }

            int width = _boardWidth;
            if (width <= 0)
            {
                return;
            }

            Action<int, int>? handler = OnCellClicked;
            if (handler != null)
            {
                handler(index % width, index / width);
            }
        }

        /// <summary>"点了洗牌"抛给控制器；死局判定权仍在内核，这里只转发意图。</summary>
        private void RaiseShuffleClicked()
        {
            if (_finished)
            {
                return;
            }

            Action? handler = OnShuffleClicked;
            if (handler != null)
            {
                handler();
            }
        }

        /// <summary>
        /// 宝石 ID → 精灵，结果进缓存（含负缓存）。
        /// <b>为什么必须缓存</b>：<c>Resources.Load</c> 每次都走一遍资源索引查找，放在每 0.25 秒 × 64 格的
        /// 渲染路径里就是纯浪费；颜色种类最多 7 种，缓存后整局只查 7 次。
        /// </summary>
        private Sprite? GemSprite(int gemId)
        {
            Sprite? sprite;
            if (_gemSprites.TryGetValue(gemId, out sprite))
            {
                return sprite;
            }

            sprite = Resources.Load<Sprite>(GemSpritePrefix + gemId);
            _gemSprites[gemId] = sprite;
            return sprite;
        }

        /// <summary>具名精灵（冰/横幅/数字/进度条）的统一加载与缓存入口。</summary>
        private Sprite? NamedSprite(string key)
        {
            Sprite? sprite;
            if (_namedSprites.TryGetValue(key, out sprite))
            {
                return sprite;
            }

            sprite = Resources.Load<Sprite>(key);
            _namedSprites[key] = sprite;
            return sprite;
        }

        /// <summary>评级枚举 → 横幅图 key；<see cref="Match3Rating.None"/> 没有横幅（返回空串）。</summary>
        private static string RatingSpriteKey(Match3Rating rating)
        {
            switch (rating)
            {
                case Match3Rating.Good:
                    return RatingSpritePrefix + "good";
                case Match3Rating.Great:
                    return RatingSpritePrefix + "great";
                case Match3Rating.Excellent:
                    return RatingSpritePrefix + "excellent";
                case Match3Rating.Amazing:
                    return RatingSpritePrefix + "amazing";
                case Match3Rating.Unbelievable:
                    return RatingSpritePrefix + "unbelievable";
                default:
                    return string.Empty;
            }
        }

        /// <summary>覆冰不透明度：每多一层更实一点，封顶后不再变（再厚也要能看见底下宝石的颜色）。</summary>
        private static float IceAlpha(int layers)
        {
            float alpha = IceBaseAlpha + (IceAlphaStep * (layers - 1));
            return alpha > IceMaxAlpha ? IceMaxAlpha : alpha;
        }

        /// <summary>
        /// 进度 → 填充图档位（1..6）。<b>纯观感分层</b>（越接近目标色阶越亮），不参与任何玩法判定；
        /// 除数 167 是 <c>1000/6</c> 向上取整，否则最后一档永远进不去。
        /// </summary>
        private static int FillIndexFor(int permille)
        {
            int index = permille / 167;
            if (index < 0)
            {
                index = 0;
            }
            else if (index > 5)
            {
                index = 5;
            }

            return index + 1;
        }

        /// <summary>宝石兜底色（仅美术缺失时使用；ID 从 1 开始，故减一后再取模）。</summary>
        private static Color GemFallbackColor(int gemId)
        {
            return FallbackGemColors[(gemId - 1) % FallbackGemColors.Length];
        }

        /// <summary>
        /// 一个池化格子的一整组引用（克隆一次、取组件一次，之后渲染路径不再 <c>GetComponent</c>）。
        /// <para>
        /// <b>为什么宝石层与覆冰层要分开存</b>：宝石层负责换 sprite 与可见性，覆冰层负责独立的不透明度；
        /// 两者生命周期不同（宝石会下落、冰钉在原位），合在一张图上必然互相污染。
        /// </para>
        /// </summary>
        private sealed class CellSlot
        {
            public CellSlot(GameObject root, Image? gem, Image? ice, Button? button)
            {
                Root = root;
                Gem = gem;
                Ice = ice;
                Button = button;
            }

            /// <summary>格子实例（显隐靠它，<c>SetActive</c> 不会销毁池对象）。</summary>
            public GameObject Root { get; }

            /// <summary>宝石层（格子自身的 <c>Image</c>）；模板连 <c>Image</c> 都没有时为 <c>null</c>。</summary>
            public Image? Gem { get; }

            /// <summary>覆冰层（<c>Ice</c> 子图）；模板没有该子图时为 <c>null</c>（只丢观感）。</summary>
            public Image? Ice { get; }

            /// <summary>点击按钮；模板缺 <c>Button</c> 时为 <c>null</c>（棋盘变成只读）。</summary>
            public Button? Button { get; }
        }
    }
}
