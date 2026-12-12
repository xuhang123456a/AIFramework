#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using AIFramework.Contracts.Ports;

namespace AIFramework.Features.IdleTycoon
{
    /// <summary>
    /// 本切片专属子表入口（<c>TbBuilding</c>）。
    /// 表缺失或校验不过一律显式抛异常，禁止静默按空表继续——空表和"表没打进包"是两件事。
    /// 布局（Phase 1 夹具）：小端 <c>[int32 rowCount]</c> + <c>rowCount × { int32 buildingId; int32 baseIncome; int32 upgradeCost; int32 maxLevel; }</c>，单行 16 字节。
    /// </summary>
    public sealed class IdleTables
    {
        private const string TableNameValue = "TbBuilding";

        private readonly BuildingDef[] _rows;

        public IdleTables(IBinaryTableLoader loader)
        {
            if (loader == null)
            {
                throw new ArgumentNullException(nameof(loader));
            }

            byte[]? payload = loader.Load(TableNameValue);
            if (payload == null)
            {
                throw new InvalidOperationException("放置经营子表 '" + TableNameValue + "' 不存在，切片拒绝启用。");
            }

            _rows = Parse(payload);
        }

        /// <summary>子表行数；0 行是合法配置（空建筑表），不是加载失败。</summary>
        public int Count
        {
            get { return _rows.Length; }
        }

        /// <summary>按行序取第 <paramref name="index"/> 行；越界抛 <see cref="ArgumentOutOfRangeException"/>。</summary>
        public BuildingDef Get(int index)
        {
            if (index < 0 || index >= _rows.Length)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(index),
                    index,
                    "建筑行下标必须落在 0.." + (_rows.Length - 1) + " 之间。");
            }

            return _rows[index];
        }

        private static BuildingDef[] Parse(byte[] payload)
        {
            TbBuildingRow[] rawRows = TbBuildingReader.Parse(payload);
            BuildingDef[] rows = new BuildingDef[rawRows.Length];
            HashSet<int> seenBuildingIds = new HashSet<int>();
            for (int i = 0; i < rawRows.Length; i++)
            {
                TbBuildingRow raw = rawRows[i];
                int buildingId = raw.BuildingId;
                int baseIncome = raw.BaseIncome;
                int upgradeCost = raw.UpgradeCost;
                int maxLevel = raw.MaxLevel;

                if (!seenBuildingIds.Add(buildingId))
                {
                    throw new InvalidDataException("放置经营子表 buildingId 重复：" + buildingId + "。");
                }

                if (baseIncome <= 0)
                {
                    throw new InvalidDataException(
                        "放置经营子表 baseIncome 必须大于 0，buildingId " + buildingId + " 实际为 " + baseIncome + "。");
                }

                if (upgradeCost < 0)
                {
                    throw new InvalidDataException(
                        "放置经营子表 upgradeCost 不能为负，buildingId " + buildingId + " 实际为 " + upgradeCost + "。");
                }

                if (maxLevel <= 0)
                {
                    throw new InvalidDataException(
                        "放置经营子表 maxLevel 必须大于 0，buildingId " + buildingId + " 实际为 " + maxLevel + "。");
                }

                rows[i] = new BuildingDef(buildingId, baseIncome, upgradeCost, maxLevel);
            }

            return rows;
        }
    }
}
