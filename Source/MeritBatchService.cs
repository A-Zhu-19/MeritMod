using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Extensions;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using MeritMod.Core;
using MeritMod.UI;

namespace MeritMod
{
    /// <summary>
    /// 【批量管理】侍从体系的两件批量操作：**批量晋升**（士兵 → 侍从/领主/同伴）与**统一称呼**（侍从对玩家的称谓）。
    ///
    /// ==================== 为什么要有它 ====================
    /// 单个晋升要走四步编排（称号 → 后缀 → 装备 → 熟练度 → 三选一身份），一次一个；
    /// 侍从对玩家的称呼（`SquireInfo.PlayerTitle`）只能在对话里逐个改。玩家要"一次管一批"。
    ///
    /// ==================== 批量晋升的口径（维护者定 A+D） ====================
    /// · 身份：整批统一（用户在弹窗里选一次）；
    /// · 装备：**不传 equipmentCode** ⇒ `PromoteVeteran` 内部用兵种模板默认套；
    /// · 熟练度：按 `MeritPromotionReward.FreeProficiency` 算出的自由点数，**全部投给该兵种基础熟练度最高的那一项**
    ///   （与玩家手动"全给一项"的习惯一致；不投的话点数会变成未分配状态）；
    /// · 随机底子：照单个流程调 `BuildRandomBaseProficiency`，保证与单个晋升同口径；
    /// · ⚠️ **每帧只建一个**：`CharacterObject.CreateFrom` 独立副本 + 设 Clan + 设 Party 是重操作，
    ///   一次几十个会卡帧；队列化后画面不冻，且每个都有独立成败日志。
    ///
    /// ==================== 边界 ====================
    /// · 建人只走 `SquirePromotionService.PromoteVeteran`（唯一建人入口），本类**不新增建人逻辑**；
    /// · 称呼只写 `SquireInfo.PlayerTitle`（唯一出口），**不碰 Hero.SetName**；
    /// · 不新增存档字段、不加 MCM 开关。
    /// </summary>
    public static class MeritBatchService
    {
        /// <summary>待晋升队列（每帧处理队首一个）。</summary>
        private static readonly Queue<VeteranRecord> _pending = new Queue<VeteranRecord>();

        private static SquireManager.PromoteIdentity _identity = SquireManager.PromoteIdentity.Squire;
        private static string _prefix;
        private static int _total;
        private static int _doneOk;
        private static int _doneFail;
        private static bool _running;

        public static bool IsRunning { get { return _running; } }
        public static int PendingCount { get { return _pending.Count; } }

        /// <summary>把一批老兵放进晋升队列（调用前必须已校验过身份与称号）。</summary>
        public static void BeginPromote(IEnumerable<VeteranRecord> records,
            SquireManager.PromoteIdentity identity, string prefix)
        {
            if (records == null) return;
            var list = records.Where(r => r != null && !r.IsPromoted && r.IsAlive).ToList();
            if (list.Count == 0)
            {
                InformationManager.DisplayMessage(new InformationMessage("没有可晋升的老兵"));
                return;
            }
            if (_running)
            {
                InformationManager.DisplayMessage(new InformationMessage("上一批还在处理中，请稍候"));
                return;
            }

            _pending.Clear();
            foreach (var r in list) _pending.Enqueue(r);
            _identity = identity;
            _prefix = prefix;
            _total = list.Count;
            _doneOk = 0;
            _doneFail = 0;
            _running = true;

            MeritModSubModule.LogInfo(string.Format("[批量晋升] 开始：共 {0} 人｜身份={1}｜称号前缀={2}",
                _total, SquireManager.GetIdentityName(identity),
                string.IsNullOrEmpty(prefix) ? "(自动取名)" : prefix));
            InformationManager.DisplayMessage(new InformationMessage(
                string.Format("开始批量晋升：共 {0} 人（每帧处理 1 人）", _total)));
        }

        /// <summary>由 `MeritModSubModule.OnApplicationTick` 每帧驱动：处理队首一个。</summary>
        public static void Tick()
        {
            if (!_running || _pending.Count == 0)
            {
                if (_running && _pending.Count == 0) Finish();
                return;
            }

            VeteranRecord record = null;
            try { record = _pending.Dequeue(); }
            catch (Exception ex) { MeritModSubModule.LogError("[批量晋升] 取队首异常", ex); Finish(); return; }
            if (record == null) return;

            try
            {
                PromoteOne(record);
            }
            catch (Exception ex)
            {
                _doneFail++;
                MeritModSubModule.LogError(string.Format("[批量晋升] {0} 异常", Describe(record)), ex);
            }
        }

        private static void PromoteOne(VeteranRecord record)
        {
            // 三重复核：队列入队后世界状态可能变（玩家把兵取走 / 士兵阵亡 / 已被别的路径晋升）
            if (record == null || record.IsPromoted || !record.IsAlive)
            {
                _doneFail++;
                MeritModSubModule.LogInfo(string.Format("[批量晋升] {0} 跳过：已晋升或已阵亡", Describe(record)));
                return;
            }
            if (record.LocationId != MeritDataManager.PlayerPartyLocation)
            {
                _doneFail++;
                MeritModSubModule.LogInfo(string.Format("[批量晋升] {0} 跳过：不在玩家部队", Describe(record)));
                return;
            }

            Dictionary<string, int> allocations = BuildAutoAllocations(record);
            Dictionary<string, int> randomBase = null;
            try
            {
                var vetChar = SquirePromotionService.FindTroopTemplate(record.TroopId);
                if (vetChar != null) randomBase = SquirePromotionService.BuildRandomBaseProficiency(vetChar, record);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogInfo(string.Format("[批量晋升] {0} 随机底子生成失败（继续）：{1}",
                    Describe(record), ex.Message));
            }

            Hero hero = SquirePromotionService.PromoteVeteran(
                record, _prefix, null, allocations, null, _identity, randomBase);

            if (hero != null)
            {
                _doneOk++;
                MeritModSubModule.LogInfo(string.Format("[批量晋升] {0} → 成功：{1}",
                    Describe(record), hero.Name != null ? hero.Name.ToString() : "?"));
            }
            else
            {
                _doneFail++;
                MeritModSubModule.LogInfo(string.Format("[批量晋升] {0} → 失败（原因见上一行晋升日志）", Describe(record)));
            }
        }

