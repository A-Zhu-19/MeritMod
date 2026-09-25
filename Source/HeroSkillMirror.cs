using System;
using System.Reflection;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Extensions;   // ⚠️ `Skills.All` 在 CampaignSystem.Extensions，不在 TaleWorlds.Core
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;

namespace MeritMod.Core
{
    /// <summary>
    /// 【熟练度镜像】（2026-09-25 新增，勿回退）
    ///
    /// ⚠️⚠️ **原生英雄身上有两份熟练度，界面读的往往不是我们写的那一份**：
    ///   ① `Hero._heroSkills`（`Hero.GetSkillValue`）—— **游戏真正口径**（升级 / AI / 加点 / 学习率都走它）。
    ///      我们的快照还原（`HeroDeveloper.SetInitialSkillLevel`）写的就是这一份。
    ///   ② `CharacterObject.DefaultCharacterSkills`（`BasicCharacterObject.GetSkillValue`）—— **很多界面读它**，
    ///      例如部队界面悬停兵种/英雄的提示 `TooltipRefresherCollection.RefreshCharacterTooltip:438`
    ///      （`foreach (SkillObject item in Skills.All) characterObject.GetSkillValue(item)`）。
    ///   ⇒ 结果：**我们的英雄本人数值是对的，可界面上显示的还是兵种模板那套**（实测就是这个现象）。
    ///
    /// ⚠️⚠️ **第 ② 份绝对不能就地写**：`BasicCharacterObject.FillFrom:208` 是
    ///   `DefaultCharacterSkills = character.DefaultCharacterSkills;` —— **引用赋值**，
    ///   英雄的 `CharacterObject` 与**兵种模板共用同一个 `MBCharacterSkills` 实例** ⇒
    ///   就地写会把**全世界同兵种**的熟练度一起改掉（污染模板）。
    ///   正解 = **克隆一份独立实例**（原生同款入口：`BasicCharacterObject.cs:344` 也是
    ///   `MBObjectManager.Instance.CreateObject<MBCharacterSkills>(id)`）再**反射换掉字段**。
    ///
    /// ⚠️ `DefaultCharacterSkills` **不是 `[SaveableField]`**（`BasicCharacterObject.cs:40` 是裸字段）⇒
    ///   读档时 `CharacterObject.cs:533` 会把它**重新指回 `_originCharacter`（兵种模板）**，
    ///   我们换上去的克隆会被丢掉 ⇒ **每次读档后都要重新镜像一次**（`SyncAllOurHeroes`），
    ///   这也是它必须在 `OnGameLoaded` 里被调用的原因。
    /// </summary>
    public static class HeroSkillMirror
    {
        /// <summary>克隆实例的 id 前缀（带它 = 认出"这是我们建的"，重复同步时优先复用而不是无限新建）</summary>
        public const string CloneIdPrefix = "merit_hskills_";

        /// <summary>`BasicCharacterObject.DefaultCharacterSkills`（protected 裸字段，需沿继承链查）</summary>
        private static FieldInfo _skillsField;
        private static bool _fieldSearched;

        /// <summary>本次会话累计同步过的英雄数（日志/自检用）</summary>
        public static int SyncCount { get; private set; }

        /// <summary>是否为我们晋升/召唤创建的英雄（StringId 前缀就是晋升时定的三种身份前缀）</summary>
        public static bool IsOurHero(Hero h)
        {
            if (h == null || string.IsNullOrEmpty(h.StringId)) return false;
            return h.StringId.StartsWith("squire_") || h.StringId.StartsWith("knight_")
                || h.StringId.StartsWith("companion_");
        }

