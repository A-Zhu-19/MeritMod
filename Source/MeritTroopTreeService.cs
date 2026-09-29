using System;
using System.Collections.Generic;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.ObjectSystem;

namespace MeritMod.Core
{
    /// <summary>
    /// 【兵种树读取】—— 2026-09-27 维护者要求：「读取角色兵种树，然后放他的兵种树士兵，而不依赖是否为贵族头人」。
    ///
    /// 目标：给定荣军院的**驻留头人**，找出**他自己兵种所在那条线的一级兵（线头）**，
    /// 由原生把它填进他的志愿兵池（`MeritVolunteerModel.GetBasicVolunteer`），之后交给原生按
    /// `UpgradeTargets` 逐级往上练（`RecruitmentCampaignBehavior.cs:229-249`）——
    /// 于是池子里出的就是「他这条线的兵」，而不再是村庄文化的通用基础兵。
    ///
    /// ⭐ 原生事实（反编译核实）：
    ///   · 前向升级线 = `CharacterObject.UpgradeTargets`（`CharacterObject.cs:314`）；
    ///   · 「一级兵」标记 = `CharacterObject.IsBasicTroop`（`:286`，对应 XML `is_basic_troop="true"`）；
    ///   · **原生没有父指针** ⇒ 想向上回溯必须自己建「子 → 父」表：
    ///     `MBObjectManager.Instance.GetObjectTypeList&lt;CharacterObject&gt;()`（`MBObjectManager.cs:737`）
    ///     全量枚举一次即可（`CharacterObject` 未密封 ⇒ 内部会拼一个 MBList 返回）。
    ///
    /// ⚠️ **缓存必须随开档失效**：全部 `CharacterObject` 都由对象管理器持有，每次开档/读档都会重建
    ///   ⇒ `Invalidate()` 已挂在 `MeritCampaignBehavior.OnNewGame / OnGameLoaded`，否则会拿着上一档的旧实例。
    /// ⚠️ **取不到一律返回 null**（调用方保持原生行为并留日志），**绝不编造**一个"看起来有值"的兵种。
    /// </summary>
    internal static class MeritTroopTreeService
    {
        private static Dictionary<string, CharacterObject> _parentOf;
        private static Dictionary<string, CharacterObject> _rootOf;
        private static readonly HashSet<string> _loggedHeroes = new HashSet<string>();
        private static readonly HashSet<string> _loggedMiss = new HashSet<string>();

        /// <summary>开档 / 读档时清缓存（对象管理器会重建全部 CharacterObject）</summary>
        public static void Invalidate()
        {
            _parentOf = null;
            _rootOf = null;
            _loggedHeroes.Clear();
            _loggedMiss.Clear();
        }

        /// <summary>
        /// 兵种 → 它那条线的**一级兵**（`IsBasicTroop` 的那个）。
        /// 做法：沿「子 → 父」一路向上走到没有父指针的兵种，再确认它是不是一级兵。
        /// 拿不到 / 线头没标一级兵 ⇒ 返回 **null**（调用方走原生口径）。
        /// </summary>
        public static CharacterObject ResolveLineRoot(CharacterObject troop)
        {
            try
            {
                if (troop == null || string.IsNullOrEmpty(troop.StringId)) return null;
                EnsureBuilt();
                if (_parentOf == null) return null;

                CharacterObject cached;
                if (_rootOf.TryGetValue(troop.StringId, out cached)) return cached;

                CharacterObject cur = troop;
                int guard = 0;
                while (cur != null && guard++ < 32)
                {
                    CharacterObject parent;
                    if (string.IsNullOrEmpty(cur.StringId)) break;
                    if (!_parentOf.TryGetValue(cur.StringId, out parent) || parent == null) break;
                    cur = parent;
                }

                if (cur != null && cur.IsBasicTroop)
                {
                    _rootOf[troop.StringId] = cur;
                    return cur;
                }
                // 走到线头却不是一级兵（雇佣兵 / 民兵这类没标 is_basic_troop 的线）⇒ 不猜，交给原生
                if (_loggedMiss.Add(troop.StringId))
                {
                    MeritDebug.Log("兵种树", string.Format(
                        "[兵种树] {0}(T{1}) 回溯到线头 {2}，但它没标 is_basic_troop ⇒ 本兵种按原生口径（不动池子）",
                        troop.StringId, troop.Tier, cur != null ? cur.StringId : "null"));
                }
                return null;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritTroopTreeService.ResolveLineRoot异常", ex);
                return null;
            }
        }

        /// <summary>驻留头人 → 他这条线的一级兵（拿不到返回 null）</summary>
        public static CharacterObject ResolveHeadmanEntryTroop(Hero hero)
        {
            try
            {
                if (hero == null) return null;
                CharacterObject troop = ResolveHeadmanTroop(hero);
                if (troop == null)
                {
                    if (_loggedMiss.Add("hero:" + hero.StringId))
                    {
                        MeritDebug.Log("兵种树", string.Format(
                            "[兵种树] 头人 {0}：拿不到兵种（OriginalCharacter 与 SourceTroopId 都为空）⇒ 本日按原生口径",
                            hero.StringId));
                    }
                    return null;
                }

                CharacterObject root = ResolveLineRoot(troop);
                if (root == null) return null;

                if (_loggedHeroes.Add(hero.StringId))   // 量具：每会话每英雄一行
                {
                    MeritDebug.Log("兵种树", string.Format("[兵种树] 头人 {0}：兵种 {1}(T{2}) ⇒ 入口兵 {3}(T{4})",
                        hero.StringId, troop.StringId, troop.Tier, root.StringId, root.Tier));
                }
                return root;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritTroopTreeService.ResolveHeadmanEntryTroop异常", ex);
                return null;
            }
        }

