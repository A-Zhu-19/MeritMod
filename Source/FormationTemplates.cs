using System;
using System.Collections.Generic;
using System.Linq;

namespace MeritMod.Core.Formations
{
    /// <summary>
    /// 存档内模板库：新建/重命名/修订/删除、单队套用、独立复制与跟随模板。
    /// 所有修改都落到 FormationStore.Data.Templates；套用后复用 ApplyConfig（含取消未完成转训与重新评估）。
    /// </summary>
    internal static class FormationTemplates
    {
        private static List<FormationSlot> CloneSlots(IEnumerable<FormationSlot> slots)
        {
            return FormationEngine.NormalizeSlots(slots).Select(s => s.Clone()).ToList();
        }

        private static void CopyInto(FormationTemplate t, IEnumerable<FormationSlot> slots)
        {
            t.Slots = CloneSlots(slots);
        }

        /// <summary>模板名规范化：去首尾空白；空名称或超过 30 个字符均不接受。</summary>
        public static bool TryNormalizeName(string raw, out string name)
        {
            name = (raw ?? "").Trim();
            return name.Length >= 1 && name.Length <= 30;
        }

        /// <summary>是否已有同名模板（去空白后按不区分大小写比较；exceptId 为正在改名的模板自身）。</summary>
        public static bool NameExists(string rawName, string exceptId = null)
        {
            string name = (rawName ?? "").Trim();
            if (name.Length == 0) return false;
            try
            {
                var templates = FormationStore.Data.Templates;
                if (templates == null) return false;
                foreach (var t in templates)
                {
                    if (t == null || t.Id == exceptId) continue;
                    if (string.Equals((t.Name ?? "").Trim(), name, StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            catch { }
            return false;
        }

        public static FormationTemplate SaveAsTemplate(FormationPartyPlan plan, string name)
        {
            if (plan == null) return null;
            return SaveAsTemplate(plan.Slots, name);
        }

        public static FormationTemplate SaveAsTemplate(IEnumerable<FormationSlot> slots, string name)
        {
            string cleanName;
            if (!TryNormalizeName(name, out cleanName)) return null;
            if (NameExists(cleanName)) return null;
            string id = "FTPL" + FormationStore.TakeNumber().ToString();
            var t = new FormationTemplate
            {
                Id = id, Name = cleanName, Revision = 1,
                Slots = CloneSlots(slots),
            };
            FormationStore.Data.Templates.Add(t);
            return t;
        }

        public static bool Rename(FormationTemplate t, string newName)
        {
            string cleanName;
            if (t == null || !TryNormalizeName(newName, out cleanName)) return false;
            if (NameExists(cleanName, t.Id)) return false;
            t.Name = cleanName;
            return true;
        }

        /// <summary>套用模板到指定队伍：follow=true 为“跟随模板”，false 为“独立复制”。</summary>
        public static bool ApplyTemplate(FormationPartyContext ctx, FormationPartyPlan plan, string templateId, bool follow, bool? autoEnabled = null)
        {
            if (ctx == null || plan == null || FormationStore.Corrupt) return false;
            var t = FormationStore.FindTemplate(templateId);
            if (t == null) return false;
            var slots = CloneSlots(t.Slots);
            if (follow) { plan.TemplateId = t.Id; plan.AppliedTemplateRevision = t.Revision; }
            else { plan.TemplateId = ""; plan.AppliedTemplateRevision = 0; }
            if (!FormationService.ApplyConfig(ctx, plan, slots, autoEnabled ?? plan.AutoEnabled)) return false;
            return true;
        }

        /// <summary>把当前方案从模板关系中断开（独立复制），自身槽位不变。</summary>
        public static void Detach(FormationPartyPlan plan)
        {
            if (plan == null) return;
            plan.TemplateId = "";
            plan.AppliedTemplateRevision = 0;
        }

        /// <summary>修改模板并发布新修订：所有跟随该模板且处于活动状态的队伍套用新配置；已有训练按 ApplyConfig 规则处理。</summary>
        public static int PublishRevision(string templateId, IEnumerable<FormationSlot> newSlots)
        {
            var t = FormationStore.FindTemplate(templateId);
            if (t == null) return 0;
            CopyInto(t, newSlots);
            t.Revision++;
            int applied = 0;
            foreach (var plan in FormationStore.Data.Parties.ToList())
            {
                if (plan == null || plan.TemplateId != t.Id) continue;
                var ctx = FormationParties.FindByKey(plan.PartyKey);
                if (ctx != null)
                {
                    if (ApplyTemplate(ctx, plan, t.Id, true)) { applied++; }
                    else
                    {
                        plan.AppliedTemplateRevision = t.Revision;
                    }
                }
                else
                {
                    // 离队/休眠：只更新关联队伍的最后配置与修订，等重新出现时沿用。
                    plan.Slots = CloneSlots(t.Slots);
                    plan.AppliedTemplateRevision = t.Revision;
                    plan.Revision++;
                }
            }
            return applied;
        }

        /// <summary>删除模板：关联队伍解除关联并保留最后配置。</summary>
        public static bool DeleteTemplate(string templateId)
        {
            var t = FormationStore.FindTemplate(templateId);
            if (t == null) return false;
            foreach (var plan in FormationStore.Data.Parties)
            {
                if (plan == null || plan.TemplateId != t.Id) continue;
                plan.TemplateId = "";
                plan.AppliedTemplateRevision = 0;
            }
            FormationStore.Data.Templates.Remove(t);
            return true;
        }

        /// <summary>按当前队伍草稿或已保存方案新建模板（名称由调用方给）。</summary>
        public static FormationTemplate SavePlanAsTemplate(FormationPartyPlan plan)
        {
            if (plan == null) return null;
            string name = (string.IsNullOrWhiteSpace(plan.DisplayName) ? "队伍" : plan.DisplayName)
                + "·" + (plan.Slots != null ? plan.Slots.Count : 0) + "种";
            return SaveAsTemplate(plan.Slots, name);
        }
    }
}
