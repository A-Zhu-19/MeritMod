using System;
using MCM.Abstractions.Attributes;
using MCM.Abstractions.Attributes.v2;
using MCM.Abstractions.Base.Global;
using MeritMod.Core;
using TaleWorlds.Library;

namespace MeritMod
{
    /// <summary>
    /// MeritMod 全局设置
    /// 参考SmithMod的MCM设置格式
    /// </summary>
    public sealed class MeritModSettings : AttributeGlobalSettings<MeritModSettings>
    {
        public override string Id => "MeritMod_GlobalSettings";
        public override string DisplayName => "W-MeritMod 功勋晋升";
        public override string FolderName => "MeritMod";
        public override string FormatType => "json";

        public MeritModSettings()
        {
            ExportNameLibrary = () =>
            {
                string result = NameLibrary.ManualExport();
                InformationManager.DisplayMessage(new InformationMessage(result));
            };

            RunValhallaSelfTest = () =>
            {
                string result = MeritMod.Core.ValhallaSnapshotService.RunSelfTest();
                InformationManager.DisplayMessage(new InformationMessage(result));
            };

            RestoreValhallaFromSave = () =>
            {
                try
                {
                    int added = MeritMod.Core.ValhallaManager.RestoreFromInnerBackup();
                    InformationManager.DisplayMessage(new InformationMessage(added > 0
                        ? string.Format("已从当前存档的内嵌备份补入 {0} 位英灵（名录共 {1} 位）",
                            added, MeritMod.Core.ValhallaManager.Heroes.Count)
                        : "当前存档的内嵌备份里没有可补入的英灵（详见运行日志）"));
                }
                catch (Exception ex)
                {
                    InformationManager.DisplayMessage(new InformationMessage("恢复英灵名录失败：" + ex.Message));
                }
            };

            RunValhallaCoverageAudit = () =>
            {
                try
                {
                    string result = MeritMod.Core.ValhallaSnapshotService.RunCoverageAudit();
                    InformationManager.DisplayMessage(new InformationMessage(result));
                }
                catch (Exception ex)
                {
                    InformationManager.DisplayMessage(new InformationMessage("英灵体检失败：" + ex.Message));
                }
            };
        }

        // ── 晋升设置 ──

        [SettingPropertyInteger(
            "每服役天数给自由熟练度",
            0,
            100,
            RequireRestart = false,
            HintText = "每服役1天获得的自由熟练度，默认1")]
        [SettingPropertyGroup("晋升设置/自由熟练度")]
        public int ProficiencyPerServiceDay { get; set; } = 1;

        [SettingPropertyInteger(
            "每击杀给自由熟练度",
            0,
            100,
            RequireRestart = false,
            HintText = "每击杀1人获得的自由熟练度，默认1")]
        [SettingPropertyGroup("晋升设置/自由熟练度")]
        public int ProficiencyPerKill { get; set; } = 1;

        [SettingPropertyInteger(
            "每X战功给1属性点",
            1,
            100000,
            RequireRestart = false,
            HintText = "晋升时每累计X战功给1点自由属性点，默认100")]
        [SettingPropertyGroup("晋升设置/属性点")]
        public int MeritPerAttributePoint { get; set; } = 100;

        [SettingPropertyInteger(
            "每X战功给1专精点",
            1,
            100000,
            RequireRestart = false,
            HintText = "晋升时每累计X战功给1点自由专精点，默认100")]
        [SettingPropertyGroup("晋升设置/专精点")]
        public int MeritPerFocusPoint { get; set; } = 100;

        // ── 战斗统计设置（双互斥开关：恒有且仅有一个为true）──

        private bool _useRealisticDistribution = true;
        private bool _useClassicDistribution = false;

        [SettingPropertyBool(
            "真实击杀分配（默认）",
            RequireRestart = false,
            HintText = "同兵种老兵随机均分击杀、斩将随机归属，不跨兵种树抢功；无同兵种老兵则击杀浪费。与经典模式互斥")]
        [SettingPropertyGroup("战斗统计/击杀分配")]
        public bool UseRealisticDistribution
        {
            get => _useRealisticDistribution;
            set
            {
                if (_useRealisticDistribution == value) return;
                _useRealisticDistribution = value;
                if (value) _useClassicDistribution = false;
                else if (!_useClassicDistribution) _useClassicDistribution = true; // 不允许两项全关
                OnPropertyChanged(nameof(UseRealisticDistribution));
                OnPropertyChanged(nameof(UseClassicDistribution));
            }
        }

