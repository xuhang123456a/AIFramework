#nullable enable
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Gameplay.Turn;
using AIFramework.Contracts.Ports;
using AIFramework.Core.Gameplay;

namespace AIFramework.Adapters.Console
{
    /// <summary>
    /// "卡带巡礼"：通过开放式 <see cref="GameplaySessionHost"/> 与 <see cref="GameplayCartridgeId"/>
    /// 无头跑一遍扫雷卡带，验证统一会话契约与开放注册工厂。
    /// </summary>
    internal static class CartridgeShowcase
    {
        /// <summary>无头运行扫雷卡带并打印状态。</summary>
        public static void Run(IIOWriter writer, GameplaySessionHost? host = null)
        {
            GameplaySessionHost activeHost = host ?? new GameplaySessionHost(
                new DemoKernelFactory(new MockSpatialWorld(), DemoKernelFactory.DefaultPhases()));

            RunMineSweeper(writer, activeHost);
        }

        private static void RunMineSweeper(IIOWriter writer, GameplaySessionHost host)
        {
            if (host.HasActiveSession)
            {
                host.Release();
            }

            IGameplaySession session = host.Begin(
                new GameplayCartridgeId("MineSweeper"),
                new GameplayInitData(levelId: 1, randomSeed: 20261120, unitCount: 0));
            var view = (IMineSweeperReadView)session;
            var input = (IMineSweeperInput)session;

            input.TryInitializeBoard();
            session.Step(1f / 60f);

            writer.WriteLine("[MineSweeper] 棋盘=" + view.Rows + "x" + view.Cols
                + " 雷数=" + view.MineCount
                + " 已翻=" + view.RevealedSafeCount + "/" + view.TotalSafeCount
                + " 通关=" + view.IsCleared);
            host.Release();
        }
    }
}
