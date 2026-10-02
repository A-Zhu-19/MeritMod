using System;

namespace MeritMod.Core
{
    /// <summary>
    /// 兵种等阶（原生 `CharacterObject.Tier`）→ 分级击杀索引的换算。
    ///
    /// ⚠️⚠️ 为什么必须钳制（2026-09-24，反编译钉死）：
    ///   原生 `DefaultCharacterStatsModel.GetTier` 是
    ///   `IsHero ? 0 : Clamp(ceil((Level - 5) / 5), 0, MaxCharacterTier(=6))`
    ///   ⇒ **合法取值是 0..6**：英雄恒 0；`Level <= 5` 的杂兵（农民/民兵一类）也是 0。
    ///   直接写 `KillsByTier[tier - 1]` 会得到下标 -1 ⇒ `IndexOutOfRangeException`，
    ///   而它发生在 `MeritMissionBehavior.OnAgentRemoved` 的 catch 里 ⇒
    ///   **表现成"某些击杀莫名不计"**（静默失败，极难查）。
    ///
    /// ⚠️ 另注：项目里还有一套**自建**的"兵种等阶" `SquirePromotionService.GetTroopTier`
    ///   （沿 `UpgradeTargets` 反向递归的升级树深度，1..∞），与本类的原生 Tier **不是一回事**，
    ///   本类一律指**原生那套**。
    /// </summary>
    public static class MeritTier
    {
        /// <summary>分级档位数（T1..T6）</summary>
        public const int TierCount = 6;

        /// <summary>把原生 Tier 换算成分级索引（0..5）：`&lt;= 1` 归 T1、`&gt;= 6` 归 T6</summary>
        public static int ToIndex(int nativeTier)
        {
            if (nativeTier <= 1) return 0;
            if (nativeTier >= TierCount) return TierCount - 1;
            return nativeTier - 1;
        }

        /// <summary>索引 → 显示档位号（1..6）</summary>
        public static int ToTier(int index)
        {
            if (index < 0) return 1;
            if (index >= TierCount) return TierCount;
            return index + 1;
        }
    }

    /// <summary>
    /// 战功权重快照（从 MCM 读一次；异常/未就绪一律回退默认值，绝不抛、绝不静默）。
    ///
    /// ⚠️ `VeteranRecord.MeritScore` 会被**每帧路径**间接读到
    ///   （`PartyBase.get_PartySizeLimit` 的 Postfix → `GetSquireMerit` → 全表线性扫），
    ///   所以这里**不做缓存**：每次读几个属性比"缓存 + 失效"更便宜，也不会读到脏值。
    ///
    /// ⚠️⚠️ 改权重会**立刻重算全部历史档案**（`MeritScore` 是实时计算属性、不落盘）⇒
    ///   老兵分栏线（`IsVeteran` ≥1000）、侍从等阶（1000/3000/10000）、自由点数都会跟着变。
    /// </summary>
    public struct MeritWeights
    {
        public int ServiceDay;
        public int Battle;
        public int LordKill;
        public int FirstOverWall;
        public int BreakFormation;
        public int CaptureBanner;
        public int LeadKill;
        public int LeadBattle;
        public int CaptainBattle;
        public int CaptainKill;
        public float GlobalMultiplier;

        /// <summary>默认值（MCM 取不到时用；与 `MeritModSettings` 的默认值保持一致）</summary>
        public static MeritWeights Defaults()
        {
            return new MeritWeights
            {
                ServiceDay = 5,
                Battle = 5,
                LordKill = 10,
                FirstOverWall = 15,
                BreakFormation = 15,
                CaptureBanner = 10,
                // 领军/队长四项按维护者方案「不变」
                LeadKill = 1,
                LeadBattle = 3,
                CaptainBattle = 2,
                CaptainKill = 1,
                GlobalMultiplier = 1f
            };
        }

