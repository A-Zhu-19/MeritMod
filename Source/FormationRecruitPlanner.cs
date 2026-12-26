using System;
using System.Collections.Generic;

namespace MeritMod.Core.Formations
{
    /// <summary>
    /// 真实村庄募兵的纯匹配：当前村庄实际非空志愿者槽位作为候选，按编制各行缺口容量分配；
    /// 候选只能进入其可升级到达的目标行，不会凭空生成任何兵种。独立于游戏程序集，便于离线回归。
    /// </summary>
    public static class FormationRecruitPlanner
    {
        /// <summary>
        /// 返回每个候选被分配到的编制槽位行下标；-1 表示未选中。至多选 maxCount 人。
        /// 使用带容量的二分匹配（Kuhn 增广路）：共享升级前置的候选可以尽量填满不同目标行，
        /// 候选人顺序 / 槽位行顺序保证结果确定。
        /// </summary>
        public static int[] AssignCandidates(int[] rowGaps, IList<string> candidateTroopIds,
            IList<string> slotTroopIds, Func<string, string, bool> canReach, int maxCount)
        {
            int candidateCount = candidateTroopIds != null ? candidateTroopIds.Count : 0;
            var result = new int[candidateCount];
            for (int i = 0; i < candidateCount; i++) result[i] = -1;
            int slotCount = slotTroopIds != null ? slotTroopIds.Count : 0;
            if (rowGaps == null || slotTroopIds == null || canReach == null || maxCount <= 0
                || candidateCount == 0 || slotCount == 0 || rowGaps.Length != slotCount)
                return result;

            // 每个槽位行按缺口展开成若干席位；容量不超过 maxCount，避免无意义的巨型匹配。
            var seats = new List<int>();
            for (int s = 0; s < slotCount; s++)
            {
                int cap = Math.Min(Math.Max(0, rowGaps[s]), maxCount);
                for (int k = 0; k < cap; k++) seats.Add(s);
            }
            int seatCount = seats.Count;
            if (seatCount == 0) return result;

            var seatOwner = new int[seatCount];
            for (int i = 0; i < seatCount; i++) seatOwner[i] = -1;
            var seen = new bool[seatCount];

            bool TrySeat(int candidate)
            {
                string candidateId = candidateTroopIds[candidate] ?? "";
                for (int seat = 0; seat < seatCount; seat++)
                {
                    if (seen[seat]) continue;
                    string slotId = slotTroopIds[seats[seat]] ?? "";
                    bool ok;
                    try { ok = canReach(candidateId, slotId); } catch { ok = false; }
                    if (!ok) continue;
                    seen[seat] = true;
                    int owner = seatOwner[seat];
                    if (owner < 0 || TrySeat(owner))
                    {
                        seatOwner[seat] = candidate;
                        return true;
                    }
                }
                return false;
            }

            int assigned = 0;
            for (int c = 0; c < candidateCount && assigned < maxCount; c++)
            {
                for (int i = 0; i < seatCount; i++) seen[i] = false;
                if (TrySeat(c)) assigned++;
            }
            for (int seat = 0; seat < seatCount; seat++)
            {
                int owner = seatOwner[seat];
                if (owner >= 0) result[owner] = seats[seat];
            }
            return result;
        }
    }
}
