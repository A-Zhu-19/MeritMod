using System;
using System.Linq;

namespace MeritMod.Core
{
    /// <summary>
    /// 荣誉MOD调试日志系统
    /// 编译期开关：修改 DebugLogEnabled 后重新编译即可控制是否输出调试日志
    /// </summary>
    public static class MeritDebug
    {
        /// <summary>
        /// 调试日志总开关（编译期）
        /// true = 输出详细调试日志
        /// false = 仅输出重要信息（错误/警告/关键事件）
        /// 修改后需重新编译
        /// </summary>
        public const bool DebugLogEnabled = true;

        /// <summary>
        /// 输出调试日志（受 DebugLogEnabled 控制）
        /// </summary>
        public static void Log(string message)
        {
            if (DebugLogEnabled)
            {
                MeritModSubModule.LogInfo("[调试] " + message);
            }
        }

        /// <summary>
        /// 输出带标签的调试日志（受 DebugLogEnabled 控制）
        /// </summary>
        public static void Log(string tag, string message)
        {
            if (DebugLogEnabled)
            {
                MeritModSubModule.LogInfo("[调试][" + tag + "] " + message);
            }
        }

        /// <summary>
        /// 输出当前数据状态快照（受 DebugLogEnabled 控制）
        /// </summary>
        public static void DumpState(string context)
        {
            if (DebugLogEnabled)
            {
                try
                {
                    MeritModSubModule.LogInfo("[调试][快照] " + context);
                    MeritModSubModule.LogInfo("  批次: " + MeritDataManager.Batches.Count +
                        "  老兵: " + MeritDataManager.Veterans.Count +
                        "(存活" + MeritDataManager.Veterans.Count(v => v.IsAlive) + ")" +
                        "  上次结算: " + MeritDataManager.LastSettlementDay +
                        "  当前天: " + MeritDataManager.GetCurrentDay());

                    // 按位置统计
                    var byLoc = MeritDataManager.Batches
                        .GroupBy(b => b.LocationId)
                        .Select(g => new { Loc = g.Key, Troops = g.Sum(b => b.Count), BatchCount = g.Count() });
                    foreach (var loc in byLoc)
                    {
                        MeritModSubModule.LogInfo("    [" + loc.Loc + "] " + loc.BatchCount + "批次, " + loc.Troops + "人");
                    }
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("DumpState异常", ex);
                }
            }
        }
    }
}
