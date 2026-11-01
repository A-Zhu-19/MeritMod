using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;

namespace MeritMod.Core
{
    /// <summary>
    /// 【我方部队兵员写入闸门】—— 我方的 AI 部队，兵员**增员**只允许两种来源：
    ///   ① 我们自己的代码（自动募兵 / 练兵补员 / 迁移 / 重建）
    ///   ② 玩家在原生部队界面手动存放（村庄菜单 →「管理驻军/护民队」→ 原生 PartyScreen）
    /// 其余来源一律拦下并留永久证据。
    ///
    /// 【作用面 —— 只碰自己的部队】
    ///   判据链里第 ③ 步是 <see cref="MeritPartyRegistry.Classify"/>：返回 None 就立刻放行。
    ///   ⇒ 玩家主队、原生部队、其他 mod 的部队，本闸门**一个字节都不写、不拦、不改**。
    ///   所以「会不会影响别的 mod」的答案是：只有一种情况会被看见 ——
    ///   某个 mod 想往**我们的**村庄驻军/护民队/押送队里塞兵，那正是本闸门要拦的东西。
    ///
    /// 【为什么减员不拦（只记日志）】
    ///   减员被拒会让原生的一致性断掉：部队被击溃/销毁时原生逐个 RemoveTroop，拒掉就留下空壳；
    ///   而且「少了人」对我们没有污染风险（每日对账会按编制补回来）。
    ///   ⇒ 减员**放行**，但打永久日志记下「谁在抽我们的兵」，供事后判断要不要升级成拦截。
    ///
    /// 【fail-open】
    ///   闸门自己抛异常一律**放行**（见补丁里的 catch）。宁可漏拦一次，绝不因为守卫判断出错吞掉玩家的兵。
    ///
    /// 【不拦读档】
    ///   `TroopRoster.DeserializeFrom` 直接写内部数组，**不经过** `AddToCountsAtIndex`
    ///   （反编译 v1.4 `TroopRoster.cs:703-713` 实测）⇒ 读档不会被本闸门干扰。
    ///
    /// 【与 RosterChangeTracker 的关系】
    ///   那个只认 `MobileParty.MainParty.MemberRoster`（玩家主队）；本闸门只认**我方 AI 部队**。
    ///   两者判据互斥，不会双计。
    /// </summary>
    public static class MeritPartyRosterGuard
    {
        public const string LogTag = "部队闸门";

        private static readonly Assembly OurAssembly = typeof(MeritPartyRosterGuard).Assembly;

