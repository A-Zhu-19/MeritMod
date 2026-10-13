// =====================================================================================
//  崩溃诊断（CrashDiag）—— 全项目统一模板
//  ---------------------------------------------------------------------------------
//  ⚠️ 这是**模板**，不是可直接编译的源文件。复制到某个 mod 时：
//      1) 类名        MeritModCrashDiag        -> <Mod>CrashDiag      （例如 MountModCrashDiag）
//      2) const string ModName            -> 该 mod 的显示名
//      3) const string ModVersion         -> 与该项目 `ModVersion` **保持一致**
//      4) const string ModNamespacePrefix -> 该 mod 的**全部**命名空间前缀（判定"是不是我们的锅"靠它）
//      5) using 里的 TaleWorlds.* 引用按该项目实际有的程序集调整（多数项目已引用 Core / Library）
//      6) 在同项目 `OnSubModuleLoad`（**幂等守卫之后**）加一行：
//             MeritModCrashDiag.Install(<该 mod 的日志根目录>);
//
//  设计要点（为什么这么写）
//  ---------------------------------------------------------------------------------
//  · **纯 C# 层**：只挂 AppDomain.UnhandledException / TaskScheduler.UnobservedTaskException。
//    ☠️ 抓不到原生（C++）崩溃 —— 那种只有 dump，没有托管栈（本项目 2026-10-13 实测确认）。
//  · **归属判定** = 遍历堆栈帧取类型全名 → 按命名空间前缀匹配 → 输出「本 mod / 其它 mod / 游戏本体」。
//    这是 CrashDoctor 的同一套思路（它拿报告里那句 `(basegame) — inside GAME code, not a mod`），
//    但**我们不依赖它**：玩家可能没装，而且我们要的是"写进我们自己的日志"。
//  · **永远输出、不受任何 MCM 开关控制**：崩溃留痕是底线，不能因为"没开调试日志"就消失。
//  · **自己直接写文件**（不走项目日志门面）：门面每次写都开关一次文件，崩溃路径上要
//    尽可能少依赖 —— 而且门面可能已被异常牵连。
//  · **日志一次读出、追加写回**：保证"最新一次崩溃在最前面"。
// =====================================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

// 按各项目实际情况保留/删除（绝大多数项目已引用 TaleWorlds.Library 与 TaleWorlds.Core）
using TaleWorlds.Library;
using TaleWorlds.Core;

namespace MeritMod
{
    /// <summary>
    /// 崩溃诊断：捕获托管未处理异常 → 写进本 mod 自己的日志 → **判定归属**（是不是我们的锅）。
    /// 由 <c>OnSubModuleLoad</c>（幂等守卫之后）调用 <see cref="Install"/> 注册，进程内只装一次。
    /// </summary>
    internal static class MeritModCrashDiag
    {
        // ── 由复制者改写的四项 ─────────────────────────────────────────────
        private const string ModName = "MeritMod 士兵功勋";                 // 例如 "MountMod 骑兵增强"
        private const string ModVersion = "0.5.2";           // 必须与该项目 ModVersion 一致
        /// <summary>本 mod 的全部命名空间前缀 —— 判定"是不是我们的锅"的唯一依据。</summary>
        private static readonly string[] ModNamespacePrefix = new[] { "MeritMod" };
        /// <summary>崩溃日志文件名（落在该 mod 的日志目录里）。</summary>
        private const string CrashLogName = "MeritMod_crash.log";

        private const string Tag = "崩溃诊断";

        private static readonly object _lock = new object();
        private static bool _installed;
        private static string _logPath;
        private static string _logDir;
        private static List<string> _installedMods = new List<string>();

        // ── 安装 ───────────────────────────────────────────────────────────

        /// <summary>
        /// 注册全局异常钩子。⚠️ 必须放在 <c>OnSubModuleLoad</c> 的**幂等守卫之后**。
        /// 本方法**永远不抛异常**（自身失败只吞掉 —— 崩溃诊断不能反过来搞崩启动）。
        /// </summary>
        /// <param name="logDir">
        /// 该 mod 的日志目录。⚠️ **传 null / 空串即可** —— 会自动定位到
        /// 「本 dll 所在目录上溯两级 = Modules\&lt;Mod&gt;\」下的 logs\（与本项目日志规范一致），
        /// 避免"传错目录"这种静默错误。
        /// </param>
        internal static void Install(string logDir)
        {
            try
            {
                if (_installed)
                    return;
                _installed = true;

                if (string.IsNullOrEmpty(logDir))
                    logDir = ResolveOwnLogDir();
                _logDir = logDir;
                _logPath = Path.Combine(logDir ?? ".", CrashLogName);

                EnsureLogFile();

                AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
                System.Threading.Tasks.TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

                CollectInstalledMods();
                WriteHeader();
            }
            catch
            {
                // 诊断自身失败绝不外抛（连日志都不强求）
            }
        }

