// uGUI 布局与运行时系统的形状桩（Canvas / RectTransform / LayoutGroup / EventSystem）。
// 只覆盖编辑器建场景脚本用到的 API；不含任何渲染或事件实现。
using System;

namespace UnityEngine
{
    /// <summary>线段/矩形偏移（VerticalLayoutGroup.padding 用）。</summary>
    public struct RectOffset
    {
        public int left;
        public int right;
        public int top;
        public int bottom;

        public RectOffset(int left, int right, int top, int bottom)
        {
            this.left = left;
            this.right = right;
            this.top = top;
            this.bottom = bottom;
        }
    }

    /// <summary>文本对齐。</summary>
    public enum TextAnchor
    {
        UpperLeft = 0,
        UpperCenter = 1,
        UpperRight = 2,
        MiddleLeft = 3,
        MiddleCenter = 4,
        MiddleRight = 5,
        LowerLeft = 6,
        LowerCenter = 7,
        LowerRight = 8
    }

    /// <summary>画布渲染模式。</summary>
    public enum RenderMode
    {
        ScreenSpaceOverlay = 0,
        ScreenSpaceCamera = 1,
        WorldSpace = 2
    }

    /// <summary>UI 矩形变换（Transform 的 UI 版本）。</summary>
    public class RectTransform : Transform
    {
        /// <summary>锚点最小。</summary>
        public Vector2 anchorMin;

        /// <summary>锚点最大。</summary>
        public Vector2 anchorMax;

        /// <summary>轴心。</summary>
        public Vector2 pivot;

        /// <summary>锚点位置。</summary>
        public Vector2 anchoredPosition;

        /// <summary>尺寸。</summary>
        public Vector2 sizeDelta;

        /// <summary>相对锚点最小偏移。</summary>
        public Vector2 offsetMin;

        /// <summary>相对锚点最大偏移。</summary>
        public Vector2 offsetMax;

        /// <summary>
        /// 自身在父坐标系里的矩形（只读）。
        /// <para>
        /// <b>为什么需要它</b>：特效要按"第几行第几列"算屏幕位置，唯一稳妥的算法是拿棋盘矩形的
        /// <c>rect.xMin/xMax/yMin/yMax</c> 做线性插值——直接读 <c>anchoredPosition</c> 会漏掉
        /// padding 与 GridLayoutGroup 的排布偏移。
        /// </para>
        /// </summary>
        public Rect rect;

        public enum Axis
        {
            Horizontal = 0,
            Vertical = 1
        }

        public void SetSizeWithCurrentAnchors(Axis axis, float size)
        {
        }
    }

    /// <summary>
    /// 画布组（形状桩）：控制一组 UI 的整体透明度与射线拦截。
    /// <para>
    /// <b>为什么特效层需要它</b>：特效铺满整屏，若不加 <c>CanvasGroup.blocksRaycasts = false</c>，
    /// 它会把下面的棋盘点击全部吃掉，表现为"格点点不动"。
    /// </para>
    /// </summary>
    public class CanvasGroup : MonoBehaviour
    {
        /// <summary>整体透明度（0~1）。</summary>
        public float alpha = 1f;

        /// <summary>是否拦截射线。</summary>
        public bool blocksRaycasts = true;

        /// <summary>是否响应交互。</summary>
        public bool interactable = true;
    }

    /// <summary>画布。</summary>
    public class Canvas : MonoBehaviour
    {
        /// <summary>渲染模式。</summary>
        public RenderMode renderMode;

        /// <summary>渲染相机。</summary>
        public Camera? worldCamera;

        /// <summary>平面距离。</summary>
        public float planeDistance = 100f;

        /// <summary>是否覆盖排序。</summary>
        public bool overrideSorting;

        /// <summary>排序层。</summary>
        public int sortingOrder;

        /// <summary>附加着色器通道。</summary>
        public AdditionalCanvasShaderChannels additionalShaderChannels;

        /// <summary>根画布。</summary>
        public Canvas rootCanvas
        {
            get { return this; }
        }

        /// <summary>强制刷新画布。</summary>
        public static void ForceUpdateCanvases()
        {
        }
    }

