using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace MeritMod.Core.Formations
{
    /// <summary>
    /// 部队编制的随档存储：独立键 Merit_FormationPlans_v1，整条 JSON 走现有 MeritSaveCodec 分片，
    /// 不改 Merit_Ver / 主载荷。缺键=新档空集合；有键但解码/反序列化失败=损坏（保留原分片、禁止自动写入）。
    /// </summary>
    internal static class FormationStore
    {
        public const string SaveKey = "Merit_FormationPlans_v1";
        private static List<string> _corruptChunks;

        public static FormationSaveData Data { get; private set; } = new FormationSaveData();
        /// <summary>已有数据损坏：只读、不重写、不自动评估。</summary>
        public static bool Corrupt { get; private set; }

        public static void Clear()
        {
            Data = new FormationSaveData();
            Corrupt = false;
            _corruptChunks = null;
        }

        public static void LoadFromStrings(List<string> chunks)
        {
            _corruptChunks = null;
            Corrupt = false;
            if (chunks == null || chunks.Count == 0)
            {
                Data = new FormationSaveData();
                return;
            }
            try
            {
                byte[] bytes = MeritSaveCodec.JoinFromChunks(chunks);
                if (bytes == null || bytes.Length == 0) throw new InvalidOperationException("分片无法解码");
                string text = MeritSaveCodec.ToText(bytes);
                var data = JsonConvert.DeserializeObject<FormationSaveData>(text);
                if (data == null) throw new InvalidOperationException("反序列化为空");
                Normalize(data);
                Data = data;
            }
            catch (Exception ex)
            {
                Data = new FormationSaveData();
                Corrupt = true;
                _corruptChunks = new List<string>(chunks);
                try { MeritModSubModule.LogError("部队编制存档损坏，已停止自动写入", ex); } catch { }
            }
        }

        public static List<string> SaveToStrings()
        {
            if (Corrupt) return _corruptChunks != null ? new List<string>(_corruptChunks) : new List<string>();
            try
            {
                Normalize(Data);
                string json = JsonConvert.SerializeObject(Data, Formatting.None);
                return MeritSaveCodec.SplitToChunks(MeritSaveCodec.ToBytes(json));
            }
            catch (Exception ex)
            {
                try { MeritModSubModule.LogError("部队编制存档序列化异常", ex); } catch { }
                return new List<string>();
            }
        }

        public static void Normalize(FormationSaveData data)
        {
            if (data.Templates == null) data.Templates = new List<FormationTemplate>();
            if (data.Parties == null) data.Parties = new List<FormationPartyPlan>();
            if (data.NextNumber <= 0) data.NextNumber = 1;
            foreach (var t in data.Templates)
            {
                if (t == null) continue;
                if (t.Id == null) t.Id = "";
                if (t.Name == null) t.Name = "";
                if (t.Revision <= 0) t.Revision = 1;
                if (t.Slots == null) t.Slots = new List<FormationSlot>();
                t.Slots.RemoveAll(s => s == null || string.IsNullOrWhiteSpace(s.TroopId));
                foreach (var s in t.Slots) { if (s.Weight <= 0) s.Weight = 1; if (s.Minimum < 0) s.Minimum = 0; }
            }
            foreach (var p in data.Parties)
            {
                if (p == null) continue;
                if (p.PartyKey == null) p.PartyKey = "";
                if (p.Slots == null) p.Slots = new List<FormationSlot>();
                p.Slots.RemoveAll(s => s == null || string.IsNullOrWhiteSpace(s.TroopId));
                foreach (var s in p.Slots) { if (s.Weight <= 0) s.Weight = 1; if (s.Minimum < 0) s.Minimum = 0; }
                if (p.Training == null) p.Training = new List<FormationTrainingTask>();
                p.Training.RemoveAll(t => t == null);
                if (p.Approvals == null) p.Approvals = new List<FormationApprovalRecord>();
                p.Approvals.RemoveAll(a => a == null);
            }
        }

        public static int TakeNumber()
        {
            int n = Data.NextNumber <= 0 ? 1 : Data.NextNumber;
            Data.NextNumber = n + 1;
            return n;
        }

        public static FormationPartyPlan FindParty(string partyKey)
        {
            if (string.IsNullOrEmpty(partyKey)) return null;
            foreach (var p in Data.Parties) if (p != null && p.PartyKey == partyKey) return p;
            return null;
        }

        public static FormationPartyPlan GetOrCreateParty(string partyKey, string leaderHeroId, string displayName)
        {
            var p = FindParty(partyKey);
            if (p == null)
            {
                p = new FormationPartyPlan { PartyKey = partyKey ?? "", LeaderHeroId = leaderHeroId ?? "", DisplayName = displayName ?? "" };
                Data.Parties.Add(p);
            }
            else
            {
                if (!string.IsNullOrEmpty(leaderHeroId) && p.LeaderHeroId != leaderHeroId)
                {
                    // 按队长绑定：换队长不继承旧模板（由调用方决定新建；这里仅修显示）。
                }
                if (!string.IsNullOrEmpty(displayName)) p.DisplayName = displayName;
            }
            return p;
        }

        public static FormationTemplate FindTemplate(string templateId)
        {
            if (string.IsNullOrEmpty(templateId)) return null;
            foreach (var t in Data.Templates) if (t != null && t.Id == templateId) return t;
            return null;
        }

        public static FormationTemplate CloneTemplate(FormationTemplate t, string newId, string newName)
        {
            var c = t.Clone();
            c.Id = newId; c.Name = newName; c.Revision = 1;
            return c;
        }
    }
}
