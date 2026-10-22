using System;
using System.Collections.Generic;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using TaleWorlds.MountAndBlade;

namespace MeritMod.Core
{
    /// <summary>
    /// 【四大战功横幅】2026-10-22（维护者：「让士兵在触发四大战功时可以弹出这个提示一下，
    /// 比如说'头像+士兵名字+兵种名字+触发XXXX'，斩将可以加敌将名称，陷阵可以加杀敌数量，增加战场氛围」）
    ///
    /// ── 为什么走这条路（不是地图通知条）──
    ///   维护者记忆里"能展示头像的弹窗"实际是**两条不同的线**：
    ///   ① 地图通知条（`MapNotificationItemBaseVM` 28 个子类，含"与 XXX 开战"）—— 实测**没有任何头像位**，
    ///      只有固定 sprite 圆环图标（子类目录全文搜 `ImageIdentifier|CharacterCode` = 0 命中，prefab 里也没有）；
    ///   ② **横幅/快讯**（`MBInformationManager.AddQuickInformation`）—— 第三参数给 `BasicCharacterObject`
    ///      就带头像：`GauntletGameNotification`（GlobalLayer）→ `GameNotificationVM.AddGameNotification`
    ///      → `GameNotificationItemVM.Announcer` = `CharacterImageIdentifierVM(CharacterCode.CreateFrom(...))`，
    ///      prefab 里 `AnnouncerImageIdentifier` 是 127×94.77 的固定头像框、`HideWhenNull=true`（没头像自动隐藏）。
    ///   ⇒ 我们只用 ②，**不新建 UI、不碰 KV/存档**（`AddQuickInformation` 只往队列里加一条，不进 `_mapNotices`）。
    ///
    /// ── 文案（维护者 2026-10-22 选定「A 战报式」）──
    ///   · 斩将：`「玩家」（诺德负盾伙友）阵斩敌将加文！`
    ///   · 夺旗：`「玩家」（诺德负盾伙友）阵斩敌方掌旗官，夺旗！`
    ///   · 陷阵：`「玩家」（诺德负盾伙友）单场杀敌12人，陷阵破敌！`
    ///   · 先登：`「玩家」（诺德负盾伙友）率先登上城头，先登！`
    ///   人话前缀复用 `MeritCombatRoleService.DescribeVeteran`（= 职位/「名字」（兵种名）），与日志同一口径。
    ///   ⚠️ 侍从/英雄没有"兵种"，只写 `「名字」`（他们是具体的人，不是兵种单位）。
    ///
    /// ── 三条硬约束 ──
    ///   ① **`{=!}` 前缀**：本工作区既定文本规范（不做本地化查找、原样显示），否则中文会被当本地化键；
    ///   ② **额外时长必须给**：`GameNotificationVM.GetNumberOfWords` 按空白分词 ⇒ 整段中文只算 1 个词 ⇒
    ///      默认只有约 1.1 秒；本类固定 `3000ms` 补偿，不然玩家根本看不清；
    ///   ③ **文案要唯一**：`GameNotificationVM.AddGameNotification` 会**按文本去重**（同文本在队里直接丢弃）
    ///      ⇒ 本类再叠一层"本场同文案只弹一次"，重复的那条**打日志留痕**，不静默。
    ///
    /// ⚠️ 只在 **Mission（实战）** 里有意义：坐镇没有 Agent、也没有战场，天然不弹（结算时战功照记）。
    /// </summary>
    internal static class MeritBattleNotification
    {
        /// <summary>横幅停留时长（毫秒）。⚠️ 中文分词问题见类注释 ②</summary>
        private const int ExtraTimeMs = 3000;

        /// <summary>一场最多弹几条（防止极端战况刷屏）；超出部分只记账不弹</summary>
        private const int MaxPerBattle = 12;

        /// <summary>
        /// 「救回」横幅**独立的**每场上限（2026-10-22 维护者：「加一条救回播报。触发我们的救活的话」）。
        /// ⚠️ 为什么不共用 12 条：救回是**被动事件**（本来会死、被命硬救下），
        ///    大战里可能几十次；共用名额会把斩将/夺旗这些玩家真正想看的成就挤掉。
        ///    实测参考（2026-10-22 1 场 73 vs 1780）：插手 47 次、救回 2 次 ⇒ 2 条，5 条上限有余量。
        /// </summary>
        private const int SavedPerBattle = 5;

        /// <summary>音效：留空 = 用游戏默认；原生关系变化提示用的是 `event:/ui/notification/relation`，这里不抢那个音</summary>
        private const string SoundPath = "";

