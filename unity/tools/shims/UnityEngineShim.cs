// 仅用于在无 Unity 的机器上做"形状级"编译校验：不是真的 UnityEngine，别进仓库。
using System;

namespace UnityEngine
{
    public class Object
    {
        public string name = string.Empty;

        public static bool operator ==(Object? a, Object? b) { return ReferenceEquals(a, b); }

        public static bool operator !=(Object? a, Object? b) { return !ReferenceEquals(a, b); }

        public override bool Equals(object o) { return ReferenceEquals(this, o); }

        public override int GetHashCode() { return base.GetHashCode(); }

        /// <summary>与 UnityEngine.Object.Instantiate(Object) 同形。</summary>
        public static T Instantiate<T>(T original) where T : Object { return original; }

        /// <summary>与 UnityEngine.Object.Instantiate(Object, Transform) 同形；派生类的非限定调用靠它解析。</summary>
        public static T Instantiate<T>(T original, Transform parent) where T : Object { return original; }

        /// <summary>
        /// 按类型找场景内第一个实例（形状桩：恒返回 <c>null</c>）。
        /// <para>
        /// <b>为什么补它</b>：玩法场景控制器需要在 <c>Start</c> 里找到宿主的
        /// <c>AIFrameworkUnityHost</c>；Unity 6 的推荐 API 是 <c>FindFirstObjectByType</c>，
        /// 桩必须能识别这个调用形状才能做离线编译校验。
        /// </para>
        /// </summary>
        public static T? FindFirstObjectByType<T>() where T : Component { return null; }

        /// <summary>按类型找场景内任意一个实例（形状桩：恒返回 <c>null</c>）。</summary>
        public static T? FindAnyObjectByType<T>() where T : Component { return null; }

        /// <summary>按类型找场景内第一个实例（旧 API，形状桩：恒返回 <c>null</c>）。</summary>
        public static T? FindObjectOfType<T>() where T : Component { return null; }

        /// <summary>销毁对象（形状桩）：真实 Unity 里是延迟销毁，帧末才真正移除。</summary>
        public static void Destroy(Object target)
        {
        }

        /// <summary>
        /// 延迟销毁（形状桩）：真实 Unity 里 <c>Destroy(obj, seconds)</c> 在若干秒后才销毁。
        /// 一次性特效（爆炸/扫描/评级横幅）靠它自动回收，否则会一直留在场景里累积。
        /// </summary>
        public static void Destroy(Object target, float delay)
        {
        }

        public static void DestroyImmediate(Object target)
        {
        }

        /// <summary>跨场景保留对象（形状桩）。</summary>
        public static void DontDestroyOnLoad(Object target)
        {
        }
    }

    /// <summary>可序列化资源基类（形状桩）：HybridCLR 设置资产用到 CreateInstance(Type)。</summary>
    public class ScriptableObject : Object
    {
        public static ScriptableObject CreateInstance(Type type)
        {
            return (ScriptableObject)Activator.CreateInstance(type)!;
        }

        public static T CreateInstance<T>() where T : ScriptableObject
        {
            return Activator.CreateInstance<T>();
        }
    }

    public class Component : Object
    {
        private Transform? _transform;
        private GameObject? _gameObject;

        /// <summary>所属 Transform（形状桩）：**懒初始化**。
        /// 之前写成 `= new Transform()` 会与 <c>Transform : Component</c> 形成构造递归，
        /// 任何 `new GameObject()` 都会 StackOverflow——离线夹具因此不得不绕路。</summary>
        public Transform transform
        {
            get { return _transform ?? (_transform = new Transform()); }
        }

        /// <summary>所属 GameObject（形状桩）：懒初始化，避免无参构造的递归。</summary>
        public GameObject gameObject
        {
            get { return _gameObject ?? (_gameObject = new GameObject()); }
        }

        /// <summary>对象标签（形状桩）。</summary>
        public string tag
        {
            get { return "Untagged"; }
            set { }
        }

        /// <summary>取自身或子节点上的组件（形状桩）。真实 Unity 在 Component 上也有这个名字。</summary>
        public T[] GetComponents<T>() where T : Component
        {
            return System.Array.Empty<T>();
        }

        public T GetComponent<T>() where T : Component
        {
            return null!;
        }

        /// <summary>取子节点上的组件（形状桩）。</summary>
        public T GetComponentInChildren<T>() where T : Component
        {
            return null!;
        }