    /// <summary>
    /// 画布缩放（形状桩）。
    /// <para>
    /// <b>为什么必须把枚举补成嵌套类型而不是 int</b>：真实 Unity 里 <c>uiScaleMode</c> 与
    /// <c>screenMatchMode</c> 的类型分别是 <c>CanvasScaler.ScaleMode</c> 和
    /// <c>CanvasScaler.ScreenMatchMode</c>。桩若退化成 <c>int</c>，建场景脚本里
    /// <c>scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize</c> 这种真实写法就编不过，
    /// 而"为了编过而改成 int"又会造出真实 Unity 没有的 API——形状校验的全部意义就是拦住这两类偏差。
    /// </para>
    /// </summary>
    public class CanvasScaler : MonoBehaviour
    {
        /// <summary>缩放模式（与真实 Unity 同名同序）。</summary>
        public enum ScaleMode
        {
            ConstantPixelSize = 0,
            ScaleWithScreenSize = 1,
            ConstantPhysicalSize = 2
        }

        /// <summary>参考分辨率下的屏幕匹配模式（与真实 Unity 同名同序）。</summary>
        public enum ScreenMatchMode
        {
            MatchWidthOrHeight = 0,
            Expand = 1,
            Shrink = 2
        }

        /// <summary>缩放模式。</summary>
        public ScaleMode uiScaleMode;

        /// <summary>参考分辨率。</summary>
        public Vector2 referenceResolution;

        /// <summary>屏幕匹配模式。</summary>
        public ScreenMatchMode screenMatchMode;

        /// <summary>匹配权重（0 = 按宽度，1 = 按高度，0.5 = 折中）。</summary>
        public float matchWidthOrHeight;
    }

    /// <summary>射线检测器。</summary>
    public class GraphicRaycaster : MonoBehaviour
    {
    }

    /// <summary>垂直布局组。</summary>
    public class VerticalLayoutGroup : MonoBehaviour
    {
        /// <summary>内边距。</summary>
        public RectOffset padding = new RectOffset(0, 0, 0, 0);

        /// <summary>间距。</summary>
        public float spacing;

        /// <summary>子项对齐。</summary>
        public TextAnchor childAlignment;

        /// <summary>是否控制子项宽度。</summary>
        public bool childControlWidth = true;

        /// <summary>是否控制子项高度。</summary>
        public bool childControlHeight = true;

        /// <summary>是否强制撑开子项宽度。</summary>
        public bool childForceExpandWidth = true;

        /// <summary>是否强制撑开子项高度。</summary>
        public bool childForceExpandHeight = false;
    }

    /// <summary>水平布局组。</summary>
    public class HorizontalLayoutGroup : MonoBehaviour
    {
        /// <summary>内边距。</summary>
        public RectOffset padding = new RectOffset(0, 0, 0, 0);

        /// <summary>间距。</summary>
        public float spacing;

        /// <summary>子项对齐。</summary>
        public TextAnchor childAlignment;

        /// <summary>是否控制子项宽度。</summary>
        public bool childControlWidth = true;

        /// <summary>是否控制子项高度。</summary>
        public bool childControlHeight = true;

        /// <summary>是否强制撑开子项宽度。</summary>
        public bool childForceExpandWidth = true;

        /// <summary>是否强制撑开子项高度。</summary>
        public bool childForceExpandHeight = false;
    }

    /// <summary>内容尺寸适配。</summary>
    public class ContentSizeFitter : MonoBehaviour
    {
        /// <summary>横向适配模式（0 = 不限制，1 = 最小尺寸，2 = 首选尺寸）。</summary>
        public int horizontalFit;

        /// <summary>纵向适配模式。</summary>
        public int verticalFit;
    }

    /// <summary>
    /// 滚动视图（形状桩）。
    /// <para>
    /// <b>为什么需要它</b>：原版扫雷棋盘放在 <c>Scroll View</c> 里，15×15 在手机上装不下，
    /// 必须靠拖拽/缩放浏览；适配层要能读到 <c>content</c> 并改它的 <c>anchoredPosition</c>。
    /// </para>
    /// </summary>
    public class ScrollRect : MonoBehaviour
    {
        /// <summary>内容容器。</summary>
        public RectTransform content = null!;

