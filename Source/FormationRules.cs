using System;

// 部队编制的纯函数规则：技能差、转训天数/小时、换装费。全部输入都是普通数值，便于离线回归。
namespace MeritMod.Core.Formations
{
    public static class FormationRules
    {
        public const int MinTrainingHours = 24;

        /// <summary>
        /// 整编训练是否正在推进：只有自动整编开启且未因最低人数暂停时，Training 任务才会获得训练小时/结业。
        /// 其余暂停态（玩家关闭自动整编、最低人数不足暂停）下任务与进度保留，但不应作为自动募兵的完成投影，
        /// 也不应继续占用自动募兵的可支配金库预留。
        /// </summary>
        public static bool IsTrainingProgressActive(bool autoEnabled, bool pausedForMinimum)
        {
            return autoEnabled && !pausedForMinimum;
        }

        /// <summary>
        /// 自动真实募兵可支配的侍从金库：现有金库扣除在训任务尚未支付的侍从承诺，低于 0 按 0。
        /// 训练承诺金额为 long，避免多批任务累计溢出。
        /// </summary>
        public static long SpendableGold(int gold, long unpaidCaptainCommitment)
        {
            return Math.Max(0L, (long)gold - Math.Max(0L, unpaidCaptainCommitment));
        }

        /// <summary>技能等级在 0~300 线性归一，超过 300 封顶。</summary>
        public static double NormalizedF(int skill)
        {
            if (skill <= 0) return 0.0;
            if (skill >= 300) return 1.0;
            return skill / 300.0;
        }

        /// <summary>加权技能缺口；缺副武器时剩余权重同比归一。</summary>
        public static double WeightedSkillGap(int mainGap, int moveGap, int secondaryGap,
            double mainWeight = 0.5, double moveWeight = 0.3, double secondaryWeight = 0.2, bool hasSecondary = true)
        {
            mainGap = Math.Max(0, mainGap); moveGap = Math.Max(0, moveGap); secondaryGap = Math.Max(0, secondaryGap);
            double wm = Math.Max(0, mainWeight), wv = Math.Max(0, moveWeight), ws = hasSecondary ? Math.Max(0, secondaryWeight) : 0;
            double total = wm + wv + ws;
            if (total <= 0) return 0;
            return (mainGap * wm + moveGap * wv + (hasSecondary ? secondaryGap * ws : 0)) / total;
        }

        /// <summary>
        /// 队长专项得分（0~1）：沿用目标兵种主武器/移动/副武器权重，代入队长对应技能的 f 值。
        /// 缺副武器时剩余权重同比归一。
        /// </summary>
        public static double SpecialtyScore(int mainSkill, int moveSkill, int secondarySkill,
            double mainWeight = 0.5, double moveWeight = 0.3, double secondaryWeight = 0.2, bool hasSecondary = true)
        {
            double wm = Math.Max(0, mainWeight), wv = Math.Max(0, moveWeight), ws = hasSecondary ? Math.Max(0, secondaryWeight) : 0;
            double total = wm + wv + ws;
            if (total <= 0) return 0;
            return (NormalizedF(mainSkill) * wm + NormalizedF(moveSkill) * wv + (hasSecondary ? NormalizedF(secondarySkill) * ws : 0)) / total;
        }

        /// <summary>加成前同阶/跨阶（仅由数据决定，自动转训不走跨阶）训练天数。</summary>
        public static int TrainingDays(int skillGap, int dailySkillGap, int nobleExtraDays, int baseAdaptationDays = 1)
        {
            if (skillGap < 0) skillGap = 0;
            if (dailySkillGap <= 0) throw new ArgumentOutOfRangeException("dailySkillGap");
            int days = Math.Max(0, baseAdaptationDays) + (skillGap + dailySkillGap - 1) / dailySkillGap + Math.Max(0, nobleExtraDays);
            return days;
        }

