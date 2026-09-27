using System;
using TaleWorlds.CampaignSystem.Settlements;

namespace MeritMod.Core
{
    /// <summary>
    /// 荣军院**酒馆收入**（2026-09-16，维护者定案）。
    ///
    /// ⚠️ 命名：本类是「算酒馆每天赚多少钱」，与 `MeritHallTavernService`（**打开酒馆场景**的那个）
    ///   是两回事 —— 起名时撞过一次车，故此处刻意用 Income 区分，两者不要混。
    ///
    /// ⚠️ 本类**只算不给钱**，是纯函数 —— 调用方是 `MeritClanFinanceModel.CalculateClanIncome`，
    ///   而那个方法会被 UI **反复调用**（每次打开家族财务面板/刷新提示都会调）。
    ///   在那里给钱必然重复给；正确做法是把金额加进 `ExplainedNumber`，
    ///   由原生按 `收入 − 支出` 统一结算入账，同时自动出现在「大地图金额汇总」里。
    ///
    /// 【公式（维护者拍板）】
    ///   · 基础：村庄户数（`Village.Hearth`）× 1 第纳尔/户
    ///   · 加成：每名**工作人员 +10%** —— 工作人员 = 驻留头人（平民 + 贵族，走 CountStationed）
    ///     **+ 侍女职位 1 位**（2026-09-27 维护者拍板：荣军院的「侍女」职位算一名工作人员 ⇒ **额外 +10% 税收**）
    ///   · 日收入 = 户数 × 1 × (1 + 0.1 × 工作人员数)
    ///   例：500 户 + 3 名驻留头人 + 1 位侍女 ⇒ 500 × 1.4 = 700 第纳尔/天
    ///   · 村庄状态非正常（被劫掠/烧毁）⇒ **归零**（与原生村庄收入口径一致）
    ///   · **不参与**原生的收入平滑（`RevenueSmoothenFraction`），数字直观
    /// ⚠️ 侍女**不算头人**（不占头人栏位、不给平民头人那份 +10% 产业）⇒ `CountStationed` 已把她排除，
    ///    这里**显式 +1** 是唯一给她的加成点；她阵亡/不在岗时 `IsPostActive` 为假，加成随之消失。
    /// </summary>
    internal static class MeritTavernIncomeService
    {
        /// <summary>每户人家的基础日收入（第纳尔）</summary>
        public const int GoldPerHearth = 1;

        /// <summary>每名工作人员的加成（10%）</summary>
        public const float BonusPerWorker = 0.10f;

        /// <summary>算该荣军院酒馆的日收入（0 表示没有收入 / 村庄状态异常）</summary>
        public static int GetDailyIncomeFor(Settlement s, out int hearths, out int workers)
        {
            hearths = 0;
            workers = 0;
            if (s == null || s.Village == null) return 0;

            // 村庄被打/被烧的时候酒馆自然没生意
            try
            {
                if (s.Village.VillageState != Village.VillageStates.Normal) return 0;
            }
            catch { return 0; }

            int h = 0;
            try { h = (int)s.Village.Hearth; } catch { }
            if (h <= 0) return 0;

            int w = 0;
            try { w = MeritHallStationService.CountStationed(s); } catch { }
            // ⭐ 侍女职位：算 1 名工作人员 ⇒ 额外 +10%（唯一加成点，见类顶部说明）
            try { if (MeritHallMaidService.IsPostActive(s)) w += 1; } catch { }

            hearths = h;
            workers = w;

            float mult = 1f + BonusPerWorker * w;
            int income = (int)Math.Round(h * (float)GoldPerHearth * mult);
            return income > 0 ? income : 0;
        }
    }
}