        /// <summary>
        /// 单项总熟练度上限 —— 与 `ProficiencyAllocPanelVM.MaxAllocPerSkill` 同口径（300）。
        /// ⚠️ 面板的 `TryAllocate` 会按这条钳制；批量不走面板，必须自己钳，否则会比手动加点"更强"。
        /// </summary>
        private const int MaxAllocPerSkill = 300;

        /// <summary>
        /// 自动分配自由熟练度：**按基础熟练度从高到低，逐项补到单项 300 上限为止**
        /// （等价于玩家对最高项按 Ctrl 加满、还有剩余就加下一项）。
        /// ⚠️ 不分配等于把点数丢掉（`SetHeroSkills` 只认传进来的字典）。
        /// </summary>
        private static Dictionary<string, int> BuildAutoAllocations(VeteranRecord record)
        {
            var result = new Dictionary<string, int>();
            try
            {
                int free = MeritPromotionReward.FreeProficiency(record.MeritScore);
                if (free <= 0) return result;

                var troopChar = SquirePromotionService.FindTroopTemplate(record.TroopId);
                if (troopChar == null) return result;

                var ordered = new List<KeyValuePair<string, int>>();
                foreach (SkillObject skill in Skills.All)
                {
                    if (skill == null) continue;
                    int value = 0;
                    try { value = troopChar.GetSkillValue(skill); } catch { continue; }
                    ordered.Add(new KeyValuePair<string, int>(skill.StringId, value));
                }
                ordered.Sort(delegate (KeyValuePair<string, int> a, KeyValuePair<string, int> b)
                {
                    return b.Value.CompareTo(a.Value);
                });

                int remain = free;
                string firstTarget = null;
                foreach (var kv in ordered)
                {
                    if (remain <= 0) break;
                    int room = MaxAllocPerSkill - kv.Value;
                    if (room <= 0) continue;
                    int give = remain < room ? remain : room;
                    result[kv.Key] = give;
                    remain -= give;
                    if (firstTarget == null) firstTarget = kv.Key;
                }
                if (remain > 0 && ordered.Count > 0)
                {
                    // 所有技能都到 300 还有剩 ⇒ 全加给最高项（超上限也比丢掉好），并留痕
                    string top = ordered[0].Key;
                    int had;
                    result.TryGetValue(top, out had);
                    result[top] = had + remain;
                    MeritDebug.Log("批量晋升", string.Format("熟练度全项已满，剩余 {0} 点并入 {1}（超单项上限）", remain, top));
                }
                MeritDebug.Log("批量晋升", string.Format("自由熟练度 {0} 已按上限分配，主投 {1}",
                    free, firstTarget ?? "?"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[批量晋升] 自动分配熟练度异常（本兵将不带自由点数）", ex);
            }
            return result;
        }

        private static void Finish()
        {
            if (!_running) return;
            _running = false;
            MeritModSubModule.LogInfo(string.Format("[批量晋升] 完成：成功 {0}、失败 {1}（共 {2}）",
                _doneOk, _doneFail, _total));
            InformationManager.DisplayMessage(new InformationMessage(
                string.Format("批量晋升完成：成功 {0}、失败 {1}", _doneOk, _doneFail)));
            _pending.Clear();

            // ⚠️ 照单个晋升的收尾：晋升完要**关闭部队界面**（维护者实测要求）
            try
            {
                MeritPanelManager.Close();
                PartyScreenClosePatch.ForceClosePartyPresentation(false, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[批量晋升] 关闭部队界面失败", ex);
            }
        }

        private static string Describe(VeteranRecord r)
        {
            if (r == null) return "(空档案)";
            try
            {
                string name = r.DisplayName;
                if (string.IsNullOrEmpty(name)) name = r.TroopId;
                return string.Format("{0}({1})", name, r.GetHashCode());
            }
            catch { return "(档案)"; }
        }

        /// <summary>
        /// 统一称呼：把 `targets` 里的侍从对玩家的称谓改成 `title`（`SquireInfo.PlayerTitle`，唯一出口）。
        /// 只写有变化的，返回实际改动条数。
        /// </summary>
        public static int ApplyPlayerTitle(IEnumerable<SquireInfo> targets, string title)
        {
            if (string.IsNullOrWhiteSpace(title) || targets == null) return 0;
            string trimmed = title.Trim();
            int changed = 0;
            try
            {
                foreach (var info in targets)
                {
                    if (info == null) continue;
                    if (info.PlayerTitle == trimmed) continue;
                    info.PlayerTitle = trimmed;
                    changed++;
                }
                MeritModSubModule.LogInfo(string.Format("[统一称呼] 已写入 {0} 位侍从：{1}", changed, trimmed));
                InformationManager.DisplayMessage(new InformationMessage(
                    changed > 0 ? string.Format("已改 {0} 位侍从的称呼：{1}", changed, trimmed)
                                : "勾选的侍从称呼已经是这个了"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[统一称呼] 写入异常", ex);
            }
            return changed;
        }
    }
}
