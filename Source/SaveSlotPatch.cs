using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace MeritMod.Core
{
    /// <summary>
    /// 捕获"本次保存/读取的真实存档槽名"。
    /// 最终汇聚点是 TaleWorlds.SaveSystem.SaveManager（所有存读盘必经）：
    ///   Save(object, MetaData, string saveName, ISaveDriver)
    ///   Load(string saveName, ISaveDriver [, bool loadAsLateInitialize])
    /// SyncData(IsSaving/IsLoading) 在其内部执行，Prefix 一定早于 SyncData，
    /// 因此这里捕获的 saveName 正是后台序列化那一刻的目标槽，不受"UI先采集后落盘"
    /// 两段式时序、异步保存、另存为绕过 MBSaveLoad 公开方法等情况影响。
    /// 用反射按类型名获取（SaveManager 在独立的 TaleWorlds.SaveSystem 程序集），
    /// 用 object[]__args 取第一个 string 参数，跨 1.2-1.5 签名/重载差异都不致命；
    /// 找不到类型/方法时安全回退 ActiveSaveSlotName，绝不影响游戏存读档。
    /// </summary>
    internal static class SaveSlotPatch
    {
        private const string SaveManagerTypeName = "TaleWorlds.SaveSystem.SaveManager";

        public static void Apply(Harmony harmony)
        {
            try
            {
                Type smType = AccessTools.TypeByName(SaveManagerTypeName);
                if (smType == null)
                {
                    MeritDebug.Log("存档槽", "未找到 SaveManager 类型，槽名回退 ActiveSaveSlotName");
                    return;
                }

                int saveN = 0, loadN = 0;
                foreach (MethodInfo m in smType.GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    if (m == null) continue;
                    // 必须含 string 形参（槽名），避免误挂无关重载
                    bool hasString = m.GetParameters().Any(p => p.ParameterType == typeof(string));
                    if (!hasString) continue;

                    if (m.Name == "Save")
                    {
                        harmony.Patch(m, prefix: new HarmonyMethod(typeof(SaveSlotPatch), nameof(SavePrefix)));
                        saveN++;
                    }
                    else if (m.Name == "Load")
                    {
                        harmony.Patch(m, prefix: new HarmonyMethod(typeof(SaveSlotPatch), nameof(LoadPrefix)));
                        loadN++;
                    }
                }
                MeritDebug.Log("存档槽", string.Format("已挂载 SaveManager：Save {0}个 / Load {1}个 槽名捕获", saveN, loadN));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SaveSlotPatch.Apply异常", ex);
            }
        }

        private static string FirstStringArg(object[] args)
        {
            if (args == null) return null;
            foreach (object a in args)
            {
                if (a is string s && !string.IsNullOrEmpty(s)) return s;
            }
            return null;
        }

        // 不做 Postfix 清空：保存是异步的，SyncData 在后台线程稍后才执行，
        // 槽名需保留到那时；下次保存 Prefix 会覆盖。
        private static void SavePrefix(object[] __args)
        {
            try { MeritPaths.CurrentSavingSlotName = FirstStringArg(__args); } catch { }
        }

        private static void LoadPrefix(object[] __args)
        {
            try { MeritPaths.CurrentLoadingSlotName = FirstStringArg(__args); } catch { }
        }
    }
}
