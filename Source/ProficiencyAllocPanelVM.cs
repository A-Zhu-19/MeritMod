using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Core;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 熟练度自由分配面板VM
    /// 三列布局，每行3个技能，名称在上，[-][值][+]在下
    /// 动态读取游戏全部技能，单技能分配上限300，Shift+10
    /// </summary>
    public class ProficiencyAllocPanelVM : ViewModel
    {
        /// <summary>
        /// 原生游戏角色界面技能排序（按属性分组，每组3个）
        /// Vigor: OneHanded, TwoHanded, Polearm
        /// Control: Bow, Crossbow, Throwing
        /// Endurance: Riding, Athletics, Crafting
        /// Cunning: Scouting, Tactics, Roguery
        /// Social: Charm, Leadership, Trade
        /// Intelligence: Steward, Medicine, Engineering
        /// </summary>
        private static readonly string[] NativeSkillOrder = new string[]
        {
            "OneHanded", "TwoHanded", "Polearm",
            "Bow", "Crossbow", "Throwing",
            "Riding", "Athletics", "Crafting",
            "Scouting", "Tactics", "Roguery",
            "Charm", "Leadership", "Trade",
            "Steward", "Medicine", "Engineering"
        };

        private static readonly Dictionary<string, int> SkillOrderMap =
            NativeSkillOrder.Select((id, i) => new { id, i })
                .ToDictionary(x => x.id, x => x.i);

        public const int MaxAllocPerSkill = 300;
        public const int NormalStep = 1;
        public const int ShiftStep = 10;

        private MBBindingList<SkillRowVM> _skillRows;
        private int _totalFreeProficiency;
        private int _remaining;
        private bool _isVisible;
        private string _titleText;

        public System.Action<Dictionary<string, int>> OnConfirmCallback { get; set; }
        public System.Action OnCancelCallback { get; set; }

        [DataSourceProperty]
        public bool IsVisible
        {
            get => _isVisible;
            set { if (_isVisible != value) { _isVisible = value; OnPropertyChanged(nameof(IsVisible)); } }
        }

        [DataSourceProperty]
        public string TitleText
        {
            get => _titleText;
            set { if (_titleText != value) { _titleText = value; OnPropertyChanged(nameof(TitleText)); } }
        }

        [DataSourceProperty]
        public int Remaining
        {
            get => _remaining;
            set { if (_remaining != value) { _remaining = value; OnPropertyChanged(nameof(Remaining)); OnPropertyChanged(nameof(RemainingText)); } }
        }

        [DataSourceProperty]
        public string RemainingText => string.Format("剩余熟练度: {0}", _remaining);

        [DataSourceProperty]
        public MBBindingList<SkillRowVM> SkillRows
        {
            get => _skillRows;
            set { _skillRows = value; OnPropertyChanged(nameof(SkillRows)); }
        }

        public ProficiencyAllocPanelVM()
        {
            _skillRows = new MBBindingList<SkillRowVM>();
            _isVisible = false;
        }

        public void Open(int freeProficiency, string troopName, Dictionary<string, int> baseProficiencies)
        {
            _totalFreeProficiency = freeProficiency;
            Remaining = freeProficiency;
            TitleText = string.Format("{0} - 熟练度分配", troopName ?? "老兵");

            // 动态读取全部技能
            var allSkills = GetAllSkills();

            // 按原生游戏角色界面顺序排序（按属性分组，每组3个）
            allSkills = allSkills
                .OrderBy(s => SkillOrderMap.ContainsKey(s.StringId) ? SkillOrderMap[s.StringId] : 999)
                .ToList();

            MeritDebug.Log("熟练度面板", string.Format("读取到{0}个技能（已按原生顺序排序）", allSkills.Count));
            foreach (var s in allSkills)
            {
                MeritDebug.Log("熟练度面板", string.Format("  技能: {0} ({1})", s.Name, s.StringId));
            }

            // 按每行3个分组（正好对应一个属性组）
            _skillRows.Clear();
            var row = new SkillRowVM();
            foreach (var skill in allSkills)
            {
                int baseProf = 0;
                if (baseProficiencies != null && baseProficiencies.ContainsKey(skill.StringId))
                    baseProf = baseProficiencies[skill.StringId];
                var item = new SkillAllocItemVM(skill.StringId, skill.Name?.ToString() ?? skill.StringId, 0, baseProf, this);
                row.AddSkill(item);
                if (row.Count >= 3)
                {
                    _skillRows.Add(row);
                    row = new SkillRowVM();
                }
            }
            if (row.Count > 0)
                _skillRows.Add(row);

            MeritDebug.Log("熟练度面板", string.Format("打开: {0}, 自由熟练度={1}, {2}行", troopName, freeProficiency, _skillRows.Count));
            IsVisible = true;
        }

        public void Close() { IsVisible = false; }

        public Dictionary<string, int> GetAllocations()
        {
            var result = new Dictionary<string, int>();
            foreach (var r in _skillRows)
            {
                foreach (var item in r.Skills)
                {
                    if (item != null && item.Allocated > 0)
                        result[item.SkillId] = item.Allocated;
                }
            }
            return result;
        }

        public bool TryAllocate(string skillId, int amount)
        {
            if (amount <= 0) return false;
            if (Remaining <= 0) return false;

            var item = FindItem(skillId);
            if (item == null) return false;

            // 实际可加 = min(请求量, 剩余量, 300-基础-已分配)；上限按"基础+分配总熟练度<=300"计
            int actual = System.Math.Min(amount, Remaining);
            actual = System.Math.Min(actual, MaxAllocPerSkill - item.BaseProficiency - item.Allocated);
            if (actual <= 0) return false;

            item.Allocated += actual;
            Remaining -= actual;
            return true;
        }

        public void Deallocate(string skillId, int amount)
        {
            if (amount <= 0) return;
            var item = FindItem(skillId);
            if (item == null) return;

            int actual = System.Math.Min(amount, item.Allocated);
            if (actual <= 0) return;

            item.Allocated -= actual;
            Remaining += actual;
        }

        private SkillAllocItemVM FindItem(string skillId)
        {
            foreach (var r in _skillRows)
            {
                foreach (var item in r.Skills)
                {
                    if (item != null && item.SkillId == skillId)
                        return item;
                }
            }
            return null;
        }

        /// <summary>动态读取游戏全部技能（不硬编码）</summary>
        private List<SkillObject> GetAllSkills()
        {
            var result = new List<SkillObject>();
            try
            {
                // 方法1: SkillObject.All
                var allProp = typeof(SkillObject).GetProperty("All", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                if (allProp != null)
                {
                    var all = allProp.GetValue(null) as IEnumerable<SkillObject>;
                    if (all != null)
                    {
                        result.AddRange(all);
                        MeritDebug.Log("熟练度面板", "通过SkillObject.All读取技能");
                    }
                }

                // 方法2: ObjectManager
                if (result.Count == 0)
                {
                    var om = Game.Current?.ObjectManager;
                    if (om != null)
                    {
                        var method = om.GetType().GetMethod("GetObjectTypeList");
                        if (method != null)
                        {
                            var generic = method.MakeGenericMethod(typeof(SkillObject));
                            var list = generic.Invoke(om, null) as IEnumerable<SkillObject>;
                            if (list != null)
                            {
                                result.AddRange(list);
                                MeritDebug.Log("熟练度面板", "通过ObjectManager读取技能");
                            }
                        }
                    }
                }
            }
            catch (System.Exception ex)
            {
                MeritDebug.Log("熟练度面板", "读取技能异常: " + ex.Message);
            }

            // 兜底：硬编码18个技能ID
            if (result.Count == 0)
            {
                MeritDebug.Log("熟练度面板", "动态读取失败，使用兜底硬编码");
                string[] fallback = { "OneHanded", "TwoHanded", "Polearm", "Bow", "Crossbow", "Throwing", "Riding", "Athletics", "Crafting", "Scouting", "Tactics", "Roguery", "Charm", "Leadership", "Trade", "Steward", "Medicine", "Engineering" };
                foreach (string id in fallback)
                {
                    try
                    {
                        var s = Game.Current?.ObjectManager?.GetObject<SkillObject>(id);
                        if (s != null) result.Add(s);
                    }
                    catch { }
                }
            }

            return result;
        }

        public void ExecuteConfirm()
        {
            var allocations = GetAllocations();
            IsVisible = false;
            OnConfirmCallback?.Invoke(allocations);
        }

        public void ExecuteCancel()
        {
            foreach (var r in _skillRows)
                foreach (var item in r.Skills)
                    if (item != null) item.Allocated = 0;
            Remaining = _totalFreeProficiency;
            IsVisible = false;
            OnCancelCallback?.Invoke();
        }
    }

    /// <summary>一行3个技能</summary>
    public class SkillRowVM : ViewModel
    {
        private MBBindingList<SkillAllocItemVM> _skills;

        [DataSourceProperty]
        public MBBindingList<SkillAllocItemVM> Skills
        {
            get => _skills;
            set { _skills = value; OnPropertyChanged(nameof(Skills)); }
        }

        public int Count => _skills?.Count ?? 0;

        public SkillRowVM()
        {
            _skills = new MBBindingList<SkillAllocItemVM>();
        }

        public void AddSkill(SkillAllocItemVM item)
        {
            _skills.Add(item);
        }
    }

    /// <summary>单个技能分配项</summary>
    public class SkillAllocItemVM : ViewModel
    {
        private string _skillId;
        private string _skillName;
        private int _allocated;
        private int _baseProficiency;
        private ProficiencyAllocPanelVM _owner;

        [DataSourceProperty]
        public string SkillId { get => _skillId; set { _skillId = value; OnPropertyChanged(nameof(SkillId)); } }

        [DataSourceProperty]
        public string SkillName { get => _skillName; set { _skillName = value; OnPropertyChanged(nameof(SkillName)); OnPropertyChanged(nameof(SkillNameWithCurrent)); } }

        /// <summary>技能名 + 当前总熟练度，格式："单手：120"</summary>
        [DataSourceProperty]
        public string SkillNameWithCurrent => string.Format("{0}：{1}", _skillName, _baseProficiency + _allocated);

        [DataSourceProperty]
        public int BaseProficiency
        {
            get => _baseProficiency;
            set { if (_baseProficiency != value) { _baseProficiency = value; OnPropertyChanged(nameof(BaseProficiency)); OnPropertyChanged(nameof(CurrentProficiencyText)); OnPropertyChanged(nameof(SkillNameWithCurrent)); } }
        }

        [DataSourceProperty]
        public string CurrentProficiencyText => (_baseProficiency + _allocated).ToString();

        [DataSourceProperty]
        public int Allocated
        {
            get => _allocated;
            set
            {
                if (_allocated != value)
                {
                    _allocated = value;
                    OnPropertyChanged(nameof(Allocated));
                    OnPropertyChanged(nameof(AllocatedText));
                    OnPropertyChanged(nameof(CurrentProficiencyText));
                    OnPropertyChanged(nameof(SkillNameWithCurrent));
                    OnPropertyChanged(nameof(CanDecrease));
                }
            }
        }

        [DataSourceProperty]
        public string AllocatedText => _allocated > 0 ? string.Format("+{0}", _allocated) : "0";

        [DataSourceProperty]
        public bool CanDecrease => _allocated > 0;

        public SkillAllocItemVM(string skillId, string skillName, int allocated, int baseProficiency, ProficiencyAllocPanelVM owner)
        {
            _skillId = skillId;
            _skillName = skillName;
            _allocated = allocated;
            _baseProficiency = baseProficiency;
            _owner = owner;
        }

        public void ExecuteIncrease()
        {
            // Ctrl：一次性把本技能加满到总熟练度300(受剩余点数限制)；Shift：+10；普通：+1
            if (Input.IsKeyDown(InputKey.LeftControl) || Input.IsKeyDown(InputKey.RightControl))
            {
                _owner?.TryAllocate(_skillId, ProficiencyAllocPanelVM.MaxAllocPerSkill);
                return;
            }
            int step = (Input.IsKeyDown(InputKey.LeftShift) || Input.IsKeyDown(InputKey.RightShift))
                ? ProficiencyAllocPanelVM.ShiftStep : ProficiencyAllocPanelVM.NormalStep;
            _owner?.TryAllocate(_skillId, step);
        }

        public void ExecuteDecrease()
        {
            // ⭐ 2026-10-02 补（维护者报「Ctrl 全放入没提示，而且 Ctrl+减不能全撤回」）：
            //    Ctrl+减 = **一次把本技能已分配的全部退回** —— 与 `ExecuteIncrease` 的「Ctrl+加：一次加满」对称。
            //    ⚠️ 原来这里只认 Shift(+10) / 普通(+1) 两档 ⇒ Ctrl 加满之后**没法一键退回去**（只能一路按回去）。
            if (Input.IsKeyDown(InputKey.LeftControl) || Input.IsKeyDown(InputKey.RightControl))
            {
                _owner?.Deallocate(_skillId, _allocated);
                return;
            }
            int step = (Input.IsKeyDown(InputKey.LeftShift) || Input.IsKeyDown(InputKey.RightShift))
                ? ProficiencyAllocPanelVM.ShiftStep : ProficiencyAllocPanelVM.NormalStep;
            _owner?.Deallocate(_skillId, step);
        }
    }
}