        /// <summary>
        /// 自动定位日志目录：取本程序集所在路径 → 找 <c>\Modules\</c> → 取模块目录名 →
        /// 拼 <c>&lt;模块目录&gt;\logs\</c>。定位失败则退到「本 dll 同级的 logs\」。
        /// ⚠️ 不用 <c>BasePath.Name</c>（它是 cwd 相对路径）—— 与项目日志规范同一条纪律。
        /// </summary>
        private static string ResolveOwnLogDir()
        {
            try
            {
                System.Reflection.Assembly self = System.Reflection.Assembly.GetExecutingAssembly();
                string loc = null;
                try { loc = self.Location; } catch { }
                if (!string.IsNullOrEmpty(loc))
                {
                    int idx = loc.IndexOf("\\Modules\\", StringComparison.OrdinalIgnoreCase);
                    if (idx >= 0)
                    {
                        string rest = loc.Substring(idx + 9);
                        int slash = rest.IndexOf('\\');
                        string modDirName = slash > 0 ? rest.Substring(0, slash) : rest;
                        string modRoot = Path.Combine(loc.Substring(0, idx + 9), modDirName);
                        return Path.Combine(modRoot, "logs");
                    }
                    string dir = Path.GetDirectoryName(loc);
                    if (!string.IsNullOrEmpty(dir))
                        return Path.Combine(dir, "logs");
                }
            }
            catch { }
            return "logs";
        }

        private static void EnsureLogFile()
        {
            try
            {
                if (!string.IsNullOrEmpty(_logDir) && !Directory.Exists(_logDir))
                    Directory.CreateDirectory(_logDir);
                if (!File.Exists(_logPath))
                    File.WriteAllText(_logPath, "=== " + ModName + " 崩溃诊断日志 ===\r\n"
                        + "（本文件**跨进程保留**，只记录托管未处理异常；每次崩溃追加在最前面）\r\n\r\n",
                        new UTF8Encoding(false));
            }
            catch { }
        }

        private static void WriteHeader()
        {
            try
            {
                string head = string.Format(
                    "===== {0} v{1} | pid={2} | 启动 {3} =====\r\n已加载 mod（{4} 个）：{5}\r\n\r\n",
                    ModName, ModVersion, System.Diagnostics.Process.GetCurrentProcess().Id,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    _installedMods.Count,
                    _installedMods.Count > 0 ? string.Join("、", _installedMods.ToArray()) : "（读取失败）");
                WriteAtTop(head);
            }
            catch { }
        }

        // ── 已加载 mod 清单（反射读 ModuleHelper，避免强类型依赖各版本游戏程序集）────