        /// <summary>取子节点上的组件（含未激活，形状桩）。</summary>
        public T GetComponentInChildren<T>(bool includeInactive) where T : Component
        {
            return null!;
        }

        /// <summary>取自身及子节点上的全部组件（形状桩；真实 Unity 有 bool includeInactive 重载）。</summary>
        public T[] GetComponentsInChildren<T>(bool includeInactive) where T : Component
        {
            return Array.Empty<T>();
        }

        /// <summary>取自身及子节点上的全部组件（形状桩，默认不含未激活对象）。</summary>
        public T[] GetComponentsInChildren<T>() where T : Component
        {
            return Array.Empty<T>();
        }

        /// <summary>向父级查找组件（形状桩）：滚动视图常挂在格子的祖先上，需要往上找。</summary>
        public T GetComponentInParent<T>() where T : Component
        {
            return null!;
        }
    }

    public class GameObject : Object
    {
        public Transform transform = new Transform();

        public bool activeSelf { get; private set; } = true;

        /// <summary>对象标签（形状桩）。</summary>
        public string tag
        {
            get { return "Untagged"; }
            set { }
        }

        public GameObject()
        {
        }

        public GameObject(string name)
        {
            this.name = name;
        }

        public GameObject(string name, params Type[] components)
        {
            this.name = name;
        }

        /// <summary>创建内置图元（形状桩：返回空对象，没有任何网格与碰撞体）。</summary>
        public static GameObject CreatePrimitive(PrimitiveType type)
        {
            return new GameObject(type.ToString());
        }


        public void SetActive(bool value) { activeSelf = value; }

        /// <summary>取自身或子节点上的组件（形状桩，运行期返回 null）。Unity 自己不标注可空，这里照抄其表面。</summary>
        public T[] GetComponents<T>() where T : Component
        {
            return System.Array.Empty<T>();
        }

        public T GetComponent<T>() where T : Component
        {
            return null!;
        }

        /// <summary>取子节点上的组件（形状桩）。</summary>
        public T GetComponentInChildren<T>() where T : Component
        {
            return null!;
        }

        /// <summary>取子节点上的组件（含未激活，形状桩）。</summary>
        public T GetComponentInChildren<T>(bool includeInactive) where T : Component
        {
            return null!;
        }

        /// <summary>向父级查找组件（形状桩）：滚动视图常挂在格子的祖先上，需要往上找。</summary>
        public T GetComponentInParent<T>() where T : Component
        {
            return null!;
        }

        /// <summary>加组件（形状桩）。</summary>
        public T AddComponent<T>() where T : Component, new()
        {
            return new T();
        }

        /// <summary>取子物体上的组件（含未激活，形状桩）。</summary>
        public T[] GetComponentsInChildren<T>(bool includeInactive) where T : Component
        {
            return Array.Empty<T>();
        }
    }

    public class Transform : Component
    {
        public Vector3 position;

        /// <summary>本地位置。</summary>
        public Vector3 localPosition;

        /// <summary>本地缩放。</summary>
        public Vector3 localScale = new Vector3(1f, 1f, 1f);

        /// <summary>父级 Transform（形状桩）。</summary>
        public Transform? parent { get; set; }

        /// <summary>本地点转世界点（形状桩）。</summary>
        public Vector3 TransformPoint(Vector3 pos)
        {
            return pos;
        }

        /// <summary>世界向量转本地向量（形状桩）。</summary>
        public Vector3 InverseTransformVector(Vector3 vector)
        {
            return vector;
        }

        /// <summary>
        /// 世界旋转（<b>追加段</b>，类型见 <c>UnitySceneRigShim.cs</c>）：弹幕射击是俯视玩法，
        /// 相机必须绕 X 轴转 90° 才能从上往下看战斗平面（X-Z）；没有它战场会缩成一条横线。
        /// </summary>
        public Quaternion rotation;

        /// <summary>挂到父节点下（形状桩）。</summary>
        public void SetParent(Transform parent)
        {
        }

        /// <summary>挂到父节点下（UI 用法：不保留世界坐标）。</summary>
        public void SetParent(Transform parent, bool worldPositionStays)
        {
        }

        /// <summary>
        /// 子节点数量（<b>追加桩</b>，T3-5 层级递归用）：<c>CanvasSortOrder</c> 要遍历子节点找嵌套 Canvas。
        /// 桩恒为 0（没有层级概念），因此离线校验只能证明"递归写对了类型"，真机上是否按层递增仍需 PlayMode 验收。
        /// </summary>
        public int childCount
        {
            get { return 0; }
        }

