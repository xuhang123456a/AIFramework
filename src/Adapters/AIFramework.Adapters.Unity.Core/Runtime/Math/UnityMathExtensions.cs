#nullable enable
using AIFramework.Contracts.Numerics;
using UnityEngine;

namespace AIFramework.Adapters.Unity
{
    /// <summary>
    /// Unity 数学向量与纯逻辑值类型（<see cref="Vec2"/> / <see cref="Vec3"/>）的零分配转换扩展。
    /// </summary>
    public static class UnityMathExtensions
    {
        /// <summary>将纯逻辑二维向量转换为 Unity <see cref="Vector2"/>。</summary>
        public static Vector2 ToUnity(this Vec2 value)
        {
            return new Vector2(value.X, value.Y);
        }

        /// <summary>将 Unity <see cref="Vector2"/> 转换为纯逻辑 <see cref="Vec2"/>。</summary>
        public static Vec2 ToFramework(this Vector2 value)
        {
            return new Vec2(value.x, value.y);
        }

        /// <summary>将纯逻辑三维向量转换为 Unity <see cref="Vector3"/>。</summary>
        public static Vector3 ToUnity(this Vec3 value)
        {
            return new Vector3(value.X, value.Y, value.Z);
        }

        /// <summary>将 Unity <see cref="Vector3"/> 转换为纯逻辑 <see cref="Vec3"/>。</summary>
        public static Vec3 ToFramework(this Vector3 value)
        {
            return new Vec3(value.x, value.y, value.z);
        }

        /// <summary>将二维平面坐标 <see cref="Vec2"/> 映射到 Unity 水平 XZ 平面。</summary>
        public static Vector3 ToUnityXZ(this Vec2 value, float y = 0f)
        {
            return new Vector3(value.X, y, value.Y);
        }

        /// <summary>从 Unity 空间坐标提取水平 XZ 平面为纯逻辑 <see cref="Vec2"/>。</summary>
        public static Vec2 ToFrameworkXZ(this Vector3 value)
        {
            return new Vec2(value.x, value.z);
        }
    }
}