        public static MeritWeights Current
        {
            get
            {
                MeritWeights w = Defaults();
                try
                {
                    MeritModSettings s = MeritModSettings.Instance;
                    if (s == null) return w;

                    w.ServiceDay = s.MeritWeightServiceDay;
                    w.Battle = s.MeritWeightBattle;
                    w.LordKill = s.MeritWeightLordKill;
                    w.FirstOverWall = s.MeritWeightFirstOverWall;
                    w.BreakFormation = s.MeritWeightBreakFormation;
                    w.CaptureBanner = s.MeritWeightCaptureBanner;
                    w.GlobalMultiplier = s.MeritGlobalMultiplier;
                }
                catch (Exception ex)
                {
                    // 读设置失败不改变战功口径（继续用默认值），但**必须留痕且只留一次**
                    ReportWeightError(ex);
                }
                return w;
            }
        }

        /// <summary>陷阵阈值（单人单场击杀达到此数即记一次陷阵；一场战斗可多人获得）</summary>
        public static int BreakFormationThreshold
        {
            get
            {
                try
                {
                    MeritModSettings s = MeritModSettings.Instance;
                    if (s != null)
                    {
                        int t = s.MeritBreakFormationKillThreshold;
                        if (t < 1) t = 1;
                        if (t > 100) t = 100;
                        return t;
                    }
                }
                catch (Exception ex) { ReportWeightError(ex); }
                return 10;
            }
        }

        private static bool _weightErrorLogged;
        private static bool _scoreErrorLogged;

        /// <summary>读权重失败：只报一次（这条会在每帧路径上被调到，不能刷屏）</summary>
        internal static void ReportWeightError(Exception ex)
        {
            if (_weightErrorLogged) return;
            _weightErrorLogged = true;
            try
            {
                MeritModSubModule.LogError("战功权重读取失败 ⇒ 本局回退默认权重（本条只报一次）", ex);
            }
            catch { }
        }

        /// <summary>
        /// `MeritScore` 计算抛异常：只报一次。
        /// ⚠️ 战功是**死亡分配 / 遣散 / 升级 / 取回 / 等阶判定**的唯一排序键，
        ///   静默归零会让"低战功先死、先遣散"的逻辑错乱（老档案会被当炮灰优先清掉）。
        /// </summary>
        public static void ReportScoreError(Exception ex)
        {
            if (_scoreErrorLogged) return;
            _scoreErrorLogged = true;
            try
            {
                MeritModSubModule.LogError("战功(MeritScore)计算异常 ⇒ 该档案按 0 计（本条只报一次，请把日志发给助手）", ex);
            }
            catch { }
        }
    }

