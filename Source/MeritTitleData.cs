using System.Collections.Generic;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 头衔**种类**定义。
    ///
    /// ⚠️ **内容全是占位**（维护者 2026-09-25 明确："5 个种类和功能是占位符"）—— 名字、说明、数值都在等维护者定；
    ///    **只有 `Id` 是契约**（存档里存的就是它），改显示名不影响老档，改 Id 会让老档的头衔失效。
    ///
    /// 【语义分工（勿混）】
    /// · **种类**（本文件）：固定 5 选 1，决定**效果**（光环 buff 打哪几个属性）；
    /// · **名字**：玩家自己命名，存在 `VeteranRecord.CustomName`（现有「授予头衔」流程）⇒ 与种类互不影响，
    ///   界面显示形如「先锋 · 血蹄」。
    /// </summary>
    public sealed class MeritTitleKind
    {
        /// <summary>稳定英文 id（**存档只存它**；玩家可见文本一律走 Name）</summary>
        public readonly string Id;

        /// <summary>玩家可见显示名（占位）</summary>
        public readonly string Name;

        /// <summary>一行说明（授勋弹窗里当 hint；**纯中文、不用 Markdown 记号**）</summary>
        public readonly string Description;

        public MeritTitleKind(string id, string name, string description)
        {
            Id = id;
            Name = name;
            Description = description;
        }
    }

    public static class MeritTitleData
    {
        // ── 老兵头顶标记要用的图标 / 文字样式名（运行时注入原生 brush，见 MeritSpriteLoader）──
        /// <summary>【老兵·无头衔】绿色点点样式名（注入 `NameMarker.VisualBrush`）</summary>
        public const string IconTypeVeteran = "merit_veteran";

        /// <summary>【老兵·带头衔】金色点点样式名（注入 `NameMarker.VisualBrush`）</summary>
        public const string IconTypeVeteranTitled = "merit_veteran_titled";

        /// <summary>名字文字样式名（注入 `NameMarker.TextBrush`，金色）</summary>
        public const string NameTypeVeteran = "MeritVeteran";

        // ── 【占位】5 个种类 ──
        public static readonly MeritTitleKind Command = new MeritTitleKind("command", "统帅", "身边的友军行军与冲锋更快");
        public static readonly MeritTitleKind Vanguard = new MeritTitleKind("vanguard", "先锋", "身边的友军近战伤害更高");
        public static readonly MeritTitleKind Bulwark = new MeritTitleKind("bulwark", "铁壁", "身边的友军护甲更厚");
        public static readonly MeritTitleKind Marksman = new MeritTitleKind("marksman", "神射", "身边的友军射得更准、装填更快");
        public static readonly MeritTitleKind Inspire = new MeritTitleKind("inspire", "鼓舞", "本队的友军更加无畏");

        /// <summary>【第 6 种·只加本人】战狂：本人独享全部五种加成 + 上三路熟练度（活力/控制/耐力），且吃队友的光环</summary>
        public static readonly MeritTitleKind Berserk = new MeritTitleKind("berserk", "战狂", "本人独享全部五种加成，上三路熟练度随战功成长（不封顶）");

        /// <summary>全部种类（顺序 = 授勋弹窗里的显示顺序）</summary>
        public static readonly List<MeritTitleKind> All = new List<MeritTitleKind>
        {
            Command, Vanguard, Bulwark, Marksman, Inspire, Berserk
        };

        /// <summary>按 id 找种类；未授勋 / 未知 id 一律返回 <c>null</c>（**绝不编造一个默认种类**）</summary>
        public static MeritTitleKind Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            for (int i = 0; i < All.Count; i++)
            {
                if (All[i].Id == id) return All[i];
            }
            return null;
        }

        /// <summary>id → 显示名；未授勋 / 未知 id 返回空串（界面据此决定不显示头衔前缀）</summary>
        public static string GetName(string id)
        {
            MeritTitleKind k = Find(id);
            return k != null ? k.Name : string.Empty;
        }

        /// <summary>【自检用】id 是否合法（MCM 测试按钮给老兵发衔前先过一遍）</summary>
        public static bool IsValidId(string id)
        {
            return Find(id) != null;
        }

        /// <summary>【测试用】随机挑一个种类（`MBRandom.RandomFloat` 是原生常用入口，避免猜 RandomInt 的区间语义）</summary>
        public static MeritTitleKind PickRandom()
        {
            if (All.Count == 0) return null;
            int i = (int)(MBRandom.RandomFloat * All.Count);
            if (i < 0) i = 0;
            if (i >= All.Count) i = All.Count - 1;
            return All[i];
        }
    }
}
