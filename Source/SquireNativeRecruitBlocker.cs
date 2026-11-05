using System;
using System.Collections.Generic;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Party;

namespace MeritMod.Core
{
    /// <summary>
    /// 拦掉原生 AI 对「侍从部队」的招募，让侍从的招募**完全**由我们自己的两条入口接管：
    ///   · `SquireSettlementRecruitPatch`（进村瞬间，含跟随/军团等一切进村场景）；
    ///   · `SquirePartyBrain.TryAutoRecruit`（非跟随模式下主动赶路去村）。
    /// ⚠️ 只拦不发：本补丁只负责挡住原生的随机招募；真正招人的是上面两条入口。
    ///   ⚠️ 如果哪天我们的入口又出现"不招"的场景，现象会是"队伍不增兵"而不是"队伍被随机塞兵"
    ///   —— 此时查 `TryAutoRecruit` 的模式排除与 `RecruitOnSettlementEntered` 的开关判据。
    ///
    /// 【为什么要拦（2026-09-16 反编译实证）】
    ///   玩家设了「帝国精英具装骑兵」，侍从却在荣军院招回了 `imperial_recruit`，且日志里
    ///   **没有任何** `[募兵] … 按偏好招募 / 放弃招募 / 招募N人` ⇒ 那波招募不是我们自己的代码干的。
    ///   真实来源是原生 `RecruitmentCampaignBehavior`：
    ///     · `HourlyTickParty`（v1.4:291）—— 队伍停在定居点里时**每小时**一次；
    ///     · `OnBeforeSettlementEntered`（v1.4:563）—— 进村瞬间对同一支队**连跑 7 轮**。
    ///   两者都汇到私有方法 `CheckRecruiting`（v1.4:414），而它的第一道门是
    ///   `!mobileParty.IsLordParty`，其中 `IsLordParty = _partyComponent is LordPartyComponent`
    ///   （`MobileParty.cs:4177`）—— 我们的侍从队正是用 `LordPartyComponent.CreateLordParty(...)`
    ///   建的（`SquirePartyBrain.cs:204`）⇒ **侍从队天生就是「领主队」，完美通过这道门**。
    ///   于是 `RecruitVolunteersFromNotable`（v1.4:504）从权贵池里**随机**抓一个非空槽塞进侍从队，
    ///   我们的 `OnTroopRecruited` 只负责记账，就把它原样记成了「带队招募」。
    ///
    /// 【附带修掉的第二个后果】
    ///   原生每次进村 7 轮 + 每小时 1 轮，会把**荣军院权贵池掏空**；池子空了，我们自己
    ///   按偏好的招募也就没兵可招 —— 这是同一个根因的另一面。
    ///
    /// 【判据与边界】
    ///   · 只拦「队长是侍从」的队（`SquireManager.IsSquire`，全项目唯一侍从判据）。
    ///   · 玩家主队、其他领主、商队、原生同伴队**一律放行**（返回 true = 继续走原生）。
    ///   · 荣军院驻军 / 护民队 / 募兵队都是无队长 `CustomPartyComponent`（`IsLordParty = false`），
    ///     本来就过不了原生那道门，这里也会因 `LeaderHero == null` 直接放行，**互不干扰**。
    ///   · v1.3.15 与 v1.4 该文件行号完全一致（291/414/499/504/563），特性式补丁两版通吃。
    ///
    /// 【挂载】走 `[HarmonyPatch]` 特性，由 `MeritModSubModule.cs:83` 的 `PatchAll` 自动扫描。
    ///   目标方法在 v1.3 与 v1.4 **都已核对存在**，不会拖垮整个 PatchAll。
    /// </summary>
    [HarmonyPatch(typeof(RecruitmentCampaignBehavior), "CheckRecruiting")]
    internal static class SquireNativeRecruitBlocker
    {
        /// <summary>日志节流：队伍 StringId → 最后一次报过的游戏天（同一支队同一天只报一行）</summary>
        private static readonly Dictionary<string, int> _lastLogDay =
            new Dictionary<string, int>(StringComparer.Ordinal);

        /// <summary>「补丁活着」的证据：第一次被调用时报一行（不依赖是否真的拦下）</summary>
        private static bool _announced;

        /// <summary>
        /// Prefix：返回 false = 跳过原生 AI 招募。
        /// ⚠️ 全程 try-catch，任何异常都 `return true` 放行原生 ——
        ///    补丁出错绝不能改变游戏行为（铁律：Prefix 必须兜底）。
        /// </summary>
        private static bool Prefix(MobileParty mobileParty)
        {
            try
            {
                if (mobileParty == null) return true;

                Hero leader = mobileParty.LeaderHero;
                if (leader == null) return true;                  // 无队长队（驻军/护民队/募兵队）本就不归原生管
                if (!SquireManager.IsSquire(leader)) return true; // 玩家本人 / 原生同伴 / 其他领主：一律不动

                AnnounceOnce();
                LogBlocked(mobileParty, leader);
                return false;
            }
            catch (Exception ex)
            {
                try { MeritModSubModule.LogError("SquireNativeRecruitBlocker.Prefix异常", ex); } catch { }
                return true;
            }
        }

        /// <summary>
        /// 补丁已生效的**正面证据**（只报一次，可检索）。
        /// ⚠️ 用 `MasterEnabled` 兜住：调试日志总开关关着时不占掉这一次机会 ——
        ///   否则玩家在 MCM 里打开开关后反而永远看不到这行「已生效」。
        /// </summary>
        private static void AnnounceOnce()
        {
            if (_announced) return;
            if (!MeritDebug.MasterEnabled) return;
            _announced = true;
            MeritDebug.Log("募兵", "[募兵] 原生AI招募拦截已生效：侍从部队的招募改由偏好逻辑接管");
        }

        /// <summary>同一支队同一天只报一行；条数超限时整体清空重来（防长局里无限增长）</summary>
        private static void LogBlocked(MobileParty mp, Hero leader)
        {
            try
            {
                string id = !string.IsNullOrEmpty(mp.StringId) ? mp.StringId : leader.StringId;
                int day = MeritDataManager.GetCurrentDay();

                int last;
                if (_lastLogDay.TryGetValue(id, out last) && last == day) return;
                if (_lastLogDay.Count > 256) _lastLogDay.Clear();
                _lastLogDay[id] = day;

                MeritDebug.Log("募兵", string.Format("[募兵] 拦下原生AI招募：{0}（第{1}天，同日不重复）",
                    leader.Name != null ? leader.Name.ToString() : leader.StringId, day));
            }
            catch { }
        }
    }
}