        /// <summary>
        /// 把 `hero` 自己那份熟练度（真源 = `GetSkillValue`）镜像进他的 `CharacterObject`，
        /// 供界面读取。返回是否成功；`detail` 是给日志用的一行摘要。
        /// ⚠️ 全程 try-catch：调用点可能在任何时机（召唤 / 读档），失败绝不能让流程炸掉。
        /// </summary>
        public static bool Sync(Hero hero, out string detail)
        {
            detail = null;
            try
            {
                if (hero == null) { detail = "hero 为 null"; return false; }
                CharacterObject co = hero.CharacterObject;
                if (co == null) { detail = "CharacterObject 为 null"; return false; }

                MBCharacterSkills template = co.GetDefaultCharacterSkills();
                if (template == null || template.Skills == null)
                {
                    detail = "角色技能表为 null";
                    return false;
                }

                // ── 1. 先把模板现有值抄下来（既用于克隆的底子，也用于稍后的"未污染"校验）──
                //     ⚠️ 不能直接拿 template 当基准写：它是与兵种模板共用的那个实例。
                var skills = Skills.All;
                if (skills == null) { detail = "Skills.All 为 null"; return false; }

                MBCharacterSkills clone = FindOrCreateClone(hero, template);
                if (clone == null || clone.Skills == null) { detail = "克隆技能表失败"; return false; }

                int copied = 0, nonZero = 0, diffFromTemplate = 0;
                var templateBefore = new StringBuilder();   // 形如 "OneHanded=0;TwoHanded=0;…" 的校验串
                foreach (SkillObject s in skills)
                {
                    if (s == null) continue;
                    int tv = template.Skills.GetPropertyValue(s);
                    int hv = hero.GetSkillValue(s);          // ⭐ 真源
                    clone.Skills.SetPropertyValue(s, hv);
                    copied++;
                    if (hv != 0) nonZero++;
                    if (hv != tv) diffFromTemplate++;
                    templateBefore.Append(s.StringId).Append('=').Append(tv).Append(';');
                }

                // ── 2. 反射换字段（克隆独立实例 → 英雄的 CharacterObject，不动模板）──
                if (!SetSkillsField(co, clone)) { detail = "反射写入 DefaultCharacterSkills 失败"; return false; }

                // ── 3. 双重自校验 ──
                //    ① 界面口径回读：`CharacterObject.GetSkillValue` 现在应当等于英雄本人那份；
                //    ② **模板未被污染**：兵种模板那份的值必须与我们抄下来时一模一样。
                int backOk = 0, backBad = 0;
                foreach (SkillObject s in skills)
                {
                    if (s == null) continue;
                    if (co.GetSkillValue(s) == hero.GetSkillValue(s)) backOk++; else backBad++;
                }

                bool templateIntact = true;
                var sb = new StringBuilder();
                foreach (SkillObject s in skills)
                {
                    if (s == null) continue;
                    sb.Append(s.StringId).Append('=').Append(template.Skills.GetPropertyValue(s)).Append(';');
                }
                if (!string.Equals(sb.ToString(), templateBefore.ToString(), StringComparison.Ordinal))
                {
                    templateIntact = false;
                    MeritModSubModule.LogError("英灵熟练度镜像：**兵种模板被改动了**（这是我们绝不能做的事）",
                        new InvalidOperationException("troop template skills changed while mirroring"));
                }

                SyncCount++;
                detail = string.Format(
                    "熟练度镜像：写入 {0} 项（非零 {1} 项｜与兵种模板不同 {2} 项）｜界面口径回读 {3}/{4} 一致｜兵种模板未被污染={5}",
                    copied, nonZero, diffFromTemplate, backOk, backOk + backBad, templateIntact ? "是" : "否⚠️");
                return backBad == 0 && templateIntact;
            }
            catch (Exception ex)
            {
                detail = "熟练度镜像异常: " + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 读档后批量镜像：`DefaultCharacterSkills` 不是可存档字段 ⇒ 读档会把它指回兵种模板，
        /// 必须整批重做一次（只管我们自己的英雄，别人的英雄不动）。
        /// </summary>
        public static int SyncAllOurHeroes()
        {
            int ok = 0, fail = 0, skip = 0;
            try
            {
                if (Campaign.Current == null) return 0;
                var heroes = Campaign.Current.AliveHeroes;
                if (heroes == null) return 0;

                foreach (Hero h in heroes)
                {
                    if (h == null || h.CharacterObject == null) { skip++; continue; }
                    if (!IsOurHero(h)) continue;
                    string detail;
                    if (Sync(h, out detail)) ok++;
                    else
                    {
                        fail++;
                        MeritDebug.Log("英灵", string.Format("读档镜像失败：{0}（{1}）", h.Name, detail));
                    }
                }
                MeritModSubModule.LogInfo(string.Format(
                    "[英灵] 读档后熟练度镜像：同步 {0} 位（失败 {1} 位，跳过 {2} 位无效对象）", ok, fail, skip));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("HeroSkillMirror.SyncAllOurHeroes异常", ex);
            }
            return ok;
        }

        /// <summary>
        /// 取一份**独立**的 `MBCharacterSkills`：
        /// 优先复用本会话里我们自己建过的那份（id 前缀 `merit_hskills_`），否则新建一个。
        /// ⚠️ 绝不复用"不是我们建的"那一份（那正是与兵种模板共用的实例）。
        /// </summary>
        private static MBCharacterSkills FindOrCreateClone(Hero hero, MBCharacterSkills template)
        {
            string id = CloneIdPrefix + hero.StringId;
            try
            {
                if (MBObjectManager.Instance != null)
                {
                    MBCharacterSkills existing = MBObjectManager.Instance.GetObject<MBCharacterSkills>(id);
                    if (existing != null && existing != template && existing.Skills != null)
                        return existing;
                }
            }
            catch { /* 查不到就当没有，走新建 */ }

            // 原生同款建法；若 id 撞车，`RegisterObject` 会自动给新对象改名（`MBObjectManager.RegisterObject:213-233`）
            return MBObjectManager.Instance.CreateObject<MBCharacterSkills>(id);
        }

        /// <summary>反射写入 `BasicCharacterObject.DefaultCharacterSkills`（protected 裸字段，沿继承链逐级查）</summary>
        private static bool SetSkillsField(CharacterObject co, MBCharacterSkills value)
        {
            try
            {
                if (!_fieldSearched)
                {
                    _fieldSearched = true;
                    Type t = typeof(BasicCharacterObject);
                    while (t != null && t != typeof(object))
                    {
                        FieldInfo f = t.GetField("DefaultCharacterSkills",
                            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly);
                        if (f != null) { _skillsField = f; break; }
                        t = t.BaseType;
                    }
                    if (_skillsField == null)
                    {
                        MeritModSubModule.LogError("英灵熟练度镜像：找不到 BasicCharacterObject.DefaultCharacterSkills 字段（原生结构可能变了）",
                            new MissingFieldException("DefaultCharacterSkills"));
                    }
                }
                if (_skillsField == null) return false;
                _skillsField.SetValue(co, value);
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("英灵熟练度镜像：写 DefaultCharacterSkills 异常", ex);
                return false;
            }
        }
    }
}
