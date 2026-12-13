#nullable enable
using System;
using AIFramework.Contracts.Gameplay.Turn;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace AIFramework.Adapters.Unity.Battle
{
    /// <summary>
    /// 扫雷单格视图，节点路径与显隐语义严格对齐原版 <c>cell.prefab</c>。
    /// <para>
    /// <b>层级结构</b>：
    /// <code>
    /// cell (Button)
    /// └── anm (Animator)
    ///     ├── Text (TMP)      数字（保持 GameObject 激活，避免打断 Reveal 缩放曲线）
    ///     ├── item
    ///     │   ├── lei         雷标
    ///     │   └── qizi        旗标
    ///     ├── Effect          粒子特效根（Bomm / Open / Blue 由动画控）
    ///     └── cube
    ///         ├── kuai_3      爆炸红底
    ///         ├── kuai_4      探测蓝描边
    ///         ├── kuai_1      已翻开常驻底板（kuai_2.png）
    ///         └── fill        未翻开凸起盖板（kuai.png，翻开时淡出并隐藏）
    /// </code>
    /// </para>
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class MineSweeperCellView : MonoBehaviour
    {
        [SerializeField] private Transform animRoot = null!;
        [SerializeField] private TextMeshProUGUI numberLabel = null!;
        [SerializeField] private Image mineMark = null!;
        [SerializeField] private Image flagMark = null!;
        [SerializeField] private Image basePlate = null!;
        [SerializeField] private Image coverFill = null!;
        [SerializeField] private Image explodeMark = null!;
        [SerializeField] private Image probeMark = null!;
        [SerializeField] private Animator animator = null!;
        [SerializeField] private Button? cellButton;

        private string? _lastAnimState;

        /// <summary>
        /// 从预制体实例里按相对路径抓取并缓存各层控件。
        /// </summary>
        public void AutoBind()
        {
            animRoot = FindDeep(transform, "anm") ?? transform;
            numberLabel = FindDeep(animRoot, "Text (TMP)")?.GetComponent<TextMeshProUGUI>()!;
            mineMark = FindDeep(animRoot, "lei")?.GetComponent<Image>()!;
            flagMark = FindDeep(animRoot, "qizi")?.GetComponent<Image>()!;
            basePlate = FindDeep(animRoot, "kuai_1")?.GetComponent<Image>()!;
            coverFill = FindDeep(animRoot, "fill")?.GetComponent<Image>()!;
            explodeMark = FindDeep(animRoot, "kuai_3")?.GetComponent<Image>()!;
            probeMark = FindDeep(animRoot, "kuai_4")?.GetComponent<Image>()!;
            animator = animRoot.GetComponent<Animator>()!;
            cellButton = GetComponent<Button>();
            _lastAnimState = null;
        }

        /// <summary>
        /// 按内核状态刷新本格显隐、数字、交互性与动画状态。
        /// </summary>
        public void Render(MineSweeperCellState state, int neighborMines, bool probed, Color numberColor)
        {
            bool isRevealed = state == MineSweeperCellState.Revealed;
            bool isFlagged = state == MineSweeperCellState.Flagged;
            bool isExploded = state == MineSweeperCellState.Exploded;

            // kuai_1 是已翻开凹陷底板，始终激活；fill 是未翻开凸起盖板，未翻开且未爆时激活。
            SetActive(basePlate, true);
            SetActive(coverFill, !isRevealed && !isExploded);

            SetActive(flagMark, isFlagged);
            SetActive(mineMark, isExploded);
            SetActive(explodeMark, isExploded);
            SetActive(probeMark, isFlagged && probed);

            if (numberLabel != null)
            {
                if (!numberLabel.gameObject.activeSelf)
                {
                    numberLabel.gameObject.SetActive(true);
                }

                bool showNumber = isRevealed && neighborMines > 0;
                numberLabel.text = showNumber ? neighborMines.ToString() : string.Empty;
                if (showNumber)
                {
                    numberLabel.color = numberColor;
                }
            }

            if (cellButton != null)
            {
                cellButton.interactable = state == MineSweeperCellState.Hidden;
            }

            PlayStateAnimation(state, probed);
        }

        /// <summary>播放按下反馈动画（未翻开格按下或和弦高亮周围未翻开邻居时调用）。</summary>
        public void PlayPress()
        {
            PlayAnim("MineSweeper_cell_Press", forceRestart: false);
        }

        /// <summary>恢复待机动画（拖拽或指针移开取消按下预览时调用）。</summary>
        public void RestoreStandby()
        {
            PlayAnim("MineSweeper_cell_Standby", forceRestart: false);
        }

        /// <summary>重开时复位状态缓存。</summary>
        public void ResetVisualState()
        {
            _lastAnimState = null;
        }

        private void PlayStateAnimation(MineSweeperCellState state, bool probed)
        {
            string target;
            switch (state)
            {
                case MineSweeperCellState.Exploded:
                    target = "MineSweeper_cell_Explode";
                    break;
                case MineSweeperCellState.Revealed:
                    target = "MineSweeper_cell_Reveal";
                    break;
                case MineSweeperCellState.Flagged:
                    target = probed ? "MineSweeper_cell_Detect" : "MineSweeper_cell_Plant";
                    break;
                default:
                    target = "MineSweeper_cell_Standby";
                    break;
            }

            PlayAnim(target, forceRestart: false);
        }

        private void PlayAnim(string target, bool forceRestart)
        {
            if (animator == null)
            {
                return;
            }

            if (!forceRestart && (string.Equals(target, _lastAnimState, StringComparison.Ordinal)
                || animator.GetCurrentAnimatorStateInfo(0).IsName(target)))
            {
                _lastAnimState = target;
                return;
            }

            _lastAnimState = target;
            animator.Play(target, 0, 0f);
            animator.Update(0f);
        }

        private static void SetActive(Image? image, bool active)
        {
            if (image != null && image.gameObject.activeSelf != active)
            {
                image.gameObject.SetActive(active);
            }
        }

        private static Transform? FindDeep(Transform root, string name)
        {
            for (int i = 0; i < root.childCount; i++)
            {
                Transform child = root.GetChild(i);
                if (child.name == name)
                {
                    return child;
                }

                Transform? nested = FindDeep(child, name);
                if (nested != null)
                {
                    return nested;
                }
            }

            return null;
        }
    }
}