        /// <summary>取第 index 个子节点（<b>追加桩</b>，配合 <see cref="childCount"/>；桩恒返回 null）。</summary>
        public Transform GetChild(int index)
        {
            return null!;
        }

        /// <summary>
        /// 按名字查子节点（<b>追加桩</b>，真实 Unity 同名同签名，找不到返回 null）。
        /// 三消格子模板要把「宝石层 / 覆冰层」做成两个具名子图，靠它一次性取到；桩恒返回 null，
        /// 因此离线只能证明"调用形状对"，真正取不取得到仍需真机验收。
        /// </summary>
        public Transform Find(string n)
        {
            return null!;
        }
    }

    public class Collider : Component
    {
    }

    /// <summary>MonoBehaviour 继承链：Object → Component → Behaviour → MonoBehaviour（Unity 真实层级）。</summary>
    public class MonoBehaviour : Component
    {
        public bool enabled = true;

        /// <summary>
        /// 启动协程（形状桩）。Unity 表现层允许使用协程，
        /// 编译校验需要能识别 <c>StartCoroutine</c> 的调用形状。
        /// </summary>
        public Coroutine StartCoroutine(System.Collections.IEnumerator routine)
        {
            return new Coroutine();
        }

        /// <summary>停止协程（形状桩）。</summary>
        public void StopCoroutine(Coroutine routine)
        {
        }

        /// <summary>停止本组件上的全部协程（形状桩）。</summary>
        public void StopAllCoroutines()
        {
        }

        /// <summary>延时调用方法（形状桩）。</summary>
        public void Invoke(string methodName, float time)
        {
        }

        /// <summary>取消延时调用（形状桩）。</summary>
        public void CancelInvoke(string methodName)
        {
        }
    }

    /// <summary>协程句柄（形状桩）。</summary>
    public class Coroutine
    {
    }

    /// <summary>颜色（RGBA 0~1）。</summary>
    public struct Color
    {
        public float r;
        public float g;
        public float b;
        public float a;

        public Color(float r, float g, float b, float a)
        {
            this.r = r;
            this.g = g;
            this.b = b;
            this.a = a;
        }

        /// <summary>纯白（<b>追加桩</b>）：三消宝石贴图自带颜色，<c>Image.color</c> 必须保持纯白才不会二次着色。</summary>
        public static Color white
        {
            get { return new Color(1f, 1f, 1f, 1f); }
        }

        /// <summary>全透明（<b>追加桩</b>）：覆冰层靠 alpha 表达厚度，需要一个已知的基准色。</summary>
        public static Color clear
        {
            get { return new Color(0f, 0f, 0f, 0f); }
        }
    }

    /// <summary>
    /// 32 位整数颜色（RGBA 各 0~255）。
    /// <para>
    /// <b>为什么需要它</b>：美术给的色值常以十六进制书写（如 <c>#019cc9</c>），
    /// <see cref="Color32"/> 让"十六进制 → 颜色"能一字不差地落在代码里，
    /// 比手算 <c>0x01/255f</c> 更不易出错。隐式转换到 <see cref="Color"/>。
    /// </para>
    /// </summary>
    public struct Color32
    {
        public byte r;
        public byte g;
        public byte b;
        public byte a;

        public Color32(byte r, byte g, byte b, byte a)
        {
            this.r = r;
            this.g = g;
            this.b = b;
            this.a = a;
        }

        /// <summary>隐式转成浮点颜色（Unity 真实行为：除以 255）。</summary>
        public static implicit operator Color(Color32 value)
        {
            return new Color(value.r / 255f, value.g / 255f, value.b / 255f, value.a / 255f);
        }
    }

    /// <summary>
    /// 数学工具（形状桩）：只覆盖适配层实际用到的成员。
    /// </summary>
    public static class Mathf
    {
        /// <summary>取较大值。</summary>
        public static int Max(int a, int b)
        {
            return a > b ? a : b;
        }

        /// <summary>取较大值。</summary>
        public static float Max(float a, float b)
        {
            return a > b ? a : b;
        }

        /// <summary>取较小值。</summary>
        public static int Min(int a, int b)
        {
            return a < b ? a : b;
        }

        /// <summary>取较小值。</summary>
        public static float Min(float a, float b)
        {
            return a < b ? a : b;
        }

