#nullable enable
using UnityEngine;

namespace AIFramework.Adapters.Unity
{
    /// <summary>只释放服务自己创建的场景实例。编辑模式没有帧末销毁阶段。</summary>
    internal static class UnityServiceObjects
    {
        internal static void DestroyInstance(GameObject instance)
        {
#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                UnityEngine.Object.DestroyImmediate(instance);
                return;
            }
#endif
            UnityEngine.Object.Destroy(instance);
        }
    }
}
