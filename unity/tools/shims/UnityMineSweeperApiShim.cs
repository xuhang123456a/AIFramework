// 仅用于在无 Unity 机器上做"形状级"编译校验：补充扫雷移植层与场景生成器用到的 Unity API 符号。
using System;
using System.Collections.Generic;

namespace UnityEngine
{
    /// <summary>Inspector 数值滑条范围特性（形状桩）。</summary>
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class RangeAttribute : Attribute
    {
        public float min;
        public float max;

        public RangeAttribute(float min, float max)
        {
            this.min = min;
            this.max = max;
        }
    }

    /// <summary>Canvas 附加着色器通道（形状桩，数值与真实 Unity 一致）。</summary>
    [Flags]
    public enum AdditionalCanvasShaderChannels
    {
        None = 0,
        TexCoord1 = 1,
        TexCoord2 = 2,
        TexCoord3 = 4,
        Normal = 8,
        Tangent = 16
    }

    /// <summary>相机清屏标志（形状桩，数值与真实 Unity 一致）。</summary>
    public enum CameraClearFlags
    {
        Skybox = 1,
        Color = 2,
        SolidColor = 2,
        Depth = 3,
        Nothing = 4
    }

    /// <summary>RectTransform 工具（形状桩）。</summary>
    public static class RectTransformUtility
    {
        public static bool RectangleContainsScreenPoint(RectTransform rect, Vector2 screenPoint, Camera? cam)
        {
            return false;
        }
    }
}

namespace UnityEngine.Rendering
{
    /// <summary>渲染排序组（形状桩）：粒子与 UI 穿插排序用。</summary>
    public class SortingGroup : Behaviour
    {
        public int sortingOrder { get; set; }
        public int sortingLayerID { get; set; }
    }
}

namespace UnityEngine.Events
{
    /// <summary>单参数 UnityAction（形状桩）。</summary>
    public delegate void UnityAction<T0>(T0 arg0);

    /// <summary>单参数 UnityEvent（形状桩）。</summary>
    public class UnityEvent<T0>
    {
        public void AddListener(UnityAction<T0> call)
        {
        }

        public void RemoveListener(UnityAction<T0> call)
        {
        }

        public void RemoveAllListeners()
        {
        }
    }
}

namespace UnityEngine.EventSystems
{
    /// <summary>指针事件类型（形状桩，数值与真实 Unity 一致）。</summary>
    public enum EventTriggerType
    {
        PointerEnter = 0,
        PointerExit = 1,
        PointerDown = 2,
        PointerUp = 3,
        PointerClick = 4,
        Drag = 5,
        Drop = 6,
        Scroll = 7,
        UpdateSelected = 8,
        Select = 9,
        Deselect = 10,
        Move = 11,
        InitializePotentialDrag = 12,
        BeginDrag = 13,
        EndDrag = 14,
        Submit = 15,
        Cancel = 16
    }

    /// <summary>事件数据基类（形状桩）。</summary>
    public class BaseEventData
    {
    }

    /// <summary>指针事件数据（形状桩）。</summary>
    public class PointerEventData : BaseEventData
    {
        public enum InputButton
        {
            Left = 0,
            Right = 1,
            Middle = 2
        }

        public InputButton button { get; set; }
        public int pointerId { get; set; }
        public Vector2 position { get; set; }
        public Vector2 delta { get; set; }
    }

    /// <summary>事件触发器（形状桩）。</summary>
    public class EventTrigger : MonoBehaviour
    {
        public class TriggerEvent : UnityEngine.Events.UnityEvent<BaseEventData>
        {
        }

        public class Entry
        {
            public EventTriggerType eventID;
            public TriggerEvent callback = new TriggerEvent();
        }

        public List<Entry> triggers = new List<Entry>();
    }
}