        /// <summary>夹到 [min, max]。</summary>
        public static int Clamp(int value, int min, int max)
        {
            if (value < min)
            {
                return min;
            }

            return value > max ? max : value;
        }

        /// <summary>夹到 [min, max]（浮点重载）。</summary>
        public static float Clamp(float value, float min, float max)
        {
            if (value < min)
            {
                return min;
            }

            return value > max ? max : value;
        }

        public static int RoundToInt(float f) => (int)Math.Round(f);

        /// <summary>夹到 [0, 1]。</summary>
        public static float Clamp01(float value)
        {
            if (value < 0f)
            {
                return 0f;
            }

            return value > 1f ? 1f : value;
        }

        /// <summary>绝对值。</summary>
        public static float Abs(float value)
        {
            return value < 0f ? -value : value;
        }

        /// <summary>绝对值。</summary>
        public static int Abs(int value)
        {
            return value < 0 ? -value : value;
        }

        /// <summary>圆周率（形状桩）。</summary>
        public const float PI = 3.14159274f;

        /// <summary>近似相等（形状桩）。</summary>
        public static bool Approximately(float a, float b)
        {
            return Abs(b - a) < 1e-6f;
        }

        /// <summary>线性插值（夹到 [0,1]）。</summary>
        public static float Lerp(float a, float b, float t)
        {
            return a + (b - a) * Clamp01(t);
        }

        /// <summary>无限制线性插值。</summary>
        public static float LerpUnclamped(float a, float b, float t)
        {
            return a + (b - a) * t;
        }

        /// <summary>正弦（形状桩）。</summary>
        public static float Sin(float f)
        {
            return (float)Math.Sin(f);
        }
    }

    /// <summary>
    /// 协程等待指令（形状桩）。Unity 表现层允许使用协程，
    /// 编译校验需要能识别 <c>yield return new WaitForSeconds(...)</c>。
    /// </summary>
    public class YieldInstruction
    {
    }

    /// <summary>等待若干秒。</summary>
    public class WaitForSeconds : YieldInstruction
    {
        public WaitForSeconds(float seconds)
        {
            this.seconds = seconds;
        }

        public float seconds { get; private set; }
    }

    /// <summary>等待一帧。</summary>
    public class WaitForEndOfFrame : YieldInstruction
    {
    }

    /// <summary>内置图元类型。</summary>
    public enum PrimitiveType
    {
        Sphere = 0,
        Capsule = 1,
        Cylinder = 2,
        Cube = 3,
        Plane = 4,
        Quad = 5
    }

    /// <summary>
    /// 动画机（形状桩）。
    /// <para>
    /// <b>为什么需要它</b>：扫雷的格子动画（Standby/Reveal/Plant/Detect/Explode/Press）
    /// 是 <c>.anim</c> 片段，必须由 <c>Animator</c> 按状态名播放；桩若不认识
    /// <c>Animator.Play(string, int, float)</c> 与 <c>GetCurrentAnimatorStateInfo</c>，
    /// 就无法在离线阶段校验"动画调用点写对了没有"。
    /// </para>
    /// </summary>
    public class Animator : Behaviour
    {
        /// <summary>运行时动画控制器（真实 Unity 里可读写，通常由预制体序列化）。</summary>
        public RuntimeAnimatorController? runtimeAnimatorController;

        /// <summary>播放指定状态（桩：空实现）。</summary>
        public void Play(string stateName, int layer = -1, float normalizedTime = float.NegativeInfinity)
        {
        }

        /// <summary>按时间推进动画机（桩：空实现）。</summary>
        public void Update(float deltaTime)
        {
        }

        /// <summary>取指定层的当前状态信息（桩：返回默认值，<c>IsName</c> 主要用于"避免重播同一动画"）。</summary>
        public AnimatorStateInfo GetCurrentAnimatorStateInfo(int layerIndex)
        {
            return default;
        }
    }

    /// <summary>运行时动画控制器（形状桩）。</summary>
    public class RuntimeAnimatorController : Object
    {
    }

    /// <summary>
    /// 动画状态信息（形状桩）。
    /// <para>
    /// 真实 Unity 里它是含 <c>shortNameHash</c>/<c>normalizedTime</c> 的结构体；
    /// 桩只需要支持 <c>IsName(string)</c>——那是"当前是否已在该状态"的判断口，
    /// 原版扫雷用它避免同一动画被反复从头播放。
    /// </para>
    /// </summary>
    public struct AnimatorStateInfo
    {
        /// <summary>当前状态是否叫这个名字（桩：恒 false，表示"需要播放"）。</summary>
        public bool IsName(string name)
        {
            return false;
        }

