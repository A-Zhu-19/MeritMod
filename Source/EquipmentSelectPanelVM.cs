using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection.Information;
using TaleWorlds.Library;
using TooltipPropertyFlags = TaleWorlds.Core.ViewModelCollection.Information.TooltipProperty.TooltipPropertyFlags;

namespace MeritMod.Core
{
    /// <summary>
    /// 装备预设选择面板VM（简化版，无3D视图）
    /// 使用EquipmentIndex枚举正确读取装备槽位
    /// </summary>
    public class EquipmentSelectPanelVM : ViewModel
    {
        /// <summary>
        /// 最近一次加载面板时识别到的民用装备（晋升时用于设置CivilianEquipment）
        /// </summary>
        public static Equipment LastCivilianEquipment { get; private set; }

        private static readonly EquipmentIndex[] SlotOrder = new EquipmentIndex[]
        {
            EquipmentIndex.Head,
            EquipmentIndex.Body,
            EquipmentIndex.Leg,
            EquipmentIndex.Gloves,
            EquipmentIndex.Cape,
            EquipmentIndex.Weapon0,
            EquipmentIndex.Weapon1,
            EquipmentIndex.Weapon2,
            EquipmentIndex.Weapon3,
            EquipmentIndex.Horse,
            EquipmentIndex.HorseHarness,
        };

        private static readonly Dictionary<EquipmentIndex, string> SlotNames = new Dictionary<EquipmentIndex, string>
        {
            { EquipmentIndex.Head, "头盔" },
            { EquipmentIndex.Body, "护甲" },
            { EquipmentIndex.Leg, "腿甲" },
            { EquipmentIndex.Gloves, "手套" },
            { EquipmentIndex.Cape, "披风" },
            { EquipmentIndex.Weapon0, "武器1" },
            { EquipmentIndex.Weapon1, "武器2" },
            { EquipmentIndex.Weapon2, "武器3" },
            { EquipmentIndex.Weapon3, "武器4" },
            { EquipmentIndex.Horse, "坐骑" },
            { EquipmentIndex.HorseHarness, "马甲" },
        };

        private CharacterObject _troop;
        private List<Equipment> _equipmentSets;
        private int _currentSetIndex;
        private string _equipmentCode;
        private string _unitName;
        private string _setNameText;
        private bool _isVisible;
        private MBBindingList<EquipmentSlotItemVM> _equipmentSlots;

        public System.Action<string> OnConfirmCallback { get; set; }
        public System.Action OnCancelCallback { get; set; }

        [DataSourceProperty]
        public bool IsVisible
        {
            get => _isVisible;
            set { if (_isVisible != value) { _isVisible = value; OnPropertyChanged(nameof(IsVisible)); } }
        }

        [DataSourceProperty]
        public string UnitName
        {
            get => _unitName;
            set { if (_unitName != value) { _unitName = value; OnPropertyChanged(nameof(UnitName)); } }
        }

        [DataSourceProperty]
        public string SetNameText
        {
            get => _setNameText;
            set { if (_setNameText != value) { _setNameText = value; OnPropertyChanged(nameof(SetNameText)); } }
        }

        [DataSourceProperty]
        public string EquipmentCode
        {
            get => _equipmentCode;
            set { if (_equipmentCode != value) { _equipmentCode = value; OnPropertyChanged(nameof(EquipmentCode)); } }
        }

        [DataSourceProperty]
        public int SetCount => _equipmentSets?.Count ?? 0;

        [DataSourceProperty]
        public bool HasMultipleSets => (_equipmentSets?.Count ?? 0) > 1;

        [DataSourceProperty]
        public MBBindingList<EquipmentSlotItemVM> EquipmentSlots
        {
            get => _equipmentSlots;
            set { _equipmentSlots = value; OnPropertyChanged(nameof(EquipmentSlots)); }
        }

        public Equipment CurrentEquipment => _equipmentSets != null && _currentSetIndex >= 0 && _currentSetIndex < _equipmentSets.Count
            ? _equipmentSets[_currentSetIndex] : null;

        public EquipmentSelectPanelVM()
        {
            _equipmentSets = new List<Equipment>();
            _equipmentSlots = new MBBindingList<EquipmentSlotItemVM>();
            _currentSetIndex = 0;
            _isVisible = false;
        }

