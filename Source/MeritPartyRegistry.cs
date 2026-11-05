using System;
using System.Collections.Generic;
using System.Text;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace MeritMod.Core
{
    /// <summary>
    /// 「这支部队是谁」——本 mod 产生的我方 AI 单位的种类。
    /// ⚠️ 本枚举只描述**身份**，不描述「在干什么」（后者是 <see cref="SquirePartyMode"/> 等状态）。
    /// </summary>
    public enum MeritPartyKind
    {
        /// <summary>不是我们的部队（原生部队 / 我们没有接管的东西）。</summary>
        None = 0,
        /// <summary>侍从独立部队（靠 hero 身份 `SquireManager.IsSquire` 认）。</summary>
        Squire = 1,
        /// <summary>专属募兵队（无队长的自定义队，标签 `0.05f` / 名「募兵队」）。</summary>
        RecruitParty = 2,
        /// <summary>押送车队（标签 `0.0002f`）。</summary>
        Convoy = 3,
        /// <summary>护民队（兵员池；旧名押运队 / 巡逻队；标签 `0.0001f` / 名「护民队」+ 历史名）。荣军院与普通玩家村都可以有。</summary>
        Escort = 4,
        /// <summary>送兵队（标签 `0.0003f` 送驻军 / `0.0004f` 送护民队）。</summary>
        Delivery = 5,
        /// <summary>荣军院驻军（自定义队 + 老家是荣军院村 + 组件名「荣军院驻军」）。</summary>
        HallGarrison = 6,
        /// <summary>骑士领驻军（自定义队 + 老家是骑士领村）。
        /// ⚠️ **必须与 `HallGarrison` 分开**：两者的身份判据形状相同（自定义队 + 老家 + 正标记），
        /// 但**人数上限口径不同**（荣军院按院等级 100/200/300，骑士领按领等级 50/100/150）
        /// ⇒ 分类粒度必须能区分，否则"按类型查上限"这一步就没法做。</summary>
        EstateGarrison = 9,
        /// <summary>普通玩家村驻军。</summary>
        VillageGarrison = 7,
        /// <summary>AI 附属家族部队（走 Clan 认，不走部队标记）。</summary>
        AiVassal = 8,
    }

    /// <summary>
    /// ⭐【唯一分类出口】「这支部队属于谁 / 是哪一种」——全项目只此一处。
    ///
    /// <para>【为什么要有它】在此之前，「这是我们的人吗」有 **7 种互不相通的判定手法**散在 8 个文件里：
    /// hero 身份前缀（侍从）/ 速度值当标签（押送车队 `0.0002f`、护民队 `0.0001f`、送兵队 `0.0003~4f`、
    /// 专属募兵队 `0.05f`）/ 显示名 + 历史名（护民队、募兵队）/ 老家地点（两类驻军）/ Clan（AI 附属）。
    /// 结果是：加一类部队就要新人再发明一种手法；而且**没有任何一处能回答"这支部队是什么"**，
    /// 只能各处自己写一串 <c>if (HasXxxMark(mp))</c>。本类把这些串起来，给全项目一个单点答案。</para>
    ///
    /// <para>【顺序铁律 —— 改之前必读】必须按 **「独有标签 / 显示名」→「老家地点」→「Clan」** 的顺序判：
    /// 而**押送车队 / 送兵队 / 专属募兵队的老家同样是荣军院村** ⇒ 若先判驻军，这四支会被当成驻军
    /// （历史上能不出错，是因为各自调用点恰好只关心自己那一支，不是因为有谁避开了）。
    /// ⚠️ 两类驻军那一环用的是**各自的严格判定**（`IsHallGarrison` / `IsEstateGarrison`：
    /// 自定义队 + 老家 + 组件名正标记）。⛔ **别退回 `IsHallParty`** —— 它只判「自定义队 + 老家」，
    /// 原生民兵队 / 任务队同样会命中（实测误拦过一支民兵队的增兵）。
    /// ⛔ 别调换顺序，也别在中间插一条「更宽松」的判定。</para>
    ///
    /// <para>【本类不做的事 —— 别往里加】
    ///   ① <b>不改任何现有判据</b>：本类只**转调**，判定语义的真源仍在各自的 <c>HasXxxMark</c> / <c>IsXxx</c> 里；
    ///   ② <b>不做缓存</b>：部队可能在任意时刻被建 / 被毁 / 改名，缓存就是新的失真源；
    ///   ③ <b>不在这里做业务分支</b>：要「按种类区别对待」的代码自己 <c>switch</c> 结果。</para>
    ///
    /// <para>【性能】单次 <see cref="Classify"/> 是 O(1)~O(log n)：各个 <c>HasXxxMark</c> 只看这一支部队。
    /// 但**别在每帧对 <c>MobileParty.All</c> 全扫**——全扫请按需触发（面板刷新 / 日结 / 诊断探针）。</para>
    /// </summary>
    public static class MeritPartyRegistry
    {
        /// <summary>
        /// 给一支部队归类。返回 <see cref="MeritPartyKind.None"/> = 不是我们的部队。
        /// 异常一律按 <see cref="MeritPartyKind.None"/> 处理（绝不让分类失败影响原生 AI）。
        /// </summary>
        private sealed class KindCacheEntry
        {
            public MeritPartyKind Kind;
            public int Tick;
        }

 // 同一毫秒内对同一队伍重复分类直接复用（Deep 实测 5.4 万次/局、单次峰值 12.6 ms）。
        // 窗口只有 1 ms，同一帧内队伍状态不会变化；跨毫秒自动失效。
        private static readonly ConditionalWeakTable<MobileParty, KindCacheEntry> _kindCache =
            new ConditionalWeakTable<MobileParty, KindCacheEntry>();

        public static MeritPartyKind Classify(MobileParty mp)
        {
            if (mp == null) return MeritPartyKind.None;
            int tick = Environment.TickCount;
            KindCacheEntry entry;
            if (_kindCache.TryGetValue(mp, out entry) && entry.Tick == tick) return entry.Kind;
            MeritPartyKind kind = ClassifyCore(mp);
            entry = _kindCache.GetOrCreateValue(mp);
            entry.Kind = kind;
            entry.Tick = tick;
            return kind;
        }

        private static MeritPartyKind ClassifyCore(MobileParty mp)
        {
            try
            {
                // 已被销毁的部队不参与分类：读 Active 之外的字段会拿到半拆状态
                if (!mp.IsActive) return MeritPartyKind.None;

                // ── ⓪ 原生任务队伍直接排除（`SetPartyUsedByQuest`）──
                //    任务自建的 `CustomPartyComponent` 会把 `HomeSettlement` 挂到任务村，与我们的驻军锚点重合；
                //    实测：牧场任务的牧民队被 `VillageGarrisonService` 当成村驻军撤掉，任务当场失败。
                if (mp.IsCurrentlyUsedByAQuest) return MeritPartyKind.None;

                // ── ① 侍从：唯一一支靠「hero 身份」而不是「部队标记」认的 ──
                if (SquirePartyBrain.IsSquireParty(mp)) return MeritPartyKind.Squire;

                // ── ②~⑤ 四支「有独有速度标签 / 显示名」的无队长自定义队（必须先于驻军）──
                if (SquireRecruitPartyService.HasRecruitPartyMark(mp)) return MeritPartyKind.RecruitParty;
                if (MeritHallEscortService.HasEscortMark(mp)) return MeritPartyKind.Escort;
                if (MeritConvoyService.HasConvoyMark(mp)) return MeritPartyKind.Convoy;
                if (MeritTroopDeliveryService.HasDeliveryMark(mp)) return MeritPartyKind.Delivery;

                // ── ⑥ 两类驻军：自定义队 + 我们建队时写死的显示名，两条都要 ──
                //    ⚠️ 必须**分开判**（先院后领），因为两者上限口径不同 —— 见 `EstateGarrison` 的注释。
                //    两者互斥（一个村不能既是荣军院又是骑士领），所以先后无歧义。
                //    ⚠️ 光看「老家在那」不够：原生的民兵队 / 任务队同样把 `HomeSettlement` 挂到本村，
                //       只看老家会把它们当成我们的驻军 —— 实测一支原生民兵队被判成 HallGarrison 后，
                //       它的增兵被闸门误拦 29 次、人数上限模型还给它返回 0。
                //    ⇒ 一律转交两个服务各自的**严格判定**（含 `IsCustomParty` + 组件名正标记）。
                Settlement homeForGarrison = mp.HomeSettlement;
                if (homeForGarrison != null && homeForGarrison.Village != null)
                {
                    if (MeritHallGarrisonService.IsHallGarrison(mp, homeForGarrison)) return MeritPartyKind.HallGarrison;
                    if (VassalEstateGarrisonService.IsEstateGarrison(mp, homeForGarrison)) return MeritPartyKind.EstateGarrison;
                }

                // ── ⑦ 普通玩家村驻军（判据里已含「这座村该不该有驻军」，荣军院 / 骑士领村会被排除）──
                Settlement home = mp.HomeSettlement;
                if (home != null && VillageGarrisonService.IsPlainVillageGarrison(mp, home))
                    return MeritPartyKind.VillageGarrison;

                // ── ⑧ AI 附属家族部队：走 Clan，不走部队标记 ──
                if (IsAiVassalParty(mp)) return MeritPartyKind.AiVassal;

                return MeritPartyKind.None;
            }
            catch (Exception ex)
            {
                // 分类失败不是致命错：只留证据、按「不是我们的」放行给原生
                try { MeritModSubModule.LogError("MeritPartyRegistry.Classify异常", ex); } catch { }
                return MeritPartyKind.None;
            }
        }

        /// <summary>这支部队是不是某一种我方单位。</summary>
        public static bool Is(MobileParty mp, MeritPartyKind kind)
        {
            return Classify(mp) == kind;
        }

        /// <summary>这支部队是不是**我们的人**（任何一种都算）。</summary>
        public static bool IsOurs(MobileParty mp)
        {
            return Classify(mp) != MeritPartyKind.None;
        }

        /// <summary>种类的中文名（写日志 / 面板用；⛔ 别把它当玩家可见文案的唯一真源）。</summary>
        public static string Describe(MeritPartyKind kind)
        {
            switch (kind)
            {
                case MeritPartyKind.Squire: return "侍从部队";
                case MeritPartyKind.RecruitParty: return "募兵队";
                case MeritPartyKind.Convoy: return "押送车队";
                case MeritPartyKind.Escort: return "护民队";
                case MeritPartyKind.Delivery: return "送兵队";
                case MeritPartyKind.HallGarrison: return "荣军院驻军";
                case MeritPartyKind.EstateGarrison: return "骑士领驻军";
                case MeritPartyKind.VillageGarrison: return "村庄驻军";
                case MeritPartyKind.AiVassal: return "AI附属家族部队";
                default: return "非我方部队";
            }
        }

        /// <summary>一行可读描述，供日志用：<c>名(StringId) = 种类</c>。</summary>
        public static string DescribeParty(MobileParty mp)
        {
            if (mp == null) return "(null)";
            MeritPartyKind kind = Classify(mp);
            string name;
            try { name = mp.Name != null ? mp.Name.ToString() : "(无名)"; }
            catch { name = "(取名失败)"; }
            string id;
            try { id = mp.StringId; } catch { id = "(无id)"; }
            return string.Format("{0}({1})={2}", name, id, Describe(kind));
        }

        /// <summary>
        /// 诊断：把当前场上**所有我方部队**按种类统计成一行（供探针 / 日结日志）。
        /// ⚠️ 会遍历 <c>MobileParty.All</c>，只许按需调用，⛔ 别放每帧。
        /// </summary>
        public static string SummarizeAll()
        {
            try
            {
                int total = 0;
                Dictionary<MeritPartyKind, int> counts = new Dictionary<MeritPartyKind, int>();
                for (int i = 0; i < MobileParty.All.Count; i++)
                {
                    MobileParty mp = MobileParty.All[i];
                    if (mp == null) continue;
                    MeritPartyKind kind = Classify(mp);
                    if (kind == MeritPartyKind.None) continue;
                    total++;
                    int cur;
                    counts.TryGetValue(kind, out cur);
                    counts[kind] = cur + 1;
                }
                StringBuilder sb = new StringBuilder();
                sb.Append("我方部队合计 ").Append(total).Append(" 支");
                foreach (KeyValuePair<MeritPartyKind, int> kv in counts)
                {
                    sb.Append("｜").Append(Describe(kv.Key)).Append("=").Append(kv.Value);
                }
                return sb.ToString();
            }
            catch (Exception ex)
            {
                try { MeritModSubModule.LogError("MeritPartyRegistry.SummarizeAll异常", ex); } catch { }
                return "我方部队统计失败";
            }
        }

        // ───────────────────────── 内部 ─────────────────────────

        /// <summary>
        /// AI 附属家族部队：部队的隶属家族是一条「AI 附属家族」记录。
        /// ⚠️ 用 <c>ActualClan</c>（部队现在实际归属）而不是 <c>MapFaction</c>：
        /// 后者在雇佣 / 跟随状态下会漂到别处，且与 `FindAiVassalRecord` 的口径不一致。
        /// </summary>
        private static bool IsAiVassalParty(MobileParty mp)
        {
            try
            {
                Clan clan = mp.ActualClan;
                if (clan == null)
                {
                    Hero leader = mp.LeaderHero;
                    clan = leader != null ? leader.Clan : null;
                }
                if (clan == null) return false;
                return MeritAiVassalService.IsAiVassalClan(clan);
            }
            catch { return false; }
        }
    }
}
