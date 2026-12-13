// TextMesh Pro 形状桩：只补适配层实际用到的成员。
// com.unity.ugui 2.0 起 TMP 已并入该包，真机与编辑器里 TextMeshProUGUI 可直接使用；
// 离线形状校验没有 Unity 包，因此用本桩提供同形符号，保证"写了 TMPro 的代码"能过编译。
namespace TMPro
{
    /// <summary>
    /// TMP 文本（形状桩）。
    /// <para>
    /// <b>为什么继承 <c>UnityEngine.UI.Graphic</c></b>：真实层级是
    /// <c>MaskableGraphic → Graphic → UIBehaviour → MonoBehaviour</c>，适配层会把它当作
    /// <c>Graphic</c> 使用（颜色、射线开关），桩必须保持这条继承链才能暴露同名错误。
    /// </para>
    /// </summary>
    public class TMP_Text : UnityEngine.UI.Graphic
    {
        /// <summary>显示内容。</summary>
        public string text = string.Empty;

        /// <summary>字号。</summary>
        public float fontSize = 36f;

        /// <summary>对齐方式。</summary>
        public TextAlignmentOptions alignment;

        /// <summary>字体资产。</summary>
        public TMP_FontAsset? font;

        /// <summary>共享材质预设。</summary>
        public UnityEngine.Material? fontSharedMaterial;

        /// <summary>换行模式。</summary>
        public TextWrappingModes textWrappingMode = TextWrappingModes.Normal;

        /// <summary>强制刷新网格（真机用于立即应用 text 改动）。</summary>
        public void ForceMeshUpdate()
        {
        }
    }

    /// <summary>uGUI 版本的 TMP 文本（形状桩）。</summary>
    public class TextMeshProUGUI : TMP_Text
    {
    }

    /// <summary>世界空间 TMP 文本（形状桩）。</summary>
    public class TextMeshPro : TMP_Text
    {
    }

    /// <summary>文本对齐选项（形状桩，只列常用值）。</summary>
    public enum TextAlignmentOptions
    {
        TopLeft = 257,
        Top = 258,
        TopRight = 260,
        Left = 513,
        Center = 514,
        Right = 516,
        BottomLeft = 1025,
        Bottom = 1026,
        BottomRight = 1028
    }

    /// <summary>TMP 文本换行模式（形状桩，数值与 Unity 6 ugui 2.0 一致）。</summary>
    public enum TextWrappingModes
    {
        NoWrap = 0,
        Normal = 1,
        PreserveWhitespace = 2,
        PreserveWhitespaceNoWrap = 3
    }

    /// <summary>TMP 字体资产（形状桩）。</summary>
    public class TMP_FontAsset : UnityEngine.Object
    {
    }
}
