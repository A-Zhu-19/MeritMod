using System;
using System.Collections.Generic;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;      // MobileParty（驻留前提判定用）
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 【荣军院侍女】（2026-09-27 维护者要求：给荣军院酒馆加一个菜单选项「招募侍女」）
    ///
    /// 维护者拍板的五条口径（问询时全部选 A）：
    /// ① **熟练度**：总数 **600** 点（MCM 可调），分给「下三路」9 个技能（魅力/统御/交易 + 侦察/战术/流氓 + 管理/医疗/工程），
    ///    分配方式**沿用现有士兵晋升那一套**：9 个技能洗牌 → 每 3 个一档 → 档间 **50%/30%/20%**（强/中/弱），档内逐点随机，单技能上限 300；
    /// ② **模板** = 荣军院所在村庄文化的**基础平民兵**（`CultureObject.BasicTroop`，取不到按兜底链降级并打日志）；
    /// ③ **强制女性** + 称号「侍女」+ **正式侍从**（`squire_` 前缀，走 `PromoteIdentity.Squire`）；
    /// ④ **免费**、初始 **0 战功**、**自动驻留本院**并把岗位指派成**侍女**（`MeritHallTavernRole.Wench`
    ///    ⇒ 酒馆场景里她会真的站在 `sp_tavern_wench` 那个点上）；
    /// ⑤ **每个荣军院永久只能一位** —— 记在 `MeritHallRecord.MaidHeroStringId`（JSON 自动序列化，随存档走）。
    ///
    /// ⚠️ 三条踩坑点（都已在代码里显式处理，改之前先读）：
    /// · **不能按 `TroopId` 去名册扣人** ⇒ 调用 `PromoteVeteran` 必须传 `consumeTroop: false`
    ///   （她不是从队里某个兵升上来的，默认逻辑会凭空扣掉队里一名同兵种士兵并登记成"晋升腾位减员"）；
    /// · **强制性别必须在建人之前**（`forceFemale: true`）—— 建完再改只剩"性别标签对了、脸还是男人脸"；
    /// · 合成档案必须走 `PromoteVeteran`（它会置 `PromotedDay`/`BoundHeroStringId`）⇒ 豁免全部士兵逻辑，
    ///   否则一条 `TroopId=平民兵` 的活档案会被对账/裁剪/阵亡扣减当成真士兵处理。
    /// </summary>
    public static class MeritHallMaidService
    {
        /// <summary>称号（= `VeteranRecord.CustomName` 与 `SquireInfo.CustomPrefix`，同时是 Hero 的 first name）</summary>
        public const string MaidTitle = "侍女";

        /// <summary>档案来源文本（会写进百科介绍）</summary>
        public const string OriginText = "荣军院招募的侍女";

        /// <summary>现成口径（`BuildRandomBaseProficiency`）里的单技能上限，保持一致</summary>
        private const int SkillCap = 300;

        /// <summary>MCM 允许的总池范围</summary>
        public const int PoolMin = 100;
        public const int PoolMax = 2000;

        /// <summary>「下三路」9 个技能 —— 与 `SquirePromotionService.RandomBaseSkillIds` 同一张表（狡诈3+社交3+智力3）</summary>
        private static readonly string[] LowerThreeSkillIds = new string[]
        {
            "Charm", "Leadership", "Trade",
            "Scouting", "Tactics", "Roguery", "Steward", "Medicine", "Engineering"
        };

        private const string LogTag = "侍女";

        // ─────────────────────────────────────────── 状态查询 ───────────────────────────────────────────

        /// <summary>本院是否已经招过侍女（永久一位）</summary>
        public static bool HasMaid(MeritHallRecord hall)
        {
            return hall != null && !string.IsNullOrEmpty(hall.MaidHeroStringId);
        }

        /// <summary>MCM 里的熟练度总池（越界自动夹到范围内；设置读不到时用默认 600）</summary>
        public static int GetPool()
        {
            int v = 600;
            try
            {
                MeritModSettings s = MeritModSettings.Instance;
                if (s != null) v = s.MeritHallMaidProficiencyPool;
            }
            catch { v = 600; }
            if (v < PoolMin) v = PoolMin;
            if (v > PoolMax) v = PoolMax;
            return v;
        }

        /// <summary>
        /// 能否招募。reason = 不能的原因（**可直接给玩家看**，菜单里会当 tooltip 用）。
        /// </summary>
        public static bool CanRecruit(Settlement hall, out string reason)
        {
            reason = null;
            try
            {
                if (hall == null) { reason = "这里没有荣军院"; return false; }
                if (!MeritModSettings.HallSystemOn) { reason = "荣军院功能总开关已关闭"; return false; }

                MeritHallRecord rec = MeritHallManager.FindHall(hall);
                if (rec == null) { reason = "这里不是荣军院"; return false; }

                if (HasMaid(rec))
                {
                    // 口令⑤：永久一位 —— 即便她已经不在人世，也不再补位（菜单里常显灰 + 说明）
                    Hero old = MeritDataManager.FindBoundHero(rec.MaidHeroStringId);
                    string who = old != null && old.Name != null ? old.Name.ToString() : "已不在人世";
                    reason = string.Format("本院已经有过一位侍女（{0}）—— 每座荣军院只能招募一位", who);
                    return false;
                }

                if (MobileParty.MainParty == null) { reason = "当前不在战役中"; return false; }
                return true;
            }
            catch (Exception ex)
            {
                reason = "招募条件判定异常（详见运行日志）";
                MeritModSubModule.LogError("侍女：CanRecruit 异常", ex);
                return false;
            }
        }

        // ─────────────────────────────────────────── 招募主流程 ───────────────────────────────────────────

        /// <summary>
        /// 招募一位侍女并晋升为正式侍从。成功返回新建的 Hero，失败返回 null（reason 里给玩家看得懂的原因）。
        /// ⚠️ 每一步都有可检索日志；失败路径**先回滚再返回**，绝不静默。
        /// </summary>
        public static Hero Recruit(Settlement hall, out string reason)
        {
            reason = null;
            if (!CanRecruit(hall, out reason)) return null;

            MeritHallRecord hallRec = MeritHallManager.FindHall(hall);
            int day = MeritDataManager.GetCurrentDay();
            VeteranRecord record = null;
            Hero hero = null;

            try
            {
                MeritDebug.Log(LogTag, string.Format("招募开始：荣军院={0}（第 {1} 天）", hall.StringId, day));

                // ① 骨架模板 = 本文化基础平民兵
                string note;
                CharacterObject template = ResolveCommonerTemplate(hall, out note);
                if (template == null)
                {
                    reason = "找不到可用的平民兵种模板（该文化没有基础平民兵）";
                    MeritDebug.Log(LogTag, "招募失败：" + reason);
                    return null;
                }
                MeritDebug.Log(LogTag, string.Format("模板 = {0}（{1}｜文化={2}｜来源：{3}）",
                    template.StringId,
                    template.Name != null ? template.Name.ToString() : "?",
                    template.Culture != null ? template.Culture.StringId : "(null)",
                    note));

                // ② 名字（女性名库；⚠️ 空名字**不入库、不建人**，绝不编造占位名）
                string cultureId = template.Culture != null ? template.Culture.StringId : null;
                string maidName = PickFemaleName(template.Culture, cultureId);
                if (string.IsNullOrEmpty(maidName))
                {
                    reason = "名字库拿不到女性名字（请检查 NameLibrary 的 custom.txt 与本文化名字池）";
                    MeritDebug.Log(LogTag, "招募失败：" + reason);
                    return null;
                }

                // ③ 熟练度：600（MCM）按「强/中/弱」三档分给下三路 9 技能
                int pool = GetPool();
                string detail;
                Dictionary<string, int> skills = RollLowerThreeProficiency(pool, out detail);
                if (skills.Count == 0)
                {
                    reason = "熟练度分配失败（技能对象查找不到，详见运行日志）";
                    MeritDebug.Log(LogTag, "招募失败：" + reason);
                    return null;
                }
                MeritDebug.Log(LogTag, string.Format("熟练度：池={0}｜{1}", pool, detail));

                // ④ 合成档案（走 PromoteVeteran ⇒ 它会置 PromotedDay / BoundHeroStringId，从而豁免全部士兵逻辑）
                record = new VeteranRecord(template.StringId, day, MeritDataManager.PlayerPartyLocation,
                    0, OriginText, hall.StringId);
                record.CustomName = MaidTitle;
                record.GivenName = maidName;
                MeritDataManager.Veterans.Add(record);

                // ⑤ 建人（⚠️ 强制女性必须在建人之前；⚠️ consumeTroop:false ⇒ 绝不动玩家名册）
                hero = SquirePromotionService.PromoteVeteran(
                    record, MaidTitle, maidName,
                    null,                                   // skillAllocations：不给自由点数（初始 0 战功 ⇒ 自由点也是 0）
                    null,                                   // equipmentCode：穿模板装备
                    SquireManager.PromoteIdentity.Squire,
                    skills,                                 // randomBase：我们的 600 点
                    null,                                   // sourceHero：无原件
                    true,                                   // forceFemale
                    false);                                 // consumeTroop

                if (hero == null)
                {
                    RollbackRecord(record);
                    reason = "建人失败（详情见运行日志）";
                    MeritDebug.Log(LogTag, "招募失败：" + reason);
                    return null;
                }

                MeritDebug.Log(LogTag, string.Format(
                    "建人成功：hero={0}｜姓名={1}｜性别自检={2}｜战功={3}",
                    hero.StringId,
                    hero.Name != null ? hero.Name.ToString() : "(null)",
                    hero.IsFemale ? "女" : "男",
                    record.MeritScore));

                // ⑥ 落库：标记本院已招（**先落库再驻留** —— 驻留失败也不允许重复招募）
                hallRec.MaidHeroStringId = hero.StringId;

                // ⑦ 驻留本院 + 岗位=侍女（酒馆场景里会站在 sp_tavern_wench）
                StationAndAssignWench(hero, hall);

                // ⑧ 收尾
                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "{0} 已在「{1}」安顿下来，往后就是这儿的侍女了。",
                    hero.Name, hall.Name)));
                MeritDebug.Log(LogTag, string.Format(
                    "招募完成：{0} 的侍女 = {1}（{2}；熟炼度 {3} 点已分配）",
                    hall.StringId, hero.Name, hero.StringId, pool));
                return hero;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("侍女：招募异常", ex);
                // ⚠️ 失败必须回滚：档案不回滚会留下"已晋升但英雄不存在"的幽灵记录（面板看得到、点不动）
                if (hero == null) RollbackRecord(record);
                reason = "招募过程中发生异常（详见运行日志）";
                return null;
            }
        }

        // ─────────────────────────────────────────── 内部步骤 ───────────────────────────────────────────

        /// <summary>建人失败时把合成档案移除（不留幽灵记录）</summary>
        private static void RollbackRecord(VeteranRecord record)
        {
            if (record == null) return;
            try
            {
                MeritDataManager.Veterans.Remove(record);
                MeritDebug.Log(LogTag, "招募失败回滚：已移除合成档案（兵种=" + record.TroopId + "）");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("侍女：回滚合成档案异常", ex);
            }
        }

        /// <summary>
        /// 取「普通平民模板」：本文化基础平民兵 → 精锐基础兵 → 家族文化基础兵 → 本文化任意非英雄兵种。
        /// 每一步都记来源，取不到返回 null（**绝不假造文化**）。
        /// </summary>
        private static CharacterObject ResolveCommonerTemplate(Settlement hall, out string note)
        {
            note = null;
            try
            {
                CultureObject culture = hall != null ? hall.Culture : null;
                if (culture == null && hall != null && hall.OwnerClan != null) culture = hall.OwnerClan.Culture;

                if (culture != null && culture.BasicTroop != null && !culture.BasicTroop.IsHero)
                {
                    note = "本文化基础平民兵 basic_troop";
                    return culture.BasicTroop;
                }
                if (culture != null && culture.EliteBasicTroop != null && !culture.EliteBasicTroop.IsHero)
                {
                    note = "本文化没有基础平民兵 ⇒ 降级用精锐基础兵 elite_basic_troop";
                    return culture.EliteBasicTroop;
                }

                // 最后兜底：在本文化里随便找一个非英雄兵种（与英灵殿召唤的兜底链同款思路）
                if (culture != null)
                {
                    var all = Campaign.Current?.ObjectManager?.GetObjectTypeList<CharacterObject>();
                    if (all != null)
                    {
                        for (int i = 0; i < all.Count; i++)
                        {
                            CharacterObject c = all[i];
                            // 只排除英雄兵种（我们自己的侍从副本 IsHero==true ⇒ 天然被排除）
                            if (c == null || c.IsHero) continue;
                            if (c.Culture != culture) continue;
                            note = "本文化无 basic_troop / elite_basic_troop ⇒ 降级用同文化任意非英雄兵种 " + c.StringId;
                            return c;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("侍女：取平民模板异常", ex);
            }
            note = "找不到任何可用的本文化平民兵种";
            return null;
        }

        /// <summary>
        /// 把总池按「9 技能洗牌 → 每 3 个一档 → **50%/30%/20%**（强/中/弱）→ 档内逐点随机、单技能上限 300」
        /// 分到下三路技能上。这是**现成口径**（`SquirePromotionService.BuildRandomBaseProficiency` 的同一套算法），
        /// 只把池值从"战功×Tier×0.1"换成固定值（维护者要求 600）。
        /// detail = 给日志/界面用的一行说明。
        /// </summary>
        private static Dictionary<string, int> RollLowerThreeProficiency(int pool, out string detail)
        {
            detail = "";
            var result = new Dictionary<string, int>();
            try
            {
                if (pool <= 0) { detail = "池为 0，本次不分配"; return result; }

                // ① 只保留能查到的技能对象
                var available = new List<string>();
                foreach (string id in LowerThreeSkillIds)
                {
                    if (FindSkill(id) == null) continue;
                    available.Add(id);
                }
                if (available.Count == 0) { detail = "9 个下三路技能一个都查不到（对象管理器未初始化？）"; return result; }

                // ② Fisher-Yates 洗牌 —— 决定哪三个是"强项"、哪三个是"中"、哪个是"弱"
                for (int i = available.Count - 1; i > 0; i--)
                {
                    int j = MBRandom.RandomInt(i + 1);
                    string tmp = available[i]; available[i] = available[j]; available[j] = tmp;
                }

                // ③ 每 3 个一档：档1=50% 档2=30% 档3=20%；不足 9 个时按实际档位归一，保证总点不丢
                var groups = new List<List<string>>();
                for (int s = 0; s < available.Count; s += 3)
                    groups.Add(available.GetRange(s, Math.Min(3, available.Count - s)));
                double[] baseRatio = { 0.5, 0.3, 0.2 };
                double ratioSum = 0;
                for (int g = 0; g < groups.Count; g++) ratioSum += baseRatio[g];

                int[] groupPoints = new int[groups.Count];
                int used = 0;
                for (int g = 0; g < groups.Count; g++)
                {
                    if (g < groups.Count - 1)
                    {
                        groupPoints[g] = (int)(pool * baseRatio[g] / ratioSum + 0.5);
                        used += groupPoints[g];
                    }
                    else groupPoints[g] = Math.Max(0, pool - used); // 最后一档兜底余数，总和精确 = pool
                }

                // ④ 档内逐点随机（单技能到 300 就退出本档候选；本档全满则溢出给任意未满技能）
                var cur = new Dictionary<string, int>();
                for (int i = 0; i < available.Count; i++) cur[available[i]] = 0;

                for (int g = 0; g < groups.Count; g++)
                {
                    var cand = new List<string>(groups[g]);
                    for (int p = 0; p < groupPoints[g]; p++)
                    {
                        string pick;
                        if (cand.Count == 0)
                        {
                            pick = null;
                            for (int k = 0; k < available.Count; k++)
                            {
                                string id = available[k];
                                if (cur[id] < SkillCap) { pick = id; break; }
                            }
                            if (pick == null) break;    // 全部到顶（池远超 9×300 才会发生）
                            cur[pick]++;
                            continue;
                        }
                        int idx = MBRandom.RandomInt(cand.Count);
                        pick = cand[idx];
                        cur[pick]++;
                        if (cur[pick] >= SkillCap) cand.RemoveAt(idx);
                    }
                }

                foreach (var kv in cur)
                    if (kv.Value > 0) result[kv.Key] = kv.Value;

                // ⑤ 一行说明（点名强/中/弱三档分别是哪几个技能 —— 排查"分得对不对"只看这一行）
                var sb = new StringBuilder();
                int total = 0;
                sb.AppendFormat("档位点数[{0}]｜", string.Join("/", Array.ConvertAll(groupPoints, x => x.ToString())));
                for (int g = 0; g < groups.Count; g++)
                {
                    string label = g == 0 ? "强" : (g == 1 ? "中" : "弱");
                    sb.Append(label).Append("=");
                    for (int k = 0; k < groups[g].Count; k++)
                    {
                        string id = groups[g][k];
                        if (k > 0) sb.Append('/');
                        sb.Append(SkillCn(id)).Append(',').Append(cur[id]);
                    }
                    sb.Append("　");
                }
                foreach (var kv in result) total += kv.Value;
                sb.AppendFormat("｜实分={0}", total);
                detail = sb.ToString();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("侍女：熟练度分配异常", ex);
                detail = "分配异常：" + ex.Message;
            }
            return result;
        }

        /// <summary>驻留本院 + 岗位 = 侍女（两步都单独 try，任一步失败不影响"人已经招到"这个事实）</summary>
        private static void StationAndAssignWench(Hero hero, Settlement hall)
        {
            try
            {
                string reason;
                if (MeritHallStationService.Station(hero, hall, out reason))
                {
                    MeritDebug.Log(LogTag, string.Format("已驻留 {0}（成为本院私人头人）", hall.StringId));
                }
                else
                {
                    // ⚠️ 失败路径**必须有日志**（她仍留在玩家队伍里，玩家可自己在酒馆面板里指派）
                    MeritDebug.Log(LogTag, string.Format(
                        "驻留失败（她暂留在玩家队伍里）：{0}", reason ?? "(无原因)"));
                    InformationManager.DisplayMessage(new InformationMessage(string.Format(
                        "{0} 暂时没能驻留荣军院（{1}），先留在你的队伍里。", hero.Name, reason)));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("侍女：驻留异常", ex);
            }

            try
            {
                SquireInfo info = SquireManager.GetSquireByStringId(hero.StringId);
                if (info == null)
                {
                    MeritDebug.Log(LogTag, "岗位指派失败：找不到侍从档案（请检查 SquireManager.RegisterSquire）");
                    return;
                }
                info.TavernRoleRaw = (int)MeritHallTavernRole.Wench;
                MeritDebug.Log(LogTag, string.Format("岗位已指派：{0}（酒馆场景站位 sp_tavern_wench）",
                    TavernRoleText(info.TavernRoleRaw)));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("侍女：指派岗位异常", ex);
            }
        }

        private static string TavernRoleText(int raw)
        {
            switch ((MeritHallTavernRole)raw)
            {
                case MeritHallTavernRole.Wench: return "侍女";
                case MeritHallTavernRole.Tavernkeeper: return "老板";
                case MeritHallTavernRole.Musician: return "乐师";
                case MeritHallTavernRole.Mercenary: return "佣兵";
                default: return "未指派（随机）";
            }
        }

        /// <summary>从**女性**名字池取名（走 NameLibrary 唯一出口；拿不到返回 null，调用方必须中止）</summary>
        private static string PickFemaleName(CultureObject culture, string cultureId)
        {
            try
            {
                string n = NameLibrary.GetRandomName(cultureId, true, culture);
                if (string.IsNullOrEmpty(n)) n = NameLibrary.GetRandomName(null, true);
                return n;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("侍女：取名异常", ex);
                return null;
            }
        }

        private static SkillObject FindSkill(string id)
        {
            try { return Game.Current?.ObjectManager?.GetObject<SkillObject>(id); }
            catch { return null; }
        }

        private static string SkillCn(string skillId)
        {
            SkillObject sk = FindSkill(skillId);
            if (sk != null && sk.Name != null)
            {
                string n = sk.Name.ToString();
                if (!string.IsNullOrEmpty(n)) return n;
            }
            return skillId;
        }
    }
}
