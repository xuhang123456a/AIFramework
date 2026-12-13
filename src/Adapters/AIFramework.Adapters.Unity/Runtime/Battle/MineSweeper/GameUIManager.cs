#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using AIFramework.Contracts.Gameplay.Turn;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

namespace AIFramework.Adapters.Unity.Battle
{
    /// <summary>
    /// 扫雷界面管理器：字段与原版 <c>GameUIManager</c> 一一同名同序，
    /// 以便直接吃下原版 <c>MineSweeperGame.prefab</c> 里已有的序列化绑定。
    /// <para>
    /// <b>与原版的差别只有一处：数据来源</b>。原版从 client 的
    /// <c>MineSweeperPresenter</c>（依赖 <c>ReplayV2</c> / <c>Mirror.ModuleManager</c> /
    /// <c>Modules.Game</c> / <c>DG.Tweening</c> / <c>PoolManager</c>）读状态；
    /// 本类改为读 <see cref="IMineSweeperReadView"/>（内核只读视图），动作走
    /// <see cref="IMineSweeperInput"/>（内核输入端口）。
    /// </para>
    /// <para>
    /// <b>为什么必须保留原字段名</b>：预制体是按字段名序列化的，
    /// 少一个字段或改一个名字，Unity 会把对应引用静默丢成 <c>null</c>——不报错，只在运行时空引用。
    /// </para>
    /// <para>
    /// <b>本类不含任何规则</b>：能不能翻、扣多少分、能量满没满、道具给谁，全部由内核判定。
    /// </para>
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class GameUIManager : MonoBehaviour
    {
        /// <summary>Bootstrap（提供开局参数与特效引用）。</summary>
        [SerializeField] private MineSweeperBootstrap game = null!;

        /// <summary>棋盘格子容器（运行时按行列生成格子挂这里）。</summary>
        [SerializeField] private Transform boardContainer = null!;

        /// <summary>棋盘网格布局。</summary>
        [SerializeField] private GridLayoutGroup boardGrid = null!;

        /// <summary>格子预制体（原版 <c>MinesweeperItem.prefab</c>）。</summary>
        [SerializeField] private Button cellPrefab = null!;

        /// <summary>剩余雷数文本。</summary>
        [SerializeField] private TextMeshProUGUI minesLeftText = null!;

        /// <summary>分数文本。</summary>
        [SerializeField] private TextMeshProUGUI scoreText = null!;

        /// <summary>能量文本。</summary>
        [SerializeField] private TextMeshProUGUI energyText = null!;

        /// <summary>能量条填充图。</summary>
        [SerializeField] private Image energyFill = null!;

        /// <summary>能量条满宽（像素）。</summary>
        [SerializeField] private float energyFillMaxWidth = 794f;

        /// <summary>道具 A 按钮。</summary>
        [SerializeField] private Button buttonItemA = null!;

        /// <summary>道具 B 按钮。</summary>
        [SerializeField] private Button buttonItemB = null!;

        /// <summary>道具 A 数量文本。</summary>
        [SerializeField] private TextMeshProUGUI itemACountText = null!;

        /// <summary>道具 B 数量文本。</summary>
        [SerializeField] private TextMeshProUGUI itemBCountText = null!;

        /// <summary>翻开/插旗模式切换按钮。</summary>
        [SerializeField] private Button toggleModeButton = null!;

        /// <summary>扫描光效预制体。</summary>
        [SerializeField] private GameObject scanEffectPrefab = null!;

        /// <summary>评级特效预制体。</summary>
        [SerializeField] private GameObject greatEffectPrefab = null!;

        /// <summary>加分飘字特效。</summary>
        [SerializeField] private GameObject addScoreEffectPrefab = null!;

        /// <summary>能量满槽特效。</summary>
        [SerializeField] private GameObject fullEffect = null!;

        /// <summary>加分飘字起点 1。</summary>
        [SerializeField] private Transform AddScorePos = null!;

        /// <summary>加分飘字起点 2。</summary>
        [SerializeField] private Transform AddScorePos2 = null!;

        /// <summary>棋盘背景（决定可见区域与缩放基准）。</summary>
        [SerializeField] private RectTransform gridbg = null!;

        /// <summary>模式切换动画机。</summary>
        [SerializeField] private Animator ModeAnim = null!;

        /// <summary>最小缩放。</summary>
        [SerializeField] private float minZoom = 0.5f;

        /// <summary>最大缩放。</summary>
        [SerializeField] private float maxZoom = 2.0f;

        /// <summary>滚轮缩放速度。</summary>
        [SerializeField] private float mouseZoomSpeed = 0.1f;

        /// <summary>计时文本。</summary>
        [SerializeField] private TextMeshProUGUI timeText = null!;

        /// <summary>视口额外扩展。</summary>
        [SerializeField] private Vector2 viewportExtra = Vector2.zero;

        /// <summary>滚动条自动隐藏延迟（秒）。</summary>
        [SerializeField] private float scrollbarTimeout = 1f;

        /// <summary>是否拖拽中。</summary>
        public bool bandrag;

        /// <summary>格子按钮表，下标 <c>[row, col]</c>。</summary>
        private Button[,]? _cellButtons;

        /// <summary>格子视图表（与 <see cref="_cellButtons"/> 同形）。</summary>
        private MineSweeperCellView[,]? _cellViews;

        /// <summary>当前内核视图。</summary>
        private IMineSweeperReadView? _view;

        /// <summary>当前内核输入端口。</summary>
        private IMineSweeperInput? _input;

        /// <summary>当前缩放。</summary>
        private float _currentZoom = 1f;

        /// <summary>点击回调（由 Bootstrap 注入）。</summary>
        private Action<int, int, MineSweeperClickKind>? _onCellClicked;

        /// <summary>道具 A 点击回调。</summary>
        private Action? _onItemAClicked;

        /// <summary>道具 B 点击回调。</summary>
        private Action? _onItemBClicked;

        /// <summary>模式切换回调。</summary>
        private Action? _onToggleMode;

        /// <summary>滚动视图（可能有，也可能没有）。</summary>
        private ScrollRect? _scrollRect;

        /// <summary>当前是否插旗模式（由 Bootstrap 驱动）。</summary>
        public bool IsFlagMode { get; private set; }

        /// <summary>滚动条隐藏计时的剩余秒数。</summary>
        private float _scrollbarHideTimer;

        /// <summary>
        /// 每帧处理滚动条自动隐藏。
        /// <para>
        /// 原版观感：拖动时出现细滚动条，停手 <see cref="scrollbarTimeout"/> 秒后淡出，
        /// 避免滚动条常驻挡住棋盘边缘。
        /// </para>
        /// </summary>
        private void Update()
        {
            HandleMouseZoom();

            if (_scrollbarHideTimer <= 0f)
            {
                return;
            }

            _scrollbarHideTimer -= Time.deltaTime;
            if (_scrollbarHideTimer <= 0f && gridbg != null)
            {
                SetScrollbarsVisible(false);
            }
        }

        /// <summary>设置两个滚动条的显隐。</summary>
        private void SetScrollbarsVisible(bool visible)
        {
            if (gridbg == null)
            {
                return;
            }

            Scrollbar[] bars = gridbg.GetComponentsInChildren<Scrollbar>(includeInactive: true);
            for (int i = 0; i < bars.Length; i++)
            {
                if (bars[i] != null)
                {
                    bars[i].gameObject.SetActive(visible);
                }
            }
        }

        /// <summary>拖动时调用：显示滚动条并重置隐藏计时。</summary>
        public void NotifyScrolling()
        {
            SetScrollbarsVisible(true);
            _scrollbarHideTimer = scrollbarTimeout;
        }

        /// <summary>加分飘字特效（原版 addScoreEffect + 两个落点）。</summary>
        public void PlayAddScoreEffect(int amount)
        {
            if (addScoreEffectPrefab == null || amount == 0)
            {
                return;
            }

            Transform? anchor = AddScorePos != null ? AddScorePos : AddScorePos2;
            if (anchor == null)
            {
                return;
            }

            GameObject instance = Instantiate(addScoreEffectPrefab, anchor);
            instance.transform.localPosition = Vector3.zero;
            var label = instance.GetComponentInChildren<TextMeshProUGUI>();
            if (label != null)
            {
                label.text = amount > 0 ? ("+" + amount) : amount.ToString();
            }

            Destroy(instance, 1.2f);
        }

        /// <summary>Bootstrap 引用（供双向调用）。</summary>
        public MineSweeperBootstrap? Game
        {
            get { return game; }
        }

        /// <summary>绑定内核视图与交互回调。</summary>
        public void Bind(
            IMineSweeperReadView view,
            IMineSweeperInput input,
            Action<int, int, MineSweeperClickKind> onCellClicked,
            Action onItemAClicked,
            Action onItemBClicked,
            Action onToggleMode)
        {
            _view = view;
            _input = input;
            _onCellClicked = onCellClicked;
            _onItemAClicked = onItemAClicked;
            _onItemBClicked = onItemBClicked;
            _onToggleMode = onToggleMode;

            if (buttonItemA != null)
            {
                buttonItemA.onClick.AddListener(() => _onItemAClicked?.Invoke());
            }

            if (buttonItemB != null)
            {
                buttonItemB.onClick.AddListener(() => _onItemBClicked?.Invoke());
            }

            if (toggleModeButton != null)
            {
                toggleModeButton.onClick.AddListener(() => _onToggleMode?.Invoke());
            }

            if (gridbg != null)
            {
                _scrollRect = gridbg.GetComponentInParent<ScrollRect>();
            }
        }

        /// <summary>
        /// 按内核尺寸生成棋盘格子，并套用原版的尺寸算法。
        /// <para>
        /// <b>原版尺寸算法（照抄）</b>：10×10 基准对应 1050px，每多一列/行 +100px；
        /// 默认缩放到 <see cref="minZoom"/>。这套算法决定了 15×15 棋盘在小屏上是否装得下，
        /// 自己重算一套必然和原版观感不一致。
        /// </para>
        /// </summary>
        public void InitializeBoard()
        {
            if (_view == null || boardContainer == null)
            {
                return;
            }

            int rows = _view.Rows;
            int cols = _view.Cols;

            // 清空旧格子。
            for (int i = boardContainer.childCount - 1; i >= 0; i--)
            {
                Destroy(boardContainer.GetChild(i).gameObject);
            }

            _cellButtons = new Button[rows, cols];
            _cellViews = new MineSweeperCellView[rows, cols];

            if (boardGrid != null)
            {
                boardGrid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
                boardGrid.constraintCount = cols;
            }

            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    Button cell = Instantiate(cellPrefab, boardContainer);
                    cell.name = "Cell_" + r + "_" + c;

                    int row = r;
                    int col = c;
                    cell.onClick.RemoveAllListeners();
                    cell.onClick.AddListener(() => OnCellClicked(row, col));

                    // 原版 cell.prefab 上并没有挂"格子视图"脚本（它只有 RenderSortComponent），
                    // 这里补挂一个并让它按 anm/ 下的固定路径自取各层控件。
                    var view = cell.GetComponent<MineSweeperCellView>();
                    if (view == null)
                    {
                        view = cell.gameObject.AddComponent<MineSweeperCellView>();
                    }

                    view.AutoBind();
                    view.Bind(row, col, OnCellClicked);

                    _cellButtons[r, c] = cell;
                    _cellViews[r, c] = view;
                }
            }

