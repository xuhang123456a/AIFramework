#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AIFramework.Contracts.Ports;
using AIFramework.Features.DailySignIn;

namespace AIFramework.Adapters.Unity
{
    /// <summary>
    /// 无头签到视图：只把"渲染了多少格"记进日志，并把最近一次渲染结果留成快照，
    /// 供控制台打印与自动化断言使用。<b>它不是 UI 实现</b>——真机 UI 由 <c>ISignInView</c> 的
    /// 生成式实现（<c>SignInViewBinder</c>）接，本类只在没有 UI 的场景里占位。
    /// </summary>
    public sealed class NullSignInView : ISignInView
    {
        /// <summary>日志端口；视图自己不打 <c>Debug.Log</c>，一律走注入的端口，保持可替换。</summary>
        private readonly ILogger _logger;

        /// <summary>最近一次渲染结果；初值为空列表，调用方无需判空。</summary>
        private IReadOnlyList<SignInSlotViewData> _lastRendered = Array.Empty<SignInSlotViewData>();

        /// <summary>以日志端口构造。</summary>
        /// <param name="logger">日志端口。</param>
        /// <exception cref="ArgumentNullException"><paramref name="logger"/> 为 <c>null</c>。</exception>
        public NullSignInView(ILogger logger)
        {
            if (logger == null)
            {
                throw new ArgumentNullException(nameof(logger));
            }

            _logger = logger;
        }

        /// <inheritdoc />
        public event Action? OnClaimClicked;

        /// <inheritdoc />
        public event Action<int>? OnRetroactiveClicked;

        /// <summary>最近一次渲染的快照。<b>为什么留一份</b>：无头视图没有界面可看，
        /// 演示与断言只能从视图侧取回实际渲染出来的数据（Console 侧同名实现也是这么做的）。</summary>
        public IReadOnlyList<SignInSlotViewData> LastRendered
        {
            get { return _lastRendered; }
        }

        /// <inheritdoc />
        /// <remarks>不判空、不改数据：Presenter 每次 <c>Refresh</c> 都新建列表且之后不再改动它，因此直接存引用是安全的。</remarks>
        /// <exception cref="ArgumentNullException"><paramref name="slots"/> 为 <c>null</c>。</exception>
        public void RenderSlots(IReadOnlyList<SignInSlotViewData> slots)
        {
            if (slots == null)
            {
                throw new ArgumentNullException(nameof(slots));
            }

            _lastRendered = slots;
            _logger.Info("[SignIn] 渲染格子数=" + slots.Count);
        }

        /// <summary>模拟点击"领取"（无头场景没有按钮，演示与测试靠它驱动）。</summary>
        public void SimulateClaimClicked()
        {
            Action? handler = OnClaimClicked;
            if (handler != null)
            {
                handler();
            }
        }

        /// <summary>模拟点击某一格的"补签"。参数为 1..7 的格子序号，Presenter 会换算成绝对天序号。</summary>
        /// <param name="dayIndexOrSlotIndex">格子序号（1..7）。</param>
        public void SimulateRetroactiveClicked(int dayIndexOrSlotIndex)
        {
            Action<int>? handler = OnRetroactiveClicked;
            if (handler != null)
            {
                handler(dayIndexOrSlotIndex);
            }
        }
    }

    /// <summary>
    /// StreamingAssets 子表加载器：把表名映射成 <c>&lt;relativeDirectory&gt;/&lt;tableName&gt;.bin</c> 再交给资源端口。
    /// <para>
    /// <b>缺表返回 <c>null</c> 而不是抛异常</b>：这是 <see cref="IBinaryTableLoader"/> 的契约——
    /// 缺表由切片显式判定失败（签到切片会抛 <c>InvalidOperationException</c>），
    /// 适配层既不能替它决定"用空表继续"，也不能自己造一张假表。
    /// </para>
    /// </summary>
    internal sealed class UnityStreamingAssetsTableLoader : IBinaryTableLoader, IAsyncBinaryTableLoader
    {
        /// <summary>子表文件后缀（约定 <c>.bin</c>，与 Luban cs-bin 导出一致）。</summary>
        private const string TableFileExtension = ".bin";

        /// <summary>资源端口。</summary>
        private readonly IAssetLoader _assets;
        private readonly IAsyncAssetLoader? _asyncAssets;

        /// <summary>子目录前缀（不含首尾斜杠）；空串表示直接放在 StreamingAssets 根。</summary>
        private readonly string _relativeDirectory;

        /// <summary>注入资源端口与子目录。</summary>
        /// <param name="assets">资源端口。</param>
        /// <param name="relativeDirectory">子目录，可为空串。</param>
        /// <exception cref="ArgumentNullException"><paramref name="assets"/> 为 <c>null</c>。</exception>
        public UnityStreamingAssetsTableLoader(IAssetLoader assets, string relativeDirectory)
            : this(assets, assets as IAsyncAssetLoader, relativeDirectory)
        {
        }

        /// <summary>注入同步与异步资源端口与子目录。</summary>
        public UnityStreamingAssetsTableLoader(
            IAssetLoader assets,
            IAsyncAssetLoader? asyncAssets,
            string relativeDirectory)
        {
            if (assets == null)
            {
                throw new ArgumentNullException(nameof(assets));
            }

            _assets = assets;
            _asyncAssets = asyncAssets ?? (assets as IAsyncAssetLoader);
            _relativeDirectory = relativeDirectory ?? string.Empty;
        }

        /// <inheritdoc />
        public byte[]? Load(string tableName)
        {
            if (tableName == null)
            {
                throw new ArgumentNullException(nameof(tableName));
            }

            string fileName = tableName + TableFileExtension;
            string key = _relativeDirectory.Length == 0
                ? fileName
                : _relativeDirectory + "/" + fileName;

            if (!_assets.Exists(key))
            {
                return null;
            }

            return _assets.LoadBytes(key);
        }

        /// <inheritdoc />
        public async Task<byte[]?> LoadAsync(string tableName, CancellationToken cancellationToken = default)
        {
            if (tableName == null)
            {
                throw new ArgumentNullException(nameof(tableName));
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (_asyncAssets == null)
            {
                return Load(tableName);
            }

            string fileName = tableName + TableFileExtension;
            string key = _relativeDirectory.Length == 0
                ? fileName
                : _relativeDirectory + "/" + fileName;

            if (!await _asyncAssets.ExistsAsync(key, cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            return await _asyncAssets.LoadBytesAsync(key, cancellationToken).ConfigureAwait(false);
        }
    }
}
