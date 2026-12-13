// UnityEngine.UI 形状桩：只覆盖适配层实际用到的 API（Text / Button / UnityEvent）。
// 这不是 UI 实现，只用于在没有 Unity 的机器上编译校验适配层。
using System;

namespace UnityEngine
{
    /// <summary>UnityEngine.Events.UnityEvent 的精简桩（本仓只用无参 onClick）。</summary>
    public class UnityEvent
    {
        public void AddListener(UnityEngine.Events.UnityAction call)
        {
        }

        public void RemoveListener(UnityEngine.Events.UnityAction call)
        {
        }

        public void RemoveAllListeners()
        {
        }
    }
}

namespace UnityEngine.Events
{
    /// <summary>UnityEvent 的委托类型（形状桩）：真实 Unity 里 <c>UnityEvent.AddListener</c> 只收它，
    /// 不收 <see cref="System.Action"/>——这条差异曾让"传 Action 变量"的代码在桩里通过、真 Unity 编译失败。</summary>
    public delegate void UnityAction();
}

namespace UnityEngine.UI
{
    /// <summary>所有可绘制控件的基类。</summary>
    public class Graphic : MonoBehaviour
    {
        /// <summary>颜色。</summary>
        public Color color;

        /// <summary>是否参与射线检测。</summary>
        public bool raycastTarget = true;

        /// <summary>
        /// 该控件自身的 <see cref="RectTransform"/>（<b>追加桩</b>）：真实 Unity 里 <c>Graphic.rectTransform</c>
        /// 是只读属性，就是 <c>GetComponent&lt;RectTransform&gt;()</c> 的缓存。进度条要靠它改 <c>anchorMax</c>。
        /// </summary>
        public RectTransform rectTransform
        {
            get { return (RectTransform)transform; }
        }
    }

    /// <summary>文本控件。</summary>
    public class Text : Graphic
    {
        /// <summary>显示内容。</summary>
        public string text = string.Empty;

        /// <summary>字号。</summary>
        public int fontSize = 14;

        /// <summary>字体。</summary>
        public Font font = null!;

        /// <summary>对齐方式。</summary>
        public TextAnchor alignment;

        /// <summary>行距倍率（1 = 默认；字符网格用 0.85 让 20 行塞进固定高度的文本控件）。</summary>
        public float lineSpacing = 1f;

        /// <summary>字型（正常/粗体/斜体/粗斜体）。扫雷数字用粗体更醒目。</summary>
        public FontStyle fontStyle;
    }

    /// <summary>字型（形状桩）：与 <c>UnityEngine.FontStyle</c> 取值一致。</summary>
    public enum FontStyle
    {
        Normal = 0,
        Bold = 1,
        Italic = 2,
        BoldAndItalic = 3
    }

    /// <summary>
    /// 图片控件。
    /// <para>
    /// <b><c>sprite</c> 的类型必须是 <see cref="Sprite"/></b>：真实 Unity 里它是 <c>public Sprite sprite</c>。
    /// 早期桩写成 <c>UnityEngine.Object?</c> 只是"够编译"，反而掩盖了"把 Texture2D / Material 赋给
    /// sprite"这类真机上编不过的错误——形状桩的意义就是让这类错误在离线就暴露。
    /// </para>
    /// </summary>
    public class Image : Graphic
    {
        /// <summary>精灵（null = 不绘制任何图）。</summary>
        public Sprite? sprite;

        /// <summary>是否保留宽高比（九宫格/进度条填充图通常关掉，让图随容器拉伸）。</summary>
        public bool preserveAspect;

        /// <summary>绘制类型（Simple / Sliced / Tiled / Filled）。</summary>
        public Type type;

        /// <summary>填充比例（仅 <see cref="Type.Filled"/> 生效，0~1）。</summary>
        public float fillAmount = 1f;

        /// <summary>填充方式（仅 <see cref="Type.Filled"/> 生效）。</summary>
        public FillMethod fillMethod;

        /// <summary>填充原点（仅 <see cref="Type.Filled"/> 生效）。</summary>
        public int fillOrigin;

        /// <summary>
        /// 绘制类型（形状桩）：与真实 Unity 同名同序。
        /// <b>本仓的进度条刻意不用 <see cref="Type.Filled"/></b>——Filled 需要美术资源按"填充图"切好
        /// （<c>spriteBorder</c>/<c>fillAmount</c> 语义），而 <c>bar_fill_*</c> 是普通拉伸图；
        /// 用锚点伸缩能保持圆角与高光不被横向压扁。
        /// </summary>
        public enum Type
        {
            Simple = 0,
            Sliced = 1,
            Tiled = 2,
            Filled = 3
        }

        /// <summary>填充方式（形状桩）：与真实 Unity 同名同序。</summary>
        public enum FillMethod
        {
            Horizontal = 0,
            Vertical = 1,
            Radial90 = 2,
            Radial180 = 3,
            Radial360 = 4
        }
    }

    /// <summary>可交互控件基类。</summary>
    public class Selectable : MonoBehaviour
    {
        /// <summary>是否可点。</summary>
        public bool interactable = true;
    }

    /// <summary>按钮控件。</summary>
    public class Button : Selectable
    {
        /// <summary>按钮目标图像。</summary>
        public Image? image { get; set; }

        /// <summary>点击回调集合。</summary>
        public UnityEvent onClick = new UnityEvent();
    }
}

