#nullable enable
using AIFramework.Features.Gacha;
using UnityEngine;

namespace AIFramework.Adapters.Unity.Lobby
{
    /// <summary>
    /// 抽卡场景控制器：从常驻 <see cref="AIFrameworkApp"/> 借用宿主 → 用 <see cref="GachaHud"/> 当视图装配 Presenter。
    /// <para>
    /// <see cref="GachaHandler"/> 已由宿主模块系统统一注册，场景往返不会重复注册总线。
    /// </para>
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class GachaPanelController : MonoBehaviour
    {
        /// <summary>抽卡面板皮肤（Presenter 的视图）。</summary>
        [SerializeField] private GachaHud hud = null!;

        /// <summary>共享宿主引用；销毁时仅置空，不释放全局宿主。</summary>
        private AIFrameworkUnityHost? _host;

        /// <summary>面板大脑；子表缺失时为 <c>null</c>（面板保持占位文案，不崩）。</summary>
        private GachaPresenter? _presenter;

        private void Awake()
        {
            AIFrameworkUnityHost host = AIFrameworkApp.EnsureHost();
            _host = host;

            if (hud == null)
            {
                host.Log.Error("[Gacha] 控制器未挂 GachaHud，抽卡面板不装配。");
                return;
            }

            if (!host.GachaAvailable)
            {
                _presenter = null;
                host.Log.Error("[Gacha] 抽卡切片未装配（子表 TbGachaPool 缺失或损坏），面板已禁用。");
                return;
            }

            _presenter = new GachaPresenter(host.Bus, host.Gacha, hud);
        }

        private void Start()
        {
            _presenter?.Refresh();
        }

        private void OnDestroy()
        {
            _presenter = null;
            _host = null;
        }
    }
}