    /// <summary>
    /// ⭐ **晋升奖励的唯一算法**（维护者 2026-09-26 拍板方案 A：三样奖励**全部按战功**）。
    ///
    /// ⚠️ **面板显示的可分配预算**（`MeritPanelVM.OnEquipmentConfirmed`）与**真正发放**
    ///   （`SquirePromotionService.SetHeroSkills` / `SetUnspentPoints`）**必须调同一处** ——
    ///   以前公式在两边各写一遍，改一处就会变成"面板显示 100 点、实际只给 80 点"这种**零报错**的不一致。
    ///
    /// 公式（整数除法，除不尽向下取整）：
    ///   · **属性点**     = 战功 / `MeritPerAttributePoint`（MCM，默认 100）
    ///   · **专精点**     = 战功 / `MeritPerFocusPoint`（MCM，默认 100）
    ///   · **自由熟练度** = 战功 / `MeritPerFreeProficiencyPoint`（MCM，**默认 1**）
    ///
    /// ⭐ **2026-10-02 维护者改口径：自由熟练度改成 1:1**（每 1 点战功给 1 点熟练度）——
    ///   原来默认 100（每 100 战功 1 点），玩家看到"战功 665 只给 6 点"就以为丢了点数
    ///   （维护者转述的现象："战功显示 300、自由熟练度只有 2~3"，根子就是这个 **100:1 的换算从没在界面上露出来**）。
    ///   ⚠️ **属性点 / 专精点仍是 100:1**（维护者 2026-10-02 明确只改熟练度这一个）。
    ///   ⚠️⚠️ **属性名同时从 `MeritPerProficiencyPoint` 改成 `MeritPerFreeProficiencyPoint`，这是有意为之、别改回去**：
    ///     MCM 的 JSON 是**按属性名存值**的（实测玩家存档里就是 `"MeritPerProficiencyPoint": 100`）⇒
    ///     **只改默认值而不改名 = 老玩家 JSON 里那个 100 会被读回来、新默认值压根不生效**；
    ///     改了名 ⇒ 新键在 JSON 里不存在 ⇒ 走 C# 里的新默认值。MCM 读档时只按定义逐个取值、**多余键直接忽略且不报错**
    ///     （`BaseSettingsJsonConverter.cs:60-67`），写回时只写当前定义 ⇒ **旧键会在下次保存时自动清掉**，不会残留。
    ///     ⇒ 代价：老玩家**自己调过**的这个值会被重置为新默认 1（这正是"刷新默认值"要达到的效果）。
    ///
    /// ⚠️ 旧口径「自由熟练度 = 服役天数×系数 + 击杀×系数」**自本版起废弃**，MCM 那两个选项已删除；
    ///   玩家 JSON 里残留的 `ProficiencyPerServiceDay` / `ProficiencyPerKill` 两个键**不会再被读取**
    ///   （留着无害、也不会被写回，属于**静默归档**，不需要清理存档）。
    /// </summary>
    public static class MeritPromotionReward
    {
        public const int DefaultMeritPerAttributePoint = 100;
        public const int DefaultMeritPerFocusPoint = 100;
        /// <summary>自由熟练度默认 **1**（= 每 1 点战功给 1 点熟练度，维护者 2026-10-02 定的 1:1）。
        /// ⚠️ 常量名与 MCM 属性名保持同名（虽不含 "Free" 也不参与 JSON 键，但避免以后搜索时把
        ///    它误当成"MCM 那个旧属性名还在"）</summary>
        public const int DefaultMeritPerFreeProficiencyPoint = 1;

        /// <summary>防御式整除：`per` 取不到 / 为 0（坏 JSON）时退回默认阈值，**绝不做除零**</summary>
        private static int Div(int merit, int per, int fallback)
        {
            if (merit <= 0) return 0;
            if (per <= 0) per = fallback;
            int n = merit / per;
            return n > 0 ? n : 0;
        }

        /// <summary>属性点 = 战功 / 阈值</summary>
        public static int AttributePoints(int merit)
        {
            MeritModSettings s = MeritModSettings.Instance;
            return Div(merit, s != null ? s.MeritPerAttributePoint : DefaultMeritPerAttributePoint,
                DefaultMeritPerAttributePoint);
        }

        /// <summary>专精点 = 战功 / 阈值</summary>
        public static int FocusPoints(int merit)
        {
            MeritModSettings s = MeritModSettings.Instance;
            return Div(merit, s != null ? s.MeritPerFocusPoint : DefaultMeritPerFocusPoint,
                DefaultMeritPerFocusPoint);
        }

        /// <summary>
        /// 自由熟练度 = 战功 / 阈值（玩家在熟练度面板自己分配）。
        /// ⚠️ 阈值来自 MCM `MeritPerFreeProficiencyPoint`（**2026-10-02 起默认 1 = 1:1**；
        ///    属性名从 `MeritPerProficiencyPoint` 换过，**改名是为了让老玩家 JSON 里的旧值 100 失效**，
        ///    详见本类头部注释 —— 别"顺手改回旧名"）。
        /// </summary>
        public static int FreeProficiency(int merit)
        {
            MeritModSettings s = MeritModSettings.Instance;
            return Div(merit, s != null ? s.MeritPerFreeProficiencyPoint : DefaultMeritPerFreeProficiencyPoint,
                DefaultMeritPerFreeProficiencyPoint);
        }

        /// <summary>日志用一行（三样一起报，便于一眼对上"面板显示 = 实际发放"）</summary>
        public static string Describe(int merit)
        {
            return string.Format("战功{0} ⇒ 属性点{1} / 专精点{2} / 自由熟练度{3}",
                merit, AttributePoints(merit), FocusPoints(merit), FreeProficiency(merit));
        }
    }
}