        /// <summary>
        /// 驻留头人的**兵种**。
        /// ⚠️ 必须走 `OriginalCharacter`：晋升时 `CharacterObject.CreateFrom` 会给英雄建独立副本并把副本
        ///    `StringId` 改写成 `squire_xxx` ⇒ 直接读 `hero.CharacterObject.StringId` 永远查不到兵种
        ///    （本项目铁律，见 `内部资料` 英灵殿一节）。
        /// </summary>
        public static CharacterObject ResolveHeadmanTroop(Hero hero)
        {
            try
            {
                if (hero == null) return null;
                CharacterObject co = hero.CharacterObject;
                if (co != null)
                {
                    CharacterObject origin = co.OriginalCharacter;
                    CharacterObject t = FindTroopById(origin != null ? origin.StringId : null);
                    if (t != null) return t;
                }
                // 兜底：侍从登记的"晋升前兵种"
                SquireInfo info = SquireManager.GetSquireByHero(hero);
                if (info != null) return FindTroopById(info.SourceTroopId);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritTroopTreeService.ResolveHeadmanTroop异常", ex);
            }
            return null;
        }

        /// <summary>按 id 取兵种（一律走对象管理器，避免拿到跨档旧实例）</summary>
        private static CharacterObject FindTroopById(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            try
            {
                MBObjectManager om = MBObjectManager.Instance;
                if (om == null) return null;
                return om.GetObject<CharacterObject>(id);
            }
            catch { return null; }
        }

        /// <summary>建立「子 → 父」索引（每个战役一次，懒建）</summary>
        private static void EnsureBuilt()
        {
            if (_parentOf != null && _rootOf != null) return;
            var parent = new Dictionary<string, CharacterObject>();
            var root = new Dictionary<string, CharacterObject>();
            try
            {
                MBObjectManager om = MBObjectManager.Instance;
                if (om == null) return;
                MBReadOnlyList<CharacterObject> all = om.GetObjectTypeList<CharacterObject>();
                if (all == null)
                {
                    MeritModSubModule.LogError("MeritTroopTreeService.EnsureBuilt: GetObjectTypeList 返回 null",
                        new InvalidOperationException("CharacterObject 类型记录缺失"));
                    return;
                }

                int troops = 0, links = 0;
                for (int i = 0; i < all.Count; i++)
                {
                    CharacterObject t = all[i];
                    if (t == null || t.IsHero || t.IsTemplate || string.IsNullOrEmpty(t.StringId)) continue;
                    troops++;
                    CharacterObject[] targets = t.UpgradeTargets;
                    if (targets == null || targets.Length == 0) continue;
                    for (int k = 0; k < targets.Length; k++)
                    {
                        CharacterObject u = targets[k];
                        if (u == null || string.IsNullOrEmpty(u.StringId)) continue;
                        CharacterObject exist;
                        // 多父（少见）：保留层级更低、更靠近线头的那个，保证向上回溯不会跳支
                        if (parent.TryGetValue(u.StringId, out exist) && exist != null && exist.Tier <= t.Tier) continue;
                        parent[u.StringId] = t;
                        links++;
                    }
                }

                _parentOf = parent;
                _rootOf = root;
                MeritDebug.Log("兵种树", string.Format("[兵种树] 索引已建立：兵种 {0} 个、升级链接 {1} 条（本战役一次）", troops, links));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritTroopTreeService.EnsureBuilt异常", ex);
            }
        }

        /// <summary>
        /// 每日一行量具（挂 `MeritCampaignBehavior` 的荣军院每日流程）：每座院列出驻留头人的入口兵与练兵倍率。
        /// 排查"某个村为什么不产他的兵"时先看这一行。
        /// </summary>
        public static void LogDailySourceSummary()
        {
            try
            {
                List<MeritHallRecord> halls = MeritHallManager.Halls;
                if (halls == null || halls.Count == 0) return;

                for (int i = 0; i < halls.Count; i++)
                {
                    MeritHallRecord rec = halls[i];
                    if (rec == null) continue;
                    Settlement s = FindSettlement(rec.SettlementId);
                    if (s == null) continue;

                    List<SquireInfo> list = MeritHallManager.GetStationedHeadmen(s);
                    if (list == null || list.Count == 0) continue;

                    int nobles = MeritHallManager.CountNobleHeadmen(s);
                    var sb = new StringBuilder();
                    for (int k = 0; k < list.Count; k++)
                    {
                        SquireInfo info = list[k];
                        if (info == null) continue;
                        Hero h = MeritDataManager.FindBoundHero(info.HeroStringId) ?? Hero.Find(info.HeroStringId);
                        CharacterObject entry = ResolveHeadmanEntryTroop(h);
                        if (sb.Length > 0) sb.Append('｜');
                        sb.Append(string.Format("{0}⇒{1}",
                            info.HeroStringId ?? "?",
                            entry != null ? entry.StringId : "取不到(原生口径)"));
                    }

                    MeritDebug.Log("荣军院", string.Format(
                        "[荣军院] 兵源口径（院等级 {0}）：{1} 驻留头人 {2} 人（贵族 {3} ⇒ 练兵×{4}）｜入口兵 {5}",
                        rec.Level, rec.SettlementId ?? "?", list.Count, nobles, 1 + nobles, sb.ToString()));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritTroopTreeService.LogDailySourceSummary异常", ex);
            }
        }

        private static Settlement FindSettlement(string settlementId)
        {
            if (string.IsNullOrEmpty(settlementId)) return null;
            try
            {
                foreach (Settlement s in Settlement.All)
                {
                    if (s != null && s.StringId == settlementId) return s;
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritTroopTreeService.FindSettlement异常", ex);
            }
            return null;
        }
    }
}