        [SettingPropertyBool(
            "经典抢功模式",
            RequireRestart = false,
            HintText = "少数最强老兵吃全部击杀、斩将归最强者，无老兵时击杀按1/10分给同升级树。与真实模式互斥")]
        [SettingPropertyGroup("战斗统计/击杀分配")]
        public bool UseClassicDistribution
        {
            get => _useClassicDistribution;
            set
            {
                if (_useClassicDistribution == value) return;
                _useClassicDistribution = value;
                if (value) _useRealisticDistribution = false;
                else if (!_useRealisticDistribution) _useRealisticDistribution = true; // 不允许两项全关
                OnPropertyChanged(nameof(UseRealisticDistribution));
                OnPropertyChanged(nameof(UseClassicDistribution));
            }
        }

        // ── 作弊功能（2026-09-16）──

        private bool _enableHideout = false;

        [SettingPropertyBool(
            "启用藏兵洞（作弊）",
            RequireRestart = false,
            HintText = "开启后在地图上按 Alt+P 打开藏兵洞：一个不分位置、容量无限的兵员仓库，可任意存取士兵，且接入侍从士兵功勋档案。默认关闭")]
        [SettingPropertyGroup("作弊")]
        public bool EnableHideout
        {
            get => _enableHideout;
            set
            {
                if (_enableHideout == value) return;
                _enableHideout = value;
                OnPropertyChanged(nameof(EnableHideout));
            }
        }

        // ── 侍从设置 ──

        [SettingPropertyBool(
            "向侍从发放日薪",
            RequireRestart = false,
            HintText = "玩家部队中的侍从每日按等级领军饷，默认开启")]
        [SettingPropertyGroup("侍从设置")]
        public bool SquireWageEnabled { get; set; } = true;

        [SettingPropertyFloatingInteger(
            "独立行动速度倍率",
            1.0f, 3.0f, "0.00",
            RequireRestart = false,
            HintText = "侍从执行巡逻/驻守/烧村/待命等独立任务时的速度=玩家速度×此倍率，默认1.20")]
        [SettingPropertyGroup("侍从设置/部队移速")]
        public float SquireIndependentSpeedMult { get; set; } = 1.2f;

        // ───────────────── 荣军院 · 巡逻队（模块 H-3）─────────────────

        [SettingPropertyInteger(
            "巡逻队队形", 0, 1, "0",
            RequireRestart = false,
            HintText = "0 = 2×2 尾随（队长排头，4 人两排两列跟在后头）；1 = 两前两后（2 人护在队长前侧、2 人在后侧）")]
        [SettingPropertyGroup("荣军院/巡逻队")]
        public int PatrolFormation { get; set; } = 0;

        [SettingPropertyFloatingInteger(
            "巡逻队整齐度", 0f, 1f, "0.00",
            RequireRestart = false,
            HintText = "0 = 完全一致（队形严丝合缝、步调统一）；1 = 默认差距（位置随机微抖 ±0.3m、各人速度差约 5%，看起来更自然）")]
        [SettingPropertyGroup("荣军院/巡逻队")]
        public float PatrolTidiness { get; set; } = 1f;

        [SettingPropertyFloatingInteger(
            "遇敌逃离速度倍率",
            1.0f, 4.0f, "0.00",
            RequireRestart = false,
            HintText = "烧村时遭遇压倒性敌军、或独立行动中逃跑时的速度=玩家速度×此倍率，默认1.20")]
        [SettingPropertyGroup("侍从设置/部队移速")]
        public float SquireFleeSpeedMult { get; set; } = 1.2f;

        [SettingPropertyFloatingInteger(
            "劫掠回撤兵力比例",
            0.3f, 0.8f, "0.00",
            RequireRestart = false,
            HintText = "烧村中可参战兵员/总兵力低于此值时提前回撤汇报，默认0.50")]
        [SettingPropertyGroup("侍从设置/劫掠AI")]
        public float SquireRaidRetreatRatio { get; set; } = 0.5f;

        [SettingPropertyFloatingInteger(
            "自动募兵上限比例",
            0.5f, 1.0f, "0.00",
            RequireRestart = false,
            HintText = "自动募兵招到部队上限×此比例即停，默认0.80")]
        [SettingPropertyGroup("侍从设置/自动募兵")]
        public float SquireRecruitTargetRatio { get; set; } = 0.8f;