        /// <summary>归一化播放进度（桩）。</summary>
        public float normalizedTime;
    }

    /// <summary>相机（形状桩）。</summary>
    public class Camera : MonoBehaviour
    {
        /// <summary>清屏标志（桩）。</summary>
        public CameraClearFlags clearFlags;

        /// <summary>是否正交。</summary>
        public bool orthographic;

        /// <summary>正交尺寸。</summary>
        public float orthographicSize = 5f;

        /// <summary>近裁面。</summary>
        public float nearClipPlane = 0.3f;

        /// <summary>远裁面。</summary>
        public float farClipPlane = 1000f;

        /// <summary>背景色。</summary>
        public Color backgroundColor;

        /// <summary>渲染深度。</summary>
        public float depth;

        /// <summary>渲染剔除掩码。</summary>
        public int cullingMask = -1;
    }

    /// <summary>字体资产（形状桩）。</summary>
    public class Font : Object
    {
    }

    /// <summary>
    /// 精灵（形状桩）。<b>真实层级就是 <c>Sprite : Object</c></b>，因此必须能被
    /// <see cref="Resources.Load{T}(string)"/> 的泛型约束接受。
    /// <para>
    /// 桩里给一个无参构造是刻意的：真机上的 <c>Sprite</c> 只能由 <c>Sprite.Create</c> 或资源导入产生，
    /// 但离线桩的 <c>Resources.Load</c> 靠 <c>new T()</c> 返回实例；形状校验只关心"类型存在、
    /// 能作为 <c>Resources.Load</c> 的类型实参、能赋给 <c>Image.sprite</c>"，不复制实例化规则。
    /// </para>
    /// </summary>
    public class Sprite : Object
    {
    }

    /// <summary>材质（形状桩）。</summary>
    public class Material : Object
    {
        /// <summary>颜色。</summary>
        public Color color;
    }

    /// <summary>渲染器（形状桩）。</summary>
    public class Renderer : Component
    {
        public Material sharedMaterial => material;
        /// <summary>材质实例。</summary>
        public Material material = new Material();

        /// <summary>排序顺序。</summary>
        public int sortingOrder;
    }

    /// <summary>Resources 异步加载请求（形状桩）。</summary>
    public sealed class ResourceRequest : AsyncOperation
    {
        public Object? asset { get; set; }
    }

    /// <summary>资源加载（桩：只支持内置资源，返回空对象）。</summary>
    public static class Resources
    {
        /// <summary>取内置资源。</summary>
        public static T Load<T>(string path) where T : Object
        {
            return typeof(T).GetConstructor(Type.EmptyTypes) != null
                ? (T)Activator.CreateInstance(typeof(T))!
                : null!;
        }

        /// <summary>异步加载资源（形状桩）。</summary>
        public static ResourceRequest LoadAsync<T>(string path) where T : Object
        {
            return new ResourceRequest();
        }

        /// <summary>卸载非场景资源（形状桩）。</summary>
        public static void UnloadAsset(Object assetToUnload)
        {
        }

        /// <summary>异步卸载未引用资源（形状桩）。</summary>
        public static AsyncOperation UnloadUnusedAssets()
        {
            return new AsyncOperation();
        }

        /// <summary>取内置资源（泛型）。</summary>
        public static T GetBuiltinResource<T>(string path) where T : Object, new()
        {
            return new T();
        }
    }

    public struct Vector2
    {
        public float x;
        public float y;

        public Vector2(float x, float y) { this.x = x; this.y = y; }

        /// <summary>零向量。</summary>
        public static Vector2 zero
        {
            get { return new Vector2(0f, 0f); }
        }

        /// <summary>单位向量。</summary>
        public static Vector2 one
        {
            get { return new Vector2(1f, 1f); }
        }

        /// <summary>向量长度（形状桩）。</summary>
        public float magnitude
        {
            get { return (float)Math.Sqrt(x * x + y * y); }
        }

        public static Vector2 operator +(Vector2 a, Vector2 b)
        {
            return new Vector2(a.x + b.x, a.y + b.y);
        }