        private static int _shownThisBattle;
        private static int _savedShownThisBattle;   // 【救回】本场已弹条数（与战功名额分开算）
        private static int _playerKillCount;        // 【玩家本人】本场击杀数（玩家没有 VeteranRecord，单独计数判陷阵）
        private static int _skippedDuplicate;
        private static int _skippedOverLimit;
        private static readonly HashSet<string> _shownTexts = new HashSet<string>();

        /// <summary>本场每人击杀计数（判"陷阵"用；与结算侧 `row.Kills >= BreakFormationThreshold` 同一口径）</summary>
        private static readonly Dictionary<VeteranRecord, int> _killsByRec = new Dictionary<VeteranRecord, int>();

        /// <summary>本场是否已打过"横幅不可用"的提示（不刷屏）</summary>
        private static bool _loggedUnavailable;

        /// <summary>
        /// 开一场新的：清计数与去重表。由 `MeritMissionBehavior.OnBehaviorInitialize` 调（与 `BattleLedger.Begin` 同处）。
        /// </summary>
        internal static void BeginBattle()
        {
            _shownThisBattle = 0;
            _savedShownThisBattle = 0;
            _playerKillCount = 0;
            _skippedDuplicate = 0;
            _skippedOverLimit = 0;
            _shownTexts.Clear();
            _killsByRec.Clear();
        }

        /// <summary>本场收尾统计（只有真弹过/真跳过了才打，避免每场刷一行）。</summary>
        internal static void LogSummary(string from)
        {
            try
            {
                if (_shownThisBattle <= 0 && _savedShownThisBattle <= 0 && _skippedDuplicate <= 0 && _skippedOverLimit <= 0) return;
                MeritDebug.Log("战功横幅", string.Format(
                    "本场四大战功横幅：弹出 {0} 条｜救回 {1} 条｜同文案跳过 {2} 条（原生按文本去重）｜超上限跳过 {3} 条（落盘点={4}）",
                    _shownThisBattle, _savedShownThisBattle, _skippedDuplicate, _skippedOverLimit, from));
            }
            catch { }
        }

        /// <summary>【斩将】击杀者是我方士兵/侍从，被击杀的是敌方英雄。`label` = 人话前缀。</summary>
        internal static void NotifyLordKill(Agent killerAgent, string label, string lordName,
            string weapon, bool isRanged)
        {
            if (string.IsNullOrEmpty(lordName)) return;
            // 文案改由玩家可编辑的横幅库提供（`names\banners.txt`，见 MeritBannerLibrary）
            // 2026-10-22：按 `IsMissile` 分近战/远程池；`weapon` 由 ResolveWeaponName 保证非空
            string tag = isRanged ? MeritBannerLibrary.TagKillLordRanged : MeritBannerLibrary.TagKillLordMelee;
            bool isRiding = killerAgent != null && killerAgent.HasMount;
            Fire(killerAgent, MeritBannerLibrary.Build(tag, label, lordName, 0, weapon, isRiding), "斩将");
        }

        /// <summary>【夺旗】阵斩敌方掌旗官。</summary>
        internal static void NotifyBanner(Agent killerAgent, string label, string weapon, bool isRanged)
        {
            string tag = isRanged ? MeritBannerLibrary.TagBannerRanged : MeritBannerLibrary.TagBannerMelee;
            bool isRiding = killerAgent != null && killerAgent.HasMount;
            Fire(killerAgent, MeritBannerLibrary.Build(tag, label, null, 0, weapon, isRiding), "夺旗");
        }

