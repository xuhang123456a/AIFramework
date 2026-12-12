#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using AIFramework.Contracts.Meta;
using AIFramework.Contracts.Ports;

namespace AIFramework.Features.Tycoon
{
    /// <summary>
    /// 本切片专属子表入口（<c>TbTycoonBuilding</c>）。
    /// 表缺失或校验不过一律显式抛异常，禁止静默按空表继续——空表和"表没打进包"是两件事。
    /// 布局：小端 <c>[int32 rowCount]</c> + <c>rowCount × { int32 buildingId; int32 kind; int32 buildCost; int32 baseIncome; int32 maxLevel; }</c>，
    /// 单行 20 字节。
    /// </summary>
    public sealed class TycoonTables
    {
        private const string TableNameValue = "TbTycoonBuilding";

        /// <summary><see cref="TycoonBuildingKind"/> 的合法取值上界（含），越界即数据错误。</summary>
        private const int MaxKindValue = (int)TycoonBuildingKind.Restaurant;

        private readonly TycoonBuildingDef[] _rows;

        public TycoonTables(IBinaryTableLoader loader)
        {
            if (loader == null)
            {
                throw new ArgumentNullException(nameof(loader));
            }

            byte[]? payload = loader.Load(TableNameValue);
            if (payload == null)
            {
                throw new InvalidOperationException("模拟经营子表 '" + TableNameValue + "' 不存在，切片拒绝启用。");
            }

            _rows = Parse(payload);
        }

        /// <summary>子表行数；0 行是合法配置（空建筑表，什么都建不了），不是加载失败。</summary>
        public int Count
        {
            get { return _rows.Length; }
        }

        /// <summary>按行序取第 <paramref name="index"/> 行；越界抛 <see cref="ArgumentOutOfRangeException"/>。</summary>
        public TycoonBuildingDef Get(int index)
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

        /// <summary>按 buildingId 线性查找配置行；子表已保证 ID 唯一，找不到返回 <c>false</c>。</summary>
        public bool TryFind(int buildingId, out TycoonBuildingDef def)
        {
            for (int i = 0; i < _rows.Length; i++)
            {
                if (_rows[i].BuildingId == buildingId)
                {
                    def = _rows[i];
                    return true;
                }
            }

            def = default;
            return false;
        }

        private static TycoonBuildingDef[] Parse(byte[] payload)
        {
            TbTycoonBuildingRow[] rawRows = TbTycoonBuildingReader.Parse(payload);
            TycoonBuildingDef[] rows = new TycoonBuildingDef[rawRows.Length];
            HashSet<int> seenBuildingIds = new HashSet<int>();
            for (int i = 0; i < rawRows.Length; i++)
            {
                TbTycoonBuildingRow raw = rawRows[i];
                int buildingId = raw.BuildingId;
                int kindValue = raw.Kind;
                int buildCost = raw.BuildCost;
                int baseIncome = raw.BaseIncome;
                int maxLevel = raw.MaxLevel;

                if (!seenBuildingIds.Add(buildingId))
                {
                    throw new InvalidDataException("模拟经营子表 buildingId 重复：" + buildingId + "。");
                }

                if (kindValue < 0 || kindValue > MaxKindValue)
                {
                    throw new InvalidDataException(
                        "模拟经营子表 kind 越界（合法 0.." + MaxKindValue + "），buildingId " + buildingId + " 实际为 " + kindValue + "。");
                }

                if (buildCost < 0)
                {
                    throw new InvalidDataException(
                        "模拟经营子表 buildCost 不能为负，buildingId " + buildingId + " 实际为 " + buildCost + "。");
                }

                if (baseIncome < 0)
                {
                    throw new InvalidDataException(
                        "模拟经营子表 baseIncome 不能为负，buildingId " + buildingId + " 实际为 " + baseIncome + "。");
                }

                if (maxLevel < 1)
                {
                    throw new InvalidDataException(
                        "模拟经营子表 maxLevel 必须大于等于 1，buildingId " + buildingId + " 实际为 " + maxLevel + "。");
                }

                rows[i] = new TycoonBuildingDef(buildingId, (TycoonBuildingKind)kindValue, buildCost, baseIncome, maxLevel);
            }

            return rows;
        }
    }
}