        public static Vector2 operator -(Vector2 a, Vector2 b)
        {
            return new Vector2(a.x - b.x, a.y - b.y);
        }

        public static Vector2 operator *(Vector2 a, float d)
        {
            return new Vector2(a.x * d, a.y * d);
        }
    }

    public struct Vector3
    {
        public float x;
        public float y;
        public float z;

        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }

        /// <summary>逐分量相加（形状桩）：抖动/偏移这类表现运算要用到。</summary>
        public static Vector3 operator +(Vector3 a, Vector3 b)
        {
            return new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
        }

        /// <summary>逐分量相减（形状桩）。</summary>
        public static Vector3 operator -(Vector3 a, Vector3 b)
        {
            return new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
        }

        /// <summary>逐分量乘标量（形状桩）。</summary>
        public static Vector3 operator *(Vector3 a, float s)
        {
            return new Vector3(a.x * s, a.y * s, a.z * s);
        }

        /// <summary>零向量（形状桩）。</summary>
        public static Vector3 zero
        {
            get { return new Vector3(0f, 0f, 0f); }
        }

        /// <summary>单位向量（形状桩）。</summary>
        public static Vector3 one
        {
            get { return new Vector3(1f, 1f, 1f); }
        }

        public static implicit operator Vector2(Vector3 v)
        {
            return new Vector2(v.x, v.y);
        }

