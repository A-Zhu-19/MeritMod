using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;

namespace MeritMod.Core
{
    /// <summary>
    /// 【封闭原生分封路径】—— 让玩家**只能走我们的骑士领分封**（2026-10-02 维护者拍板）。
    ///
    /// 【为什么封】
    ///   原生"同伴 → 领主"那条路（`CompanionRolesCampaignBehavior` 的 `turn_companion_to_lord_*` 对话链，
    ///   共 15 步）最终调 `Clan.CreateCompanionToLordClan`（`Clan.cs:1340`），而它**最后一步**是
    ///   `ChangeOwnerOfSettlementAction.ApplyByGift(settlement, hero)`（`Clan.cs:1352`）——
    ///   **把整个村庄的所有权送出去**；而且它假定了"玩家家族必属于某个王国"
    ///   （通知里写死 `Clan.PlayerClan.Kingdom.Name` ⇒ 无王国时必 NRE，详见经验库 6.49）。
    ///   我们的设计是「**村庄归属不变，只把村庄绑在家族身上**（观感上是分封）」⇒ 这条路与设计冲突，必须封。
    ///
    /// 【封哪里 —— 已核实"只有一个入口"】
    ///   `Clan.CreateCompanionToLordClan` 在**整棵反编译树里只有一个调用点**：就是那条对话链
    ///   ⇒ 拦住它的**入口条件** `turn_companion_to_lord_on_condition` 即可，**不会漏网**。
    ///
    /// ⚠️ **故意不封的另一条**：`KingdomManager.cs:289` 的 `ApplyByGift`（**王国正常分封**：玩家当国王时
    ///   给家族封地）。那是原生政治机制本身，封了会让"国王分封"整体失效 ⇒ **保持原样**。
    ///
    /// 【挂载】`[HarmonyPatch]` 特性式，由 `MeritModSubModule.cs:108` 的 `PatchAll` 自动扫描（同 `SquireNativeRecruitBlocker`）。
    ///
    /// ⚠️ **可控开关**：`Enabled` 置 false 即恢复原生那条路（排查用，不必改代码）。
    /// </summary>
    [HarmonyPatch(typeof(CompanionRolesCampaignBehavior))]
    public static class VassalNativeFiefBlockPatch
    {
        /// <summary>是否封闭原生分封入口（排查时可临时置 false 恢复原行为）</summary>
        public static bool Enabled = true;

        /// <summary>
        /// 原生"我想奖赏你（封你为领主）"这条选项的**条件函数**。
        /// 返回 false ⇒ 选项不出现 ⇒ 整条 15 步链走不到 ⇒ `CreateCompanionToLordClan` 不会被调用。
        /// </summary>
        [HarmonyPatch("turn_companion_to_lord_on_condition")]
        [HarmonyPrefix]
        public static bool Prefix(ref bool __result)
        {
            try
            {
                if (!Enabled) return true;      // 开关关掉 ⇒ 放行原生逻辑
                __result = false;               // 选项不出现
                return false;                   // 跳过原方法
            }
            catch
            {
                // ⚠️ 任何异常都必须放行原生（绝不让补丁把对话树弄坏）
                return true;
            }
        }
    }
}
