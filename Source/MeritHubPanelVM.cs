using System;
using Bannerlord.UIExtenderEx.Attributes;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    /// <summary>
    /// 【军务台】总控面板（Hub）的 VM：只有 5 个"打开子面板"的命令 + 关闭。
    ///
    /// ⚠️ 设计纪律（维护者 2026-10-14 定）：
    /// · Hub **不持有任何业务数据**、**不做任何结算** —— 它只负责"把玩家送到该去的子面板"，
    ///   所有功能仍在原来那 5 个 Manager 里（4 旧 + `SquireCommandPanelManager`），
    ///   所以"Hub 里的功能"与"以前的按钮/对话"**必然是同一套实现**，不会长出第二份口径。
    /// · 点卡片**不关 Hub** —— 子面板(100/101/102/103)叠在 Hub(90) 之上，关掉子面板就露出 Hub。
    /// · 显示文本一律纯中文（骑砍 UI 不解析 Markdown），标题/说明写在母本里，这里只给"数量"这类活数据。
    /// </summary>
    public class MeritHubPanelVM : ViewModel
    {
        public static MeritHubPanelVM Current { get; private set; }

        private string _headerText;
        private string _lastActionText;
        private int _refreshCount;
        private bool _dispatchFilterKnown;
        private int _dispatchFilterIndex;

        /// <summary>顶部副标题：带队的侍从数量这类"一眼看清"的活数据</summary>
        [DataSourceProperty]
        public string HeaderText
        {
            get => _headerText;
            set { _headerText = value; OnPropertyChanged(); }
        }

        /// <summary>最近一次动作（给玩家和排查都留一条可见证据）</summary>
        [DataSourceProperty]
        public string LastActionText
        {
            get => _lastActionText;
            set { _lastActionText = value; OnPropertyChanged(); }
        }

        public MeritHubPanelVM()
        {
            Current = this;
            Refresh();
        }

        /// <summary>
        /// 由侍从调度台通过 `MeritHubPanelManager.NotifyDispatchView` 回写当前筛选索引；
        /// 军务台顶部固定显示侍从模式的计数行（不显示战团统计），按此筛选索引重算。
        /// 只在当前 Hub 实例内记住；新开军务台从头默认侍从·带队侍从。
        /// </summary>
        public void SetDispatchFilterState(int filterIndex)
        {
            _dispatchFilterKnown = true;
            _dispatchFilterIndex = Math.Max(0, Math.Min(2, filterIndex));
            Refresh();
        }

        /// <summary>
        /// 刷新 Hub 上的活数据（打开时 / 从子面板回到 Hub 时由 Manager 调用）。
        /// ⚠️ 这里**只读**，绝不改任何游戏状态。
        /// </summary>
        public void Refresh()
        {
            try
            {
                _refreshCount++;

                string dispatchSummary = "";
                try
                {
                    // 军务台不再自建统计：固定复用侍从调度台侍从模式的 CountText 口径（不显示战团统计）。
                    // 打开过调度台的侍从模式后按它最后的筛选索引重算；切到战团模式不回写；
                    // 切回侍从模式时 RefreshSquires 会按当前筛选索引再次回写。
                    // 本次军务台会话从未打开过调度台时，按默认（侍从·带队侍从）。
                    if (_dispatchFilterKnown)
                    {
                        dispatchSummary = SquireCommandPanelVM.BuildSquireSummaryTextForFilter(_dispatchFilterIndex);
                    }
                    else
                    {
                        dispatchSummary = SquireCommandPanelVM.BuildDefaultSquireSummaryText();
                    }
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("[军务台] 统计调度台顶部信息异常（副标题退化为占位）", ex);
                }

                HeaderText = !string.IsNullOrEmpty(dispatchSummary)
                    ? "部队界面功能总入口 · " + dispatchSummary
                    : "部队界面功能总入口";
                if (!string.IsNullOrEmpty(dispatchSummary))
                    MeritModSubModule.LogInfo("[军务台] 调度台顶部统计：" + dispatchSummary);

                if (string.IsNullOrEmpty(LastActionText))
                {
                    LastActionText = "点卡片打开对应面板；关掉子面板就会回到这里。";
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHubPanelVM.Refresh异常", ex);
            }
        }

        // ============================== 5 个卡片 ==============================

        /// <summary>英雄功勋（玩家 / 家族成员 / 同伴）</summary>
        [DataSourceMethod]
        public void ExecuteOpenHeroMerit()
        {
            OpenChild("英雄功勋", () => HeroMeritPanelManager.Open());
        }

        /// <summary>士兵功勋（全员军功档案）</summary>
        [DataSourceMethod]
        public void ExecuteOpenMeritPanel()
        {
            OpenChild("士兵功勋", () => MeritPanelManager.Open());
        }

        /// <summary>侍从档案（履历 / 阵亡名册）</summary>
        [DataSourceMethod]
        public void ExecuteOpenSquireArchive()
        {
            OpenChild("侍从档案", () => SquireArchivePanelManager.Open());
        }

        /// <summary>侍从调度（指挥独立部队）—— 本期新做的子面板</summary>
        [DataSourceMethod]
        public void ExecuteOpenSquireCommand()
        {
            // 没有侍从的玩家：同一入口改为打开「部队编制」，默认玩家主队，不要求先招侍从。
            try
            {
                var squires = MeritMod.Core.SquireManager.GetAllSquireHeroes();
                if (squires == null || squires.Count == 0)
                {
                    MeritMod.UI.SquireRecruitPrefPanelManager.OpenTeam(MeritMod.Core.Formations.FormationParties.MainKey);
                    return;
                }
            }
            catch { }
            OpenChild("侍从调度", () => SquireCommandPanelManager.Open());
        }

        /// <summary>战斗职位（职位增益 / 战绩）</summary>
        [DataSourceMethod]
        public void ExecuteOpenCombatRole()
        {
            OpenChild("战斗职位", () => MeritCombatRolePanelManager.Open());
        }

        /// <summary>领地管理（荣军院 + 骑士领）—— 2026-10-15 新增的第六张卡</summary>
        [DataSourceMethod]
        public void ExecuteOpenTerritory()
        {
            OpenChild("领地管理", () => TerritoryPanelManager.Open());
        }

        /// <summary>部队编制独立入口：直接打开“部队编制”面板（默认玩家主队，可在面板内切换队伍）。</summary>
        [DataSourceMethod]
        public void ExecuteOpenFormation()
        {
            OpenChild("部队编制", () =>
                MeritMod.UI.SquireRecruitPrefPanelManager.OpenTeam(MeritMod.Core.Formations.FormationParties.MainKey));
        }

        /// <summary>关闭军务台（连同还开着的子面板）</summary>
        [DataSourceMethod]
        public void ExecuteClose()
        {
            try
            {
                MeritHubPanelManager.Close();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[军务台] 关闭军务台异常", ex);
            }
        }

        public override void OnFinalize()
        {
            if (ReferenceEquals(Current, this)) Current = null;
            base.OnFinalize();
        }

        // ============================== 内部 ==============================

        /// <summary>
        /// 打开子面板的统一收口：**Hub 不关**（子面板叠在上面），失败必须留可见证据。
        /// ⚠️ 这一层只做"转调 + 记账"，没有第二份业务判据。
        /// </summary>
        private void OpenChild(string name, Action open)
        {
            try
            {
                open();

                LastActionText = string.Format("已打开：{0}（关掉它就会回到军务台）", name);
                MeritModSubModule.LogInfo(string.Format("[军务台] 点开子面板：{0}", name));
            }
            catch (Exception ex)
            {
                LastActionText = string.Format("打开「{0}」失败（详见日志）", name);
                MeritModSubModule.LogError("[军务台] 打开子面板异常：" + name, ex);
            }
        }
    }
}
