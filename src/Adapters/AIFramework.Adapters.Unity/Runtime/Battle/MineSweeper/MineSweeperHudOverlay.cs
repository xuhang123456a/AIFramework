#nullable enable
using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace AIFramework.Adapters.Unity.Battle
{
    /// <summary>
    /// 纯玩法 HUD 叠加层：提供常驻右上角倒计时、左上角重开/静音快捷按钮、
    /// 玩法说明弹窗（由预制体自带 ? 按钮打开）与局终结算明细弹窗（无大厅/商城耦合）。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class MineSweeperHudOverlay : MonoBehaviour
    {
        [SerializeField] private TextMeshProUGUI timerText = null!;
        [SerializeField] private Button restartButton = null!;
        [SerializeField] private Button muteButton = null!;
        [SerializeField] private TextMeshProUGUI muteLabel = null!;

        [SerializeField] private GameObject settlePanel = null!;
        [SerializeField] private TextMeshProUGUI settleTitleText = null!;
        [SerializeField] private TextMeshProUGUI settleTotalScoreText = null!;
        [SerializeField] private TextMeshProUGUI settleBaseScoreText = null!;
        [SerializeField] private TextMeshProUGUI settleCompleteBonusText = null!;
        [SerializeField] private TextMeshProUGUI settleTimeBonusText = null!;
        [SerializeField] private TextMeshProUGUI settleEnergyBonusText = null!;
        [SerializeField] private TextMeshProUGUI settleUnusedBonusText = null!;
        [SerializeField] private TextMeshProUGUI settlePenaltyText = null!;
        [SerializeField] private Button settleRestartButton = null!;

        [SerializeField] private GameObject infoPanel = null!;
        [SerializeField] private Button infoCloseButton = null!;

        private Action? _onRestart;
        private Action? _onToggleMute;
        private bool _bound;

        private static readonly Color NormalTimerColor = Color.white;
        private static readonly Color UrgentTimerColor = new Color32(0xFF, 0xEA, 0x3B, 0xFF);

        /// <summary>绑定重开与静音回调，并复位弹窗为隐藏。</summary>
        public void Bind(Action onRestart, Action onToggleMute)
        {
            _onRestart = onRestart;
            _onToggleMute = onToggleMute;

            if (!_bound)
            {
                _bound = true;
                if (restartButton != null)
                {
                    restartButton.onClick.AddListener(() => _onRestart?.Invoke());
                }

                if (settleRestartButton != null)
                {
                    settleRestartButton.onClick.AddListener(() => _onRestart?.Invoke());
                }

                if (muteButton != null)
                {
                    muteButton.onClick.AddListener(() => _onToggleMute?.Invoke());
                }

                if (infoCloseButton != null)
                {
                    infoCloseButton.onClick.AddListener(HideInfo);
                }
            }

            HideAllPanels();
        }

        /// <summary>刷新右上角常驻倒计时（MM:SS），最后 10 秒变红高亮。</summary>
        public void SetTimer(float remainingSeconds)
        {
            if (timerText == null)
            {
                return;
            }

            int totalSeconds = (int)(remainingSeconds < 0f ? 0f : remainingSeconds);
            int minutes = totalSeconds / 60;
            int seconds = totalSeconds % 60;
            timerText.text = minutes.ToString("00") + ":" + seconds.ToString("00");
            timerText.color = totalSeconds <= 10 ? UrgentTimerColor : NormalTimerColor;
        }

        /// <summary>刷新静音按钮文案。</summary>
        public void SetMuted(bool muted)
        {
            if (muteLabel != null)
            {
                muteLabel.text = muted ? "SFX: OFF" : "SFX: ON";
            }
        }

        /// <summary>打开玩法说明弹窗。</summary>
        public void ShowInfo()
        {
            if (infoPanel != null)
            {
                infoPanel.SetActive(true);
            }
        }

        /// <summary>关闭玩法说明弹窗。</summary>
        public void HideInfo()
        {
            if (infoPanel != null)
            {
                infoPanel.SetActive(false);
            }
        }

        /// <summary>弹出结算明细面板。</summary>
        public void ShowSettle(
            bool isWin,
            int totalScore,
            int baseScore,
            int completeBonus,
            int timeBonus,
            int energyBonus,
            int unusedBonus,
            int penaltyScore)
        {
            if (settleTitleText != null)
            {
                settleTitleText.text = isWin ? "ALL CLEAR!" : "TIME OUT";
            }

            if (settleTotalScoreText != null)
            {
                settleTotalScoreText.text = totalScore.ToString();
            }

            if (settleBaseScoreText != null)
            {
                settleBaseScoreText.text = baseScore.ToString();
            }

            if (settleCompleteBonusText != null)
            {
                settleCompleteBonusText.text = completeBonus.ToString();
            }

            if (settleTimeBonusText != null)
            {
                settleTimeBonusText.text = timeBonus.ToString();
            }

            if (settleEnergyBonusText != null)
            {
                settleEnergyBonusText.text = energyBonus.ToString();
            }

            if (settleUnusedBonusText != null)
            {
                settleUnusedBonusText.text = unusedBonus.ToString();
            }

            if (settlePenaltyText != null)
            {
                settlePenaltyText.text = penaltyScore == 0 ? "0" : ("-" + Mathf.Abs(penaltyScore));
            }

            if (settlePanel != null)
            {
                settlePanel.SetActive(true);
            }
        }

        /// <summary>隐藏全部覆盖弹窗（重开时调用）。</summary>
        public void HideAllPanels()
        {
            if (settlePanel != null)
            {
                settlePanel.SetActive(false);
            }

            if (infoPanel != null)
            {
                infoPanel.SetActive(false);
            }
        }
    }
}