        // ── 名字库设置 ──

        [SettingPropertyButton(
            "重新导出原生名字库",
            RequireRestart = false,
            HintText = "导出各文化原生名字并合并到custom.txt，玩家自填名字保留")]
        [SettingPropertyGroup("名字库设置")]
        public Action ExportNameLibrary { get; set; }

        // ── 英灵殿（阶段 1 自检）──

        [SettingPropertyButton(
            "英灵殿自检（快照往返）",
            RequireRestart = false,
            HintText = "取一名已晋升侍从做快照捕获+JSON往返+逐字段比对，结果打在运行日志与屏幕消息上；不改动任何英雄，可反复点")]
        [SettingPropertyGroup("英灵殿")]
        public Action RunValhallaSelfTest { get; set; }

        [SettingPropertyButton(
            "从当前存档恢复英灵名录",
            RequireRestart = false,
            HintText = "英灵名录是跨存档共用的全局档案（Configs\\MeritMod\\valhalla\\英灵名录.json）；万一该文件被误删或损坏，点这里用当前存档里的内嵌备份把名录补回来")]
        [SettingPropertyGroup("英灵殿")]
        public Action RestoreValhallaFromSave { get; set; }

        [SettingPropertyButton(
            "英灵快照体检（字段覆盖审计）",
            RequireRestart = false,
            HintText = "反射枚举英雄身上所有可存档字段，报告快照覆盖了多少、还漏了哪些。原生升级新增字段后点一下即可发现缺口；结果同时打在运行日志与屏幕消息上")]
        [SettingPropertyGroup("英灵殿")]
        public Action RunValhallaCoverageAudit { get; set; }

        // ── 荣军院产出投放村庄市场 ──

        /// <summary>
        /// 每日荣军院产出**投放进村庄市场**（`Settlement.ItemRoster`）的百分比；其余进荣军院贮藏处。
        ///
        /// 【为什么"投货"就能变成收入（走原生链路，我们自己不造收入）】
        ///   村庄市场就是村民库房：原生 `VillagerCampaignBehavior` 会让村民队从里面搬走约 20% 去城里卖掉，
        ///   卖完执行 `HomeSettlement.Village.TradeTaxAccumulated += 钱`，再由 `DefaultClanFinanceModel`
        ///   结算进**村庄所有者**的家族收入；而荣军院只能建在玩家家族的村庄
        ///   （`MeritHallManager.CanConvert` 强制 `s.OwnerClan == Clan.PlayerClan`）⇒ 税进玩家口袋。
        ///
        /// ⚠️ 村民每天只搬走约两成，且村庄仓库有容量上限（堆满会让**原生村庄停止产出** ⇒ 收入不增反减）。
        /// ⚠️ 用**新键名**：MCM 的 JSON 里已有的值会覆盖新默认值，换键名才能让大家拿到 0（默认关）。
        /// </summary>
        [SettingPropertyInteger(
            "荣军院产出投放村庄市场的比例",
            0,
            100,
            RequireRestart = false,
            HintText = "每日荣军院产出按此比例投进村庄市场，由村民自行运去城里卖掉，为你的家族带来贸易税收入；其余进荣军院贮藏处。0 = 全部进贮藏处（默认）。建议不超过 30%：村民每天只搬走约两成，且村庄仓库满仓会让原生产出停摆")]
        [SettingPropertyGroup("荣军院")]
        public int MeritHallMarketSharePercent { get; set; } = 0;

        // ===== 开发者选项 =====
        // 说明：本组只控制「日志/诊断输出」，不影响任何游戏功能。
        // 错误日志（LogError）与生命周期/存读档摘要（LogInfo）**永远输出**，不受本组任何开关影响 —— 保证出问题时有据可查。

        private bool _debugLogMaster = false;

        [SettingPropertyBool(
            "调试日志总开关",
            RequireRestart = false,
            HintText = "开启后才会输出各功能模块的详细调试日志（TaleWorlds Debug.Print 运行日志）；关闭时只保留错误日志与生命周期摘要。默认关闭")]
        [SettingPropertyGroup("开发者选项")]
        public bool DebugLogMaster
        {
            get => _debugLogMaster;
            set
            {
                if (_debugLogMaster == value) return;
                _debugLogMaster = value;
                // 让日志门面下次判定重新取值，改开关即时生效
                MeritDebug.InvalidateCache();
                OnPropertyChanged(nameof(DebugLogMaster));
            }
        }
    }
}
