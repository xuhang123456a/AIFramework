#nullable enable
using System;
using System.Collections;
using System.Text;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Gameplay.Turn;
using AIFramework.Core.Gameplay;
using AIFramework.Kernel.Turn.MineSweeper;
using TMPro;
using UnityEngine;

namespace AIFramework.Adapters.Unity.Battle
{
    /// <summary>
    /// 扫雷玩法入口：保留原版 <c>MineSweeperGame.prefab</c> 全部序列化字段名与顺序，
    /// 负责装配纯 C# <see cref="IGameplaySession"/>、开局安全区展盘、180s 计时与警告、
    /// 动作反馈编排（音效/特效/能量掉落）以及通关/超时结算与重开闭环。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class MineSweeperBootstrap : MonoBehaviour
    {
        [SerializeField] private GameUIManager gameUIManager = null!;
        [SerializeField] private int rows = 14;
        [SerializeField] private int cols = 14;
        [SerializeField] private int targetMines = 45;
        [SerializeField] private int safeZoneSize = 6;
        [SerializeField] private int seed = 0;
        [SerializeField] private int energyThreshold = 20;

        [SerializeField] private GameObject AllClear = null!;
        [SerializeField] private GameObject TimeOut = null!;
        [SerializeField] private GameObject MineHit = null!;
        [SerializeField] private GameObject TimeScoreEffect = null!;
        [SerializeField] private GameObject EnergyScoreEffect = null!;
        [SerializeField] private GameObject ClearScoreEffect = null!;
        [SerializeField] private GameObject PropScoreEffect = null!;

        [SerializeField] private int guideType = 0;
        [SerializeField] private bool pasue = false;
        [SerializeField] private bool test = false;
        [SerializeField] private bool isReplay = false;
        [SerializeField] private int gamestatus;

        private const float TimeLimitSeconds = 180f;

        private AIFrameworkUnityHost? _host;
        private IGameplaySession? _session;
        private GameplaySessionHost.Lease? _lease;
        private ITimedGameplaySession? _timedSession;
        private IMineSweeperReadView? _view;
        private IMineSweeperInput? _input;

        private MineSweeperAudioPlayer? _audioPlayer;
        private MineSweeperHudOverlay? _hudOverlay;

        private bool _selectingScanTarget;
        private bool _isActionBusy;
        private bool _ended;
        private int _lastWarnTipStage;
        private int _lastSecondShown = -1;
        private int _nextCountdownSecond = 10;

        public IGameplaySession? Session { get { return _session; } }
        public int GameStatus { get { return gamestatus; } }
        public bool TestMode { get { return test; } }

        private void Start()
        {
            GameUIManager? ui = gameUIManager;
            if (ui == null)
            {
                Debug.LogError("[MineSweeperBootstrap] gameUIManager 未注入，界面无法初始化。");
                return;
            }

            _audioPlayer = FindFirstObjectByType<MineSweeperAudioPlayer>();
            _hudOverlay = FindFirstObjectByType<MineSweeperHudOverlay>();

            HideAllBannerAndBonusEffects();
            ui.HideTimeWarning();

            if (test)
            {
                Debug.Log("[MineSweeperBootstrap] test 模式：跳过内核会话，仅显示界面。");
                return;
            }

            if (!StartMineSweeperSession())
            {
                return;
            }

            ui.Bind(
                _view!,
                _audioPlayer,
                _hudOverlay,
                OnCellClicked,
                OnItemAClicked,
                OnItemBClicked,
                OnToggleMode);

            if (_hudOverlay != null)
            {
                _hudOverlay.Bind(RestartGame, OnToggleMute);
                _hudOverlay.SetMuted(_audioPlayer != null && _audioPlayer.IsMuted);
                _hudOverlay.SetTimer(TimeLimitSeconds);
            }

            ui.InitializeBoard();
            ui.SetFlagMode(false, playTransition: false);
            ui.UpdateUI(syncAnimatedBars: true);

            if (guideType == 1)
            {
                ui.SetZoom(10f / cols);
            }
            else if (!isReplay)
            {
                ui.StartZoomAnim();
            }

            gamestatus = 1;
            _audioPlayer?.PlayBgm();
        }

        private void Update()
        {
            if (_view == null || _session == null || _timedSession == null || _ended || gamestatus != 1)
            {
                return;
            }

            _timedSession.IsPaused = pasue;
            if (pasue)
            {
                return;
            }

            _session.Step(Time.deltaTime);
            float remaining = _timedSession.RemainingSeconds;
            _hudOverlay?.SetTimer(remaining);

            if (!isReplay && !test)
            {
                UpdateCountdownWarnings(remaining);
            }

            if (_session.IsFinished)
            {
                FinishRound();
            }
        }

        private void OnDestroy()
        {
            _audioPlayer?.UnbindAudioService();
            ReleaseSession();
        }

        private void ReleaseSession()
        {
            _lease?.Dispose();
            _lease = null;
            _session = null;
            _timedSession = null;
            _view = null;
            _input = null;
        }

        /// <summary>重开一局：停止进行中的演出、重建会话并重置界面。</summary>
        public void RestartGame()
        {
            StopAllCoroutines();
            _isActionBusy = false;
            _selectingScanTarget = false;
            _ended = false;
            _lastWarnTipStage = 0;
            _lastSecondShown = -1;
            _nextCountdownSecond = 10;

            HideAllBannerAndBonusEffects();
            gameUIManager?.HideTimeWarning();
            _hudOverlay?.HideAllPanels();
            _hudOverlay?.SetTimer(TimeLimitSeconds);

            if (!StartMineSweeperSession())
            {
                return;
            }

            if (gameUIManager != null)
            {
                gameUIManager.Bind(
                    _view!,
                    _audioPlayer,
                    _hudOverlay,
                    OnCellClicked,
                    OnItemAClicked,
                    OnItemBClicked,
                    OnToggleMode);
                gameUIManager.InitializeBoard();
                gameUIManager.SetFlagMode(false, playTransition: false);
                gameUIManager.UpdateUI(syncAnimatedBars: true);

                if (guideType == 1)
                {
                    gameUIManager.SetZoom(10f / cols);
                }
                else if (!isReplay)
                {
                    gameUIManager.StartZoomAnim();
                }
            }

            gamestatus = 1;
            _audioPlayer?.PlayBgm();
        }

        private bool StartMineSweeperSession()
        {
            try
            {
                if (_host == null)
                {
                    _host = AIFrameworkApp.EnsureHost();
                }

                _audioPlayer?.BindAudioService(_host.Audio);

                ReleaseSession();
            }
            catch (Exception exception)
            {
                Debug.LogError("[MineSweeperBootstrap] 宿主装配失败：" + exception);
                return false;
            }

            int actualSeed = seed != 0 ? seed : Environment.TickCount;
            if (actualSeed == 0)
            {
                actualSeed = 1;
            }

            var setup = new MineSweeperSetupPayload(
                rows, cols, targetMines, safeZoneSize, actualSeed, energyThreshold, TimeLimitSeconds);
            var request = new GameplaySessionRequest(
                GameplayCartridgeId.MineSweeper,
                new GameplayInitData(1, actualSeed, 1),
                setup);

            try
            {
                _lease = _host.Sessions.BeginOwned(in request);
                _session = _lease.Session;
            }
            catch (Exception exception)
            {
                Debug.LogError("[MineSweeperBootstrap] 开局失败：" + exception);
                return false;
            }

            _timedSession = _session as ITimedGameplaySession;
            _view = _session as IMineSweeperReadView;
            _input = _session as IMineSweeperInput;
            if (_view == null || _input == null || _timedSession == null)
            {
                Debug.LogError("[MineSweeperBootstrap] 会话未实现 IMineSweeperReadView/IMineSweeperInput/ITimedGameplaySession。");
                ReleaseSession();
                return false;
            }

            // 开局立即按当前种子生成盘面并展开起手安全区（对齐原版：进局即可看到安全区）。
            if (!_input.TryInitializeBoard())
            {
                Debug.LogError("[MineSweeperBootstrap] 初始化盘面失败，请检查行列与雷数配置。");
                ReleaseSession();
                return false;
            }

            return true;
        }

        private void OnCellClicked(int row, int col, MineSweeperClickKind kind)
        {
            if (_input == null || _view == null || _ended || isReplay || _isActionBusy || gamestatus != 1)
            {
                return;
            }

            if (_selectingScanTarget)
            {
                StartCoroutine(CoExecuteScanItem(row, col));
                return;
            }

            bool ok;
            if (kind == MineSweeperClickKind.Chord)
            {
                ok = _input.TryChord(row, col);
            }
            else if (kind == MineSweeperClickKind.Flag)
            {
                ok = _input.TryToggleFlag(row, col);
            }
            else
            {
                ok = _input.TryReveal(row, col);
            }

            if (!ok)
            {
                _audioPlayer?.PlayClickCheck();
                return;
            }

            MineSweeperActionFeedback fb = _view.LastFeedback;
            ApplyActionFeedback(in fb, kind);
        }

        private void OnItemAClicked()
        {
            if (_view == null || _ended || isReplay || _isActionBusy || gamestatus != 1)
            {
                return;
            }

            if (!_selectingScanTarget && _view.ItemACount <= 0)
            {
                return;
            }

            _selectingScanTarget = !_selectingScanTarget;
            gameUIManager?.SetScanSelectionVisual(_selectingScanTarget);
            _audioPlayer?.PlayPropClick();
        }

        private void OnItemBClicked()
        {
            if (_input == null || _view == null || _ended || isReplay || _isActionBusy || gamestatus != 1)
            {
                return;
            }

            if (_selectingScanTarget)
            {
                _selectingScanTarget = false;
                gameUIManager?.SetScanSelectionVisual(false);
            }

            if (!_input.TryUseProbeItem())
            {
                _audioPlayer?.PlayClickCheck();
                return;
            }

            _audioPlayer?.PlayPropDetect();
            gameUIManager?.UpdateUI(syncAnimatedBars: false);
            CheckClearedAndTriggerEnd();
        }

        private void OnToggleMode()
        {
            if (gameUIManager == null || _ended || gamestatus != 1)
            {
                return;
            }

            bool nextMode = !gameUIManager.IsFlagMode;
            gameUIManager.SetFlagMode(nextMode, playTransition: true);
            _audioPlayer?.PlayModeChange();
        }

        private void OnToggleMute()
        {
            if (_audioPlayer == null)
            {
                return;
            }

            bool muted = _audioPlayer.ToggleMute();
            _hudOverlay?.SetMuted(muted);
        }

        private IEnumerator CoExecuteScanItem(int row, int col)
        {
            if (_input == null || _view == null || gameUIManager == null)
            {
                yield break;
            }

            // 扫描仪不能用在已翻开格（支持点未翻开/已插旗格；若无效则保留或取消选中）。
            MineSweeperCellState state = _view.GetCellState(row, col);
            if (state == MineSweeperCellState.Revealed || state == MineSweeperCellState.Exploded)
            {
                _audioPlayer?.PlayClickCheck();
                yield break;
            }

            _isActionBusy = true;
            _selectingScanTarget = false;
            gameUIManager.SetScanSelectionVisual(false);

            if (!_input.TryUseScanItem(row, col))
            {
                _isActionBusy = false;
                _audioPlayer?.PlayClickCheck();
                yield break;
            }

            _audioPlayer?.PlayPropScan();
            gameUIManager.PlayScanEffect(row, col);

            yield return new WaitForSeconds(0.2f);

            MineSweeperActionFeedback fb = _view.LastFeedback;
            gameUIManager.UpdateUI(syncAnimatedBars: false);

            if (fb.ScoreDelta != 0)
            {
                gameUIManager.PlayAddScoreFeedback(fb.ScoreDelta, fb.TargetRow, fb.TargetCol);
            }

            if (fb.EnergyDelta > 0 || _view.LastDropCount > 0)
            {
                gameUIManager.EnqueueEnergyGain(fb.EnergyDelta, _view);
            }

            _isActionBusy = false;
            CheckClearedAndTriggerEnd();
        }

        private void ApplyActionFeedback(in MineSweeperActionFeedback fb, MineSweeperClickKind kind)
        {
            if (_view == null || gameUIManager == null)
            {
                return;
            }

            gameUIManager.UpdateUI(syncAnimatedBars: false);

            if (kind == MineSweeperClickKind.Flag)
            {
                if (fb.FlaggedNow)
                {
                    _audioPlayer?.PlayFlag();
                }
                else
                {
                    _audioPlayer?.PlayClickCheck();
                }

                return;
            }

            if (fb.NewlyExplodedCount > 0)
            {
                _audioPlayer?.PlayMineHit();
                if (fb.EnergyCleared || _view.Energy == 0)
                {
                    gameUIManager.ClearEnergyVisualImmediate();
                }
            }
            else if (kind == MineSweeperClickKind.Chord)
            {
                if (fb.NewlyRevealedCount > 0)
                {
                    _audioPlayer?.PlayOpenScore(fb.NewlyRevealedCount);
                }
            }
            else
            {
                _audioPlayer?.PlayOpenScore(fb.NewlyRevealedCount);
            }

            if (fb.ScoreDelta != 0)
            {
                gameUIManager.PlayAddScoreFeedback(fb.ScoreDelta, fb.TargetRow, fb.TargetCol);
            }

            if (fb.NewlyExplodedCount == 0 && (fb.EnergyDelta > 0 || _view.LastDropCount > 0))
            {
                gameUIManager.EnqueueEnergyGain(fb.EnergyDelta, _view);
            }

            CheckClearedAndTriggerEnd();
        }

        private void CheckClearedAndTriggerEnd()
        {
            if (_view == null || !_view.IsCleared || _ended)
            {
                return;
            }

            FinishRound();
        }

        private void FinishRound()
        {
            if (_ended || _view == null || _timedSession == null || _lease?.IsCurrent != true || !_timedSession.IsFinished) return;
            _ended = true;
            gamestatus = 2;
            var settlement = new MineSweeperSettlement(_view.IsCleared, _view.ExplodedCount, _view.Score,
                _timedSession.RemainingSeconds, _view.Energy, _view.EnergyThreshold, _view.ItemACount, _view.ItemBCount);
            GameSessionId sessionId = _lease?.SessionId ?? GameSessionId.None;
            if (!isReplay)
                settlement.NotifyOnce(win =>
                    _host!.PublishGameFinished(sessionId, GameplayCartridgeId.MineSweeper, 1, win));
            StartCoroutine(settlement.Victory ? CoWinSequence(settlement) : CoTimeoutSequence(settlement));
        }

        private void UpdateCountdownWarnings(float remaining)
        {
            if (gameUIManager == null)
            {
                return;
            }

            if (remaining <= 31f && _lastWarnTipStage == 0)
            {
                _lastWarnTipStage = 1;
                gameUIManager.ShowTimeWarning("30 seconds left", replayIdle: false);
                _audioPlayer?.PlayTimeHint();
            }

            if (remaining <= 11f)
            {
                int sec = (int)remaining;
                if (sec != _lastSecondShown)
                {
                    _lastSecondShown = sec;
                    string label = sec <= 1 ? (sec + " second left") : (sec + " seconds left");
                    gameUIManager.ShowTimeWarning(label, replayIdle: true);
                    _audioPlayer?.PlayTimeHint();
                }
            }

            if (remaining < _nextCountdownSecond && _nextCountdownSecond > 0)
            {
                _audioPlayer?.PlayCountdownTick();
                _nextCountdownSecond--;
            }
        }

        private IEnumerator CoWinSequence(MineSweeperSettlement settlement)
        {
            _audioPlayer?.StopBgm();
            _audioPlayer?.PlayAllClear();
            gameUIManager?.HideTimeWarning();

            if (AllClear != null)
            {
                AllClear.SetActive(false);
                AllClear.SetActive(true);
            }

            yield return CoFinishSettle(settlement, 1.5f);
        }

        private IEnumerator CoTimeoutSequence(MineSweeperSettlement settlement)
        {
            _audioPlayer?.StopBgm();
            _audioPlayer?.PlayTimeOut();
            gameUIManager?.HideTimeWarning();

            if (TimeOut != null)
            {
                TimeOut.SetActive(false);
                TimeOut.SetActive(true);
            }

            yield return CoFinishSettle(settlement, 2.0f);
        }

        private IEnumerator CoFinishSettle(MineSweeperSettlement settlement, float initialDelay)
        {
            if (_view == null)
            {
                yield break;
            }

            int unusedBonus = settlement.UnusedBonus;
            int energyBonus = settlement.EnergyBonus;
            int completeScore = settlement.ClearBonus;
            int timeScore = settlement.TimeBonus;
            int rollingScore = settlement.BaseScore;

            yield return new WaitForSeconds(initialDelay);

            int soundIndex = 1;
            if (completeScore > 0)
            {
                yield return CoPlayBonusItem(ClearScoreEffect, completeScore, soundIndex++, rollingScore);
                rollingScore += completeScore;
            }

            if (timeScore > 0)
            {
                yield return CoPlayBonusItem(TimeScoreEffect, timeScore, soundIndex++, rollingScore);
                rollingScore += timeScore;
            }

            if (energyBonus > 0)
            {
                yield return CoPlayBonusItem(EnergyScoreEffect, energyBonus, soundIndex++, rollingScore);
                rollingScore += energyBonus;
            }

            if (unusedBonus > 0)
            {
                yield return CoPlayBonusItem(PropScoreEffect, unusedBonus, soundIndex++, rollingScore);
                rollingScore += unusedBonus;
            }

            if (completeScore > 0 || timeScore > 0 || energyBonus > 0 || unusedBonus > 0)
            {
                _audioPlayer?.PlayWinScrollEnd();
                yield return new WaitForSeconds(0.4f);
            }

            _hudOverlay?.ShowSettle(
                settlement.Victory,
                settlement.Total,
                _view.RevealScore,
                completeScore,
                timeScore,
                energyBonus,
                unusedBonus,
                _view.PenaltyScore);
        }

        private IEnumerator CoPlayBonusItem(GameObject? target, int bonus, int soundIndex, int currentScore)
        {
            if (target != null)
            {
                target.SetActive(false);
                target.SetActive(true);
                TextMeshProUGUI? tmp = target.GetComponentInChildren<TextMeshProUGUI>(true);
                if (tmp != null)
                {
                    tmp.text = FormatSpriteBonus(bonus);
                }
            }

            _audioPlayer?.PlayWinScore(soundIndex);
            yield return new WaitForSeconds(0.5f);

            _audioPlayer?.PlayWinScroll();
            gameUIManager?.PlayScoreRollAnim(currentScore, currentScore + bonus, 0.5f);
            yield return new WaitForSeconds(0.5f);
        }

        private static string FormatSpriteBonus(int amount)
        {
            string digits = amount.ToString();
            var sb = new StringBuilder(16 + digits.Length * 11);
            sb.Append("<sprite=10>");
            for (int i = 0; i < digits.Length; i++)
            {
                sb.Append("<sprite=").Append(digits[i]).Append('>');
            }

            return sb.ToString();
        }

        private void HideAllBannerAndBonusEffects()
        {
            SetInactive(AllClear);
            SetInactive(TimeOut);
            SetInactive(MineHit);
            SetInactive(TimeScoreEffect);
            SetInactive(EnergyScoreEffect);
            SetInactive(ClearScoreEffect);
            SetInactive(PropScoreEffect);
        }

        private static void SetInactive(GameObject? target)
        {
            if (target != null && target.activeSelf)
            {
                target.SetActive(false);
            }
        }
    }
}
