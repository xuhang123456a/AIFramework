#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using AIFramework.Adapters.Unity.Assets;
using UnityEngine;
using UnityEngine.SceneManagement;
// 注意：Unity 自己有一个 UnityEngine.ILogger（形状桩里特意保留了同名接口），
// 一旦同时 using 两个命名空间，裸写 ILogger 就会撞成 CS0104；这里用别名把归属钉死。
using ILogger = AIFramework.Contracts.Ports.ILogger;

namespace AIFramework.Adapters.Unity.Scene
{
    /// <summary>
    /// 场景切换器：把 Unity 的同步/异步场景加载收成"有返回值、不抛异常"的统一入口。
    /// <para>
    /// <b>职责边界（场景切换纪律）</b>：
    /// <list type="bullet">
    /// <item>本类<b>不持有宿主</b>（<c>AIFrameworkUnityHost</c>）、<b>不注册总线</b>、不引用任何切片；
    /// 它只负责切换场景。</item>
    /// <item>跨场景宿主由常驻容器 <see cref="AIFrameworkApp"/>（<c>DontDestroyOnLoad</c>）统一持有与释放；
    /// 各场景控制器在 <c>Awake</c> 里通过 <see cref="AIFrameworkApp.EnsureHost"/> 借用宿主，
    /// 在 <c>OnDestroy</c> 里只清理本场景的局内会话与 UI 绑定，严禁销毁共享宿主。</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>为什么失败不抛异常</b>：场景没进 Build Settings 属于<b>部署/配置问题</b>，不是程序逻辑错误。
    /// 让异常从 <c>Start</c> 里冒出来会直接打断启动流程，且调用方无从补救；这里统一
    /// catch <see cref="UnityException"/> → 记日志 → 返回 <c>false</c>，把"要不要兜底"的决定权交回调用方。
    /// </para>
    /// <para>
    /// <b>同步与异步</b>：<see cref="Load(string)"/> 用于轻量同步切换；
    /// <see cref="LoadAsync(string, Action{float}?, CancellationToken)"/> 通过当前 YooAsset 包加载，
    /// 只有编辑器直接调试单个场景时使用 SceneManager。
    /// </para>
    /// </summary>
    public sealed class UnitySceneDirector
    {
        /// <summary>日志端口；未注入时为 <c>null</c>，此时静默执行（单元测试与纯形状校验里不希望刷日志）。</summary>
        private readonly ILogger? _logger;

        /// <summary>
        /// 最近一次<b>成功</b>加载的场景名；从未加载过时为空串（不是 <c>null</c>，调用方无需判空）。
        /// <b>为什么不直接在 getter 里取活动场景名</b>：那样"本类是否加载过场景"这个状态就丢了，
        /// <c>Reload</c> 也无法区分"没加载过（忽略）"和"加载过（重载）"。
        /// </summary>
        private string _currentSceneName = string.Empty;

        /// <summary>创建场景切换器。</summary>
        /// <param name="logger">
        /// 日志端口，可省略。<b>为什么允许 <c>null</c></b>：本类要能在没有宿主的启动场景里被 new 出来，
        /// 而宿主是日志端口的装配者；此时"没有日志"是合法状态，不是错误。
        /// </param>
        public UnitySceneDirector(ILogger? logger = null)
        {
            _logger = logger;
        }

        /// <summary>最近一次成功加载的场景名；从未加载过时为 <see cref="string.Empty"/>。</summary>
        public string CurrentSceneName
        {
            get { return _currentSceneName; }
        }

        /// <summary>
        /// 按场景名同步加载。<b>只有在 Build Settings 里存在的场景才能加载成功。</b>
        /// <para>
        /// 三种"返回 false 但不算错误"的情况：场景名为空、目标场景<b>已经是当前场景</b>（重复加载要跳过）、
        /// 场景不在 Build Settings（Unity 抛 <see cref="UnityException"/>，这里吃掉并记日志）。
        /// </para>
        /// </summary>
        /// <param name="sceneName">场景名，<b>不带</b> <c>.unity</c> 后缀，且必须与 Build Settings 列表中的文件名一致。</param>
        /// <returns>是否真的发生了切换。</returns>
        public bool Load(string sceneName)
        {
            if (string.IsNullOrEmpty(sceneName))
            {
                LogError("场景名为空，已跳过加载。");
                return false;
            }

            // 同场景重复 LoadScene 会触发一次完整的场景重建（对象全销毁再重建、宿主来回 Dispose/Initialize），
            // 属于纯粹的性能浪费与状态抖动，所以先比对活动场景名。
            string activeSceneName = SceneManager.GetActiveScene().name;
            if (string.Equals(activeSceneName, sceneName, StringComparison.Ordinal))
            {
                LogInfo("目标场景就是当前场景，跳过重复加载：" + sceneName);
                return false;
            }

            if (UnityAssetRuntime.UseYooAsset)
            {
                if (!UnityAssetRuntime.LoadSceneSync(sceneName))
                {
                    LogError("YooAsset 场景加载失败 " + sceneName);
                    return false;
                }
                _currentSceneName = sceneName;
                return true;
            }

            // Player 在场景缺失时可能只记录错误并正常返回，不能据此宣告切换成功。
            if (!Application.CanStreamedLevelBeLoaded(sceneName))
            {
                LogError("场景未内置且未加载对应资源包：" + sceneName);
                return false;
            }

            try
            {
                SceneManager.LoadScene(sceneName);
            }
            catch (UnityException exception)
            {
                // Unity 在"场景不在 Build Settings / AssetBundle 未加载"时抛的就是这个类型；
                // 这里必须吃掉：异常逃到 MonoBehaviour.Start 会打断整个启动流程。
                LogError("场景加载失败（" + sceneName + " 可能不在 Build Settings 里）：" + exception.Message);
                return false;
            }
            catch (ArgumentException exception)
            {
                // 兜底网：UnityException 与 ArgumentException 是兄弟类型（互不捕获），
                // 个别 Unity 版本会把"场景不在 Build Settings"报成 ArgumentException。
                // 契约的真正要求是"不要把异常抛给调用方"，所以这里一并吃掉。
                LogError("场景名不合法或未进 Build Settings（" + sceneName + "）：" + exception.Message);
                return false;
            }

            _currentSceneName = sceneName;
            LogInfo("已切换到场景：" + sceneName + "（原场景："
                + (activeSceneName.Length == 0 ? "<未命名>" : activeSceneName) + "）");
            return true;
        }