        /// <summary>
        /// 【陷阵】按"每人本场击杀数"判：**跨过阈值那一刻**弹一次（不是每人一条、也不重复弹）。
        /// ⚠️ 计数口径必须与结算侧一致：结算看 `row.Kills >= MeritWeights.BreakFormationThreshold`
        ///   （含被打晕的目标），所以这里也在**每次击杀事件**里 +1。
        /// </summary>
        internal static void CountKillForBreakFormation(Agent killerAgent, VeteranRecord rec, string label,
            string weapon, bool isRanged)
        {
            try
            {
                if (rec == null) return;
                int n;
                _killsByRec.TryGetValue(rec, out n);
                n++;
                _killsByRec[rec] = n;

                int threshold = MeritWeights.BreakFormationThreshold;
                if (threshold <= 0 || n < threshold) return;
                if (n != threshold) return;   // 只在跨过阈值那一次弹
                {
                    string tag = isRanged ? MeritBannerLibrary.TagBreakFormationRanged : MeritBannerLibrary.TagBreakFormationMelee;
                    bool isRiding = killerAgent != null && killerAgent.HasMount;
                    Fire(killerAgent, MeritBannerLibrary.Build(tag, label, null, n, weapon, isRiding), "陷阵");
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("战功横幅·陷阵计数异常", ex);
            }
        }

        /// <summary>【先登】第一个进城的我方士兵（由 `MeritMissionBehavior.TickFirstOverWall` 认到人时调）。</summary>
        internal static void NotifyFirstOverWall(Agent agent, string label, string weapon)
        {
            // 先登一般徒步攀城，但攻城时也可能骑马冲到城下 ⇒ 同样带上骑乘判定
            bool isRiding = agent != null && agent.HasMount;
            Fire(agent, MeritBannerLibrary.Build(MeritBannerLibrary.TagFirstOverWall, label, null, 0, weapon, isRiding), "先登");
        }

        /// <summary>
        /// 【救回】我方士兵本来会阵亡、被命硬（`SoldierSurvivalRules.TryDecide` 的 `savedByArmor`）救下时弹一条。
        ///
        /// ⚠️ 这是**被动事件**：走独立名额（`SavedPerBattle`），不吃四大战功的 12 条上限 ——
        ///    否则大战里几十次救回会把斩将/夺旗这些玩家真正想看的成就挤掉。
        /// ⚠️ **只在 `saved == true` 时调**：普通打晕（本来就不会死）不弹，否则一场会刷屏。
        /// </summary>
        internal static void NotifySavedFromDeath(Agent agent, string label)
        {
            if (string.IsNullOrEmpty(label)) return;
            Fire(agent,
                // 救回这一类的文案**刻意不含 {weapon}**（他是挨打没死，不是用武器做了什么）⇒ 传 null；
                // 也没有骑乘/步战之分 ⇒ isRiding = false
                MeritBannerLibrary.Build(MeritBannerLibrary.TagSavedFromDeath, label, null, 0, null, false),
                MeritBannerLibrary.TagSavedFromDeath, true);
        }

        /// <summary>士兵的"人话前缀"：`职位/「名字」（兵种名）`；档案缺失时退回 `「兵种名」` 之外什么都不编。</summary>
        internal static string LabelForSoldier(VeteranRecord rec, Agent agent)
        {
            try
            {
                if (rec != null) return MeritCombatRoleService.DescribeVeteran(rec);
                // 没绑定到档案（开场几秒 / 该兵种没档案）⇒ 只报兵种，别编名字
                if (agent != null && agent.Character != null && agent.Character.Name != null)
                {
                    string troop = agent.Character.Name.ToString();
                    if (!string.IsNullOrEmpty(troop)) return troop;
                }
            }
            catch { }
            return "一名士兵";
        }

        /// <summary>侍从/英雄的人话前缀：`「名字」`（英雄没有兵种，硬写兵种名只会重复一遍）。</summary>
        internal static string LabelForHero(string heroName)
        {
            if (string.IsNullOrEmpty(heroName)) return "一名侍从";
            return "「" + heroName + "」";
        }

        /// <summary>
        /// 【玩家本人】2026-10-22 维护者：「给玩家也加上横幅，这样很好玩」。
        /// 前缀写成 `你「名字」` —— 与士兵/侍从的 `「名字」` 明确区分，玩家一眼看出这是**自己**打出来的。
        /// ⚠️ 玩家走这条就**不再走** `LabelForSoldier`，否则同一击杀会弹两条不同文案（去重挡不住）。
        /// </summary>
        internal static string LabelForPlayer(string playerName)
        {
            if (string.IsNullOrEmpty(playerName)) return "你";
            return "你「" + playerName + "」";
        }

        /// <summary>
        /// 【玩家本人·陷阵】玩家没有 `VeteranRecord`（那是**士兵**档案），所以 `_killsByRec`
        /// 那套按档案索引的计数用不了 ⇒ 单独按"玩家本人"计一个数，
        /// 阈值仍旧复用 MCM 的 `MeritBreakFormationKillThreshold`（**不新开调参口**）。
        /// </summary>
        internal static void CountKillForPlayerBreakFormation(Agent killerAgent, string label,
            string weapon, bool isRanged)
        {
            try
            {
                _playerKillCount++;
                int threshold = MeritWeights.BreakFormationThreshold;
                if (threshold <= 0 || _playerKillCount < threshold) return;
                if (_playerKillCount != threshold) return;   // 只在跨过阈值那一次弹
                string tag = isRanged ? MeritBannerLibrary.TagBreakFormationRanged : MeritBannerLibrary.TagBreakFormationMelee;
                bool isRiding = killerAgent != null && killerAgent.HasMount;
                Fire(killerAgent,
                    MeritBannerLibrary.Build(tag, label, null, _playerKillCount, weapon, isRiding),
                    "陷阵");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("战功横幅·玩家陷阵计数异常", ex);
            }
        }

        /// <summary>
        /// 【武器短语】2026-10-22 探针实测结论：**25/25 条都拿到了真名**（含远程击杀，如 `草原反曲弓`）。
        /// ① 优先 `WieldedWeapon.Item.Name`（真名，最个性化）；
        /// ② 拿不到再退回粗分通名（**不查 `WeaponClass` 枚举**，避免枚举名对不上导致编译/运行问题）；
        /// ③ 最差返回"武器" —— ⚠️ **绝不返回 null/空**：`{weapon}` 若被抹掉会把文案弄成
        ///    「XX 的破开了 YY 的防线」这种语法窟窿。
        /// ⚠️ 远程击杀时 `WieldedWeapon.Item` 给的是**弓名**（探针：`武器名=草原反曲弓`），这是对的；
        ///    但**分池判据必须用 `blow.IsMissile`**，⛔ 别用 `WeaponClass`（远程时它给的是弹药 `Arrow`）。
        /// </summary>
        internal static string ResolveWeaponName(Agent killerAgent, KillingBlow blow)
        {
            try
            {
                if (killerAgent != null)
                {
                    MissionWeapon mw = killerAgent.WieldedWeapon;
                    if (!mw.IsEmpty && mw.Item != null && mw.Item.Name != null)
                    {
                        string n = mw.Item.Name.ToString();
                        if (!string.IsNullOrEmpty(n)) return n;
                    }
                }
            }
            catch { }
            return blow.IsMissile ? "弓箭" : "武器";
        }

        /// <summary>
        /// 给 `MeritBattleShout`（战场喊话）用的推送入口。
        /// 喊话与战功横幅**共用同一条原生队列与同一套同文案去重**（`_shownTexts`），
        /// 但不占用四大战功的 12 条名额（喊话自己有限流，见 `MeritBattleShout`）。
        /// </summary>
        internal static void PushRaw(Agent agent, string body, string tag)
        {
            Fire(agent, body, tag);
        }

        /// <summary>
        /// 唯一出口：真正把横幅推给原生。所有异常都兜住（这是战斗热路径，绝不能把异常抛回引擎）。
        /// </summary>
        private static void Fire(Agent agent, string body, string tag, bool isSaveNotice = false)
        {
            try
            {
                if (string.IsNullOrEmpty(body)) return;

                // 救回横幅走独立名额（见 SavedPerBattle 注释），不与四大战功抢 12 条上限
                int shown = isSaveNotice ? _savedShownThisBattle : _shownThisBattle;
                int limit = isSaveNotice ? SavedPerBattle : MaxPerBattle;
                if (shown >= limit)
                {
                    _skippedOverLimit++;
                    MeritDebug.Log("战功横幅", string.Format("│超上限跳过│ {0} {1}", tag, body));
                    return;   // 记账照常，只是不弹
                }
                if (!_shownTexts.Add(body))
                {
                    _skippedDuplicate++;
                    MeritDebug.Log("战功横幅", string.Format("│同文案跳过│ {0} {1}", tag, body));
                    return;
                }

                BasicCharacterObject co = (agent != null) ? agent.Character : null;
                if (co == null && !_loggedUnavailable)
                {
                    _loggedUnavailable = true;
                    MeritDebug.Log("战功横幅", "★无头像★ 本次拿不到 Agent.Character ⇒ 这条横幅只有文字（头像框会自动隐藏）");
                }

                // ⚠️ `{=!}` = 不查本地化表、原样显示（本工作区既定文本规范）
                MBInformationManager.AddQuickInformation(new TextObject("{=!}" + body), ExtraTimeMs, co, null, SoundPath);
                if (isSaveNotice) _savedShownThisBattle++; else _shownThisBattle++;
                MeritDebug.Log("战功横幅", string.Format("弹出【{0}】{1}（头像={2}）",
                    tag, body, co != null ? "有" : "无"));
            }
            catch (Exception ex)
            {
                // 横幅只是氛围，**绝不能**因为它把战斗搞崩
                MeritModSubModule.LogError("战功横幅异常（已忽略，战斗继续）", ex);
            }
        }
    }
}