        private static void CollectInstalledMods()
        {
            try
            {
                var asms = AppDomain.CurrentDomain.GetAssemblies();
                System.Reflection.Assembly core = null;
                for (int i = 0; i < asms.Length; i++)
                {
                    if (asms[i] != null && asms[i].GetName().Name == "TaleWorlds.ModuleManager")
                    {
                        core = asms[i];
                        break;
                    }
                }
                if (core == null)
                    return;

                Type helper = core.GetType("TaleWorlds.ModuleManager.ModuleHelper");
                if (helper == null)
                    return;

                // ModuleHelper.GetModuleInfo(string) / GetModuleInfos() 都试（不同版本可能只有一个）
                System.Reflection.MethodInfo getAll = helper.GetMethod("GetModuleInfos",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                if (getAll != null && getAll.GetParameters().Length == 0)
                {
                    var list = getAll.Invoke(null, null) as System.Collections.IEnumerable;
                    if (list != null)
                    {
                        foreach (object mi in list)
                            AppendModuleInfo(mi);
                        return;
                    }
                }

                // 回退：按固定 id 逐个问
                string[] ids = new string[]
                {
                    "Native","SandBoxCore","CustomBattle","Sandbox","StoryMode",
                    "Bannerlord.Harmony","Bannerlord.ButterLib","Bannerlord.UIExtenderEx",
                    "Bannerlord.MBOptionScreen",
                    "MeritMod","MountMod","ProwessMod","SmithMod","SmithModAffix",
                    "WorkshopMod","ForgeLibraryMod","HybridForgeMod","BannerForgeMod","ChampionToolbox"
                };
                System.Reflection.MethodInfo get = helper.GetMethod("GetModuleInfo",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static,
                    null, new Type[] { typeof(string) }, null);
                if (get == null)
                    return;
                foreach (string id in ids)
                {
                    try { AppendModuleInfo(get.Invoke(null, new object[] { id })); }
                    catch { }
                }
            }
            catch { }
        }

        private static void AppendModuleInfo(object mi)
        {
            if (mi == null)
                return;
            try
            {
                Type t = mi.GetType();
                var pId = t.GetProperty("Id");
                var pVer = t.GetProperty("Version");
                string id = pId != null ? (pId.GetValue(mi, null) as string ?? "") : "";
                string ver = pVer != null ? (pVer.GetValue(mi, null) as object ?? "").ToString() : "";
                if (string.IsNullOrEmpty(id))
                    return;
                _installedMods.Add(id + " " + ver);
            }
            catch { }
        }

        // ── 钩子 ───────────────────────────────────────────────────────────

        private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            try
            {
                Exception ex = e.ExceptionObject as Exception;
                Dump("未处理异常（进程即将终止）", ex, e.ExceptionObject);
            }
            catch { }
        }

        private static void OnUnobservedTaskException(object sender,
            System.Threading.Tasks.UnobservedTaskExceptionEventArgs e)
        {
            try
            {
                Exception ex = e.Exception;
                Dump("后台任务未观察异常（进程继续，但可能是隐患）", ex, ex);
            }
            catch { }
        }

        // ── 记录 + 判定 ────────────────────────────────────────────────────

        private static void Dump(string kind, Exception ex, object raw)
        {
            StackTraceInfo info = Analyze(ex);

            StringBuilder sb = new StringBuilder(4096);
            sb.AppendLine("======================================================================");
            sb.Append("[").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append("] ")
              .Append(Tag).Append(" —— ").AppendLine(kind);
            sb.AppendLine("----------------------------------------------------------------------");

            // ⭐ 归属判定（本文件的存在意义）
            sb.Append("  归属判定 : ").AppendLine(info.OwnerText);
            sb.Append("  判定依据 : ").AppendLine(info.ReasonText);
            if (!string.IsNullOrEmpty(info.FirstRealFrame))
                sb.Append("  首个非框架帧 : ").AppendLine(info.FirstRealFrame);
            if (!string.IsNullOrEmpty(info.ModsInStack))
                sb.Append("  栈里出现的 mod : ").AppendLine(info.ModsInStack);
            sb.AppendLine();

            sb.Append("  异常类型 : ").AppendLine(ex != null ? ex.GetType().FullName : (raw != null ? raw.GetType().FullName : "null"));
            sb.Append("  异常消息 : ").AppendLine(ex != null ? ex.Message : "-");
            sb.AppendLine();

            // 环境
            try
            {
                sb.AppendLine("  --- 环境 ---");
                sb.Append("  进程 pid : ").AppendLine(System.Diagnostics.Process.GetCurrentProcess().Id.ToString());
                sb.Append("  本 mod   : ").Append(ModName).Append(" v").AppendLine(ModVersion);
                sb.Append("  已加载 mod : ").AppendLine(string.Join("、", _installedMods.ToArray()));
                sb.Append("  OS       : ").AppendLine(Environment.OSVersion.ToString());
                sb.Append("  CLR      : ").AppendLine(Environment.Version.ToString());
            }
            catch { }
            sb.AppendLine();

            // 完整堆栈（含 inner）
            sb.AppendLine("  --- 完整堆栈 ---");
            sb.AppendLine(info.FullStack ?? "(取不到堆栈)");
            sb.AppendLine();

            // 给维护者的一句话
            sb.AppendLine("  --- 怎么办 ---");
            sb.AppendLine("  · 本例归属：" + info.OwnerText);
            sb.AppendLine("  · 请把上面这一段（到本行为止）连同 " + ModName + " 的普通日志一起发给开发者。");
            sb.AppendLine("  · ⚠️ 本文件只覆盖**托管（C#）异常**；若游戏是「直接闪退 / 无任何托管异常」，");
            sb.AppendLine("    那属于**原生崩溃**，需要 dump + 反汇编才能定位（本诊断不覆盖）。");
            sb.AppendLine("======================================================================");
            sb.AppendLine();

            WriteAtTop(sb.ToString());
        }

