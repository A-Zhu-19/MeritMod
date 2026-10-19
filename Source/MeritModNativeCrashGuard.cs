using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace MeritMod
{
    /// <summary>
    /// 【原生崩溃取证】（⭐ 2026-10-19 新建，维护者要求「不靠游戏自己的报错」）
    ///
    /// 【要解决什么】
    ///   `AppDomain.UnhandledException` **只能收到托管异常**；原生（C++/引擎）崩溃它一律收不到。
    ///   而游戏自己生成的 dump（CrashDumper）有两个硬伤：
    ///     · 它写的是 **691 MB 全量包**并直接上传 TaleWorlds 服务器 ⇒ 玩家拿不到、我们也拿不到；
    ///     · 玩家那份 `watchdog_log` 里明写 `Thread ID writing is skipped` ⇒ **连线程栈都没有** ⇒ 定位不了。
    ///
    /// 【本类做什么】
    ///   在进程级挂一个 **顶层异常过滤器**，崩溃瞬间抢在我们之前做三件事：
    ///     ① 写一行**文本**（异常码 / 访问地址 / 模块+偏移 / 最近一次埋点）；
    ///     ② 写一份**小 dump**（`MiniDumpNormal`：只含线程栈+句柄，通常几百 KB~数 MB）；
    ///     ③ **转发给引擎原来的过滤器**（CrashDumper）—— ⚠️ 绝不能独占，否则官方 dump 就没了。
    ///
    /// 【小 dump 能定位到什么（诚实交底）】
    ///   · ❌ **原生 C++ 帧**只有地址 —— TaleWorlds 不公开 PDB，地址变不成函数名；
    ///   · ✅ **托管 JIT 帧带完整函数名** —— 用 Visual Studio / WinDbg + SOS 打开，能看到
    ///        `MeritMod.SomeService.InvalidateSizeLimitCacheNative` 这种名字。
    ///   ⇒ 也就是说：**它能回答"崩的那一瞬间，我们的哪一行正在调原生"，这正是我们要的。**
    ///
    /// 【⚠️ 四条铁律】
    ///   1. **转发不独占**：一定调用引擎原来的 filter（保存下来的 `_previousFilter`）；
    ///   2. **本类任何代码都不许抛**：崩溃现场再抛就是二次崩溃（所有路径 try/catch + 最后 return 0）；
    ///   3. **不写超大文件**：`MiniDumpNormal`（不是 `WithFullMemory`）；写失败只留文本；
    ///   4. **只装一次**：模块级幂等（`_installed`），并且只在 `OnSubModuleLoad` 里装。
    ///
    /// 【与反作弊】用的是 **Win32 常规 API**（`SetUnhandledExceptionFilter`），不是注入、不是 VEH 钩子链。
    ///   ⚠️ 但仍属"未验证"：如果玩家环境开了未知的防篡改，本类可被常量 `Enabled = false` 一键关掉。
    ///
    /// 【⭐⭐ 全工作区统一口径（2026-10-19 维护者定案）：**每个 mod 都装、各写自己的一份**】
    ///   · `SetUnhandledExceptionFilter` 是**全局单槽位** ⇒ 各 mod 依次安装后自动形成**转发链**：
    ///     引擎 CrashDumper → 最后装的 mod → … → 第一个装的 mod → 引擎原 filter。
    ///     ⚠️ 所以**任何一环都不许独占**（绝不 return 1），否则后面的（含引擎）都收不到。
    ///   · 代价（维护者已知并接受）：同一次原生崩溃会留下 **N 份文本 + N 份小 dump**（N = 装了几个 mod）。
    ///     好处：**任意一个 mod 的 logs 目录都自足**，玩家不用猜该找谁要。
    ///   · 文本内容除 `写这份日志的 mod` / `最近一次原生埋点` / `小 dump` 路径三行外**逐字一致**。
    /// </summary>
    internal static class MeritModNativeCrashGuard
    {
        /// <summary>
        /// 总开关（排查时可置 false；不改配置、不改键名）。
        /// ⚠️ 用 <c>static readonly</c> 而非 <c>const</c>：const 会让编译器把 <c>if (!Enabled) return;</c> 判为
        /// 「不可达代码」并报 CS0162 —— 而这个开关**必须**保留成真实分支，主机要能一键关掉。
        /// </summary>
        public static readonly bool Enabled = true;

        /// <summary>日志前缀（搜 `[原生崩溃]`）</summary>
        public const string LogTag = "原生崩溃";

        /// <summary>`native_crash.log` 保留几次运行（含当前。⭐ 2026-10-19：原来无限累积）</summary>
        public const int NativeLogKeepSessions = 3;

        /// <summary>
        /// 是否写小 dump（默认 true）。⚠️ 全工作区都装时，一次崩溃会写 N 份 ⇒ 若发现崩溃现场被拖慢，
        /// 可把**部分 mod** 的这里改 false（文本仍照写，定位信息不丢）。
        /// </summary>
        public static readonly bool DumpEnabled = true;

        private static bool _installed;
        private static IntPtr _previousFilter = IntPtr.Zero;
        private static string _dumpDir;
        private static string _textLogPath;

        // ── Win32 ────────────────────────────────────────────────────────
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int TopLevelExceptionFilter(IntPtr exceptionPointers);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr SetUnhandledExceptionFilter(IntPtr lpTopLevelExceptionFilter);

        [DllImport("dbghelp.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MiniDumpWriteDump(
            IntPtr hProcess, uint processId, IntPtr hFile, uint dumpType,
            IntPtr exceptionParam, IntPtr userStreamParam, IntPtr callbackParam);

        private const uint MiniDumpNormal = 0x00000000;

        /// <summary>
        /// 安装。⚠️ 必须在 `OnSubModuleLoad` 的**幂等守卫之后**调用，且**只调一次**。
        /// </summary>
        /// <param name="logDir">本 mod 日志目录（与本项目日志规范一致）；空则退到模块 logs\</param>
        public static void Install(string logDir)
        {
            if (!Enabled) return;
            if (_installed) return;
            _installed = true;
            try
            {
                // ⚠️ 落点必须与项目日志规范一致：`<游戏目录>\Modules\MeritMod\logs\`。
                //   绝不能默认 "." —— 那是**游戏根目录**，我们不许往那儿丢文件。
                _dumpDir = string.IsNullOrEmpty(logDir) ? ResolveOwnLogDir() : logDir;
                try { if (!Directory.Exists(_dumpDir)) Directory.CreateDirectory(_dumpDir); } catch { }
                _textLogPath = Path.Combine(_dumpDir, "native_crash.log");

                // ⭐ 2026-10-19：**轮转**（原来每次启动追加一行安装横幅 ⇒ 跨运行无上限累积）。
                //   保留最近 3 次运行，与 `MeritModCrashDiag` 同一套实现（复用它的 RotateLogFile，避免两套分叉）。
                try { MeritModCrashDiag.RotateLogFile(_textLogPath, NativeLogKeepSessions); } catch { }

                // ⚠️ 必须保存"装之前"的那个 filter（= 引擎的 CrashDumper），崩溃时要转发给它
                TopLevelExceptionFilter f = OnTopLevelException;
                _previousFilter = SetUnhandledExceptionFilter(Marshal.GetFunctionPointerForDelegate(f));
                // ⚠️ 委托必须保活，否则被 GC 回收后崩溃时回调到野地址
                _keepAlive = f;

                WriteTextLine(string.Format(
                    "=== 原生崩溃取证已安装 {0} {1} === 原 filter={2}（0 表示原来没有），dump 目录={3}",
                    MeritModCrashDiag.ModuleIdText, MeritModCrashDiag.VersionText,
                    _previousFilter.ToInt64(), _dumpDir));
            }
            catch (Exception ex)
            {
                try { WriteTextLine("安装失败（本次不取证）: " + ex.Message); } catch { }
            }
        }

        private static TopLevelExceptionFilter _keepAlive;

        /// <summary>
        /// 自动定位日志目录：本程序集路径 → 找 <c>\Modules\</c> → 取模块名 → 拼 <c>&lt;模块&gt;\logs\</c>；
        /// 失败退到 dll 同级 <c>logs\</c>。与 `MeritModCrashDiag.ResolveOwnLogDir()` 同一套口径
        /// （⚠️ 不用 <c>BasePath.Name</c>，它是 cwd 相对路径）。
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

        /// <summary>最近一次"原生操作埋点"（供崩溃时一并写出，定位"最后一步"）</summary>
        private static string _lastNativeStep = "(无)";

        /// <summary>
        /// 记录"即将调用原生"的埋点（`SquireRecruitPartyService.InvalidateSizeLimitCacheNative` 等热路径会调）。
        /// ⚠️ 只写静态字段（零分配），**不写文件** —— 崩溃时才把它一起落盘。
        /// </summary>
        public static void MarkNativeStep(string step)
        {
            try { _lastNativeStep = step ?? "(null)"; } catch { }
        }

        public static string LastNativeStepText
        {
            get { try { return _lastNativeStep; } catch { return "(取不到)"; } }
        }

        /// <summary>
        /// 顶层异常过滤器。⚠️ **任何分支都不许抛**；最后必须 return 原 filter 的结果（或 0）。
        /// </summary>
        private static int OnTopLevelException(IntPtr exceptionPointers)
        {
            try
            {
                int code = -1;
                long addr = 0;
                try
                {
                    if (exceptionPointers != IntPtr.Zero)
                    {
                        // EXCEPTION_POINTERS { PEXCEPTION_RECORD; PCONTEXT; }
                        IntPtr recPtr = Marshal.ReadIntPtr(exceptionPointers, 0);
                        if (recPtr != IntPtr.Zero)
                        {
                            code = Marshal.ReadInt32(recPtr, 0);                 // ExceptionCode
                            IntPtr addrPtr = Marshal.ReadIntPtr(recPtr, IntPtr.Size * 3); // ExceptionAddress
                            addr = addrPtr.ToInt64();
                        }
                    }
                }
                catch { }

                uint pid = 0;
                try { pid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id; } catch { }

                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                string dumpPath = Path.Combine(_dumpDir ?? ".",
                    string.Format("native_crash_{0}_pid{1}.dmp", stamp, pid));

                bool dumpOk = false;
                string dumpErr = "";
                if (!DumpEnabled)
                {
                    dumpErr = "已按 DumpEnabled=false 关闭（文本仍照写）";
                }
                else
                try
                {
                    using (FileStream fs = new FileStream(dumpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        IntPtr hProc = IntPtr.Zero;
                        try { hProc = System.Diagnostics.Process.GetCurrentProcess().Handle; } catch { }
                        if (hProc != IntPtr.Zero)
                        {
                            dumpOk = MiniDumpWriteDump(hProc, pid, fs.SafeFileHandle.DangerousGetHandle(),
                                MiniDumpNormal, exceptionPointers, IntPtr.Zero, IntPtr.Zero);
                            if (!dumpOk) dumpErr = "MiniDumpWriteDump 返回 false, GetLastError=" + Marshal.GetLastWin32Error();
                        }
                        else dumpErr = "取不到进程句柄";
                    }
                }
                catch (Exception ex) { dumpErr = ex.Message; }

                var sb = new StringBuilder(1200);
                sb.AppendLine("======================================================================");
                sb.Append("[").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"))
                  .Append("] [").Append(LogTag).AppendLine("] 原生（非托管）崩溃");
                sb.AppendLine("----------------------------------------------------------------------");
                sb.Append("  写这份日志的 mod : ").Append(MeritModCrashDiag.ModuleIdText).Append(" v").AppendLine(MeritModCrashDiag.VersionText);
                sb.Append("  异常码 : 0x").AppendLine(code.ToString("X8"));
                sb.Append("  访问地址 : 0x").AppendLine(addr.ToString("X"));
                sb.Append("  模块+偏移 : ").AppendLine(DescribeModuleOffset(addr));
                sb.Append("  进程 pid : ").AppendLine(pid.ToString());
                sb.Append("  最近一次原生埋点 : ").AppendLine(_lastNativeStep);
                sb.Append("  小 dump : ").AppendLine(dumpOk ? dumpPath : ("(未生成) " + dumpErr));
                sb.AppendLine("  ── 怎么用这份东西 ──");
                sb.AppendLine("  · 小 dump 用 Visual Studio / WinDbg 打开（需要 SOS），能看到**托管帧的函数名**");
                sb.AppendLine("    ⇒ 能定位“崩的那一瞬间我们的哪一行在调原生”；原生帧只有地址（无 PDB）。");
                sb.AppendLine("  · 引擎自己的全量 dump 仍照常生成（本类只转发、不独占）。");
                sb.AppendLine("======================================================================");

                WriteTextLine(sb.ToString());
            }
            catch
            {
                // ⚠️ 崩溃现场绝不再抛
            }

            // ⭐ 转发给引擎原来的过滤器（CrashDumper 照常工作）
            try
            {
                if (_previousFilter != IntPtr.Zero)
                {
                    TopLevelExceptionFilter prev =
                        (TopLevelExceptionFilter)Marshal.GetDelegateForFunctionPointer(_previousFilter, typeof(TopLevelExceptionFilter));
                    return prev(exceptionPointers);
                }
            }
            catch { }
            return 0;   // EXCEPTION_CONTINUE_SEARCH
        }

        /// <summary>把地址换算成"模块+偏移"（拿不到就返回十六进制地址）</summary>
        private static string DescribeModuleOffset(long addr)
        {
            try
            {
                if (addr == 0) return "(无)";
                IntPtr a = new IntPtr(addr);
                foreach (System.Diagnostics.ProcessModule m in System.Diagnostics.Process.GetCurrentProcess().Modules)
                {
                    try
                    {
                        long baseAddr = m.BaseAddress.ToInt64();
                        long end = baseAddr + m.ModuleMemorySize;
                        if (addr >= baseAddr && addr < end)
                            return string.Format("{0}+0x{1:X}", m.ModuleName, addr - baseAddr);
                    }
                    catch { }
                }
                return "0x" + addr.ToString("X");
            }
            catch { return "0x" + addr.ToString("X"); }
        }

        /// <summary>写一行（追加；⚠️ 失败只吞，绝不抛）</summary>
        public static void WriteTextLine(string text)
        {
            try
            {
                if (string.IsNullOrEmpty(_textLogPath)) return;
                File.AppendAllText(_textLogPath, text + Environment.NewLine, new UTF8Encoding(false));
            }
            catch { }
        }
    }
}
