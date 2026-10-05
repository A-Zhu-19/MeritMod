using SandBox.ViewModelCollection.Missions.NameMarker;
using SandBox.ViewModelCollection.Missions.NameMarker.Targets;
using TaleWorlds.Engine;
using TaleWorlds.Localization;
using TaleWorlds.MountAndBlade;

namespace MeritMod.Core
{
    /// <summary>
    /// 【老兵头顶标记】一名老兵一个。
    ///
    /// 【为什么用这套】原生在**战斗模式下不生成任何个体名牌**（`DefaultMissionNameMarkerHandler.CreateMarkers` 里
    ///   `Mode == Battle || Deployment` 直接 return），所以战斗里按 Alt 只能看到"编队标记"。
    ///   而这套系统本身（`MissionNameMarkerVM` + `NameMarker` 母本 + Alt 判据
    ///   `MissionGauntletNameMarkerView.OnMissionScreenTick` 的 `Input.IsGameKeyDown(5)`）**是原生留了扩展点的**：
    ///   只要往 `MissionNameMarkerFactory.DefaultContext` 注册自己的 provider，我们的标记就会跟着 Alt 一起显示。
    ///
    /// 【显示内容】**金色圆环（外框）**（`MeritCombatRoleData.IconTypeVeteran`，样式由 `MeritSpriteLoader.EnsureMarkerStyles` 注入：
    ///   原生白色圆环精灵 `BlankWhiteCircleOutlined` 染金，圈里**不放图标**）
    ///   + 一行**原生颜色**的名字：「头衔 · 角色名」，未授衔时只显示角色名。
    ///   ⚠️ 显示时机由 `MeritVeteranMarkerOverlay` 控制 = **按住 Alt**（同原生），不是常显。
    ///
    /// ⚠️ 基类 `MissionNameMarkerTargetVM&lt;Agent&gt;` 已经把母本要绑的属性全提供了
    ///   （`ScreenPosition / Name / IconType / NameType / Distance / IsEnabled / Quests…`），
    ///   这里只需要实现 `GetName()` 与 `UpdatePosition()`；`Equals` 由基类按 Target 比较（同名同兵不会被重复加）✓。
    /// </summary>
    public class MeritVeteranMarkerTargetVM : MissionNameMarkerTargetVM<Agent>
    {
        private readonly VeteranRecord _record;

        /// <summary>
        /// ⚠️ 样式名由调用方传入（**不是硬编码**）：金色样式是运行时注入原生 brush 的，注入失败时必须退回原生已有的
        ///   样式名（图标 `noble`、文字 `Friendly`），否则 `SetState` 找不到样式会落到"隐藏的默认层"⇒ 标记会变成
        ///   没有图标 / 看不见的文字（**静默失效**，正是本项目最忌讳的那种失败）。
        /// </summary>
        public MeritVeteranMarkerTargetVM(Agent agent, VeteranRecord record, string iconType, string nameType)
            : base(agent)
        {
            _record = record;

            IconType = string.IsNullOrEmpty(iconType) ? "character" : iconType;
            NameType = string.IsNullOrEmpty(nameType) ? "Friendly" : nameType;

            RefreshValues();   // 基类实现 = Name = GetName().ToString()（原生 MissionAgentMarkerTargetVM 同款）
        }

        /// <summary>绑定的档案（日志/调试用）</summary>
        public VeteranRecord Record
        {
            get { return _record; }
        }

        /// <summary>
        /// 位置 = **眼睛位置 + 原生 AgentHeightOffset**（`(0,0,0.35)`），与原生个体名牌完全一致
        /// （`MissionAgentMarkerTargetVM.UpdatePosition` 同款）。
        /// </summary>
        public override void UpdatePosition(Camera missionCamera)
        {
            UpdatePositionWith(missionCamera, Target.GetEyeGlobalPosition() + MissionNameMarkerHelper.AgentHeightOffset);
        }

        /// <summary>「头衔 · 角色名」；未授衔 ⇒ 只显示角色名；名字也取不到 ⇒ 「老兵」（不给空串，免得标记只剩图标）</summary>
        protected override TextObject GetName()
        {
            string who = null;
            if (_record != null)
            {
                who = !string.IsNullOrEmpty(_record.GivenName) ? _record.GivenName : _record.CustomName;
            }
            if (string.IsNullOrEmpty(who)) who = "老兵";

            string title = _record != null ? MeritCombatRoleData.GetName(_record.TitleKindId) : string.Empty;
            return new TextObject(string.IsNullOrEmpty(title) ? who : title + " · " + who);
        }
    }
}