        private class StackTraceInfo
        {
            internal string FullStack;
            internal string OwnerText;      // 本 mod / 其它 mod / 游戏本体 / 判定不了
            internal string ReasonText;
            internal string FirstRealFrame;
            internal string ModsInStack;
        }

        /// <summary>
        /// 归属判定：逐帧取类型全名，按命名空间前缀匹配。
        /// 规则（与 CrashDoctor 同思路）：**第一个"非框架"的帧说了算** ——
        /// 那才是真正抛异常的地方；上面的 System/Reflection 帧只是调用包装。
        /// </summary>
        private static StackTraceInfo Analyze(Exception ex)
        {
            var res = new StackTraceInfo();
            if (ex == null)
            {
                res.OwnerText = "判定不了（没有异常对象）";
                res.ReasonText = "-";
                return res;
            }

            try { res.FullStack = ex.ToString(); }
            catch { res.FullStack = "(ToString 失败)"; }

            try
            {
                var sb = new StringBuilder();
                Exception cur = ex;
                while (cur != null)
                {
                    sb.AppendLine("[" + cur.GetType().FullName + "] " + cur.Message);
                    if (cur.StackTrace != null)
                        sb.AppendLine(cur.StackTrace);
                    cur = cur.InnerException;
                    if (cur != null)
                        sb.AppendLine("--- inner ---");
                }
                res.FullStack = sb.ToString();
            }
            catch { }

            try
            {
                string[] lines = (res.FullStack ?? "").Split('\n');
                var owners = new List<string>();
                foreach (string raw in lines)
                {
                    string line = raw.Trim();
                    if (!line.StartsWith("at ")) continue;

                    string frameText = line.Substring(3).Trim();
                    string typeName = ExtractTypeName(frameText);
                    if (string.IsNullOrEmpty(typeName))
                        continue;

                    // 记录第一个"非框架"帧
                    if (res.FirstRealFrame == null && !IsFrameworkType(typeName))
                        res.FirstRealFrame = frameText;

                    string owner = Classify(typeName);
                    if (owner != null && !owners.Contains(owner))
                        owners.Add(owner);
                }

                // 归属 = 第一个非框架帧的归属
                string main = null;
                if (!string.IsNullOrEmpty(res.FirstRealFrame))
                {
                    string t = ExtractTypeName(res.FirstRealFrame);
                    if (!string.IsNullOrEmpty(t))
                        main = Classify(t);
                }
                if (string.IsNullOrEmpty(main) && owners.Count > 0)
                    main = owners[0];

                if (string.IsNullOrEmpty(main))
                {
                    res.OwnerText = "判定不了（栈里没有可识别的模块）";
                    res.ReasonText = "栈帧为空或全为系统框架";
                }
                else if (main == "__OURS__")
                {
                    res.OwnerText = "★★★【本 mod】—— 是 " + ModName + " 的问题";
                    res.ReasonText = "首个非框架帧的命名空间匹配本 mod 的 " + string.Join(" / ", ModNamespacePrefix);
                }
                else if (main == "__GAME__")
                {
                    res.OwnerText = "【游戏本体】—— 不是本 mod 的问题";
                    res.ReasonText = "首个非框架帧属于 TaleWorlds.* / 游戏程序集";
                }
                else
                {
                    res.OwnerText = "【其它 mod：" + main + "】—— 不是本 mod 的问题";
                    res.ReasonText = "首个非框架帧落在其它 mod 的程序集里";
                }

                var others = new List<string>();
                foreach (string o in owners)
                {
                    if (o == "__OURS__") others.Add(ModName);
                    else if (o == "__GAME__") others.Add("游戏本体");
                    else others.Add(o);
                }
                res.ModsInStack = string.Join(" / ", others.ToArray());
            }
            catch
            {
                res.OwnerText = "判定不了（分析过程出错）";
                res.ReasonText = "Analyze 内部异常";
            }

            return res;
        }

        /// <summary>从 "Namespace.Type.Method(...)" 里取 "Namespace.Type"。</summary>
        private static string ExtractTypeName(string frame)
        {
            try
            {
                int p = frame.IndexOf('(');
                if (p < 0) p = frame.Length;
                string sig = frame.Substring(0, p).Trim();
                int lastDot = sig.LastIndexOf('.');
                if (lastDot <= 0) return sig;
                return sig.Substring(0, lastDot);
            }
            catch { return null; }
        }

