using System.Collections.Generic;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 战斗职位**种类**定义。
    ///
    /// ⚠️ **具体数值仍在调**（维护者 2026-09-25 定"5 个种类和功能是占位符"，2026-09-26 已扩到 8 个并在改数值）；
    ///    **只有 `Id` 是契约**（存档里存的就是它），改显示名不影响老档，改 Id 会让老档的战斗职位失效。
    ///
    /// 【语义分工（勿混）】
    /// · **种类**（本文件）：决定**效果**（光环 buff 打哪几个属性），9 选 1；
    /// · **名字**：玩家自己命名，存在 `VeteranRecord.CustomName`（现有「任命职位」流程）⇒ 与种类互不影响，
    ///   界面显示形如「武器工匠 · 血蹄」。
    /// </summary>
    public sealed class MeritCombatRoleKind
    {
        /// <summary>稳定英文 id（**存档只存它**；玩家可见文本一律走 Name）</summary>
        public readonly string Id;

        /// <summary>玩家可见显示名（占位）</summary>
        public readonly string Name;

        /// <summary>一行说明（授勋弹窗里当 hint；**纯中文、不用 Markdown 记号**）</summary>
        public readonly string Description;

        /// <summary>
        /// 【只加本人】= 不发给编队，五条效果全给持有职位者自己 + 上三路熟练度等效（战狂 / 冠军 / 神选）。
        /// ⚠️ 效果判定一律读本字段，**不要**再写 `kind == MeritCombatRoleData.Berserk` ——
        ///    那种写法在新增"同效果的不同称号"时会漏（2026-09-26 加冠军 / 神选时就正踩在这上面）。
        /// </summary>
        public readonly bool SelfOnly;

        public MeritCombatRoleKind(string id, string name, string description, bool selfOnly = false)
        {
            Id = id;
            Name = name;
            Description = description;
            SelfOnly = selfOnly;
        }
    }

    public static class MeritCombatRoleData
    {
        // ── 老兵头顶标记要用的图标 / 文字样式名（运行时注入原生 brush，见 MeritSpriteLoader）──
        /// <summary>【老兵·无职位】绿色点点样式名（注入 `NameMarker.VisualBrush`）</summary>
        public const string IconTypeVeteran = "merit_veteran";

        /// <summary>【老兵·带战斗职位】金色点点样式名（注入 `NameMarker.VisualBrush`）</summary>
        public const string IconTypeVeteranTitled = "merit_veteran_titled";

        /// <summary>名字文字样式名（注入 `NameMarker.TextBrush`，金色）</summary>
        public const string NameTypeVeteran = "MeritVeteran";

        // ── 8 个种类：5 个「发给编队」的光环 + 3 个「只加本人」的同效果称号 ──
        public static readonly MeritCombatRoleKind Command = new MeritCombatRoleKind("command", "冲锋者", "同一编队的友军行军与冲锋更快");
        public static readonly MeritCombatRoleKind Vanguard = new MeritCombatRoleKind("vanguard", "武器工匠", "同一编队的友军近战伤害更高");
        public static readonly MeritCombatRoleKind Bulwark = new MeritCombatRoleKind("bulwark", "盔甲工匠", "同一编队的友军护甲更厚");
        public static readonly MeritCombatRoleKind Marksman = new MeritCombatRoleKind("marksman", "弓弩匠", "同一编队的友军射得更准、装填更快");
        /// <summary>护佑者：2026-09-26 由「鼓舞 → 励军 → 护佑者」两次改名（id 仍是 `inspire`，老档不受影响）；效果 = 加血量上限</summary>
        public static readonly MeritCombatRoleKind Inspire = new MeritCombatRoleKind("inspire", "护佑者", "同一编队的友军血量上限更高");

        /// <summary>
        /// 掠袭者（2026-09-27 维护者加）：**给同一编队的骑乘单位加速** —— 马速与起步加速。
        /// ⚠️ 骑兵速度主要由**马**决定（`MountSpeed` 是独立字段），不是步兵用的 `MaxSpeedMultiplier`；
        ///   所以本战斗职位专门写 `MountSpeed` / `MountDashAccelerationMultiplier`（步战单位写入无效果、无害）。
        /// </summary>
        public static readonly MeritCombatRoleKind Raider = new MeritCombatRoleKind("raider", "掠袭者", "同一编队的骑乘单位马匹更快（马速与起步）");

        /// <summary>
        /// 【只加本人】战狂 / 冠军 / 神选：三者**效果完全一样**（本人独享全部五种加成 +
        /// 上三路熟练度随战功成长、不封顶），只是名字不同 ⇒ 授勋时按喜好挑一个即可。
        /// </summary>
        private const string SelfOnlyDescription = "本人独享全部五种加成，上三路熟练度随战功成长（不封顶）";

        public static readonly MeritCombatRoleKind Berserk = new MeritCombatRoleKind("berserk", "战狂", SelfOnlyDescription, selfOnly: true);
        public static readonly MeritCombatRoleKind Champion = new MeritCombatRoleKind("champion", "冠军", SelfOnlyDescription, selfOnly: true);
        public static readonly MeritCombatRoleKind Chosen = new MeritCombatRoleKind("chosen", "神选", SelfOnlyDescription, selfOnly: true);

        /// <summary>全部种类（顺序 = 授勋弹窗里的显示顺序）</summary>
        public static readonly List<MeritCombatRoleKind> All = new List<MeritCombatRoleKind>
        {
            Command, Vanguard, Bulwark, Marksman, Raider, Inspire, Berserk, Champion, Chosen
        };

        /// <summary>按 id 找种类；未授勋 / 未知 id 一律返回 <c>null</c>（**绝不编造一个默认种类**）</summary>
        public static MeritCombatRoleKind Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            for (int i = 0; i < All.Count; i++)
            {
                if (All[i].Id == id) return All[i];
            }
            return null;
        }

        /// <summary>id → 显示名；未授勋 / 未知 id 返回空串（界面据此决定不显示职位前缀）</summary>
        public static string GetName(string id)
        {
            MeritCombatRoleKind k = Find(id);
            return k != null ? k.Name : string.Empty;
        }

        /// <summary>【自检用】id 是否合法（MCM 测试按钮给老兵发衔前先过一遍）</summary>
        public static bool IsValidId(string id)
        {
            return Find(id) != null;
        }

        /// <summary>【测试用】随机挑一个种类（`MBRandom.RandomFloat` 是原生常用入口，避免猜 RandomInt 的区间语义）</summary>
        public static MeritCombatRoleKind PickRandom()
        {
            if (All.Count == 0) return null;
            int i = (int)(MBRandom.RandomFloat * All.Count);
            if (i < 0) i = 0;
            if (i >= All.Count) i = All.Count - 1;
            return All[i];
        }
    }
}