        /// <summary>`TroopRoster.OwnerParty` 是 internal ⇒ 一次反射取 PropertyInfo，之后直接 GetValue。</summary>
        private static readonly PropertyInfo OwnerPartyProp =
            typeof(TroopRoster).GetProperty("OwnerParty", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        private static int _blockedTotal;
        private static int _externalRemovalTotal;
        private static int _guardErrorTotal;

        /// <summary>日志限流：同一（部队+兵种+调用方）本会话最多打 N 条，防别的 mod 每帧塞兵刷爆日志。</summary>
        private static readonly Dictionary<string, int> LogThrottle = new Dictionary<string, int>();
        private const int LogPerKeyPerSession = 3;

        public static int BlockedTotal { get { return _blockedTotal; } }
        public static int ExternalRemovalTotal { get { return _externalRemovalTotal; } }
        public static int GuardErrorTotal { get { return _guardErrorTotal; } }

        public static void ResetSession()
        {
            _blockedTotal = 0;
            _externalRemovalTotal = 0;
            _guardErrorTotal = 0;
            LogThrottle.Clear();
        }

        /// <summary>一行诊断（放日结日志 / 探针用）：本会话拦了多少、放行了多少外部减员。</summary>
        public static string Report()
        {
            return string.Format("我方部队兵员闸门：拦截外部增兵 {0} 次｜外部减员放行 {1} 次｜闸门自身异常 {2} 次",
                _blockedTotal, _externalRemovalTotal, _guardErrorTotal);
        }

        // ───────────────────────── 主判定 ─────────────────────────

        /// <summary>
        /// 返回 true = 放行本次写入；false = 拦下。
        /// ⚠️ 调用方（Harmony Prefix）必须把这个方法的异常吞掉并按 true 处理。
        /// </summary>
        public static bool ShouldAllow(TroopRoster roster, CharacterObject c, int countChange)
        {
            if (roster == null || c == null) return true;
            if (countChange == 0) return true;                 // 纯伤兵 / 治疗转换，总人数不变

            // ① 快路径：玩家主队。全游戏写入最频繁的 roster，直接放行，连分类都不做。
            try
            {
                MobileParty main = MobileParty.MainParty;
                if (main != null && main.MemberRoster != null && ReferenceEquals(main.MemberRoster, roster))
                    return true;
            }
            catch { }

            // ② 认属主：没有 MobileParty（定居点驻军 roster / 临时 roster）⇒ 不归本闸门管
            MobileParty mp = null;
            try
            {
                PartyBase owner = OwnerPartyProp != null ? (PartyBase)OwnerPartyProp.GetValue(roster, null) : null;
                if (owner != null) mp = owner.MobileParty;
            }
            catch { }
            if (mp == null) return true;

            // ③ 认身份：不是我们的部队 ⇒ 立刻放行（**这是"零影响其他 mod"的那道闸**）
            MeritPartyKind kind;
            try { kind = MeritPartyRegistry.Classify(mp); }
            catch { return true; }
            if (kind == MeritPartyKind.None) return true;

            // ④ 减员：放行，但留证据（理由见类注释）
            if (countChange < 0)
            {
                NoteExternalRemoval(mp, kind, c, countChange);
                return true;
            }

            // ⑤ 我们自己写的（栈里在原生方法帧之后出现 MeritMod 的帧）
            if (IsCalledByUs()) return true;

            // ⑥ 玩家在原生部队界面手动存放的
            if (IsPlayerPanelWrite(roster)) return true;

            // ⑦ 剧情 / DLC 整队移走期间（与 RosterChangeTracker 同一个冻结信号）
            try { if (TroopFreezeGuard.IsFrozen) return true; } catch { }

            // ⑧ 拦
            NoteBlocked(mp, kind, c, countChange);
            return false;
        }

        // ───────────────────────── 判据 ─────────────────────────

        /// <summary>
        /// 本次写入是不是我们自己调起来的。
        /// 做法：跳过栈开头连续的「本程序集」帧（Harmony Prefix 自己），
        /// 之后只要任何一层还是本程序集 ⇒ 源头在我们这里（中间可能夹了一串原生帧）。
        /// </summary>
        private static bool IsCalledByUs()
        {
            try
            {
                StackTrace st = new StackTrace(1, false);
                int n = st.FrameCount;
                int i = 0;
                while (i < n && IsOurFrame(st, i)) i++;      // 跳过 Prefix 自身
                for (; i < n; i++)
                {
                    if (IsOurFrame(st, i)) return true;
                }
                return false;
            }
            catch { return false; }
        }

        private static bool IsOurFrame(StackTrace st, int index)
        {
            try
            {
                StackFrame f = st.GetFrame(index);
                if (f == null) return false;
                MethodBase m = f.GetMethod();
                if (m == null) return false;
                Type dt = m.DeclaringType;
                Assembly asm = dt != null ? dt.Assembly : m.Module.Assembly;
                return ReferenceEquals(asm, OurAssembly);
            }
            catch { return false; }
        }

        /// <summary>玩家在原生部队界面，且面板的任一侧就是这支部队。</summary>
        private static bool IsPlayerPanelWrite(TroopRoster roster)
        {
            try
            {
                if (!PartyScreenSession.IsOpen) return false;
                PartyBase l = PartyScreenSession.LeftParty;
                PartyBase r = PartyScreenSession.RightParty;
                if (l != null && l.MemberRoster != null && ReferenceEquals(l.MemberRoster, roster)) return true;
                if (r != null && r.MemberRoster != null && ReferenceEquals(r.MemberRoster, roster)) return true;
            }
            catch { }
            return false;
        }

        // ───────────────────────── 日志 ─────────────────────────

        private static void NoteBlocked(MobileParty mp, MeritPartyKind kind, CharacterObject c, int countChange)
        {
            _blockedTotal++;
            string caller = CallerText();
            string key = SafeId(mp) + "|" + SafeTroopId(c) + "|" + caller;
            int cnt;
            LogThrottle.TryGetValue(key, out cnt);
            if (cnt >= LogPerKeyPerSession) return;
            LogThrottle[key] = cnt + 1;

            try
            {
                MeritDebug.LogPermanent(LogTag, string.Format(
                    "★拒绝外部增兵★ {0}｜{1} x{2}｜调用方 {3}｜本会话已拦 {4} 次",
                    MeritPartyRegistry.DescribeParty(mp), SafeTroopId(c), countChange, caller, _blockedTotal));
            }
            catch { }
        }

        private static void NoteExternalRemoval(MobileParty mp, MeritPartyKind kind, CharacterObject c, int countChange)
        {
            _externalRemovalTotal++;
            string caller = CallerText();
            string key = "R|" + SafeId(mp) + "|" + SafeTroopId(c) + "|" + caller;
            int cnt;
            LogThrottle.TryGetValue(key, out cnt);
            if (cnt >= LogPerKeyPerSession) return;
            LogThrottle[key] = cnt + 1;

            try
            {
                MeritDebug.LogPermanent(LogTag, string.Format(
                    "[外部减员·放行] {0}｜{1} x{2}｜调用方 {3}｜（减员不拦：防原生击溃/销毁链路断裂，只记证据）",
                    MeritPartyRegistry.DescribeParty(mp), SafeTroopId(c), countChange, caller));
            }
            catch { }
        }

        /// <summary>调用方一句话描述：取栈里第一个「不是我们、也不是 TaleWorlds 引擎」的帧；找不到则取第一个非我们的帧。</summary>
        private static string CallerText()
        {
            try
            {
                StackTrace st = new StackTrace(2, false);
                string firstForeign = null;
                for (int i = 0; i < st.FrameCount && i < 20; i++)
                {
                    StackFrame f = st.GetFrame(i);
                    if (f == null) continue;
                    MethodBase m = f.GetMethod();
                    if (m == null) continue;
                    Type dt = m.DeclaringType;
                    Assembly asm = dt != null ? dt.Assembly : m.Module.Assembly;
                    if (asm == null || ReferenceEquals(asm, OurAssembly)) continue;

                    string text = (dt != null ? dt.Name : "?") + "." + m.Name + " @ " + asm.GetName().Name;
                    if (firstForeign == null) firstForeign = text;
                    string asmName = asm.GetName().Name;
                    if (!asmName.StartsWith("TaleWorlds", StringComparison.Ordinal) &&
                        !asmName.StartsWith("SandBox", StringComparison.Ordinal) &&
                        !asmName.StartsWith("StoryMode", StringComparison.Ordinal) &&
                        !asmName.StartsWith("Native", StringComparison.Ordinal) &&
                        !asmName.StartsWith("Bannerlord", StringComparison.Ordinal))
                    {
                        return text;   // 真·第三方 mod，最有信息量
                    }
                }
                return firstForeign ?? "(未知)";
            }
            catch { return "(取调用方失败)"; }
        }

        private static string SafeId(MobileParty mp)
        {
            try { return mp != null ? mp.StringId : "(null)"; } catch { return "(无id)"; }
        }

        private static string SafeTroopId(CharacterObject c)
        {
            try { return c != null ? c.StringId : "(null)"; } catch { return "(无兵种)"; }
        }
    }

    /// <summary>
    /// 挂在 <see cref="TroopRoster.AddToCountsAtIndex"/> 上 —— 原生所有改兵路径
    /// （AddToCounts / AddToCountsXxx / RemoveTroop / WoundTroop）都汇聚于此。
    /// ⚠️ `Priority.First`：必须排在 `RosterChangeTracker` 的 Prefix 之前（那个只看玩家主队，两者判据互斥）。
    /// </summary>
    [HarmonyPatch(typeof(TroopRoster), "AddToCountsAtIndex")]
    public static class MeritPartyRosterGuardPatch
    {
        [HarmonyPriority(Priority.First)]
        static bool Prefix(TroopRoster __instance, int index, int countChange)
        {
            try
            {
                if (index < 0) return true;
                CharacterObject c;
                try { c = __instance.GetElementCopyAtIndex(index).Character; }
                catch { return true; }
                return MeritPartyRosterGuard.ShouldAllow(__instance, c, countChange);
            }
            catch (Exception ex)
            {
                // fail-open：闸门自己出错绝不吞兵
                try { MeritModSubModule.LogError("兵员闸门异常（已放行）", ex); } catch { }
                return true;
            }
        }
    }
}