        /// <summary>系统框架帧 —— 它们不代表"谁写的代码"。</summary>
        private static bool IsFrameworkType(string typeName)
        {
            if (string.IsNullOrEmpty(typeName)) return true;
            return typeName.StartsWith("System.", StringComparison.Ordinal)
                || typeName.StartsWith("Microsoft.", StringComparison.Ordinal)
                || typeName.StartsWith("Mono.", StringComparison.Ordinal)
                || typeName.StartsWith("HarmonyLib", StringComparison.Ordinal)
                || typeName.StartsWith("MonoMod", StringComparison.Ordinal)
                || typeName.StartsWith("Bannerlord.ModuleLoader", StringComparison.Ordinal)
                || typeName.StartsWith("Bannerlord.BUTR", StringComparison.Ordinal)
                || typeName.StartsWith("BUTR.", StringComparison.Ordinal);
        }

        /// <summary>分类：返回 "__OURS__" / "__GAME__" / 其它 mod 名 / null（不认识）。</summary>
        private static string Classify(string typeName)
        {
            if (string.IsNullOrEmpty(typeName))
                return null;

            // 1) 我们自己的命名空间
            //    ⚠️ **必须要求"前缀后面紧跟 `.` 或就到头"** —— 否则前缀重叠会误判：
            //    本项目真实例子：SmithMod 与 SmithModAffix 同处一个工作区，
            //    只判 StartsWith("SmithMod") 会把 `SmithModAffix.Api.X` 判成 SmithMod 的问题。
            for (int i = 0; i < ModNamespacePrefix.Length; i++)
            {
                string p = ModNamespacePrefix[i];
                if (string.IsNullOrEmpty(p))
                    continue;
                if (typeName.Length == p.Length)
                {
                    if (string.Equals(typeName, p, StringComparison.Ordinal))
                        return "__OURS__";
                    continue;
                }
                if (typeName.Length > p.Length
                    && typeName[p.Length] == '.'
                    && string.CompareOrdinal(typeName, 0, p, 0, p.Length) == 0)
                    return "__OURS__";
            }

            // 2) 原版游戏程序集（命名空间几乎都是 TaleWorlds.*）
            if (typeName.StartsWith("TaleWorlds.", StringComparison.Ordinal)
                || typeName.StartsWith("SandBox.", StringComparison.Ordinal)
                || typeName.StartsWith("SandBox", StringComparison.Ordinal)
                || typeName.StartsWith("NavalDLC", StringComparison.Ordinal)
                || typeName.StartsWith("StoryMode", StringComparison.Ordinal)
                || typeName.StartsWith("Helpers.", StringComparison.Ordinal))
                return "__GAME__";

            // 3) 其它 mod：拿类型名去已加载程序集里找，取其 Location 里的 Modules\<目录名>
            try
            {
                string asmName = null;
                int dot = typeName.IndexOf('.');
                if (dot > 0)
                    asmName = typeName.Substring(0, dot);

                if (!string.IsNullOrEmpty(asmName))
                {
                    var asms = AppDomain.CurrentDomain.GetAssemblies();
                    for (int i = 0; i < asms.Length; i++)
                    {
                        var a = asms[i];
                        if (a == null) continue;
                        string an = a.GetName().Name;
                        if (an == asmName || an == typeName)
                        {
                            string loc = null;
                            try { loc = a.Location; } catch { }
                            if (!string.IsNullOrEmpty(loc))
                            {
                                int idx = loc.IndexOf("\\Modules\\", StringComparison.OrdinalIgnoreCase);
                                if (idx >= 0)
                                {
                                    string rest = loc.Substring(idx + 9);
                                    int slash = rest.IndexOf('\\');
                                    return slash > 0 ? rest.Substring(0, slash) : rest;
                                }
                            }
                            return an;
                        }
                    }
                }
            }
            catch { }

            return null;
        }

        // ── 写盘（一次读、追加回，保证最新在最前）────────────────────────────

        private static void WriteAtTop(string text)
        {
            lock (_lock)
            {
                try
                {
                    string old = "";
                    try { if (File.Exists(_logPath)) old = File.ReadAllText(_logPath, Encoding.UTF8); } catch { }
                    File.WriteAllText(_logPath, text + old, new UTF8Encoding(false));
                }
                catch { }
            }
        }
    }
}