            AdjustBoardSize();
        }

        /// <summary>
        /// 原版尺寸算法：10×10 → 1050px，每多一行/列 +100px；默认缩放到 minZoom。
        /// </summary>
        public void AdjustBoardSize()
        {
            if (_view == null || gridbg == null)
            {
                return;
            }

            int rows = _view.Rows;
            int cols = _view.Cols;

            float bgW = (1042f * cols / 10f) + (Screen.width * 1.5f);
            float bgH = (1042f * rows / 10f) + (Screen.height * 1.5f);
            gridbg.sizeDelta = new Vector2(bgW, bgH);

            if (gridbg.childCount > 0)
            {
                var inner = gridbg.GetChild(0) as RectTransform;
                if (inner != null)
                {
                    inner.sizeDelta = new Vector2(
                        1050f + (cols - 10) * 100f,
                        1050f + (rows - 10) * 100f);
                }
            }

            _currentZoom = minZoom;
            ApplyZoom();
        }

        /// <summary>把当前缩放应用到棋盘容器。</summary>
        private void ApplyZoom()
        {
            if (boardContainer == null)
            {
                return;
            }

            float z = _currentZoom;
            boardContainer.localScale = new Vector3(z, z, 1f);
        }

        /// <summary>格子被点击（模式决定语义）。</summary>
        private void OnCellClicked(int row, int col)
        {
            if (_onCellClicked == null)
            {
                return;
            }

            var kind = IsFlagMode ? MineSweeperClickKind.Flag : MineSweeperClickKind.Reveal;
            _onCellClicked(row, col, kind);
        }

        /// <summary>切换翻开/插旗模式（由 Bootstrap 调用）。</summary>
        public void SetFlagMode(bool flagMode)
        {
            IsFlagMode = flagMode;

            if (ModeAnim != null)
            {
                ModeAnim.Play(flagMode ? "MinesweeperGame_Mode_right" : "MinesweeperGame_Mode_left", 0, 0f);
            }
        }

        /// <summary>
        /// 全量刷新界面。
        /// </summary>
        public void UpdateUI()
        {
            if (_view == null)
            {
                return;
            }

            RenderBoard();

            if (minesLeftText != null)
            {
                int left = _view.MineCount - _view.FlagCount;
                minesLeftText.text = Mathf.Max(0, left).ToString();
            }

            if (scoreText != null)
            {
                scoreText.text = _view.Score.ToString();
            }

            if (energyText != null)
            {
                energyText.text = _view.Energy + "/" + _view.EnergyThreshold;
            }

            if (energyFill != null)
            {
                float ratio = _view.EnergyThreshold > 0
                    ? Mathf.Clamp01((float)_view.Energy / _view.EnergyThreshold)
                    : 0f;
                energyFill.fillAmount = ratio;

                // 原版用「固定满宽 × 比例」控制填充条长度（energyFillMaxWidth = 806），
                // 而不是依赖图片自身的 fillAmount：这样换一张任意尺寸的底图，填充比例仍然对。
                var fillRect = energyFill.rectTransform;
                if (fillRect != null && energyFillMaxWidth > 0f)
                {
                    Vector2 size = fillRect.sizeDelta;
                    size.x = energyFillMaxWidth * ratio;
                    fillRect.sizeDelta = size;
                }
            }

            if (itemACountText != null)
            {
                itemACountText.text = _view.ItemACount.ToString();
            }

            if (itemBCountText != null)
            {
                itemBCountText.text = _view.ItemBCount.ToString();
            }

            if (buttonItemA != null)
            {
                buttonItemA.interactable = _view.ItemACount > 0;
            }

            if (buttonItemB != null)
            {
                buttonItemB.interactable = _view.ItemBCount > 0;
            }
        }

        /// <summary>刷新棋盘所有格子。</summary>
        private void RenderBoard()
        {
            if (_view == null || _cellViews == null)
            {
                return;
            }

            for (int r = 0; r < _view.Rows; r++)
            {
                for (int c = 0; c < _view.Cols; c++)
                {
                    var cellView = _cellViews[r, c];
                    if (cellView == null)
                    {
                        continue;
                    }

                    MineSweeperCellState state = _view.GetCellState(r, c);
                    int number = _view.GetNeighborMines(r, c);
                    cellView.Render(state, number, _view.IsProbed(r, c), NumberColor(number));
                }
            }
        }

        /// <summary>
        /// 数字颜色表：与原版 <c>GetNumberColor</c> 完全一致（1..8 各有固定色）。
        /// </summary>
        public static Color NumberColor(int number)
        {
            switch (number)
            {
                case 1: return new Color32(0x01, 0x9C, 0xC9, 255);
                case 2: return new Color32(0x57, 0xBF, 0x04, 255);
                case 3: return new Color32(0xE0, 0x29, 0x24, 255);
                case 4: return new Color32(0xA2, 0x41, 0xE0, 255);
                case 5: return new Color32(0xD9, 0x62, 0x01, 255);
                case 6: return new Color32(0x00, 0xD7, 0x91, 255);
                case 7: return new Color32(0x22, 0x4A, 0xDE, 255);
                case 8: return new Color32(0xA2, 0x94, 0x97, 255);
                default: return new Color32(115, 115, 115, 255);
            }
        }

        /// <summary>取格子在世界坐标下的位置（特效定位用）。</summary>
        public Vector3 GetCellWorldPosition(int row, int col)
        {
            if (_cellButtons == null)
            {
                return Vector3.zero;
            }

            if (row < 0 || col < 0 || row >= _cellButtons.GetLength(0) || col >= _cellButtons.GetLength(1))
            {
                return Vector3.zero;
            }

            Button cell = _cellButtons[row, col];
            return cell != null ? cell.transform.position : Vector3.zero;
        }

        /// <summary>取格子按钮（引导高亮用）。</summary>
        public Button? GetCellButton(int row, int col)
        {
            if (_cellButtons == null)
            {
                return null;
            }

            if (row < 0 || col < 0 || row >= _cellButtons.GetLength(0) || col >= _cellButtons.GetLength(1))
            {
                return null;
            }

            return _cellButtons[row, col];
        }

        /// <summary>更新计时文本。</summary>
        public void SetTimeText(string text)
        {
            if (timeText != null)
            {
                timeText.text = text;
            }
        }

        /// <summary>共享的特效引用（供 Bootstrap 播放）。</summary>
        public GameObject? ScanEffectPrefab
        {
            get { return scanEffectPrefab; }
        }

        /// <summary>评级特效预制体。</summary>
        public GameObject? GreatEffectPrefab
        {
            get { return greatEffectPrefab; }
        }

        /// <summary>能量满槽特效。</summary>
        public GameObject? FullEffect
        {
            get { return fullEffect; }
        }

        /// <summary>加分飘字起点。</summary>
        public Transform? ScoreAnchor
        {
            get { return AddScorePos != null ? AddScorePos : AddScorePos2; }
        }

        /// <summary>滚动视图（可空）。</summary>
        public ScrollRect? ScrollView
        {
            get { return _scrollRect; }
        }

        /// <summary>当前缩放值。</summary>
        public float CurrentZoom
        {
            get { return _currentZoom; }
        }

        /// <summary>设置缩放（滚轮/双指）。</summary>
        public void SetZoom(float zoom)
        {
            _currentZoom = zoom < minZoom ? minZoom : (zoom > maxZoom ? maxZoom : zoom);
            ApplyZoom();
        }

        /// <summary>
        /// 处理滚轮缩放输入（PC 端）。原版在 <c>Update</c> 里读 <c>Input.mouseScrollDelta</c>，
        /// 这里同样只在有滚轮输入的平台生效。
        /// </summary>
        public void HandleMouseZoom()
        {
            float delta = Input.mouseScrollDelta.y * mouseZoomSpeed;
            if (delta != 0f)
            {
                SetZoom(_currentZoom + delta);
                NotifyScrolling();
            }
        }
    }

    /// <summary>格子点击语义：翻开 / 插旗。</summary>
    public enum MineSweeperClickKind
    {
        /// <summary>翻开。</summary>
        Reveal = 0,

        /// <summary>插旗。</summary>
        Flag = 1
    }
}
