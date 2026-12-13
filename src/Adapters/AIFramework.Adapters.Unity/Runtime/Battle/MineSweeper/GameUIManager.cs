#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using AIFramework.Contracts.Gameplay.Turn;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace AIFramework.Adapters.Unity.Battle
{
    /// <summary>
    /// 扫雷界面管理器：保留原版 <c>MineSweeperGame.prefab</c> 全部序列化字段名，
    /// 完整还原触控/键鼠交互（按下预览、拖拽转发防误触、0.5s 长按反向操作、右键插旗、
    /// 数字和弦联动、双指/滚轮缩放、开局聚焦安全区镜头、全套特效与能量逐格掉落动画）。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class GameUIManager : MonoBehaviour
    {
        [SerializeField] private MineSweeperBootstrap game = null!;
        [SerializeField] private Transform boardContainer = null!;
        [SerializeField] private GridLayoutGroup boardGrid = null!;
        [SerializeField] private Button cellPrefab = null!;

        [SerializeField] private TextMeshProUGUI minesLeftText = null!;
        [SerializeField] private TextMeshProUGUI scoreText = null!;
        [SerializeField] private TextMeshProUGUI energyText = null!;
        [SerializeField] private Image energyFill = null!;
        [SerializeField] private float energyFillMaxWidth = 794f;

        [SerializeField] private Button buttonItemA = null!;
        [SerializeField] private Button buttonItemB = null!;
        [SerializeField] private TextMeshProUGUI itemACountText = null!;
        [SerializeField] private TextMeshProUGUI itemBCountText = null!;

        [SerializeField] private Button toggleModeButton = null!;

        [SerializeField] private GameObject scanEffectPrefab = null!;
        [SerializeField] private GameObject greatEffectPrefab = null!;
        [SerializeField] private GameObject addScoreEffectPrefab = null!;
        [SerializeField] private GameObject fullEffect = null!;
        [SerializeField] private Transform AddScorePos = null!;
        [SerializeField] private Transform AddScorePos2 = null!;
        [SerializeField] private RectTransform gridbg = null!;
        [SerializeField] private Animator ModeAnim = null!;

        [SerializeField] private float minZoom = 0.5f;
        [SerializeField] private float maxZoom = 2.0f;
        [SerializeField] private float mouseZoomSpeed = 0.1f;

        [SerializeField] private TextMeshProUGUI timeText = null!;
        [SerializeField] private Vector2 viewportExtra = Vector2.zero;
        [SerializeField] private float scrollbarTimeout = 1f;
        public bool bandrag;

        private const float LongPressThresholdSeconds = 0.5f;
        private const float TouchZoomSpeed = 0.001f;
        private static readonly int[] ScoreEffectTable = { 50, 100, 150, 200 };

        private Button[,]? _cellButtons;
        private MineSweeperCellView[,]? _cellViews;
        private readonly List<MineSweeperCellView> _activePressCells = new List<MineSweeperCellView>();

        private IMineSweeperReadView? _view;
        private MineSweeperAudioPlayer? _audio;
        private MineSweeperHudOverlay? _hudOverlay;

        private Action<int, int, MineSweeperClickKind>? _onCellClicked;
        private Action? _onItemAClicked;
        private Action? _onItemBClicked;
        private Action? _onToggleMode;

        private ScrollRect? _scrollRect;
        private Scrollbar? _horizontalScrollbar;
        private Scrollbar? _verticalScrollbar;
        private Transform? _effectRoot;
        private GameObject? _itemASelectedBg;

        private float _adaptNum = 1f;
        private float _currentZoom = 1f;
        private float _prevPinchDistance;
        private float _scrollbarHideTimer;
        private bool _scrollbarsVisible = true;
        private bool _listenersWired;

        // 指针/长按/和弦状态
        private bool _pointerDownActive;
        private bool _pointerDragged;
        private int _activePointerId = int.MinValue;
        private int _lastPointerDownRow = -1;
        private int _lastPointerDownCol = -1;
        private float _pointerDownTime;
        private int _chordingTargetRow = -1;
        private int _chordingTargetCol = -1;
        private Coroutine? _longPressCoroutine;
        private Coroutine? _zoomAnimCoroutine;
        private Coroutine? _scoreRollCoroutine;

        // 能量/道具表现缓存，驱动逐格推进与掉落动画
        private readonly Queue<EnergyGainBatch> _energyQueue = new Queue<EnergyGainBatch>();
        private bool _isProcessingEnergyQueue;
        private int _displayedEnergy;
        private int _displayedItemA;
        private int _displayedItemB;
        private int _displayedScore;

        private struct EnergyGainBatch
        {
            public int EnergyDelta;
            public MineSweeperDropKind[] Drops;
            public int DropCount;
            public int FinalEnergy;
            public int FinalItemA;
            public int FinalItemB;
            public int FinalScore;
        }

        public MineSweeperBootstrap? Game
        {
            get { return game; }
        }

        public bool IsFlagMode { get; private set; }
        public GameObject? ScanEffectPrefab { get { return scanEffectPrefab; } }
        public GameObject? GreatEffectPrefab { get { return greatEffectPrefab; } }
        public GameObject? FullEffect { get { return fullEffect; } }
        public Transform? ScoreAnchor { get { return AddScorePos != null ? AddScorePos : AddScorePos2; } }
        public ScrollRect? ScrollView { get { return _scrollRect; } }
        public float CurrentZoom { get { return _currentZoom; } }

        private void Awake()
        {
            UpdateScreenAdapt();
            if (transform.parent != null)
            {
                _effectRoot = transform.parent.Find("Effect");
            }
        }

        private void Update()
        {
            if (game != null && (game.GameStatus == 1 || game.TestMode))
            {
                HandleZoom();
            }

            if (_scrollbarsVisible && _scrollbarHideTimer > 0f)
            {
                _scrollbarHideTimer -= Time.deltaTime;
                if (_scrollbarHideTimer <= 0f)
                {
                    SetScrollbarsVisible(false);
                }
            }
        }

        /// <summary>预制体自带 ? 说明按钮持久化回调入口。</summary>
        public void CheckInfo()
        {
            _audio?.PlayClickCheck();
            _hudOverlay?.ShowInfo();
        }

        /// <summary>绑定内核视图、音效、叠加层与交互回调。</summary>
        public void Bind(
            IMineSweeperReadView view,
            MineSweeperAudioPlayer? audio,
            MineSweeperHudOverlay? hudOverlay,
            Action<int, int, MineSweeperClickKind> onCellClicked,
            Action onItemAClicked,
            Action onItemBClicked,
            Action onToggleMode)
        {
            _view = view;
            _audio = audio;
            _hudOverlay = hudOverlay;
            _onCellClicked = onCellClicked;
            _onItemAClicked = onItemAClicked;
            _onItemBClicked = onItemBClicked;
            _onToggleMode = onToggleMode;

            if (!_listenersWired)
            {
                _listenersWired = true;

                if (buttonItemA != null)
                {
                    buttonItemA.onClick.AddListener(() => _onItemAClicked?.Invoke());

                    if (buttonItemA.transform.parent != null)
                    {
                        Transform? bg2 = buttonItemA.transform.parent.Find("bg2");
                        if (bg2 != null)
                        {
                            _itemASelectedBg = bg2.gameObject;
                            Button? bg2Btn = bg2.GetComponent<Button>();
                            if (bg2Btn != null)
                            {
                                bg2Btn.onClick.AddListener(() => _onItemAClicked?.Invoke());
                            }
                        }
                    }
                }

                if (buttonItemB != null)
                {
                    buttonItemB.onClick.AddListener(() => _onItemBClicked?.Invoke());
                }

                if (toggleModeButton != null)
                {
                    toggleModeButton.onClick.AddListener(() => _onToggleMode?.Invoke());
                }
            }

            if (gridbg != null)
            {
                _scrollRect = gridbg.GetComponentInParent<ScrollRect>();
            }
        }

        /// <summary>按内核尺寸生成格子、挂载完整指针/拖拽/长按/和弦事件触发器。</summary>
        public void InitializeBoard()
        {
            if (_view == null || boardContainer == null || cellPrefab == null)
            {
                return;
            }

            StopAllCoroutines();
            _longPressCoroutine = null;
            _zoomAnimCoroutine = null;
            _scoreRollCoroutine = null;
            _isProcessingEnergyQueue = false;
            _energyQueue.Clear();
            ResetPointerState();

            _displayedEnergy = _view.Energy;
            _displayedItemA = _view.ItemACount;
            _displayedItemB = _view.ItemBCount;
            _displayedScore = _view.Score;

            int rows = _view.Rows;
            int cols = _view.Cols;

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
                    cell.onClick.RemoveAllListeners();

                    var view = cell.GetComponent<MineSweeperCellView>();
                    if (view == null)
                    {
                        view = cell.gameObject.AddComponent<MineSweeperCellView>();
                    }

                    view.AutoBind();

                    int row = r;
                    int col = c;
                    WireCellTriggers(cell, row, col);

                    _cellButtons[r, c] = cell;
                    _cellViews[r, c] = view;
                }
            }

            ApplyScrollRectSettings();
            AdjustBoardSize();
            SetScanSelectionVisual(false);
        }

        /// <summary>启动开局聚焦动画：1 秒后平滑拉近并把中心附近已翻开安全区居中。</summary>
        public void StartZoomAnim()
        {
            if (_zoomAnimCoroutine != null)
            {
                StopCoroutine(_zoomAnimCoroutine);
            }

            _zoomAnimCoroutine = StartCoroutine(CoStartZoomAnim());
        }

        /// <summary>中止开局自动镜头（玩家开始操作时调用）。</summary>
        public void CancelZoomAnim()
        {
            if (_zoomAnimCoroutine != null)
            {
                StopCoroutine(_zoomAnimCoroutine);
                _zoomAnimCoroutine = null;
            }
        }

        /// <summary>按原版尺寸公式重置背景框大小与初始缩放。</summary>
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

        /// <summary>切换翻开/插旗模式并播放对应动画。</summary>
        public void SetFlagMode(bool flagMode, bool playTransition)
        {
            IsFlagMode = flagMode;

            if (ModeAnim == null)
            {
                return;
            }

            string stateName;
            if (playTransition)
            {
                stateName = flagMode ? "MinesweeperGame_Mode_leftToright" : "MinesweeperGame_Mode_rightToleft";
            }
            else
            {
                stateName = flagMode ? "MinesweeperGame_Mode_right" : "MinesweeperGame_Mode_left";
            }

            ModeAnim.Play(stateName, 0, 0f);
            ModeAnim.Update(0f);
        }

        /// <summary>设置道具 A（扫描仪）选中高亮框。</summary>
        public void SetScanSelectionVisual(bool selected)
        {
            if (_itemASelectedBg != null)
            {
                _itemASelectedBg.SetActive(selected);
            }
        }

        /// <summary>刷新棋盘、剩余雷数、按钮可用态与（当未播队列时）分数/能量/道具数。</summary>
        public void UpdateUI(bool syncAnimatedBars = true)
        {
            if (_view == null)
            {
                return;
            }

            RenderBoard();

            if (minesLeftText != null)
            {
                int left = _view.MineCount - _view.ExplodedCount - _view.FlagCount;
                minesLeftText.text = Mathf.Max(0, left).ToString();
            }

            if (syncAnimatedBars)
            {
                _displayedScore = _view.Score;
                if (scoreText != null)
                {
                    scoreText.text = _displayedScore.ToString();
                }

                if (!_isProcessingEnergyQueue && _energyQueue.Count == 0)
                {
                    ApplyEnergyDisplay(_view.Energy);
                    ApplyItemDisplay(_view.ItemACount, _view.ItemBCount);
                }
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

        /// <summary>踩雷清空能量时立即把能量条归零（取消滞留队列）。</summary>
        public void ClearEnergyVisualImmediate()
        {
            _energyQueue.Clear();
            _isProcessingEnergyQueue = false;
            ApplyEnergyDisplay(0);
        }

        /// <summary>播放加分/扣分飘字与高分评级横幅。</summary>
        public void PlayAddScoreFeedback(int delta, int row, int col)
        {
            if (delta == 0)
            {
                return;
            }

            int effectIndex = -1;
            for (int i = 0; i < ScoreEffectTable.Length; i++)
            {
                if (delta >= ScoreEffectTable[i])
                {
                    effectIndex = i;
                }
            }

            if (effectIndex >= 0)
            {
                PlayGreatEffect(row, col, effectIndex);
            }

            if (scoreText != null && _view != null)
            {
                _displayedScore = _view.Score;
                scoreText.text = _displayedScore.ToString();
            }

            SpawnFloatingScore(delta, AddScorePos);
        }

        /// <summary>将能量增量与掉落序列入队，每 0.02s 逐格推进进度条并播满槽/道具获取/加分。</summary>
        public void EnqueueEnergyGain(int energyDelta, IMineSweeperReadView view)
        {
            if (energyDelta <= 0 && view.LastDropCount <= 0)
            {
                return;
            }

            int dropCount = view.LastDropCount;
            var drops = new MineSweeperDropKind[dropCount];
            for (int i = 0; i < dropCount; i++)
            {
                drops[i] = view.GetLastDrop(i);
            }

            _energyQueue.Enqueue(new EnergyGainBatch
            {
                EnergyDelta = energyDelta,
                Drops = drops,
                DropCount = dropCount,
                FinalEnergy = view.Energy,
                FinalItemA = view.ItemACount,
                FinalItemB = view.ItemBCount,
                FinalScore = view.Score
            });

            if (!_isProcessingEnergyQueue)
            {
                StartCoroutine(CoProcessEnergyQueue());
            }
        }

        /// <summary>在目标格播放道具 A 扫描光效。</summary>
        public void PlayScanEffect(int row, int col)
        {
            if (scanEffectPrefab == null)
            {
                return;
            }

            Transform parent = _effectRoot != null ? _effectRoot : transform;
            GameObject instance = Instantiate(scanEffectPrefab, parent);
            instance.transform.localScale = Vector3.one * _currentZoom;
            instance.transform.position = GetCellWorldPosition(row, col);
            Destroy(instance, 1.7f);
        }

        /// <summary>启动纯协程 EaseOutCubic 分数滚动动画。</summary>
        public void PlayScoreRollAnim(int fromScore, int toScore, float duration)
        {
            if (_scoreRollCoroutine != null)
            {
                StopCoroutine(_scoreRollCoroutine);
            }

            _scoreRollCoroutine = StartCoroutine(CoRollScore(fromScore, toScore, duration));
        }

        /// <summary>显示 30 秒 / 10 秒倒计时底部警告横幅（预制体自带 <c>Botttom/Time</c>）。</summary>
        public void ShowTimeWarning(string text, bool replayIdle)
        {
            if (timeText == null)
            {
                return;
            }

            if (replayIdle)
            {
                timeText.gameObject.SetActive(true);
                Animator? anim = timeText.GetComponent<Animator>();
                if (anim != null)
                {
                    anim.Play("Idle", 0, 0f);
                    anim.Update(0f);
                }
            }
            else
            {
                timeText.gameObject.SetActive(false);
                timeText.gameObject.SetActive(true);
            }

            timeText.text = text;
        }

        /// <summary>隐藏倒计时警告横幅。</summary>
        public void HideTimeWarning()
        {
            if (timeText != null)
            {
                timeText.gameObject.SetActive(false);
            }
        }

        /// <summary>仅更新分数文本。</summary>
        public void SetScoreTextDirect(int score)
        {
            _displayedScore = score;
            if (scoreText != null)
            {
                scoreText.text = score.ToString();
            }
        }

        /// <summary>保留方法兼容既有签名的空壳。</summary>
        public void SetTimeText(string text)
        {
            if (timeText != null)
            {
                timeText.text = text;
            }
        }

        public Vector3 GetCellWorldPosition(int row, int col)
        {
            if (_cellButtons == null
                || row < 0 || col < 0
                || row >= _cellButtons.GetLength(0)
                || col >= _cellButtons.GetLength(1))
            {
                return Vector3.zero;
            }

            Button cell = _cellButtons[row, col];
            return cell != null ? cell.transform.position : Vector3.zero;
        }

        public void SetZoom(float zoom)
        {
            _currentZoom = Mathf.Clamp(zoom, minZoom, maxZoom);
            ApplyZoom();
        }

        public void NotifyScrolling()
        {
            SetScrollbarsVisible(true);
            _scrollbarHideTimer = scrollbarTimeout;
        }

        private void UpdateScreenAdapt()
        {
            Canvas? canvas = GetComponentInParent<Canvas>();
            Canvas? rootCanvas = canvas != null ? canvas.rootCanvas : null;
            if (rootCanvas == null)
            {
                _adaptNum = 1f;
                return;
            }

            CanvasScaler? scaler = rootCanvas.GetComponent<CanvasScaler>();
            if (scaler != null && Screen.height > 0 && scaler.referenceResolution.y > 0f)
            {
                float screenRatio = (float)Screen.width / Screen.height;
                float designRatio = scaler.referenceResolution.x / scaler.referenceResolution.y;
                scaler.matchWidthOrHeight = screenRatio > designRatio ? 1f : 0f;
            }

            Canvas.ForceUpdateCanvases();

            RectTransform? uiRoot = rootCanvas.GetComponent<RectTransform>();
            if (uiRoot != null && uiRoot.rect.width > 0f && uiRoot.rect.height > 0f)
            {
                float scale1 = uiRoot.rect.height / 1920f;
                float scale2 = uiRoot.rect.width / 1080f;
                float adapted = Mathf.Min(scale1, scale2);
                _adaptNum = adapted > 0f ? adapted : 1f;
            }
            else
            {
                _adaptNum = 1f;
            }
        }

        private void ApplyZoom()
        {
            if (gridbg == null)
            {
                return;
            }

            float scale = _currentZoom * _adaptNum;
            gridbg.localScale = new Vector3(scale, scale, 1f);
            NotifyScrolling();
        }

        private void HandleZoom()
        {
            if (gridbg == null || boardContainer == null)
            {
                return;
            }

            Canvas? canvas = gridbg.GetComponentInParent<Canvas>();
            Camera? cam = null;
            if (canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay)
            {
                cam = canvas.worldCamera;
            }

            if (Input.mouseScrollDelta.y != 0f)
            {
                if (RectTransformUtility.RectangleContainsScreenPoint(gridbg, Input.mousePosition, cam))
                {
                    CancelZoomAnim();
                    float delta = Input.mouseScrollDelta.y * mouseZoomSpeed;
                    SetZoom(_currentZoom * (1f + delta));
                }
            }

            if (Input.touchCount == 2)
            {
                Touch t0 = Input.GetTouch(0);
                Touch t1 = Input.GetTouch(1);
                bool over0 = RectTransformUtility.RectangleContainsScreenPoint(gridbg, t0.position, cam);
                bool over1 = RectTransformUtility.RectangleContainsScreenPoint(gridbg, t1.position, cam);
                if (!over0 || !over1)
                {
                    _prevPinchDistance = 0f;
                    return;
                }

                float curDist = (t0.position - t1.position).magnitude;
                if (_prevPinchDistance <= 0f)
                {
                    _prevPinchDistance = curDist;
                }
                else
                {
                    CancelZoomAnim();
                    float delta = (curDist - _prevPinchDistance) * TouchZoomSpeed;
                    _prevPinchDistance = curDist;
                    SetZoom(_currentZoom * (1f + delta));
                }
            }
            else
            {
                _prevPinchDistance = 0f;
            }
        }

        private void ApplyScrollRectSettings()
        {
            if (gridbg == null)
            {
                return;
            }

            ScrollRect? sr = gridbg.GetComponentInParent<ScrollRect>();
            if (sr == null)
            {
                return;
            }

            _scrollRect = sr;
            _horizontalScrollbar = sr.horizontalScrollbar;
            _verticalScrollbar = sr.verticalScrollbar;
            sr.onValueChanged.AddListener(_ => NotifyScrolling());

            EventTrigger? srTrigger = sr.GetComponent<EventTrigger>();
            if (srTrigger == null)
            {
                srTrigger = sr.gameObject.AddComponent<EventTrigger>();
            }

            AddEventTrigger(srTrigger, EventTriggerType.BeginDrag, _ =>
            {
                CancelZoomAnim();
                NotifyScrolling();
            });
            AddEventTrigger(srTrigger, EventTriggerType.PointerDown, _ =>
            {
                CancelZoomAnim();
                NotifyScrolling();
            });
            AddEventTrigger(srTrigger, EventTriggerType.EndDrag, _ => { _scrollbarHideTimer = scrollbarTimeout; });

            NotifyScrolling();
            sr.verticalNormalizedPosition = 1f;

            if (viewportExtra.x != 0f || viewportExtra.y != 0f)
            {
                RectTransform? vp = sr.viewport;
                if (vp != null)
                {
                    float w = vp.rect.width + viewportExtra.x;
                    float h = vp.rect.height + viewportExtra.y;
                    vp.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, Mathf.Max(1f, w));
                    vp.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, Mathf.Max(1f, h));
                }
            }
        }

        private void SetScrollbarsVisible(bool visible)
        {
            _scrollbarsVisible = visible;
            SetSingleScrollbarVisible(_horizontalScrollbar, visible);
            SetSingleScrollbarVisible(_verticalScrollbar, visible);
        }

        private static void SetSingleScrollbarVisible(Scrollbar? bar, bool visible)
        {
            if (bar == null)
            {
                return;
            }

            CanvasGroup? cg = bar.GetComponent<CanvasGroup>();
            if (cg == null)
            {
                cg = bar.gameObject.AddComponent<CanvasGroup>();
            }

            cg.alpha = visible ? 1f : 0f;
            cg.interactable = visible;
            cg.blocksRaycasts = visible;
        }

        private void WireCellTriggers(Button cell, int row, int col)
        {
            EventTrigger? trigger = cell.GetComponent<EventTrigger>();
            if (trigger == null)
            {
                trigger = cell.gameObject.AddComponent<EventTrigger>();
            }
            else
            {
                trigger.triggers.Clear();
            }

            AddEventTrigger(trigger, EventTriggerType.PointerDown, data => OnCellPointerDown(row, col, data));
            AddEventTrigger(trigger, EventTriggerType.PointerUp, data => OnCellPointerUp(row, col, data));
            AddEventTrigger(trigger, EventTriggerType.PointerExit, data => OnCellPointerExit(row, col));

            AddEventTrigger(trigger, EventTriggerType.BeginDrag, data =>
            {
                if (bandrag)
                {
                    return;
                }

                CancelZoomAnim();
                _pointerDragged = true;
                CancelLongPressCoroutine();
                ClearPressVisuals();

                if (_scrollRect != null && data is PointerEventData pe)
                {
                    _scrollRect.OnBeginDrag(pe);
                    NotifyScrolling();
                }
            });

            AddEventTrigger(trigger, EventTriggerType.Drag, data =>
            {
                if (bandrag)
                {
                    return;
                }

                _pointerDragged = true;
                if (_scrollRect != null && data is PointerEventData pe)
                {
                    _scrollRect.OnDrag(pe);
                    NotifyScrolling();
                }
            });

            AddEventTrigger(trigger, EventTriggerType.EndDrag, data =>
            {
                if (bandrag)
                {
                    return;
                }

                if (_scrollRect != null && data is PointerEventData pe)
                {
                    _scrollRect.OnEndDrag(pe);
                    _scrollbarHideTimer = scrollbarTimeout;
                }
            });
        }

        private void OnCellPointerDown(int row, int col, BaseEventData eventData)
        {
            if (_view == null || _cellViews == null)
            {
                return;
            }

            CancelZoomAnim();

            var pe = eventData as PointerEventData;
            if (pe != null
                && pe.button != PointerEventData.InputButton.Left
                && pe.button != PointerEventData.InputButton.Right)
            {
                return;
            }

            int incomingId = pe != null ? pe.pointerId : int.MinValue;
            if (_pointerDownActive)
            {
                if (incomingId != _activePointerId || _lastPointerDownRow != row || _lastPointerDownCol != col)
                {
                    return;
                }
            }

            _pointerDownTime = Time.time;
            _lastPointerDownRow = row;
            _lastPointerDownCol = col;
            _pointerDownActive = true;
            _activePointerId = incomingId;
            _pointerDragged = false;

            MineSweeperCellState state = _view.GetCellState(row, col);
            int neighborMines = _view.GetNeighborMines(row, col);

            // 已翻开的数字格：亮起周围未翻开且未插旗邻居的按下反馈（和弦预览）。
            if (state == MineSweeperCellState.Revealed && neighborMines > 0)
            {
                ClearPressVisuals();
                _chordingTargetRow = row;
                _chordingTargetCol = col;

                for (int dr = -1; dr <= 1; dr++)
                {
                    for (int dc = -1; dc <= 1; dc++)
                    {
                        if (dr == 0 && dc == 0) continue;
                        int nr = row + dr;
                        int nc = col + dc;
                        if (nr < 0 || nc < 0 || nr >= _view.Rows || nc >= _view.Cols) continue;
                        if (_view.GetCellState(nr, nc) == MineSweeperCellState.Hidden)
                        {
                            MineSweeperCellView? nv = _cellViews[nr, nc];
                            if (nv != null)
                            {
                                nv.PlayPress();
                                _activePressCells.Add(nv);
                            }
                        }
                    }
                }

                return;
            }

            // 未翻开且未插旗格：播按下动画并开启 0.5s 长按反向操作计时。
            if (state == MineSweeperCellState.Hidden)
            {
                MineSweeperCellView? cv = _cellViews[row, col];
                if (cv != null)
                {
                    cv.PlayPress();
                    if (!_activePressCells.Contains(cv))
                    {
                        _activePressCells.Add(cv);
                    }
                }
            }

            if (pe == null || pe.button == PointerEventData.InputButton.Left)
            {
                CancelLongPressCoroutine();
                _longPressCoroutine = StartCoroutine(CoLongPress(row, col));
            }
        }

        private void OnCellPointerUp(int row, int col, BaseEventData eventData)
        {
            CancelLongPressCoroutine();

            if (_pointerDragged)
            {
                ResetPointerState();
                ClearPressVisuals();
                return;
            }

            if (!_pointerDownActive || _lastPointerDownRow != row || _lastPointerDownCol != col)
            {
                ResetPointerState();
                return;
            }

            var pe = eventData as PointerEventData;
            float pressDuration = Time.time - _pointerDownTime;

            if (_chordingTargetRow == row && _chordingTargetCol == col)
            {
                ClearPressVisuals();
                ResetPointerState();
                _onCellClicked?.Invoke(row, col, MineSweeperClickKind.Chord);
                return;
            }

            ResetPointerState();

            if (pe != null && pe.button == PointerEventData.InputButton.Right)
            {
                _onCellClicked?.Invoke(row, col, MineSweeperClickKind.Flag);
            }
            else if (pressDuration < LongPressThresholdSeconds)
            {
                MineSweeperClickKind kind = IsFlagMode ? MineSweeperClickKind.Flag : MineSweeperClickKind.Reveal;
                _onCellClicked?.Invoke(row, col, kind);
            }
            else
            {
                MineSweeperClickKind reverseKind = IsFlagMode ? MineSweeperClickKind.Reveal : MineSweeperClickKind.Flag;
                _onCellClicked?.Invoke(row, col, reverseKind);
            }
        }

        private void OnCellPointerExit(int row, int col)
        {
            CancelLongPressCoroutine();

            if (_chordingTargetRow == row && _chordingTargetCol == col)
            {
                ClearPressVisuals();
                _chordingTargetRow = -1;
                _chordingTargetCol = -1;
            }

            if (_pointerDownActive && _lastPointerDownRow == row && _lastPointerDownCol == col)
            {
                ResetPointerState();
                ClearPressVisuals();
            }
        }

        private IEnumerator CoLongPress(int row, int col)
        {
            yield return new WaitForSeconds(LongPressThresholdSeconds);
            _longPressCoroutine = null;

            if (!_pointerDownActive || _pointerDragged || _lastPointerDownRow != row || _lastPointerDownCol != col)
            {
                yield break;
            }

            if (_view != null && _view.GetCellState(row, col) == MineSweeperCellState.Flagged && _view.IsProbed(row, col))
            {
                yield break;
            }

            _activePressCells.Clear();
            ResetPointerState();

            MineSweeperClickKind reverseKind = IsFlagMode ? MineSweeperClickKind.Reveal : MineSweeperClickKind.Flag;
            _onCellClicked?.Invoke(row, col, reverseKind);
        }

        private void CancelLongPressCoroutine()
        {
            if (_longPressCoroutine != null)
            {
                StopCoroutine(_longPressCoroutine);
                _longPressCoroutine = null;
            }
        }

        private void ResetPointerState()
        {
            _pointerDownActive = false;
            _pointerDragged = false;
            _activePointerId = int.MinValue;
            _lastPointerDownRow = -1;
            _lastPointerDownCol = -1;
            _chordingTargetRow = -1;
            _chordingTargetCol = -1;
        }

        private void ClearPressVisuals()
        {
            for (int i = 0; i < _activePressCells.Count; i++)
            {
                MineSweeperCellView? cv = _activePressCells[i];
                if (cv != null)
                {
                    cv.RestoreStandby();
                }
            }

            _activePressCells.Clear();
        }

        private void RenderBoard()
        {
            if (_view == null || _cellViews == null)
            {
                return;
            }

            _activePressCells.Clear();

            for (int r = 0; r < _view.Rows; r++)
            {
                for (int c = 0; c < _view.Cols; c++)
                {
                    MineSweeperCellView? cellView = _cellViews[r, c];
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

        private IEnumerator CoStartZoomAnim()
        {
            yield return new WaitForSeconds(0.5f);

            if (_view == null || _scrollRect == null || _scrollRect.content == null || _cellButtons == null)
            {
                _zoomAnimCoroutine = null;
                yield break;
            }

            // 找离棋盘中心最近的已翻开安全格，把镜头平滑聚焦过去。
            int targetRow = -1;
            int targetCol = -1;
            float bestDist = float.MaxValue;
            int centerRow = _view.Rows / 2;
            int centerCol = _view.Cols / 2;

            for (int r = 0; r < _view.Rows; r++)
            {
                for (int c = 0; c < _view.Cols; c++)
                {
                    if (_view.GetCellState(r, c) != MineSweeperCellState.Revealed)
                    {
                        continue;
                    }

                    float d = (r - centerRow) * (r - centerRow) + (c - centerCol) * (c - centerCol);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        targetRow = r;
                        targetCol = c;
                    }
                }
            }

            if (targetRow < 0 || targetCol < 0)
            {
                _zoomAnimCoroutine = null;
                yield break;
            }

            RectTransform content = _scrollRect.content;
            RectTransform? viewport = _scrollRect.viewport != null ? _scrollRect.viewport : (_scrollRect.transform as RectTransform);
            var targetCellRt = _cellButtons[targetRow, targetCol].transform as RectTransform;
            if (viewport == null || targetCellRt == null || content.parent == null)
            {
                _zoomAnimCoroutine = null;
                yield break;
            }

            float startZoom = _currentZoom;
            const float targetZoom = 1.2f;
            const float duration = 1.2f;

            _currentZoom = targetZoom;
            ApplyZoom();
            Canvas.ForceUpdateCanvases();
            Vector2 endPos = CalculateContentAnchoredPositionForCell(content, viewport, targetCellRt);
            Vector2 startPos = content.anchoredPosition;

            _currentZoom = startZoom;
            ApplyZoom();

            float elapsed = 0f;
            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / duration);
                float inv = 1f - t;
                float eased = 1f - inv * inv * inv;

                _currentZoom = Mathf.Lerp(startZoom, targetZoom, eased);
                ApplyZoom();
                content.anchoredPosition = new Vector2(
                    Mathf.Lerp(startPos.x, endPos.x, eased),
                    Mathf.Lerp(startPos.y, endPos.y, eased));
                yield return null;
            }

            _currentZoom = targetZoom;
            ApplyZoom();
            content.anchoredPosition = endPos;
            _zoomAnimCoroutine = null;
        }

        private static Vector2 CalculateContentAnchoredPositionForCell(
            RectTransform content,
            RectTransform viewport,
            RectTransform cell)
        {
            Vector3 cellWorldCenter = cell.TransformPoint(cell.rect.center);
            Vector3 viewportWorldCenter = viewport.TransformPoint(viewport.rect.center);
            Vector3 deltaWorld = viewportWorldCenter - cellWorldCenter;

            Transform? parent = content.parent;
            if (parent == null)
            {
                return content.anchoredPosition;
            }

            Vector2 deltaLocal = parent.InverseTransformVector(deltaWorld);
            return content.anchoredPosition + deltaLocal;
        }

        private IEnumerator CoProcessEnergyQueue()
        {
            _isProcessingEnergyQueue = true;

            while (_energyQueue.Count > 0)
            {
                EnergyGainBatch batch = _energyQueue.Dequeue();
                int threshold = _view != null && _view.EnergyThreshold > 0
                    ? _view.EnergyThreshold
                    : MineSweeperSetupPayload.DefaultEnergyThreshold;

                int dropIdx = 0;
                int remaining = batch.EnergyDelta;

                while (remaining > 0)
                {
                    remaining--;
                    _displayedEnergy++;
                    ApplyEnergyDisplay(_displayedEnergy);

                    if (_displayedEnergy >= threshold)
                    {
                        _displayedEnergy = 0;
                        if (fullEffect != null)
                        {
                            fullEffect.SetActive(false);
                            fullEffect.SetActive(true);
                        }

                        if (dropIdx < batch.DropCount)
                        {
                            MineSweeperDropKind drop = batch.Drops[dropIdx++];
                            HandleSingleDropVisual(drop);
                        }

                        yield return new WaitForSeconds(0.02f);
                        ApplyEnergyDisplay(0);
                        yield return new WaitForSeconds(0.02f);
                    }

                    yield return new WaitForSeconds(0.02f);
                }

                while (dropIdx < batch.DropCount)
                {
                    HandleSingleDropVisual(batch.Drops[dropIdx++]);
                }

                ApplyEnergyDisplay(batch.FinalEnergy);
                ApplyItemDisplay(batch.FinalItemA, batch.FinalItemB);
                SetScoreTextDirect(batch.FinalScore);
            }

            _isProcessingEnergyQueue = false;
        }

        private void HandleSingleDropVisual(MineSweeperDropKind drop)
        {
            switch (drop)
            {
                case MineSweeperDropKind.ItemA:
                    _displayedItemA++;
                    ApplyItemDisplay(_displayedItemA, _displayedItemB);
                    _audio?.PlayPropGet();
                    PlayItemGetAnim(buttonItemA);
                    break;
                case MineSweeperDropKind.ItemB:
                    _displayedItemB++;
                    ApplyItemDisplay(_displayedItemA, _displayedItemB);
                    _audio?.PlayPropGet();
                    PlayItemGetAnim(buttonItemB);
                    break;
                case MineSweeperDropKind.Score:
                    _displayedScore += 500;
                    SetScoreTextDirect(_displayedScore);
                    SpawnFloatingScore(500, AddScorePos2);
                    break;
            }
        }

        private void ApplyEnergyDisplay(int energy)
        {
            _displayedEnergy = energy;
            int threshold = _view != null && _view.EnergyThreshold > 0
                ? _view.EnergyThreshold
                : MineSweeperSetupPayload.DefaultEnergyThreshold;

            if (energyText != null)
            {
                energyText.text = energy + "/" + threshold;
            }

            if (energyFill != null)
            {
                float ratio = threshold > 0 ? Mathf.Clamp01((float)energy / threshold) : 0f;
                RectTransform? fillRect = energyFill.rectTransform;
                if (fillRect != null && energyFillMaxWidth > 0f)
                {
                    fillRect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, energyFillMaxWidth * ratio);
                }
            }
        }

        private void ApplyItemDisplay(int itemA, int itemB)
        {
            _displayedItemA = itemA;
            _displayedItemB = itemB;

            if (itemACountText != null)
            {
                itemACountText.text = itemA.ToString();
            }

            if (itemBCountText != null)
            {
                itemBCountText.text = itemB.ToString();
            }

            if (buttonItemA != null)
            {
                buttonItemA.interactable = itemA > 0;
            }

            if (buttonItemB != null)
            {
                buttonItemB.interactable = itemB > 0;
            }
        }

        private static void PlayItemGetAnim(Button? button)
        {
            if (button == null || button.transform.parent == null)
            {
                return;
            }

            Animator? anim = button.transform.parent.GetComponent<Animator>();
            if (anim != null)
            {
                anim.Play("MinesweeperItem_Get", 0, 0f);
                anim.Update(0f);
            }
        }

        private void SpawnFloatingScore(int amount, Transform? anchor)
        {
            if (addScoreEffectPrefab == null || amount == 0)
            {
                return;
            }

            Transform? targetAnchor = anchor != null ? anchor : (AddScorePos != null ? AddScorePos : AddScorePos2);
            if (targetAnchor == null)
            {
                return;
            }

            Transform parent = _effectRoot != null ? _effectRoot : transform;
            GameObject instance = Instantiate(addScoreEffectPrefab, parent);
            instance.transform.localScale = Vector3.one;
            instance.transform.position = targetAnchor.position;

            Transform? score1Tf = instance.transform.Find("anm/Score_1");
            Transform? score2Tf = instance.transform.Find("anm/Score_2");

            if (score1Tf != null && score2Tf != null)
            {
                score1Tf.gameObject.SetActive(amount > 0);
                score2Tf.gameObject.SetActive(amount < 0);

                TextMeshProUGUI? s1 = score1Tf.GetComponent<TextMeshProUGUI>();
                TextMeshProUGUI? s2 = score2Tf.GetComponent<TextMeshProUGUI>();
                if (s1 != null)
                {
                    s1.text = "+" + amount;
                }

                if (s2 != null)
                {
                    s2.text = amount.ToString();
                }
            }
            else
            {
                TextMeshProUGUI? fallback = instance.GetComponentInChildren<TextMeshProUGUI>();
                if (fallback != null)
                {
                    fallback.text = amount > 0 ? ("+" + amount) : amount.ToString();
                }
            }

            Destroy(instance, 2f);
        }

        private void PlayGreatEffect(int row, int col, int index)
        {
            if (greatEffectPrefab == null)
            {
                return;
            }

            Transform parent = _effectRoot != null ? _effectRoot : transform;
            GameObject instance = Instantiate(greatEffectPrefab, parent);
            instance.transform.localScale = Vector3.one;
            instance.transform.position = GetCellWorldPosition(row, col);

            Transform? itemRoot = instance.transform.Find("anm/item");
            if (itemRoot != null)
            {
                int count = itemRoot.childCount;
                for (int i = 0; i < count; i++)
                {
                    itemRoot.GetChild(i).gameObject.SetActive(i == index);
                }
            }

            _audio?.PlayRatingVoice(index);
            Destroy(instance, 2f);
        }

        private IEnumerator CoRollScore(int fromScore, int toScore, float duration)
        {
            if (scoreText == null)
            {
                _scoreRollCoroutine = null;
                yield break;
            }

            float elapsed = 0f;
            float dur = duration > 0.001f ? duration : 0.001f;
            while (elapsed < dur)
            {
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / dur);
                float inv = 1f - t;
                float eased = 1f - inv * inv * inv;
                int val = (int)Mathf.Lerp(fromScore, toScore, eased);
                scoreText.text = val.ToString();
                yield return null;
            }

            scoreText.text = toScore.ToString();
            _displayedScore = toScore;
            _scoreRollCoroutine = null;
        }

        private static void AddEventTrigger(
            EventTrigger trigger,
            EventTriggerType eventType,
            Action<BaseEventData> callback)
        {
            var entry = new EventTrigger.Entry
            {
                eventID = eventType
            };
            entry.callback.AddListener(data => callback(data));
            trigger.triggers.Add(entry);
        }

        /// <summary>数字颜色表：与原版 1..8 十六进制色值完全一致。</summary>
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
    }

    /// <summary>格子点击语义：翻开 / 插旗 / 和弦。</summary>
    public enum MineSweeperClickKind
    {
        Reveal = 0,
        Flag = 1,
        Chord = 2
    }
}