        public static implicit operator Vector3(Vector2 v)
        {
            return new Vector3(v.x, v.y, 0f);
        }
    }

    public static class Time
    {
        public static float deltaTime;

        public static float time;

        public static float unscaledTime;

        public static double realtimeSinceStartupAsDouble;

        /// <summary>
        /// 不受 <c>Time.timeScale</c> 影响的帧间隔（<b>追加桩</b>，T3-11 帧耗时基线用）：
        /// 帧耗时采样与 HUD 节流必须用它——<c>timeScale = 0</c> 时 <c>deltaTime</c> 变 0，
        /// 会把"暂停"洗成"0ms 完美帧"。真实 Unity 里它是只读属性，桩做成字段，因为离线校验只关心符号形状。
        /// </summary>
        public static float unscaledDeltaTime;
    }

    /// <summary>运行平台（形状桩）。</summary>
    public enum RuntimePlatform
    {
        WindowsPlayer = 2,
        IPhonePlayer = 8,
        Android = 11,
        WebGLPlayer = 17
    }

    public static class Application
    {
        public static bool isPlaying => true;
        public static NetworkReachability internetReachability => NetworkReachability.ReachableViaLocalAreaNetwork;
        public delegate void LowMemoryCallback();
        public static event LowMemoryCallback? lowMemory
        {
            add { }
            remove { }
        }
        public static bool CanStreamedLevelBeLoaded(string sceneName) => true;
        public static RuntimePlatform platform = RuntimePlatform.WindowsPlayer;

        public static string streamingAssetsPath = string.Empty;

        public static string persistentDataPath = string.Empty;

        /// <summary>Assets 目录的绝对路径（桩：空串；真实 Unity 里是 &lt;project&gt;/Assets）。</summary>
        public static string dataPath = string.Empty;

        /// <summary>引擎版本号（形状桩：真实 Unity 在 Application 上，HybridCLR 安装器要读它）。</summary>
        public static string unityVersion = "6000.0.0f1";

        public static string productName = "AIFramework";

        /// <summary>
        /// 目标帧率（<b>追加桩</b>，T7-5 画质档位用）：真实 Unity 里是 <c>int</c> 的 get/set 属性，
        /// <c>-1</c>/<c>0</c> 都表示"交给平台/垂直同步决定"。
        /// <para>
        /// 这里追加成普通字段而不是属性：离线形状校验只关心"成员是否存在、可读可写"。
        /// 之所以必须改动本文件而不是另开一个文件，是因为 <c>Application</c> 是 <c>static class</c> 且未声明
        /// <c>partial</c>，跨文件无法补成员——这是本任务对既有桩唯一的一处内联追加。
        /// </para>
        /// </summary>
        public static int targetFrameRate;

        /// <summary>退出 Player（形状桩）：真实 Unity 里会结束当前播放进程。</summary>
        public static void Quit() { }

        /// <summary>带退出码退出 Player（形状桩）：真实 Unity 里 <c>exitCode</c> 作为进程返回码。</summary>
        public static void Quit(int exitCode) { }
    }

    public enum QueryTriggerInteraction
    {
        UseGlobal = 0,
        Ignore = 1,
        Collide = 2
    }

    public struct PhysicsScene
    {
        public int OverlapSphere(Vector3 position, float radius, Collider[] results, int layerMask, QueryTriggerInteraction queryTriggerInteraction) => 0;
    }

    public static class Physics
    {
        public static PhysicsScene defaultPhysicsScene => default;
        /// <summary>把 Transform 变更同步进物理世界（形状桩）。</summary>
        public static void SyncTransforms()
        {
        }

        public static int OverlapSphereNonAlloc(
            Vector3 position, float radius, Collider[] results, int layerMask, QueryTriggerInteraction queryTriggerInteraction)
        {
            return 0;
        }
    }

    // 与 Contracts.Ports.ILogger 撞名：适配层必须显式别名或全限定，否则 Unity 里就是 CS0104。
    public interface ILogger
    {
    }

    // 与 System.Random 撞名：局外随机必须显式写 System.Random。
    public static class Random
    {
        public static int Range(int minInclusive, int maxExclusive) { return minInclusive; }
    }

    public static class Debug
    {
        public static void Log(object message) { }

        public static void LogWarning(object message) { }

        public static void LogError(object message) { }

        public static void LogException(Exception exception) { }
    }

    /// <summary>Inspector 提示（形状桩）。</summary>
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class TooltipAttribute : Attribute
    {
        /// <summary>提示文本。</summary>
        public TooltipAttribute(string tooltip)
        {
        }
    }

    [AttributeUsage(AttributeTargets.Field)]
    public sealed class SerializeField : Attribute
    {
    }

    /// <summary>Inspector 分组标题（形状桩）：参数是一个字符串。</summary>
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class HeaderAttribute : Attribute
    {
        /// <summary>标题文本。</summary>
        public string header;

        public HeaderAttribute(string header)
        {
            this.header = header;
        }
    }

    /// <summary>添加到组件的菜单路径（形状桩）。</summary>
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class AddComponentMenu : Attribute
    {
        public AddComponentMenu(string menuName)
        {
        }
    }

    /// <summary>
    /// 动画曲线（形状桩）：<c>NumberCounter</c> 用它做数字滚动缓动。
    /// <para>桩只需能构造与赋值，不需要真的求值——形状校验不跑曲线。</para>
    /// </summary>
    public class AnimationCurve : Object
    {
        public AnimationCurve()
        {
        }

        public AnimationCurve(params Keyframe[] keys)
        {
        }

        /// <summary>按时间求值（桩：返回 0）。</summary>
        public float Evaluate(float time)
        {
            return 0f;
        }

        /// <summary>线性曲线（形状桩）。</summary>
        public static AnimationCurve Linear(float timeStart, float valueStart, float timeEnd, float valueEnd)
        {
            return new AnimationCurve();
        }

        /// <summary>常值曲线（形状桩）。</summary>
        public static AnimationCurve Constant(float timeStart, float timeEnd, float value)
        {
            return new AnimationCurve();
        }

        /// <summary>缓入缓出曲线（形状桩）。</summary>
        public static AnimationCurve EaseInOut(float timeStart, float valueStart, float timeEnd, float valueEnd)
        {
            return new AnimationCurve();
        }
    }

    /// <summary>关键帧（形状桩）。</summary>
    public struct Keyframe
    {
        public float time;
        public float value;

        public Keyframe(float time, float value)
        {
            this.time = time;
            this.value = value;
        }

        public Keyframe(float time, float value, float inTangent, float outTangent)
        {
            this.time = time;
            this.value = value;
        }
    }

    [AttributeUsage(AttributeTargets.Class)]
    public sealed class DisallowMultipleComponent : Attribute
    {
    }

    /// <summary>
    /// 引擎异常（形状桩）：真实 Unity 里由 <c>SceneManager.LoadScene</c> 等在"场景不在 Build Settings"时抛出。
    /// 桩只保证"类型存在、可被 catch、能读到 message"，不复制 Unity 的具体抛出点。
    /// </summary>
    public class UnityException : SystemException
    {
        public UnityException()
        {
        }

        public UnityException(string message)
            : base(message)
        {
        }

        public UnityException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }
}

