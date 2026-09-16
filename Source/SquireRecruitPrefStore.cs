using System;
using System.Collections.Generic;

namespace MeritMod.Core
{
    /// <summary>
    /// 「自动募兵 · 兵种与比例」设置的**存取层**（募兵扩展 · 阶段 1）。
    ///
    /// ⚠️⚠️ **本类是下一步唯一的改动点**：
    ///   本轮是**纯内存字典**（重启游戏即清空），刻意如此 —— 阶段 1 的 UI 半边不许碰任何既有 .cs，
    ///   也不许动存档字段。下一步只需把 `Get` / `Set` 的内部实现换成读写
    ///   `SquireInfo.RecruitPrefs`（**扁平 `List<string>`，元素 `"troopId|weight"`**，
    ///   照 `SquireInfo.RaidQueueIds` 的写法）即可，
    ///   **面板 VM（`SquireRecruitPrefPanelVM`）与 Manager（`SquireRecruitPrefPanelManager`）一行都不用改**。
    ///
    ///   换实现时的两条附带事项（写在这里防止遗忘）：
    ///     ① `SquireManager.EnsureDefaults()` 里补 `if (RecruitPrefs == null) RecruitPrefs = new List&lt;string&gt;();`
    ///        —— 老档 JSON 没这个键 ⇒ 反序列化后为 null ⇒ 不补就是 NRE。
    ///     ② 只需在 `SquireInfo` 上加字段，**存档进出自动生效**（`SquireManager.SaveToStrings` 已把整个
    ///        `SquireInfo` JSON 化），`MeritCampaignBehavior` 一行都不用动。
    ///
    /// 约定：
    ///   · key   = 兵种 `CharacterObject.StringId`
    ///   · value = **正整数权重**（相对值，不要求合计 100；面板上显示成「权重 N」）
    ///   · 一个侍从一份，键 = `SquireInfo.HeroStringId`
    /// </summary>
    internal static class SquireRecruitPrefStore
    {
        /// <summary>权重下限（权重恒为正整数，0 会让「按比例挑」除零）</summary>
        public const int MinWeight = 1;
        /// <summary>权重上限（只作防呆，不参与算法）</summary>
        public const int MaxWeight = 99;

        /// <summary>本轮：进程内存字典（**临时**，重启即清空）</summary>
        private static readonly Dictionary<string, List<KeyValuePair<string, int>>> _memory =
            new Dictionary<string, List<KeyValuePair<string, int>>>(StringComparer.Ordinal);

        /// <summary>
        /// 取该侍从的设置。**返回的是副本** —— 调用方可以随便改，改完必须自己调 `Set` 才生效。
        /// 顺序 = 玩家在面板里加入的顺序（下一步要落进扁平 List 时，这个顺序就是存档顺序）。
        /// </summary>
        public static List<KeyValuePair<string, int>> Get(string squireHeroId)
        {
            var result = new List<KeyValuePair<string, int>>();
            try
            {
                if (string.IsNullOrEmpty(squireHeroId)) return result;

                List<KeyValuePair<string, int>> src;
                if (!_memory.TryGetValue(squireHeroId, out src) || src == null) return result;

                for (int i = 0; i < src.Count; i++)
                {
                    string id = src[i].Key;
                    if (string.IsNullOrEmpty(id)) continue;
                    result.Add(new KeyValuePair<string, int>(id, ClampWeight(src[i].Value)));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPrefStore.Get异常", ex);
            }
            return result;
        }

        /// <summary>
        /// 写入该侍从的设置。内部会**去重（同兵种保留第一次出现的权重）、裁掉空 id、把权重夹进 [MinWeight, MaxWeight]**，
        /// 所以调用方不必自己校验。
        /// </summary>
        public static void Set(string squireHeroId, List<KeyValuePair<string, int>> prefs)
        {
            try
            {
                if (string.IsNullOrEmpty(squireHeroId)) return;

                var clean = new List<KeyValuePair<string, int>>();
                if (prefs != null)
                {
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    for (int i = 0; i < prefs.Count; i++)
                    {
                        string id = prefs[i].Key;
                        if (string.IsNullOrEmpty(id)) continue;
                        if (!seen.Add(id)) continue;
                        clean.Add(new KeyValuePair<string, int>(id, ClampWeight(prefs[i].Value)));
                    }
                }

                // ⚠️ 空表也**照存**（表示为空 = 「不限制兵种」，语义由下一步的招募逻辑决定），
                //    不在这里做「空了就删键」的优化，免得面板重开时行为不一致。
                _memory[squireHeroId] = clean;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPrefStore.Set异常", ex);
            }
        }

        /// <summary>清掉某个侍从的设置（本轮只有诊断用途）</summary>
        public static void Clear(string squireHeroId)
        {
            try
            {
                if (string.IsNullOrEmpty(squireHeroId)) return;
                _memory.Remove(squireHeroId);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPrefStore.Clear异常", ex);
            }
        }

        /// <summary>把权重夹进合法区间（权重恒为正整数）</summary>
        public static int ClampWeight(int w)
        {
            if (w < MinWeight) return MinWeight;
            if (w > MaxWeight) return MaxWeight;
            return w;
        }
    }
}