        /// <summary>
        /// 队长统御与专项加权的时间缩短率（0~1）。统御和专项各占一半。
        /// </summary>
        public static double TimeShorteningRate(int leadershipSkill, double specialtyScore, int capPercent)
        {
            double cap = Math.Max(0, Math.Min(100, capPercent)) / 100.0;
            double f = 0.5 * NormalizedF(leadershipSkill) + 0.5 * Math.Max(0, Math.Min(1, specialtyScore));
            return cap * f;
        }

        /// <summary>
        /// 应用队长时间加成：先在 baseHours（已含适应天/技能天/贵族额外天）上乘缩短率，再按小时向上取整，至少 24 小时。
        /// </summary>
        public static int TrainingHours(int baseHours, int leadershipSkill, double specialtyScore, int timeCapPercent)
        {
            int before = Math.Max(0, baseHours);
            double rate = TimeShorteningRate(leadershipSkill, specialtyScore, timeCapPercent);
            double after = before * (1.0 - rate);
            int hours = (int)Math.Ceiling(after - 1e-9);
            return Math.Max(MinTrainingHours, hours);
        }

        /// <summary>队长管理减免率 = 上限 × f(管理)。</summary>
        public static double ManagementDiscountRate(int managementSkill, int managementCapPercent)
        {
            return Math.Max(0, Math.Min(100, managementCapPercent)) / 100.0 * NormalizedF(managementSkill);
        }

        /// <summary>
        /// 单人换装费：ceil(原生招募价 × 基础费率 × 贵族系数 × (1 − 管理减免率))，只取整一次。
        /// 默认费率 50%，贵族加成 +50% 即系数 1.5。报价异常（非正价格/费率）由调用方识别，不当作免费。
        /// </summary>
        public static int ExchangeRate(int nativeRecruitPrice, int baseRatePercent, bool noblePremium,
            int nobleExtraPercent, int managementSkill, int managementCapPercent)
        {
            if (nativeRecruitPrice <= 0) return 0;
            double rate = Math.Max(0, Math.Min(100, baseRatePercent)) / 100.0;
            double noble = noblePremium ? 1.0 + Math.Max(0, Math.Min(100, nobleExtraPercent)) / 100.0 : 1.0;
            double discount = ManagementDiscountRate(managementSkill, managementCapPercent);
            double raw = nativeRecruitPrice * rate * noble * (1.0 - discount);
            if (raw <= 0) return 0;
            double rounded = Math.Ceiling(raw - 1e-9);
            if (rounded > int.MaxValue) return int.MaxValue;
            return (int)rounded;
        }

        /// <summary>玩家承担额 = max(0, 整编总价 − 队长可用金)；主队/共用钱包直接传 captainAvailable=0。</summary>
        public static int PlayerShare(int totalPrice, int captainAvailable)
        {
            return Math.Max(0, totalPrice - Math.Max(0, captainAvailable));
        }

        /// <summary>
        /// 统一的花费播报措辞：侍从队明确「玩家实付」与「侍从部队自费」两侧金额。
        /// 主队/家族分队没有独立侍从金库：includeCaptain=false 时只播报玩家实付，不再显示自费 0。
        /// 用负数保护为 0。
        /// </summary>
        public static string PaymentReport(int playerPay, int captainPay, bool includeCaptain = true)
        {
            if (!includeCaptain) return string.Format("玩家实付 {0} 第纳尔", Math.Max(0, playerPay));
            return string.Format("玩家实付 {0} 第纳尔，侍从部队自费 {1} 第纳尔",
                Math.Max(0, playerPay), Math.Max(0, captainPay));
        }

        /// <summary>是否超过玩家支付确认阈值（严格大于才需要确认；等于阈值自动执行）。</summary>
        public static bool NeedsConfirmation(int playerShareAmount, int threshold)
        {
            return playerShareAmount > Math.Max(0, threshold);
        }

        /// <summary> diplomacy: 向上取整的整数除法，负数异常保护。</summary>
        public static int CeilDiv(int a, int b)
        {
            if (b <= 0) throw new ArgumentOutOfRangeException("b");
            if (a <= 0) return 0;
            return (a + b - 1) / b;
        }
    }
}