// ---------------------------------------------------------------------------
// 追加段（T3-10 音频端口）：只补形状，不含任何混音/解码逻辑。
// 单独再开一个 namespace UnityEngine 块是刻意的——只追加，不改上文既有桩。
// ---------------------------------------------------------------------------
namespace UnityEngine
{
    /// <summary>
    /// Behaviour（形状桩）：Unity 真实层级为 Object → Component → Behaviour → MonoBehaviour。
    /// <para>既有的 <see cref="MonoBehaviour"/> 桩直接继承 <see cref="Component"/>（历史原因，未改动），
    /// 本类型只服务于新增的 <see cref="AudioSource"/> / <see cref="AudioListener"/> 这类"非可编程组件"。</para>
    /// </summary>
    public class Behaviour : Component
    {
        /// <summary>组件是否启用（桩：普通字段，真机上禁用会让组件停止接收回调）。</summary>
        public bool enabled = true;
    }

    /// <summary>
    /// 音频剪辑（形状桩）。真机上由导入的 wav/ogg 生成，无法从 <c>byte[]</c> 直接构造，
    /// 因此本桩只保证"类型存在、可被 <see cref="Resources.Load{T}(string)"/> 泛型约束接受"。
    /// </summary>
    public class AudioClip : Object
    {
        /// <summary>时长（秒）。</summary>
        public float length
        {
            get { return 0f; }
        }

        /// <summary>声道数。</summary>
        public int channels
        {
            get { return 1; }
        }

        /// <summary>采样率。</summary>
        public int frequency
        {
            get { return 44100; }
        }
    }

    /// <summary>
    /// 音频源（形状桩）。<b>桩里的 <see cref="isPlaying"/> 恒为 false</b>：
    /// 因此离线形状校验能证明"代码编译得过"，但**不能**证明并发音源计数正确——那需要真机。
    /// </summary>
    public class AudioSource : Behaviour
    {
        /// <summary>当前挂载的剪辑（真机默认 null）。</summary>
        public AudioClip? clip { get; set; }

        /// <summary>音量（0~1）。</summary>
        public float volume { get; set; } = 1f;

        /// <summary>音高。</summary>
        public float pitch { get; set; } = 1f;

        /// <summary>是否循环（BGM 用）。</summary>
        public bool loop { get; set; }

        /// <summary>是否唤醒即播（框架一律显式关闭，避免"没调用却出声"）。</summary>
        public bool playOnAwake { get; set; } = true;

        /// <summary>是否静音。</summary>
        public bool mute { get; set; }

        /// <summary>2D/3D 混合（0 = 纯 2D）。</summary>
        public float spatialBlend { get; set; }

        /// <summary>衰减起始距离。</summary>
        public float minDistance { get; set; } = 1f;

        /// <summary>衰减结束距离。</summary>
        public float maxDistance { get; set; } = 500f;

        /// <summary>是否正在播放（桩恒为 false）。</summary>
        public bool isPlaying
        {
            get { return false; }
        }

        /// <summary>播放当前 <see cref="clip"/>。</summary>
        public void Play()
        {
        }

        /// <summary>停止播放。</summary>
        public void Stop()
        {
        }

        /// <summary>暂停播放。</summary>
        public void Pause()
        {
        }

        /// <summary>叠加播放一次（不改变 <see cref="clip"/>）。</summary>
        public void PlayOneShot(AudioClip clip)
        {
        }

        /// <summary>按音量比例叠加播放一次。</summary>
        public void PlayOneShot(AudioClip clip, float volumeScale)
        {
        }
    }

    /// <summary>
    /// 音频监听器（形状桩）：场景里通常只有一个，<see cref="volume"/> 是全局总音量。
    /// 框架用它的静态音量承载 Master 通道，避免每条音源各乘一次 Master。
    /// </summary>
    public class AudioListener : Behaviour
    {
        /// <summary>全局音量（0~1）。</summary>
        public static float volume = 1f;

        /// <summary>全局暂停。</summary>
        public static bool pause;
    }

    /// <summary>音频设置（形状桩）：真机上只读，由平台/工程设置决定。</summary>
    public static class AudioSettings
    {
        /// <summary>输出采样率。</summary>
        public static int outputSampleRate
        {
            get { return 48000; }
        }
    }

    /// <summary>UnityEngine.JsonUtility 形状桩。</summary>
    public static class JsonUtility
    {
        public static string ToJson(object obj)
        {
            return "{}";
        }

        public static string ToJson(object obj, bool prettyPrint)
        {
            return "{}";
        }

        public static T FromJson<T>(string json)
        {
            return default!;
        }
    }
}
