        /// <summary>异步加载场景：启用 YooAsset 时仅从当前清单加载。</summary>
        public Task<bool> LoadAsync(string sceneName)
        {
            return LoadAsync(sceneName, null, CancellationToken.None);
        }

        /// <summary>异步加载场景并上报进度（0..1），避免同步切换重场景时卡死主线程导致 LoadingOverlay 无法刷新。</summary>
        public async Task<bool> LoadAsync(string sceneName, Action<float>? onProgress, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(sceneName))
            {
                LogError("场景名为空，已跳过加载。");
                return false;
            }

            string activeSceneName = SceneManager.GetActiveScene().name;
            if (string.Equals(activeSceneName, sceneName, StringComparison.Ordinal))
            {
                LogInfo("目标场景就是当前场景，跳过重复加载：" + sceneName);
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            onProgress?.Invoke(0f);

            if (await UnityAssetRuntime.TryLoadSceneViaYooAssetAsync(sceneName, LoadSceneMode.Single))
            {
                onProgress?.Invoke(1f);
                _currentSceneName = sceneName;
                LogInfo("已通过 YooAsset 切换到场景：" + sceneName + "（原场景："
                    + (activeSceneName.Length == 0 ? "<未命名>" : activeSceneName) + "）");
                return true;
            }

            if (UnityAssetRuntime.UseYooAsset)
            {
                LogError("YooAsset 场景加载失败 " + sceneName);
                return false;
            }

            AsyncOperation? operation;
            try
            {
                operation = SceneManager.LoadSceneAsync(sceneName, LoadSceneMode.Single);
            }
            catch (UnityException exception)
            {
                LogError("异步场景加载失败（" + sceneName + " 可能不在 Build Settings 里）：" + exception.Message);
                return false;
            }
            catch (ArgumentException exception)
            {
                LogError("异步场景名不合法或未进 Build Settings（" + sceneName + "）：" + exception.Message);
                return false;
            }

            if (operation == null)
            {
                LogError("异步场景加载返回 null（" + sceneName + " 可能不在 Build Settings 里）。");
                return false;
            }

            if (!operation.isDone)
            {
                var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Action<AsyncOperation>? handler = null;
                handler = _ =>
                {
                    operation.completed -= handler;
                    tcs.TrySetResult(true);
                };
                operation.completed += handler;
                if (operation.isDone)
                {
                    operation.completed -= handler;
                    tcs.TrySetResult(true);
                }

                try
                {
                    using (cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken)))
                    {
                        await tcs.Task;
                    }
                }
                finally
                {
                    operation.completed -= handler;
                }
            }

            onProgress?.Invoke(1f);
            _currentSceneName = sceneName;
            LogInfo("已异步切换到场景：" + sceneName + "（原场景："
                + (activeSceneName.Length == 0 ? "<未命名>" : activeSceneName) + "）");
            return true;
        }

        /// <summary>
        /// 重载当前场景（把当前场景重新装载一遍，用于"回到本场景初始状态"）。
        /// <b>没有当前场景时什么也不做</b>——启动场景刚起来就调用它属于调用方的时序错误，
        /// 但没必要为此抛异常把调用方搞崩。
        /// </summary>
        public void Reload()
        {
            string sceneName = _currentSceneName;
            if (sceneName.Length == 0)
            {
                LogInfo("还没有成功加载过任何场景，忽略重载请求。");
                return;
            }

            if (UnityAssetRuntime.UseYooAsset)
            {
                if (!UnityAssetRuntime.LoadSceneSync(sceneName))
                    LogError("YooAsset 场景重载失败 " + sceneName);
                return;
            }

            try
            {
                SceneManager.LoadScene(sceneName);
            }
            catch (UnityException exception)
            {
                LogError("场景重载失败（" + sceneName + "）：" + exception.Message);
                return;
            }
            catch (ArgumentException exception)
            {
                // 与 Load 同样的兜底理由：重载失败也不允许把异常抛给调用方。
                LogError("场景重载失败，场景名不合法或已不在 Build Settings（" + sceneName + "）：" + exception.Message);
                return;
            }

            LogInfo("已重载场景：" + sceneName);
        }

        /// <summary>信息日志；端口未注入时静默丢弃。</summary>
        /// <param name="message">日志内容。</param>
        private void LogInfo(string message)
        {
            _logger?.Info(message);
        }

        /// <summary>错误日志；端口未注入时静默丢弃。</summary>
        /// <param name="message">日志内容。</param>
        private void LogError(string message)
        {
            _logger?.Error(message);
        }
    }
}
