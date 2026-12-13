#nullable enable
using System;
using System.Collections;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Gameplay.Turn;
using UnityEngine;

namespace AIFramework.Adapters.Unity.Battle
{
    /// <summary>
    /// 扫雷玩法入口：字段与原版 <c>MineSweeperBootstrap</c> 一一同名，以便直接复用
    /// 原版 <c>MineSweeperGame.prefab</c> 里的序列化绑定。
    /// <para>
    /// <b>与原版的差别只有一处：逻辑来源</b>。原版自己持有 <c>MineSweeperPresenter</c>（含规则），
    /// 本类改为建 <see cref="IGameplaySession"/>（内核 <c>MineSweeperWorld</c>）并只做两件事——
    /// 把输入翻成端口调用、把只读视图推给 <see cref="GameUIManager"/>。
    /// </para>
    /// <para>
    /// <b>为什么默认是 15×15 / 10 雷</b>：这是原版预制体里序列化的真实值
    /// （<c>rows=15, cols=15, targetMines=10, safeZoneSize=6</c>），
    /// 照抄才不会出现"配置对了但盘面不一样"的错觉。
    /// </para>
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class MineSweeperBootstrap : MonoBehaviour
    {
        /// <summary>界面管理器。</summary>
        [SerializeField] private GameUIManager gameUIManager = null!;

        /// <summary>棋盘行数（原版预制体值 15）。</summary>
        [SerializeField] private int rows = 15;

        /// <summary>棋盘列数（原版预制体值 15）。</summary>
        [SerializeField] private int cols = 15;

        /// <summary>雷数（原版预制体值 10）。</summary>
        [SerializeField] private int targetMines = 10;

        /// <summary>起手安全区大小（原版预制体值 6）。</summary>
        [SerializeField] private int safeZoneSize = 6;

        /// <summary>随机种子；0 表示不固定。</summary>
        [SerializeField] private int seed = 0;

        /// <summary>能量阈值。</summary>
        [SerializeField] private int energyThreshold = 20;

        /// <summary>全清特效容器。</summary>
        [SerializeField] private GameObject AllClear = null!;

        /// <summary>超时特效容器。</summary>
        [SerializeField] private GameObject TimeOut = null!;

        /// <summary>踩雷特效容器。</summary>
        [SerializeField] private GameObject MineHit = null!;

        /// <summary>时间加分特效。</summary>
        [SerializeField] private GameObject TimeScoreEffect = null!;

        /// <summary>能量加分特效。</summary>
        [SerializeField] private GameObject EnergyScoreEffect = null!;

        /// <summary>全清得分特效。</summary>
        [SerializeField] private GameObject ClearScoreEffect = null!;

        /// <summary>道具得分特效。</summary>
        [SerializeField] private GameObject PropScoreEffect = null!;

        /// <summary>引导类型（0 = 无，1 = 首次引导）。</summary>
        [SerializeField] private int guideType = 0;

        /// <summary>是否暂停。</summary>
        [SerializeField] private bool pasue = false;

        /// <summary>测试模式：只起界面不建会话。</summary>
        [SerializeField] private bool test = false;

        /// <summary>是否回放（回放时禁用输入）。</summary>
        [SerializeField] private bool isReplay = false;

        /// <summary>玩法状态码（诊断用）。</summary>
        [SerializeField] private int gamestatus;

        /// <summary>当前会话。</summary>
        private IGameplaySession? _session;

        /// <summary>只读视图。</summary>
        private IMineSweeperReadView? _view;

        /// <summary>输入端口。</summary>
        private IMineSweeperInput? _input;

        /// <summary>道具 A 的待选目标状态。</summary>
        private bool _selectingScanTarget;

        /// <summary>上一次刷新时的道具数与分数（掉落检测）。</summary>
        private int _lastItemA;

        private int _lastItemB;

        private int _lastScore;

        /// <summary>本局已用时间（秒），用于 180 秒时限。</summary>
        private float _elapsedSeconds;

        /// <summary>是否已超时。</summary>
        private bool _timedOut;

        /// <summary>时限（秒），与原版 <c>GameConstants.TIME_LIMIT</c> 一致。</summary>
        private const float TimeLimitSeconds = 180f;

        /// <summary>对外的会话引用（测试/诊断）。</summary>
        public IGameplaySession? Session
        {
            get { return _session; }
        }

        /// <summary>
        /// 玩法状态码：0 = 进行中，1 = 通关，2 = 超时。
        /// 与预制体里序列化的 <c>gamestatus</c> 字段同值域，外部（引导/埋点）用它判断处于哪个阶段。
        /// </summary>
        public int GameStatus
        {
            get { return gamestatus; }
        }

        private void Awake()
        {
            // 先取局部引用：可空分析器不会跨语句记住"开头判过空"，用局部变量才能一路非空。
            GameUIManager? ui = gameUIManager;
            if (ui == null)
            {
                Debug.LogError("[MineSweeperBootstrap] gameUIManager 未注入，界面无法初始化。");
                return;
            }

            // test 模式：不建真实会话，只保证界面能起来（美术/布局联调用）。
            if (test)
            {
                Debug.Log("[MineSweeperBootstrap] test 模式：跳过内核会话，仅显示界面。");
                return;
            }

            if (!StartMineSweeper())
            {
                return;
            }

            // isReplay 时禁用输入（见 OnCellClicked）：回放只播不玩。
            ui.Bind(
                _view!,
                _input!,
                OnCellClicked,
                OnItemAClicked,
                OnItemBClicked,
                OnToggleMode);

            // guideType 为 1 表示首次引导：原版用更大的初始缩放让玩家看清格子。
            if (guideType == 1)
            {
                ui.SetZoom(10f / cols);
            }

            ui.InitializeBoard();
            RefreshUI();
        }

        /// <summary>
        /// 建宿主与会话。失败时打错误日志并返回 <c>false</c>。
        /// </summary>
        private bool StartMineSweeper()
        {
            AIFrameworkUnityHost host;
            try
            {
                host = new AIFrameworkUnityHost();
                host.Initialize();
            }
            catch (Exception exception)
            {
                Debug.LogError("[MineSweeperBootstrap] 宿主装配失败：" + exception);
                return false;
            }

            if (host.Sessions.HasActiveSession)
            {
                host.Sessions.Release();
            }

            int actualSeed = seed != 0 ? seed : Environment.TickCount;

            // 能量阈值透传给内核：原版这个值在 Bootstrap 上可调（默认 20），
            // 内核侧同名常量是默认值，这里若被预制体改成别的数，必须让内核一致。
            var setup = new MineSweeperSetupPayload(
                rows, cols, targetMines, safeZoneSize, actualSeed, energyThreshold);
            var request = new GameplaySessionRequest(
                new GameplayCartridgeId("MineSweeper"),
                new GameplayInitData(1, actualSeed, 1),
                setup);

            try
            {
                _session = host.Sessions.Begin(in request);
            }
            catch (Exception exception)
            {
                Debug.LogError("[MineSweeperBootstrap] 开局失败（内核工厂未注册 MineSweeper？）：" + exception);
                return false;
            }

            if (_session == null)
            {
                Debug.LogError("[MineSweeperBootstrap] 内核未注册 MineSweeper 卡带。");
                return false;
            }

            _view = _session as IMineSweeperReadView;
            _input = _session as IMineSweeperInput;
            if (_view == null || _input == null)
            {
                Debug.LogError("[MineSweeperBootstrap] 会话未实现 IMineSweeperReadView/IMineSweeperInput。");
                return false;
            }

            return true;
        }

        /// <summary>
        /// 计时与超时判定。
        /// <para>
        /// <b>为什么时限放在适配层而不是内核</b>：时限是"关卡节奏"而非"盘面规则"——
        /// 同样的盘面在不同关卡可以有不同时限，把它写死进内核会让内核无法被别的关卡复用。
        /// 内核只负责盘面与得分，时间属于表现层编排。
        /// </para>
        /// </summary>
        private void Update()
        {
            if (_view == null || _view.IsCleared || _timedOut || pasue)
            {
                return;
            }

            _elapsedSeconds += Time.deltaTime;
            float remaining = Mathf.Max(0f, TimeLimitSeconds - _elapsedSeconds);

            if (gameUIManager != null)
            {
                int minutes = (int)(remaining / 60f);
                int seconds = (int)(remaining % 60f);
                gameUIManager.SetTimeText(minutes.ToString("00") + ":" + seconds.ToString("00"));
            }

            if (remaining <= 0f)
            {
                _timedOut = true;
                gamestatus = 2;
                PlayEffect(TimeOut);
                PlayEffect(TimeScoreEffect);
            }
        }

        /// <summary>格子点击。</summary>
        private void OnCellClicked(int row, int col, MineSweeperClickKind kind)
        {
            if (_input == null || _view == null)
            {
                return;
            }

            // 超时或回放中：所有操作冻结。回放只播不玩，超时后结算特效期间也不该继续改分。
            if (_timedOut || isReplay)
            {
                return;
            }

            // 正在选扫描目标：这一次点击改为使用道具 A。
            if (_selectingScanTarget)
            {
                _selectingScanTarget = false;
                if (_input.TryUseScanItem(row, col))
                {
                    PlayScanEffect(row, col);
                    RefreshUI();
                    CheckFinished();
                }

                return;
            }

            int explodedBefore = _view.IsExploded ? 1 : 0;

            if (kind == MineSweeperClickKind.Flag)
            {
                if (_input.TryToggleFlag(row, col))
                {
                    RefreshUI();
                }

                return;
            }

            if (!_input.TryReveal(row, col))
            {
                return;
            }

            // 踩雷特效：用 IsExploded 从 false 变 true 判定"这一下真的踩到了"，
            // 否则已经踩过一次的盘面每次点击都会重播爆炸。
            if (explodedBefore == 0 && _view.IsExploded)
            {
                PlayMineHitEffect(row, col);
            }

            RefreshUI();
            CheckFinished();
        }

        /// <summary>道具 A：进入选格状态。</summary>
        private void OnItemAClicked()
        {
            if (_view == null || _view.ItemACount <= 0)
            {
                return;
            }

            _selectingScanTarget = true;
        }

        /// <summary>道具 B：直接使用。</summary>
        private void OnItemBClicked()
        {
            if (_input == null)
            {
                return;
            }

            if (_input.TryUseProbeItem())
            {
                RefreshUI();
                CheckFinished();
            }
        }

        /// <summary>模式切换。</summary>
        private void OnToggleMode()
        {
            if (gameUIManager == null)
            {
                return;
            }

            gameUIManager.SetFlagMode(!gameUIManager.IsFlagMode);
        }

        /// <summary>把内核状态推到界面，并处理掉落提示。</summary>
        private void RefreshUI()
        {
            if (_view == null || gameUIManager == null)
            {
                return;
            }

            int itemA = _view.ItemACount;
            int itemB = _view.ItemBCount;

            gameUIManager.UpdateUI();

            if (itemA > _lastItemA)
            {
                PlayEffect(PropScoreEffect);
            }
            else if (itemB > _lastItemB)
            {
                PlayEffect(PropScoreEffect);
            }
            else if (_view.Score - _lastScore >= 500)
            {
                PlayEffect(EnergyScoreEffect);
            }

            _lastItemA = itemA;
            _lastItemB = itemB;
            _lastScore = _view.Score;
        }

        /// <summary>通关判定与全清特效。</summary>
        private void CheckFinished()
        {
            if (_view == null || !_view.IsCleared)
            {
                return;
            }

            gamestatus = 1;
            PlayEffect(ClearScoreEffect);
            PlayEffect(AllClear);
        }

        /// <summary>在指定格子播扫描光效。</summary>
        private void PlayScanEffect(int row, int col)
        {
            if (gameUIManager == null)
            {
                return;
            }

            GameObject? prefab = gameUIManager.ScanEffectPrefab;
            if (prefab == null)
            {
                return;
            }

            Vector3 position = gameUIManager.GetCellWorldPosition(row, col);
            GameObject instance = Instantiate(prefab, transform);
            instance.transform.position = position;
            Destroy(instance, 1.6f);
        }

        /// <summary>在指定格子播踩雷特效。</summary>
        private void PlayMineHitEffect(int row, int col)
        {
            if (gameUIManager == null)
            {
                return;
            }

            Vector3 position = gameUIManager.GetCellWorldPosition(row, col);

            // 优先用界面里的 MineHit 容器（原版预制体自带），没有就退化成通用特效。
            if (MineHit != null)
            {
                MineHit.SetActive(true);
                var animator = MineHit.GetComponentInChildren<Animator>();
                if (animator != null)
                {
                    animator.Play("MineHit", 0, 0f);
                }

                StartCoroutine(HideAfter(MineHit, 1.2f));
                return;
            }

            GameObject? prefab = gameUIManager.GreatEffectPrefab;
            if (prefab != null)
            {
                GameObject instance = Instantiate(prefab, transform);
                instance.transform.position = position;
                Destroy(instance, 1.6f);
            }
        }

        /// <summary>播一个一次性特效容器（激活 → 播动画 → 延时隐藏）。</summary>
        private void PlayEffect(GameObject? target)
        {
            if (target == null)
            {
                return;
            }

            target.SetActive(true);
            var animator = target.GetComponentInChildren<Animator>();
            if (animator != null)
            {
                animator.Play("", 0, 0f);
            }

            StartCoroutine(HideAfter(target, 1.5f));
        }

        /// <summary>延时把对象隐藏（不是销毁：它们属于预制体自带节点，原作靠显隐复用）。</summary>
        private IEnumerator HideAfter(GameObject target, float seconds)
        {
            yield return new WaitForSeconds(seconds);
            if (target != null)
            {
                target.SetActive(false);
            }
        }
    }
}
