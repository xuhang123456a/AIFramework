#nullable enable
using System;
using AIFramework.Contracts.Gameplay.Turn;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

namespace AIFramework.Adapters.Unity.Battle
{
    /// <summary>
    /// 扫雷单格视图，节点路径严格对齐原版 <c>cell.prefab</c>。
    /// <para>
    /// <b>实际层级（已从预制体读出）</b>：
    /// <code>
    /// cell
    /// └── anm
    ///     ├── Text (TMP)      数字
    ///     ├── item
    ///     │   ├── lei         雷
    ///     │   └── qizi        旗
    ///     ├── Effect          粒子特效根（Bomm / Open / Blue 由动画控）
    ///     └── cube
    ///         ├── kuai_3      爆炸底图
    ///         ├── kuai_4      探测描边
    ///         ├── kuai_1      未翻开底图
    ///         └── fill        已翻开填充层
    /// </code>
    /// </para>
    /// <para>
    /// <b>为什么必须按这套名字查找</b>：六个格子动画（Standby/Reveal/Plant/Detect/Explode/Press）
    /// 在 <c>.anim</c> 里用 <c>path: cube/fill</c> 这类字符串路径绑定目标；
    /// 名字或层级变了，动画就静默失效且不报错。本类只负责"按状态切显隐"，动画由 Animator 播。
    /// </para>
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class MineSweeperCellView : MonoBehaviour
    {
        /// <summary>动画根（原版 <c>anm</c>，动画机挂在这一层）。</summary>
        [SerializeField] private Transform animRoot = null!;

        /// <summary>数字文本（原版 <c>anm/Text (TMP)</c>）。</summary>
        [SerializeField] private TextMeshProUGUI numberLabel = null!;

        /// <summary>雷标（原版 <c>anm/item/lei</c>）。</summary>
        [SerializeField] private Image mineMark = null!;

        /// <summary>旗标（原版 <c>anm/item/qizi</c>）。</summary>
        [SerializeField] private Image flagMark = null!;

        /// <summary>未翻开底图（原版 <c>anm/cube/kuai_1</c>）。</summary>
        [SerializeField] private Image cover = null!;

        /// <summary>已翻开填充层（原版 <c>anm/cube/fill</c>）。</summary>
        [SerializeField] private Image fill = null!;

        /// <summary>爆炸底图（原版 <c>anm/cube/kuai_3</c>）。</summary>
        [SerializeField] private Image explodeMark = null!;

        /// <summary>探测描边（原版 <c>anm/cube/kuai_4</c>）。</summary>
        [SerializeField] private Image probeMark = null!;

        /// <summary>道具 A 放大镜（原版 <c>anm/item/detect</c>，可能不存在）。</summary>
        [SerializeField] private Image? detectMark;

        /// <summary>道具 B 雷达（原版 <c>anm/item/scan</c>，可能不存在）。</summary>
        [SerializeField] private Image? scanMark;

        /// <summary>格子动画机。</summary>
        [SerializeField] private Animator animator = null!;

        /// <summary>点击回调。</summary>
        private Action<int, int>? _onClick;

        /// <summary>本格行列。</summary>
        private int _row;

        private int _col;

        /// <summary>上一次播放的动画状态，避免重复播同一段。</summary>
        private string? _lastAnimState;

        /// <summary>绑定行列与回调。</summary>
        public void Bind(int row, int col, Action<int, int> onClick)
        {
            _row = row;
            _col = col;
            _onClick = onClick;
        }

        /// <summary>
        /// 从预制体实例里按相对路径抓取各层控件。
        /// <para>
        /// <b>为什么用路径查找而不是 Inspector 拖拽</b>：格子由 <c>GameUIManager</c> 在运行时
        /// <c>Instantiate</c> 出来，数量是「行×列」（15×15=225 个），逐个手工绑定不现实；
        /// 按固定的相对路径找一次并缓存，是唯一可行的做法。
        /// </para>
        /// </summary>
        public void AutoBind()
        {
            animRoot = FindDeep(transform, "anm") ?? transform;
            numberLabel = FindDeep(animRoot, "Text (TMP)")?.GetComponent<TextMeshProUGUI>()!;
            mineMark = FindDeep(animRoot, "lei")?.GetComponent<Image>()!;
            flagMark = FindDeep(animRoot, "qizi")?.GetComponent<Image>()!;
            cover = FindDeep(animRoot, "kuai_1")?.GetComponent<Image>()!;
            fill = FindDeep(animRoot, "fill")?.GetComponent<Image>()!;
            explodeMark = FindDeep(animRoot, "kuai_3")?.GetComponent<Image>()!;
            probeMark = FindDeep(animRoot, "kuai_4")?.GetComponent<Image>()!;
            detectMark = FindDeep(animRoot, "detect")?.GetComponent<Image>();
            scanMark = FindDeep(animRoot, "scan")?.GetComponent<Image>();
            animator = animRoot.GetComponent<Animator>()!;
        }

        /// <summary>左键点击。</summary>
        public void HandleClick()
        {
            _onClick?.Invoke(_row, _col);
        }

        /// <summary>按内核状态刷新本格并更新动画。</summary>
        public void Render(MineSweeperCellState state, int neighborMines, bool probed, Color numberColor)
        {
            bool isRevealed = state == MineSweeperCellState.Revealed
                || state == MineSweeperCellState.Exploded;
            bool isFlagged = state == MineSweeperCellState.Flagged;
            bool isExploded = state == MineSweeperCellState.Exploded;

            // 底图：未翻开显示 kuai_1，已翻开显示 fill。
            SetActive(cover, !isRevealed);
            SetActive(fill, isRevealed);

            // 旗与雷互斥。
            SetActive(flagMark, isFlagged);
            SetActive(mineMark, isExploded);

            // 爆炸底图与探测描边。
            SetActive(explodeMark, isExploded);
            SetActive(probeMark, probed);

            // 道具标记：只在插旗格上区分"谁标的"。
            SetActive(detectMark, probed && isFlagged);
            SetActive(scanMark, false);

            // 数字：只有已翻开且雷数>0 才显示。
            if (numberLabel != null)
            {
                bool showNumber = state == MineSweeperCellState.Revealed && neighborMines > 0;
                numberLabel.gameObject.SetActive(showNumber);
                if (showNumber)
                {
                    numberLabel.text = neighborMines.ToString();
                    numberLabel.color = numberColor;
                }
            }

            PlayStateAnimation(state);
        }

        /// <summary>按状态播放动画，同状态不重播。</summary>
        private void PlayStateAnimation(MineSweeperCellState state)
        {
            if (animator == null)
            {
                return;
            }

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
                    target = "MineSweeper_cell_Plant";
                    break;
                default:
                    target = "MineSweeper_cell_Standby";
                    break;
            }

            if (string.Equals(target, _lastAnimState, StringComparison.Ordinal))
            {
                return;
            }

            _lastAnimState = target;
            animator.Play(target, 0, 0f);
        }

        private static void SetActive(Image? image, bool active)
        {
            if (image != null && image.gameObject.activeSelf != active)
            {
                image.gameObject.SetActive(active);
            }
        }

        /// <summary>按名字深度优先查找子节点。</summary>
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