        public void Open(CharacterObject troop)
        {
            _troop = troop;
            _currentSetIndex = 0;

            _equipmentSets = new List<Equipment>();

            // 尝试多种方式读取装备套
            bool foundSets = false;

            // 方式1: CharacterObject.EquipmentSets 属性
            try
            {
                var setsProp = typeof(CharacterObject).GetProperty("EquipmentSets",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                if (setsProp != null)
                {
                    var sets = setsProp.GetValue(troop) as IEnumerable<Equipment>;
                    if (sets != null && sets.Any())
                    {
                        _equipmentSets = sets.ToList();
                        foundSets = true;
                        MeritDebug.Log("装备面板", "通过CharacterObject.EquipmentSets属性读取");
                    }
                }
            }
            catch (System.Exception ex) { MeritDebug.Log("装备面板", "方式1异常: " + ex.Message); }

            // 方式2: BasicCharacterObject.EquipmentSets 属性
            if (!foundSets)
            {
                try
                {
                    var setsProp = typeof(BasicCharacterObject).GetProperty("EquipmentSets",
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                    if (setsProp != null)
                    {
                        var sets = setsProp.GetValue(troop) as IEnumerable<Equipment>;
                        if (sets != null && sets.Any())
                        {
                            _equipmentSets = sets.ToList();
                            foundSets = true;
                            MeritDebug.Log("装备面板", "通过BasicCharacterObject.EquipmentSets属性读取");
                        }
                    }
                }
                catch (System.Exception ex) { MeritDebug.Log("装备面板", "方式2异常: " + ex.Message); }
            }

            // 方式3: 私有字段 _equipmentSets
            if (!foundSets)
            {
                try
                {
                    var field = typeof(CharacterObject).GetField("_equipmentSets",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    if (field == null)
                        field = typeof(BasicCharacterObject).GetField("_equipmentSets",
                            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    if (field != null)
                    {
                        var sets = field.GetValue(troop) as IEnumerable<Equipment>;
                        if (sets != null && sets.Any())
                        {
                            _equipmentSets = sets.ToList();
                            foundSets = true;
                            MeritDebug.Log("装备面板", "通过_equipmentSets字段读取");
                        }
                    }
                }
                catch (System.Exception ex) { MeritDebug.Log("装备面板", "方式3异常: " + ex.Message); }
            }

            // 方式4: GetEquipmentSets 方法
            if (!foundSets)
            {
                try
                {
                    var method = typeof(CharacterObject).GetMethod("GetEquipmentSets",
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                    if (method != null)
                    {
                        var sets = method.Invoke(troop, null) as IEnumerable<Equipment>;
                        if (sets != null && sets.Any())
                        {
                            _equipmentSets = sets.ToList();
                            foundSets = true;
                            MeritDebug.Log("装备面板", "通过GetEquipmentSets方法读取");
                        }
                    }
                }
                catch (System.Exception ex) { MeritDebug.Log("装备面板", "方式4异常: " + ex.Message); }
            }

            // 方式5: 暴力扫描所有属性/字段找Equipment集合
            if (!foundSets)
            {
                try
                {
                    var allProps = new List<System.Reflection.PropertyInfo>();
                    allProps.AddRange(typeof(CharacterObject).GetProperties(
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance));
                    if (typeof(CharacterObject).BaseType != null)
                        allProps.AddRange(typeof(CharacterObject).BaseType.GetProperties(
                            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance));

                    foreach (var p in allProps)
                    {
                        try
                        {
                            var val = p.GetValue(troop);
                            if (val == null) continue;
                            var eqList = val as IEnumerable<Equipment>;
                            if (eqList != null && eqList.Any())
                            {
                                _equipmentSets = eqList.ToList();
                                foundSets = true;
                                MeritDebug.Log("装备面板", "暴力扫描属性找到: " + p.Name + " (" + p.PropertyType.Name + ")");
                                break;
                            }
                        }
                        catch { }
                    }

                    if (!foundSets)
                    {
                        var allFields = new List<System.Reflection.FieldInfo>();
                        allFields.AddRange(typeof(CharacterObject).GetFields(
                            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance));
                        if (typeof(CharacterObject).BaseType != null)
                            allFields.AddRange(typeof(CharacterObject).BaseType.GetFields(
                                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance));

                        foreach (var f in allFields)
                        {
                            try
                            {
                                var val = f.GetValue(troop);
                                if (val == null) continue;
                                var eqList = val as IEnumerable<Equipment>;
                                if (eqList != null && eqList.Any())
                                {
                                    _equipmentSets = eqList.ToList();
                                    foundSets = true;
                                    MeritDebug.Log("装备面板", "暴力扫描字段找到: " + f.Name + " (" + f.FieldType.Name + ")");
                                    break;
                                }
                            }
                            catch { }
                        }
                    }
                }
                catch (System.Exception ex) { MeritDebug.Log("装备面板", "方式5异常: " + ex.Message); }
            }

            // 兜底: 用默认装备
            if (!foundSets)
            {
                try
                {
                    _equipmentSets.Add(troop.Equipment);
                    MeritDebug.Log("装备面板", "所有方式失败，使用默认Equipment");
                }
                catch (System.Exception ex) { MeritDebug.Log("装备面板", "默认装备读取异常: " + ex.Message); }
            }

            // 过滤：只保留军用装备（排除民用装备组），同时保存民用装备供晋升时使用
            int beforeFilter = _equipmentSets.Count;
            Equipment civilianSet = null;
            var militarySets = _equipmentSets.Where(e =>
            {
                try { return !e.IsCivilian; }
                catch { return true; }
            }).ToList();

            // 验证民用装备：IsCivilian标记为true，但内容不能和任何军用装备相同（假民用装备）
            foreach (var e in _equipmentSets)
            {
                try
                {
                    if (e.IsCivilian && civilianSet == null)
                    {
                        // 输出民用装备的具体内容
                        MeritDebug.Log("装备面板", "=== 民用装备内容 ===");
                        foreach (var idx in SlotOrder)
                        {
                            try
                            {
                                var elem = e[idx];
                                string itemName = elem.Item != null ? elem.Item.Name.ToString() : "空";
                                MeritDebug.Log("装备面板", string.Format("  {0}: {1}", idx, itemName));
                            }
                            catch { }
                        }

                        string civilianCode = e.CalculateEquipmentCode();
                        bool isFakeCivilian = militarySets.Any(m =>
                        {
                            try { return m.CalculateEquipmentCode() == civilianCode; }
                            catch { return false; }
                        });
                        if (!isFakeCivilian)
                        {
                            civilianSet = e;
                            MeritDebug.Log("装备面板", "民用装备验证通过（内容与军用不同）");
                        }
                        else
                        {
                            MeritDebug.Log("装备面板", "检测到假民用装备（内容与军用相同），已跳过");
                        }
                    }
                }
                catch { }
            }

            _equipmentSets = militarySets;
            LastCivilianEquipment = civilianSet;
            MeritDebug.Log("装备面板", string.Format("装备套过滤: {0}套 -> {1}套(军用), 民用{2}套", beforeFilter, _equipmentSets.Count, civilianSet != null ? "1" : "0"));
            // 过滤：移除全空装备套（所有槽位均为null）
            int beforeEmpty = _equipmentSets.Count;
            _equipmentSets = _equipmentSets.Where(e =>
            {
                try
                {
                    foreach (var idx in SlotOrder)
                    {
                        var item = e[idx];
                        if (item.Item != null) return true;
                    }
                    return false;
                }
                catch { return true; }
            }).ToList();
            MeritDebug.Log("装备面板", string.Format("空装备套过滤: {0}套 -> {1}套", beforeEmpty, _equipmentSets.Count));

            // 去重：移除完全相同的装备套（按EquipmentCode）
            int beforeDedup = _equipmentSets.Count;
            var seenCodes = new HashSet<string>();
            var deduped = new List<Equipment>();
            foreach (var e in _equipmentSets)
            {
                try
                {
                    string code = e.CalculateEquipmentCode();
                    if (!seenCodes.Contains(code))
                    {
                        seenCodes.Add(code);
                        deduped.Add(e);
                    }
                }
                catch { deduped.Add(e); }
            }
            _equipmentSets = deduped;
            MeritDebug.Log("装备面板", string.Format("去重: {0}套 -> {1}套", beforeDedup, _equipmentSets.Count));

            // 兜底：如果过滤后为空，回退到默认装备
            if (_equipmentSets.Count == 0)
            {
                try { _equipmentSets.Add(troop.Equipment); MeritDebug.Log("装备面板", "过滤后为空，回退默认装备"); }
                catch (System.Exception ex) { MeritDebug.Log("装备面板", "回退默认装备异常: " + ex.Message); }
            }

            MeritDebug.Log("装备面板", string.Format("兵种={0}, 装备套数={1}", troop.Name, _equipmentSets.Count));

            UnitName = troop.Name?.ToString() ?? "未知兵种";
            UpdateCurrentSet();
            IsVisible = true;
        }

        public void Close() { IsVisible = false; }

        private void UpdateCurrentSet()
        {
            if (_equipmentSets.Count == 0) return;

            var eq = _equipmentSets[_currentSetIndex];
            try { EquipmentCode = eq.CalculateEquipmentCode(); }
            catch (System.Exception ex) { MeritDebug.Log("装备面板", "CalculateEquipmentCode异常: " + ex.Message); EquipmentCode = ""; }

            SetNameText = string.Format("装备 {0}/{1}", _currentSetIndex + 1, _equipmentSets.Count);

            _equipmentSlots.Clear();
            int slotCount = 0;
            foreach (var idx in SlotOrder)
            {
                try
                {
                    var item = eq[idx];
                    string itemName = item.Item != null ? item.Item.Name?.ToString() ?? "" : "";
                    string slotName = SlotNames.ContainsKey(idx) ? SlotNames[idx] : idx.ToString();
                    if (!string.IsNullOrEmpty(itemName))
                    {
                        _equipmentSlots.Add(new EquipmentSlotItemVM(slotName, itemName, item.Item));
                        slotCount++;
                        MeritDebug.Log("装备面板", string.Format("  [{0}] {1}: {2}", idx, slotName, itemName));
                    }
                }
                catch (System.Exception ex) { MeritDebug.Log("装备面板", string.Format("  槽位{0}读取异常: {1}", idx, ex.Message)); }
            }
            MeritDebug.Log("装备面板", string.Format("当前套显示{0}个装备槽", slotCount));

            OnPropertyChanged(nameof(SetCount));
            OnPropertyChanged(nameof(HasMultipleSets));
        }

        public void ExecuteSelectPreviousSet()
        {
            if (_equipmentSets.Count <= 1) return;
            _currentSetIndex = (_currentSetIndex - 1 + _equipmentSets.Count) % _equipmentSets.Count;
            UpdateCurrentSet();
        }

        public void ExecuteSelectNextSet()
        {
            if (_equipmentSets.Count <= 1) return;
            _currentSetIndex = (_currentSetIndex + 1) % _equipmentSets.Count;
            UpdateCurrentSet();
        }

        public void ExecuteConfirm()
        {
            string code = EquipmentCode;
            IsVisible = false;
            OnConfirmCallback?.Invoke(code);
        }

        public void ExecuteCancel()
        {
            IsVisible = false;
            OnCancelCallback?.Invoke();
        }
    }

    public class EquipmentSlotItemVM : ViewModel
    {
        private string _slotName;
        private string _itemName;
        private BasicTooltipViewModel _tooltip;

        [DataSourceProperty]
        public string SlotName { get => _slotName; set { _slotName = value; OnPropertyChanged(nameof(SlotName)); } }

        [DataSourceProperty]
        public string ItemName { get => _itemName; set { _itemName = value; OnPropertyChanged(nameof(ItemName)); } }

        [DataSourceProperty]
        public BasicTooltipViewModel Tooltip { get => _tooltip; set { _tooltip = value; OnPropertyChanged(nameof(Tooltip)); } }

        public EquipmentSlotItemVM(string slotName, string itemName, ItemObject item)
        {
            _slotName = slotName;
            _itemName = itemName;
            if (item != null)
            {
                _tooltip = new BasicTooltipViewModel();
                _tooltip.SetToolipCallback(() => BuildTooltipProperties(item));
            }
        }

        /// <summary>
        /// 构建装备属性Tooltip（照搬原生装备界面信息来源）
        /// </summary>
        private static List<TooltipProperty> BuildTooltipProperties(ItemObject item)
        {
            var list = new List<TooltipProperty>();
            try
            {
                string name = item.Name?.ToString() ?? "";
                list.Add(new TooltipProperty(name, "", 0, false, TooltipPropertyFlags.Title));

                // 护甲属性
                if (item.HasArmorComponent && item.ArmorComponent != null)
                {
                    var ac = item.ArmorComponent;
                    if (ac.HeadArmor > 0) list.Add(new TooltipProperty("头部护甲", ac.HeadArmor.ToString(), 0, false, TooltipPropertyFlags.None));
                    if (ac.BodyArmor > 0) list.Add(new TooltipProperty("身体护甲", ac.BodyArmor.ToString(), 0, false, TooltipPropertyFlags.None));
                    if (ac.LegArmor > 0) list.Add(new TooltipProperty("腿部护甲", ac.LegArmor.ToString(), 0, false, TooltipPropertyFlags.None));
                    if (ac.ArmArmor > 0) list.Add(new TooltipProperty("手臂护甲", ac.ArmArmor.ToString(), 0, false, TooltipPropertyFlags.None));
                    if (ac.SpeedBonus != 0) list.Add(new TooltipProperty("速度修正", ac.SpeedBonus.ToString(), 0, false, TooltipPropertyFlags.None));
                    if (ac.ManeuverBonus != 0) list.Add(new TooltipProperty("操控修正", ac.ManeuverBonus.ToString(), 0, false, TooltipPropertyFlags.None));
                    if (ac.ChargeBonus != 0) list.Add(new TooltipProperty("冲锋修正", ac.ChargeBonus.ToString(), 0, false, TooltipPropertyFlags.None));
                }

                // 武器属性
                if (item.HasWeaponComponent && item.PrimaryWeapon != null)
                {
                    var w = item.PrimaryWeapon;
                    if (w.SwingDamage > 0) list.Add(new TooltipProperty("挥砍伤害", w.SwingDamage + " (" + w.SwingDamageType + ")", 0, false, TooltipPropertyFlags.None));
                    if (w.ThrustDamage > 0) list.Add(new TooltipProperty("穿刺伤害", w.ThrustDamage + " (" + w.ThrustDamageType + ")", 0, false, TooltipPropertyFlags.None));
                    if (w.MissileDamage > 0) list.Add(new TooltipProperty("远程伤害", w.MissileDamage.ToString(), 0, false, TooltipPropertyFlags.None));
                    if (w.SwingSpeed > 0) list.Add(new TooltipProperty("挥砍速度", w.SwingSpeed.ToString(), 0, false, TooltipPropertyFlags.None));
                    if (w.ThrustSpeed > 0) list.Add(new TooltipProperty("穿刺速度", w.ThrustSpeed.ToString(), 0, false, TooltipPropertyFlags.None));
                    if (w.MissileSpeed > 0) list.Add(new TooltipProperty("弹速", w.MissileSpeed.ToString(), 0, false, TooltipPropertyFlags.None));
                    if (w.Handling > 0) list.Add(new TooltipProperty("操控", w.Handling.ToString(), 0, false, TooltipPropertyFlags.None));
                    if (w.Accuracy > 0) list.Add(new TooltipProperty("精准度", w.Accuracy.ToString(), 0, false, TooltipPropertyFlags.None));
                    list.Add(new TooltipProperty("武器类型", w.WeaponClass.ToString(), 0, false, TooltipPropertyFlags.None));
                }

                // 坐骑属性
                if (item.HasHorseComponent && item.HorseComponent != null)
                {
                    var h = item.HorseComponent;
                    list.Add(new TooltipProperty("速度", h.Speed.ToString(), 0, false, TooltipPropertyFlags.None));
                    list.Add(new TooltipProperty("操控", h.Maneuver.ToString(), 0, false, TooltipPropertyFlags.None));
                    list.Add(new TooltipProperty("冲锋", h.ChargeDamage.ToString(), 0, false, TooltipPropertyFlags.None));
                    list.Add(new TooltipProperty("生命", h.HitPoints.ToString(), 0, false, TooltipPropertyFlags.None));
                }

                // 通用属性
                list.Add(new TooltipProperty("价值", item.Value.ToString(), 0, false, TooltipPropertyFlags.None));
                list.Add(new TooltipProperty("重量", item.Weight.ToString("0.0"), 0, false, TooltipPropertyFlags.None));
                if (item.Difficulty > 0) list.Add(new TooltipProperty("难度", item.Difficulty.ToString(), 0, false, TooltipPropertyFlags.None));
            }
            catch
            {
                list.Clear();
                list.Add(new TooltipProperty(item.Name?.ToString() ?? "物品", "", 0, false, TooltipPropertyFlags.Title));
            }
            return list;
        }
    }
}
