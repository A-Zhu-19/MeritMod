using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection.ImageIdentifiers;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 「安排亲事」面板里的一行候选人（2026-10-04 维护者要求：选择对象要能看到**人物头像 / 家族 / 所处王国 / 年龄**）。
    ///
    /// ⚠️⚠️ **本类的存在本身就是一次 bug 修复的产物**：候选原先是拿**对话行**显示的
    ///   （`SquireMarriageDialogHelper` 静态注册 5 条候选行），而对话行文本走 `GameTexts.SetVariable`
    ///   这个**全局**变量表、求值又发生在**渲染期**（反编译证据见 `内部资料` 2026-10-04 一节）
    ///   ⇒ 5 条选项**全部显示同一个人名**（最后写入的那个），且「显示的人」与「实际成婚的人」不一致。
    ///   改成面板之后，这条路径整体不再存在（不是"修好了"，是"没有了"）。
    ///
    /// ⚠️ 头像走 `CharacterImageIdentifierVM`（与 `VassalClanItemVM` / 原生 `ClanPartyItemVM.LeaderVisual` 同款构造法）；
    ///   构造失败**降级为无头像**并留一行日志，绝不让一行数据把整个面板带崩。
    /// ⚠️ 玩家可见文本**禁写 Markdown 记号**（骑砍 UI 不解析，会原样显示）。
    /// ⚠️ 判据：「所处王国」= `Clan.Kingdom`，为 null 时叫**独立（无王国）** —— 不能拿 `Clan.MapFaction` 顶替，
    ///   它等于 `Kingdom ?? this`（无王国时返回家族自己，会把"独立"谎报成有个同名王国）。
    /// </summary>
    public class MarriageCandidateItemVM : ViewModel
    {
        private readonly Action<MarriageCandidateItemVM> _onSelect;
        private bool _isSelected;

        public MarriageCandidateItemVM(Hero candidate, Action<MarriageCandidateItemVM> onSelect)
        {
            Candidate = candidate;
            _onSelect = onSelect;
            Build();
        }

        /// <summary>本行对应的候选人（面板点「完成」时取它去成婚）</summary>
        public Hero Candidate { get; private set; }

        /// <summary>头像（`ImageIdentifierWidget` 的 DataSource）</summary>
        [DataSourceProperty]
        public CharacterImageIdentifierVM Visual { get; private set; }

        /// <summary>行第一行：候选人姓名</summary>
        [DataSourceProperty]
        public string NameText { get; private set; }

        /// <summary>行第二行：家族 ｜ 所处王国 ｜ 年龄</summary>
        [DataSourceProperty]
        public string DetailText { get; private set; }

        /// <summary>行是否被选中（驱动 `Popup.SelectionElement.Tuple` 的选中样式）</summary>
        [DataSourceProperty]
        public bool IsSelected
        {
            get { return _isSelected; }
            set { if (value != _isSelected) { _isSelected = value; OnPropertyChanged("IsSelected"); } }
        }

        /// <summary>⚠️ 方法必须写在**行 VM** 上：`Command.Click="ExecuteSelect"` 是在行 VM 上找方法的，
        /// 写在面板根 VM 上会**静默失败**（有声效、无动作）。</summary>
        public void ExecuteSelect()
        {
            try
            {
                if (_onSelect != null) _onSelect(this);
            }
            catch (Exception ex) { MeritModSubModule.LogError("MarriageCandidateItemVM.ExecuteSelect异常", ex); }
        }

        private void Build()
        {
            Hero h = Candidate;
            try
            {
                NameText = HeroName(h);
                // ⚠️ 彩礼金额走 `SquireMarriageService.GetDowry`（**唯一出口**）——
                //    本类不自己判"是不是外族"，否则面板显示的金额与实际扣款会分裂。
                DetailText = string.Format("{0}｜{1}｜{2}{3}", ClanName(h), KingdomName(h), AgeText(h), DowrySuffix(h));
            }
            catch (Exception ex)
            {
                MeritDebug.Log(SquireMarriageService.LogTag, "[婚配] 候选人行文本构建异常：" + ex.Message);
                if (string.IsNullOrEmpty(NameText)) NameText = HeroName(h);
                if (string.IsNullOrEmpty(DetailText)) DetailText = "";
            }

            // ── 头像（失败降级，不影响其余字段） ──
            // ⭐ 用**绕开战争迷雾**的 `BuildCodeIgnoringFog`，不用 `CampaignUIHelper.GetCharacterCode`
            //   （后者对"没见过的领主"直接返回空 code ⇒ 脸是黑的；详见该方法自己的注释）。
            try
            {
                CharacterCode code = h != null ? BuildCodeIgnoringFog(h) : null;
                Visual = code != null ? new CharacterImageIdentifierVM(code) : new CharacterImageIdentifierVM(null);
            }
            catch (Exception ex)
            {
                MeritDebug.Log(SquireMarriageService.LogTag,
                    string.Format("[婚配] 候选人头像构建失败（该行显示为无头像）：{0}", ex.Message));
                try { Visual = new CharacterImageIdentifierVM(null); }
                catch { }
            }
        }

        // ═══════════════ 小工具（null-safe；不抛异常） ═══════════════

        private static string HeroName(Hero h)
        {
            try
            {
                if (h == null) return "（未知）";
                if (h.Name != null) return h.Name.ToString();
                if (!string.IsNullOrEmpty(h.StringId)) return h.StringId;
            }
            catch { }
            return "（无名）";
        }

        private static string ClanName(Hero h)
        {
            try
            {
                if (h == null || h.Clan == null) return "无家族";
                if (h.Clan.Name != null) return h.Clan.Name.ToString();
                if (!string.IsNullOrEmpty(h.Clan.StringId)) return h.Clan.StringId;
            }
            catch { }
            return "（未知家族）";
        }

        /// <summary>「所处王国」。⚠️ 用 `Clan.Kingdom` 而不是 `Clan.MapFaction`（后者 = `Kingdom ?? this`）。</summary>
        private static string KingdomName(Hero h)
        {
            try
            {
                if (h == null || h.Clan == null) return "无家族";
                Kingdom k = h.Clan.Kingdom;
                if (k == null) return "独立（无王国）";
                if (k.Name != null) return k.Name.ToString();
                if (!string.IsNullOrEmpty(k.StringId)) return k.StringId;
            }
            catch { }
            return "（未知王国）";
        }

        private static string AgeText(Hero h)
        {
            try
            {
                if (h == null) return "年龄未知";
                int age = (int)h.Age;
                // ⚠️ `IsChild` = `Age < AgeModel.HeroComesOfAge`（原生判据，不自己写年龄阈值）
                if (h.IsChild) return string.Format("{0}岁（未成年）", age);
                return string.Format("{0}岁", age);
            }
            catch { }
            return "年龄未知";
        }

        /// <summary>彩礼后缀（自家亲事返回空串 ⇒ 行里不显示）。金额来自唯一出口。</summary>
        private static string DowrySuffix(Hero h)
        {
            try
            {
                int dowry = SquireMarriageService.GetDowry(h);
                if (dowry <= 0) return "";
                return string.Format("｜彩礼 {0}", dowry);
            }
            catch { return ""; }
        }

        /// <summary>
        /// ⭐ **绕开战争迷雾**地生成头像 code（2026-10-04 维护者要求："面板里能不能看到没见过的候选人的脸"）。
        ///
        /// ⚠️⚠️ **为什么不能直接用 `CampaignUIHelper.GetCharacterCode`**（反编译 `CampaignUIHelper.cs:2856-2861`）：
        ///   它的第一句就是
        ///   `if (character == null || (character.IsHero && IsHeroInformationHidden(character.HeroObject, out _)))`
        ///   `    return CharacterCode.CreateEmpty();`
        ///   而 `IsHeroInformationHidden`（同文件 `:2265-2270`）转调
        ///   `Campaign.Current.Models.InformationRestrictionModel.DoesPlayerKnowDetailsOf(hero)`
        ///   ⇒ 对"没见过的领主"返回**空 code** ⇒ 头像一片黑。⚠️ 这不是纹理没生成，是**原生故意不给看**
        ///   （它连提示文案都备好了：`You haven't met this hero yet.`）。
        ///
        /// 本方法**照抄 `GetCharacterCode` 的领主分支**，只**跳过那句隐藏判断**：
        ///   · 清 `EquipmentIndex.NumAllWeaponSlots`（旗帜槽）；
        ///   · 摘掉全部**盾牌** —— 否则头像上会顶着一面盾把脸挡住（原生就是为了这个才克隆装备的）；
        ///   · 颜色取阵营色、没有阵营退回文化色（与原生同源）。
        /// ⚠️ **只影响我们这一个面板**：不改游戏状态、不动 `InformationRestrictionModel`、
        ///   **不写 `Hero.IsKnownToPlayer`**（那会永久解锁百科 / 地图信息，等价于开作弊，且会进存档）。
        /// </summary>
        private static CharacterCode BuildCodeIgnoringFog(Hero h)
        {
            try
            {
                CharacterObject character = h.CharacterObject;
                if (character == null) return null;

                // 颜色（与原生同源：阵营色优先 → 文化色 → 白）
                uint color1 = Color.White.ToUnsignedInteger();
                uint color2 = Color.White.ToUnsignedInteger();
                try
                {
                    if (h.MapFaction != null)
                    {
                        color1 = h.MapFaction.Color;
                        color2 = h.MapFaction.Color2;
                    }
                    else if (character.Culture != null)
                    {
                        color1 = character.Culture.Color;
                        color2 = character.Culture.Color2;
                    }
                }
                catch { }

                BodyProperties body = character.GetBodyProperties(character.Equipment);

                string eqCode;
                if (character.IsHero && h.IsLord)
                {
                    // ⚠️ 逐行照抄原生：**克隆**一份装备再改，绝不动角色自己的装备
                    Equipment equipment = character.Equipment.Clone();
                    equipment[EquipmentIndex.NumAllWeaponSlots] = new EquipmentElement(null);
                    for (EquipmentIndex i = EquipmentIndex.WeaponItemBeginSlot; i < EquipmentIndex.NumAllWeaponSlots; i++)
                    {
                        ItemObject item = equipment[i].Item;
                        if (item != null && item.WeaponComponent != null
                            && item.WeaponComponent.PrimaryWeapon != null
                            && item.WeaponComponent.PrimaryWeapon.IsShield)
                        {
                            equipment.AddEquipmentToSlotWithoutAgent(i, default(EquipmentElement));
                        }
                    }
                    eqCode = equipment.CalculateEquipmentCode();
                }
                else
                {
                    // 非领主（理论上不该出现在候选里，防御性保留）⇒ 与原生同样的退化路径
                    Equipment src = character.FirstBattleEquipment != null ? character.FirstBattleEquipment : character.Equipment;
                    eqCode = src != null ? src.Clone().CalculateEquipmentCode() : null;
                }

                return CharacterCode.CreateFrom(eqCode, body, character.IsFemale, character.IsHero,
                    color1, color2, character.DefaultFormationClass, character.Race);
            }
            catch (Exception ex)
            {
                // 失败路径绝不静默（但不致命：调用方会降级成"无头像"）
                MeritDebug.Log(SquireMarriageService.LogTag,
                    "[婚配] 绕开迷雾生成头像 code 失败（该行显示为无头像）：" + ex.Message);
                return null;
            }
        }
    }
}
