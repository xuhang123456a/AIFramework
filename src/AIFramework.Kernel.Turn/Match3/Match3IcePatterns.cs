#nullable enable
using System;

namespace AIFramework.Kernel.Turn.Match3
{
    /// <summary>
    /// 覆冰关卡的冰层模板生成器：把「难度档」翻译成一张 <c>Width*Height</c> 的冰层表。
    /// <para>
    /// <b>为什么模板要单独成文件而不是塞进 <see cref="Match3World"/> 的常量</b>：
    /// 冰的分布是<b>关卡设计</b>问题，不是规则问题。真实项目里它会由配置表（TbMatch3Level）下发；
    /// 现在先用纯算术模板占位，等配置表接进来时只需把 <see cref="Build"/> 换成查表，
    /// 内核其余代码一行都不用改。这也是「规则与内容分离」的最小落点。
    /// </para>
    /// <para>
    /// <b>为什么用对称模板而不是随机撒冰</b>：随机撒会产出不可复现的难度，且容易撒出"整行冰封"的
    /// 无法开局局面；对称模板可复现、可读、可预期，也便于玩家一眼看出"哪里是硬骨头"。
    /// </para>
    /// <para>
    /// 本类是纯算术、零分配（除返回的模板数组），可在无头环境批量跑。
    /// </para>
    /// </summary>
    public static class Match3IcePatterns
    {
        /// <summary>支持的难度档数（与 <see cref="Match3World"/> 的 <c>IceTierCount</c> 对齐）。</summary>
        public const int TierCount = 3;

        /// <summary>
        /// 按难度档生成冰层模板。
        /// <list type="bullet">
        /// <item>0 档：无冰（保持老关卡的纯消除手感）。</item>
        /// <item>1 档：底部两行各一格冰，共 4 格（新手关：需要剥两轮）。</item>
        /// <item>2 档：底部两行整行 + 中间两个孤岛，共 20 格（硬关：必须规划破冰顺序）。</item>
        /// </list>
        /// </summary>
        /// <param name="tier">难度档，超出范围会被夹到合法区间。</param>
        /// <returns>行优先的冰层数组，长度 = <c>width*height</c>。</returns>
        public static int[] Build(int tier)
        {
            return Build(tier, Match3Board.DefaultWidth, Match3Board.DefaultHeight);
        }

        /// <summary>按难度档与棋盘尺寸生成冰层模板（尺寸可变，便于测试与后续大棋盘关卡）。</summary>
        /// <param name="tier">难度档，超出范围会被夹到合法区间。</param>
        /// <param name="width">棋盘宽。</param>
        /// <param name="height">棋盘高。</param>
        /// <returns>行优先的冰层数组，长度 = <c>width*height</c>。</returns>
        /// <exception cref="ArgumentOutOfRangeException">尺寸非正。</exception>
        public static int[] Build(int tier, int width, int height)
        {
            if (width <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(width), "棋盘宽必须为正。");
            }

            if (height <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(height), "棋盘高必须为正。");
            }

            int clampedTier = tier < 0 ? 0 : (tier >= TierCount ? TierCount - 1 : tier);
            int[] pattern = new int[width * height];

            if (clampedTier == 0)
            {
                return pattern;
            }

            if (clampedTier == 1)
            {
                // 底部两行的两个对称位置各铺一层冰：够玩家感知到"这格要剥两次"，又不会卡住开局。
                int firstRow = height > 1 ? height - 2 : 0;
                int lastRow = height - 1;
                int leftColumn = width / 2 - 1;
                int rightColumn = width / 2;

                SetLayer(pattern, width, height, leftColumn, firstRow, 1);
                SetLayer(pattern, width, height, rightColumn, firstRow, 1);
                SetLayer(pattern, width, height, leftColumn, lastRow, 1);
                SetLayer(pattern, width, height, rightColumn, lastRow, 1);
                return pattern;
            }

            // 2 档：底部两行整行各两层冰 + 中间两个孤岛各一层冰。
            int bottom = height - 1;
            int bottomAbove = height > 1 ? height - 2 : 0;
            for (int x = 0; x < width; x++)
            {
                SetLayer(pattern, width, height, x, bottom, 2);
                SetLayer(pattern, width, height, x, bottomAbove, 2);
            }

            int middleRow = height / 2;
            SetLayer(pattern, width, height, width / 3, middleRow, 1);
            SetLayer(pattern, width, height, (width * 2) / 3, middleRow, 1);

            return pattern;
        }

        /// <summary>把 (x,y) 的冰层设为 <paramref name="layers"/>；坐标越界时静默忽略（模板可能比棋盘大）。</summary>
        private static void SetLayer(int[] pattern, int width, int height, int x, int y, int layers)
        {
            if (x < 0 || x >= width || y < 0 || y >= height)
            {
                return;
            }

            pattern[(y * width) + x] = layers;
        }
    }
}
