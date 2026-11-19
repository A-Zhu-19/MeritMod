using System;
using System.Collections.Generic;
using System.Linq;
using Helpers;
using Newtonsoft.Json;
using SandBox.View.Map;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace MeritMod.Core
{
    /// <summary>
    /// 【一封在途的信鸽】—— 存进独立存档键 `Merit_PigeonDispatches`（逐条 JSON，照 `VassalClanManager` 的既有模式）。
    /// ⚠️ 只存**绝对天数**与**快照名**：英雄对象读档后要重新 `ResolveHero`，不在记录里缓存引用。
    /// </summary>
    [Serializable]
    public class PigeonDispatch
    {
        /// <summary>收信英雄 `Hero.StringId`（主键）</summary>
        public string TargetHeroId { get; set; }

        /// <summary>收信人名字快照（英雄丢失时日志/提示用）</summary>
        public string TargetNameSnapshot { get; set; }

        /// <summary>派出日（战役绝对天数）</summary>
        public int DispatchDay { get; set; }

        /// <summary>回信日（到这一天就弹确认）</summary>
        public int ArriveDay { get; set; }

        /// <summary>当时付的邮资（作废时原路退回）</summary>
        public int Price { get; set; }

        /// <summary>当时算出的距离（取整，只作日志与核对用）</summary>
        public int Distance { get; set; }
    }

    /// <summary>
    /// 【派遣信鸽】—— 业务唯一出口（发信判定 / 计价 / 到点弹确认 / 开远程对话 / 存档全在这里）。
    ///
    /// 维护者的口径（唯一真源，改这里先改它）：
    ///   · 对象：**玩家 ↔ 百科里当前这位英雄**；
    ///   · 到点以后：**远程传书对话**（关掉盖在大地图上的界面，直接开地图对话，人不挪窝）；
    ///   · 路上天数：**随机 1~2 天**；
    ///   · 价格：**甲式线性** `clamp(20 + 距离 × 0.4, 20, 800)`；
    ///   · 按钮文案：「派遣信鸽」。
    ///
    /// ⚠️ 判据只在这里写一份：Mixin 只负责把命令转进来，prefab 只管按钮长什么样。
    /// ⚠️ 本功能**不新增 MCM 键**（新增键 = 动维护者配置，未授权）。
    /// </summary>
    public static class MeritPigeonService
    {
        /// <summary>存档键（独立键，不动 `Merit_Ver`）</summary>
        public const string SaveKey = "Merit_PigeonDispatches";

        private const string LogTag = "信鸽";

        // ── 计价与天数（维护者口径，改之前先问）──
        private const float PriceBase = 20f;
        private const float PricePerUnit = 0.4f;
        private const int PriceMin = 20;
        private const int PriceMax = 800;

        /// <summary>`DistanceHelper` 在"海陆不连通"时返回的哨兵量级（原生 `DefaultMapDistanceModel` 同款）。</summary>
        private const float UnreachableThreshold = 1e7f;

        private static List<PigeonDispatch> _pending = new List<PigeonDispatch>();

        /// <summary>在途的信鸽（只读给日志/调试用）</summary>
        public static List<PigeonDispatch> Pending { get { return _pending; } }

        // ══════════════════════ 发信判定 ══════════════════════

        /// <summary>
        /// 能不能给这位英雄发信。**返回 false 时 `reason` 一定是一句能直接给玩家看的话**（不返回 null）。
        /// 出参 `distance` 是路程（地图单位，取整），`price` 是这一封的邮资。
        /// </summary>
        public static bool CanSend(Hero hero, out string reason, out int distance, out int price)
        {
            reason = null; distance = 0; price = PriceMin;
            try
            {
                if (hero == null) { reason = "找不到这个人。"; return false; }
                Hero me = Hero.MainHero;
                if (me == null) { reason = "找不到你的角色。"; return false; }
                if (hero == me) { reason = "信鸽没法送给自己。"; return false; }
                if (!hero.IsAlive) { reason = "他不在了。"; return false; }
                if (hero.IsPrisoner) { reason = "他现在是囚犯，信鸽到不了。"; return false; }
                if (hero.IsFugitive) { reason = "他正在逃亡，找不到落脚处。"; return false; }
                try
                {
                    if (hero.PartyBelongedTo != null && hero.PartyBelongedTo == MobileParty.MainParty)
                    { reason = "他就在你的队伍里，直接说话就好。"; return false; }
                }
                catch { }
                if (IsOnTheWay(hero.StringId)) { reason = "你已经给他派过信鸽了，等回信吧。"; return false; }

                float d = ComputeDistance(hero);
                if (d >= UnreachableThreshold || float.IsNaN(d) || d < 0f)
                { reason = "这里没有路能让信鸽飞过去。"; return false; }

                distance = (int)(d + 0.5f);
                price = ComputePrice(d);

                int gold = 0;
                try { gold = me.Gold; } catch { }
                if (gold < price)
                { reason = string.Format("邮资要 {0} 第纳尔，你只有 {1}。", price, gold); return false; }

                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("信鸽：发信判定异常", ex);
                reason = "出了点问题，这次发不了。";
                return false;
            }
        }

        /// <summary>
        /// 【路程】优先走原生可通行路径（`DistanceHelper`，含海陆切换）；
        /// 目标既不在部队也不在定居点（例如被别的机制挂住）时才退回直线距离。
        /// ⚠️ 直线距离会**低估**隔海的路程，所以只在兜底分支用。
        /// </summary>
        private static float ComputeDistance(Hero hero)
        {
            try
            {
                MobileParty main = MobileParty.MainParty;
                if (main == null || hero == null) return float.MaxValue;

                MobileParty targetParty = null;
                try { targetParty = hero.PartyBelongedTo; } catch { }
                if (targetParty != null && targetParty != main)
                {
                    return DistanceHelper.FindClosestDistanceFromMobilePartyToMobileParty(
                        main, targetParty, MobileParty.NavigationType.All);
                }

                Settlement targetSettlement = null;
                try { targetSettlement = hero.CurrentSettlement; } catch { }
                if (targetSettlement == null)
                { try { targetSettlement = hero.StayingInSettlement; } catch { } }
                if (targetSettlement != null)
                {
                    return DistanceHelper.FindClosestDistanceFromMobilePartyToSettlement(
                        main, targetSettlement, MobileParty.NavigationType.All);
                }

                // 兜底：直线距离（`GetMapPoint` 是原生聚合出口：定居点 → 囚禁方 → 所在部队）
                var point = hero.GetMapPoint();
                if (point == null) return float.MaxValue;
                return main.Position.Distance(point.Position);
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "算路程异常，按不可达处理：" + ex.Message);
                return float.MaxValue;
            }
        }

        /// <summary>邮资 = `clamp(20 + 距离 × 0.4, 20, 800)`。⚠️ 老版本没有 `Math.Clamp`，手写。</summary>
        private static int ComputePrice(float distance)
        {
            double p = PriceBase + distance * PricePerUnit;
            if (p < PriceMin) p = PriceMin;
            if (p > PriceMax) p = PriceMax;
            return (int)(p + 0.5);
        }

        /// <summary>是不是已经给他派过一封还在路上的</summary>
        private static bool IsOnTheWay(string heroId)
        {
            if (string.IsNullOrEmpty(heroId) || _pending == null) return false;
            for (int i = 0; i < _pending.Count; i++)
            {
                PigeonDispatch p = _pending[i];
                if (p != null && p.TargetHeroId == heroId) return true;
            }
            return false;
        }

        // ══════════════════════ 发信 ══════════════════════

        /// <summary>派出一封。返回是否真的派出去了（钱已扣、记录已落）。</summary>
        public static bool Dispatch(Hero hero)
        {
            try
            {
                string reason; int distance; int price;
                if (!CanSend(hero, out reason, out distance, out price))
                {
                    Hint(reason);
                    return false;
                }

                // ⚠️ 先扣钱再落记录：`GiveGoldAction` 内部按 min(金库, 金额) 夹，所以钱在上一步已经查过
                GiveGoldAction.ApplyBetweenCharacters(Hero.MainHero, null, price, false);

                int today = (int)CampaignTime.Now.ToDays;
                int days = MBRandom.RandomInt(1, 3);          // 1 或 2（右开区间）
                var rec = new PigeonDispatch
                {
                    TargetHeroId = hero.StringId,
                    TargetNameSnapshot = DisplayName(hero),
                    DispatchDay = today,
                    ArriveDay = today + days,
                    Price = price,
                    Distance = distance,
                };
                _pending.Add(rec);

                Hint(string.Format("信鸽已放飞：{0}，邮资 {1} 第纳尔，约 {2} 天后回信。", rec.TargetNameSnapshot, price, days));
                MeritDebug.LogPermanent(LogTag, string.Format(
                    "★派出★ 目标={0}（{1}）｜路程={2}｜邮资={3}｜派出日={4}｜回信日={5}｜在途={6}",
                    rec.TargetNameSnapshot, hero.StringId, distance, price, today, rec.ArriveDay, _pending.Count));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("信鸽：派出异常", ex);
                return false;
            }
        }

        // ══════════════════════ 每日到点 ══════════════════════

        /// <summary>
        /// 每日 tick（`MeritCampaignBehavior.OnDailyTick` 里调）：到点的信鸽弹确认。
        /// ⚠️ **一天只弹一封**并 `return`：同一天到点好几封时连弹窗口会盖住玩家（原生只有一个弹窗位）。
        /// ⚠️ 目标已经死了 / 被俘 / 找不到 ⇒ 记一行永久日志 + **原路退钱** + 作废，不留僵尸记录。
        /// </summary>
        public static void DailyTick()
        {
            try
            {
                if (_pending == null || _pending.Count == 0) return;
                int today = (int)CampaignTime.Now.ToDays;

                for (int i = _pending.Count - 1; i >= 0; i--)
                {
                    PigeonDispatch rec = _pending[i];
                    if (rec == null) { _pending.RemoveAt(i); continue; }
                    if (today < rec.ArriveDay) continue;

                    Hero hero = ResolveHero(rec.TargetHeroId);
                    string why = null;
                    if (hero == null) why = "他不在这个世界上了";
                    else if (!hero.IsAlive) why = "他已经不在了";
                    else if (hero.IsPrisoner) why = "他成了囚犯";
                    else if (hero.IsFugitive) why = "他还在逃亡";

                    if (why != null)
                    {
                        _pending.RemoveAt(i);
                        RefundAndVoid(rec, why);
                        continue;
                    }

                    _pending.RemoveAt(i);
                    ShowArrival(rec, hero);
                    return;                       // 一天只弹一封
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("信鸽：每日到点异常", ex);
            }
        }

        /// <summary>到点弹确认（在每日 tick 里调，不在 UI 回调栈里 —— 安全）。</summary>
        private static void ShowArrival(PigeonDispatch rec, Hero hero)
        {
            try
            {
                string name = DisplayName(hero);
                int days = rec.ArriveDay - rec.DispatchDay;
                string text = string.Format(
                    "信鸽飞了 {0} 天，把{1}的回信带回来了。要现在拆开看吗？", days, name);

                InformationManager.ShowInquiry(new InquiryData(
                    "信鸽回信",
                    text,
                    true, true,
                    "现在拆信",
                    "改日再说",
                    () => { MeritDeferredAction.Enqueue(() => OpenConversation(hero, rec)); },
                    () => { }), false);

                MeritDebug.LogPermanent(LogTag, string.Format(
                    "★回信★ 目标={0}（{1}）｜实走={2}天｜路程={3}｜邮资={4}｜已经弹确认面板",
                    name, hero.StringId, days, rec.Distance, rec.Price));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("信鸽：弹回信确认异常", ex);
            }
        }

        // ══════════════════════ 远程传书对话 ══════════════════════

        /// <summary>
        /// 拆信 ⇒ **远程传书对话**：先关掉盖在大地图上的界面（百科/部队/家族页都算），
        /// 再等场景退干净，最后开**地图对话**（`CampaignMapConversation`，不加载场景、人不挪窝）。
        /// ⚠️ 为什么不在点击回调里直接开：那是 Gauntlet 的 `Command.Click` 栈，拆界面 + 切对话会卡死（见 `MeritDeferredAction`）。
        /// </summary>
        private static void OpenConversation(Hero hero, PigeonDispatch rec)
        {
            try
            {
                if (hero == null || !hero.IsAlive) { Hint("……他已经不在了。"); return; }

                // ① 关掉盖在大地图上的界面（百科本身就是一层，不关就会压在对话上面）
                try { CloseEncyclopedia(); } catch { }
                try { MeritScreenHelper.CloseMapOverlays(); } catch { }

                // ② 等场景/大地图对话退干净，再开（次数上限后照常执行，不静默丢弃）
                MeritScreenHelper.RunWhenSceneClear("信鸽传书", () => OpenMapConversation(hero, rec));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("信鸽：拆信开对话异常", ex);
            }
        }

        /// <summary>程序化关百科（⚠️ 先判 `IsEncyclopediaOpen`，否层没建时 `CloseEncyclopedia` 会 NRE）。</summary>
        private static void CloseEncyclopedia()
        {
            MapScreen screen = MapScreen.Instance;
            if (screen == null) return;
            var enc = screen.EncyclopediaScreenManager;
            if (enc != null && enc.IsEncyclopediaOpen) enc.CloseEncyclopedia();
        }

        private static void OpenMapConversation(Hero hero, PigeonDispatch rec)
        {
            try
            {
                if (Hero.OneToOneConversationHero != null) { Hint("你现在正在和人说话，等说完再拆信吧。"); return; }
                if (Mission.Current != null) { Hint("你还在场景里，回到大地图再拆信吧。"); return; }
                if (!(GameStateManager.Current?.ActiveState is MapState)) { Hint("现在不方便传书，回大地图再试。"); return; }

                ConversationCharacterData playerData = new ConversationCharacterData(
                    CharacterObject.PlayerCharacter, PartyBase.MainParty);

                // ⚠️ 对方的 party 必须是他自己的（部队 → 所在定居点 → 兜底主队），
                //    不能照抄"队内对话"那套写死 `PartyBase.MainParty` —— 场景与敌我判定都会错。
                PartyBase partnerParty = ResolvePartnerParty(hero);
                ConversationCharacterData partnerData = new ConversationCharacterData(
                    hero.CharacterObject, partnerParty);

                CampaignMapConversation.OpenConversation(playerData, partnerData);
                MeritDebug.LogPermanent(LogTag, string.Format(
                    "★传书★ 已开地图对话：{0}（{1}）｜对方 party={2}",
                    DisplayName(hero), hero.StringId, partyName(partnerParty)));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("信鸽：开地图对话异常", ex);
                Hint("传书没能开始，回大地图再试一次。");
            }
        }

        private static string partyName(PartyBase p)
        {
            try
            {
                if (p == null) return "(空)";
                if (p.MobileParty != null) return "部队:" + (p.MobileParty.Name != null ? p.MobileParty.Name.ToString() : p.MobileParty.StringId);
                if (p.Settlement != null) return "定居点:" + (p.Settlement.Name != null ? p.Settlement.Name.ToString() : p.Settlement.StringId);
                return "(其它)";
            }
            catch { return "(?)"; }
        }

        /// <summary>对方的 party：自己的部队 → 所在定居点 → 兜底玩家主队。⚠️ 兜底是最后手段，正常不该走到。</summary>
        private static PartyBase ResolvePartnerParty(Hero hero)
        {
            try
            {
                if (hero.PartyBelongedTo != null && hero.PartyBelongedTo.Party != null) return hero.PartyBelongedTo.Party;
            }
            catch { }
            try
            {
                if (hero.CurrentSettlement != null && hero.CurrentSettlement.Party != null) return hero.CurrentSettlement.Party;
            }
            catch { }
            try
            {
                if (hero.StayingInSettlement != null && hero.StayingInSettlement.Party != null) return hero.StayingInSettlement.Party;
            }
            catch { }
            try { return PartyBase.MainParty; } catch { return null; }
        }

        // ══════════════════════ 退款 / 工具 ══════════════════════

        /// <summary>目标不可达 ⇒ 原路退钱 + 作废 + 永久日志（绝不静默吞掉玩家的钱）。</summary>
        private static void RefundAndVoid(PigeonDispatch rec, string why)
        {
            try
            {
                if (rec.Price > 0)
                {
                    try { GiveGoldAction.ApplyBetweenCharacters(null, Hero.MainHero, rec.Price, false); }
                    catch (Exception gex) { MeritModSubModule.LogError("信鸽：退款异常", gex); }
                }
                MeritDebug.LogPermanent(LogTag, string.Format(
                    "★作废退款★ 目标={0}（{1}）⇒ {2}；邮资 {3} 已退回",
                    rec.TargetNameSnapshot ?? "(未知)", rec.TargetHeroId, why, rec.Price));
                Hint(string.Format("信鸽没能把信送到：{0}。邮资 {1} 第纳尔已退回。", why, rec.Price));
            }
            catch (Exception ex) { MeritModSubModule.LogError("信鸽：作废退款异常", ex); }
        }

        private static Hero ResolveHero(string heroId)
        {
            try
            {
                if (string.IsNullOrEmpty(heroId)) return null;
                return Hero.FindFirst(h => h != null && h.StringId == heroId);
            }
            catch { return null; }
        }

        private static string DisplayName(Hero hero)
        {
            try
            {
                if (hero == null) return "(未知)";
                if (hero.Name != null) { string s = hero.Name.ToString(); if (!string.IsNullOrEmpty(s)) return s; }
                return string.IsNullOrEmpty(hero.StringId) ? "(未知)" : hero.StringId;
            }
            catch { return "(未知)"; }
        }

        private static void Hint(string text)
        {
            try { if (!string.IsNullOrEmpty(text)) InformationManager.DisplayMessage(new InformationMessage(text)); }
            catch { }
        }

        // ══════════════════════ 存档 ══════════════════════

        public static List<string> SaveToStrings()
        {
            try { return _pending.Select(p => JsonConvert.SerializeObject(p, Formatting.None)).ToList(); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("信鸽：保存异常", ex);
                return new List<string>();
            }
        }

        /// <summary>
        /// 读档：独立键在旧档里不存在 ⇒ `SyncData` 回填 null ⇒ 按空列表处理（天然向后兼容，不动 `Merit_Ver`）。
        /// 坏条跳过、不连累全档。
        /// </summary>
        public static void LoadFromStrings(List<string> strings)
        {
            _pending = new List<PigeonDispatch>();
            int bad = 0;
            if (strings != null)
            {
                foreach (string s in strings)
                {
                    try
                    {
                        var rec = JsonConvert.DeserializeObject<PigeonDispatch>(s);
                        if (rec != null && !string.IsNullOrEmpty(rec.TargetHeroId)) _pending.Add(rec);
                        else bad++;
                    }
                    catch { bad++; }
                }
            }
            MeritDebug.Log(LogTag, string.Format("内嵌信鸽加载：在途 {0} 封（坏条跳过 {1}）", _pending.Count, bad));
        }

        /// <summary>读档体检：目标已经不存在的记录直接作废（退钱），不留在队列里等每天重试。</summary>
        public static void AuditAfterLoad()
        {
            try
            {
                if (_pending == null || _pending.Count == 0) return;
                int voided = 0;
                for (int i = _pending.Count - 1; i >= 0; i--)
                {
                    PigeonDispatch rec = _pending[i];
                    if (rec == null) { _pending.RemoveAt(i); voided++; continue; }
                    Hero hero = ResolveHero(rec.TargetHeroId);
                    if (hero != null) continue;
                    _pending.RemoveAt(i);
                    RefundAndVoid(rec, "读档后找不到这个人");
                    voided++;
                }
                if (voided > 0)
                {
                    MeritDebug.LogPermanent(LogTag, string.Format("★读档体检★ 作废 {0} 封在途信鸽（目标已不存在）", voided));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("信鸽：读档体检异常", ex); }
        }

        /// <summary>开新战役时清空（照其它 Manager 的做法，必须挂到 `OnNewGame`）。</summary>
        public static void Clear()
        {
            _pending = new List<PigeonDispatch>();
            MeritDebug.Log(LogTag, "已清空（新战役）");
        }
    }
}