        /// <summary>视口。</summary>
        public RectTransform viewport = null!;

        /// <summary>水平滚动开关。</summary>
        public bool horizontal = true;

        /// <summary>垂直滚动开关。</summary>
        public bool vertical = true;

        /// <summary>滚动灵敏度。</summary>
        public float scrollSensitivity = 1f;

        /// <summary>惯性衰减率。</summary>
        public float decelerationRate = 0.135f;

        /// <summary>水平滚动条。</summary>
        public Scrollbar? horizontalScrollbar;

        /// <summary>垂直滚动条。</summary>
        public Scrollbar? verticalScrollbar;

        /// <summary>垂直归一化滚动位置（0~1）。</summary>
        public float verticalNormalizedPosition = 1f;

        /// <summary>水平归一化滚动位置（0~1）。</summary>
        public float horizontalNormalizedPosition = 0f;

        /// <summary>滚动值变更事件。</summary>
        public UnityEngine.Events.UnityEvent<Vector2> onValueChanged = new UnityEngine.Events.UnityEvent<Vector2>();

        public void OnBeginDrag(UnityEngine.EventSystems.PointerEventData eventData)
        {
        }

        public void OnDrag(UnityEngine.EventSystems.PointerEventData eventData)
        {
        }

        public void OnEndDrag(UnityEngine.EventSystems.PointerEventData eventData)
        {
        }
    }

    /// <summary>滚动条（形状桩）。</summary>
    public class Scrollbar : MonoBehaviour
    {
        /// <summary>滚动值（0~1）。</summary>
        public float value;

        /// <summary>尺寸比例。</summary>
        public float size = 0.2f;
    }

    /// <summary>布局尺寸。</summary>
    public class LayoutElement : MonoBehaviour
    {
        /// <summary>首选高度。</summary>
        public float preferredHeight;

        /// <summary>首选宽度。</summary>
        public float preferredWidth;

        /// <summary>最小高度。</summary>
        public float minHeight;

        /// <summary>是否忽略布局。</summary>
        public bool ignoreLayout;
    }
}

namespace UnityEngine.EventSystems
{
    /// <summary>事件系统。</summary>
    public class EventSystem : MonoBehaviour
    {
    }

    /// <summary>标准输入模块（按钮点击依赖它）。</summary>
    public class StandaloneInputModule : MonoBehaviour
    {
    }
}

namespace UnityEngine.UI
{
    /// <summary>
    /// 网格布局组（形状桩）：三消棋盘靠它把格子排成"宽×高"的表。
    /// <para>
    /// <b>为什么必须补这个桩</b>：棋盘容器要在场景里挂 <c>GridLayoutGroup</c> 设 cellSize/constraint，
    /// 没有桩就编不过建场景脚本；桩只保证符号与真实 API 同形，不含任何排版算法。
    /// </para>
    /// </summary>
    public class GridLayoutGroup : MonoBehaviour
    {
        /// <summary>约束模式（与 Unity 同名同序：FixedColumnCount = 固定列数）。</summary>
        public enum Constraint
        {
            Flexible = 0,
            FixedColumnCount = 1,
            FixedRowCount = 2
        }

        /// <summary>起始角（第一个格子的位置）。</summary>
        public enum Corner
        {
            UpperLeft = 0,
            UpperRight = 1,
            LowerLeft = 2,
            LowerRight = 3
        }

        /// <summary>主轴方向。</summary>
        public enum Axis
        {
            Horizontal = 0,
            Vertical = 1
        }

        /// <summary>单元格尺寸。</summary>
        public Vector2 cellSize = new Vector2(100f, 100f);

        /// <summary>单元格间距。</summary>
        public Vector2 spacing = new Vector2(0f, 0f);

        /// <summary>内边距。</summary>
        public RectOffset padding = new RectOffset(0, 0, 0, 0);

        /// <summary>约束模式。</summary>
        public Constraint constraint;

        /// <summary>约束数量（固定列数/行数时生效）。</summary>
        public int constraintCount = 2;

        /// <summary>起始角。</summary>
        public Corner startCorner;

        /// <summary>主轴方向。</summary>
        public Axis startAxis;

        /// <summary>子项对齐。</summary>
        public TextAnchor childAlignment;
    }
}

