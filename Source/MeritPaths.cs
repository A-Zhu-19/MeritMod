using System;
using System.IO;
using TaleWorlds.Library;
using TaleWorlds.Core;

namespace MeritMod.Core
{
    /// <summary>
    /// MeritMod 统一文件路径管理（集中管理，禁止在其他文件散落硬编码路径）
    ///
    /// 数据根目录：我的文档\Mount and Blade II Bannerlord\Configs\MeritMod\
    /// 与游戏安装目录物理隔离——mod更新/卸载、Steam验证完整性都不会删玩家数据，
    /// 且避开 Program Files 的UAC写入限制（与ProwessMod/SmithMod等主流mod一致）。
    ///
    /// 旧版本数据曾写在 游戏目录\Modules\MeritMod\ 下，本类负责一次性迁移（复制并删旧）。
    /// </summary>
    public static class MeritPaths
    {
        /// <summary>文档下游戏配置根目录名</summary>
        private const string GameDocsFolder = "Mount and Blade II Bannerlord";
        private const string ModFolder = "MeritMod";

        /// <summary>数据根目录：文档\Mount and Blade II Bannerlord\Configs\MeritMod</summary>
        public static string RootDir { get; }

        /// <summary>存档目录：Root\saves（老兵/批次主存档 + 侍从存档）</summary>
        public static string SavesDir { get; }

        /// <summary>名字库目录：Root\names（custom.txt + 目前文化id表.txt）</summary>
        public static string NamesDir { get; }

        /// <summary>MOD 自带的 ModuleData 目录（随包发布资源，如默认名字库）</summary>
        public static string ModuleDataDir => Path.Combine(BasePath.Name, "Modules", ModFolder, "ModuleData");

        /// <summary>
        /// MOD 自带的【默认名字库】（原生文化默认名，XML，随包发布、只读）。
        /// ⚠️ 刻意不放 NamesDir、也不放 ModuleData\names —— 后者会被 MigrateAllLegacyData 整体搬到文档目录。
        /// </summary>
        public static string DefaultNamesFilePath => Path.Combine(ModuleDataDir, "名字库.txt");

        /// <summary>
        /// MOD 自带的【文化姓氏库】（XML：SurnameGroups/SurnameGroup[@Culture]/Surname）。
        /// 与名字库的「名」组合成「名·姓」，放大组合空间、降低重名率；缺失时退回纯名。
        /// </summary>
        public static string DefaultSurnamesFilePath => Path.Combine(ModuleDataDir, "姓氏库.txt");

        /// <summary>英灵名录目录（**跨存档**：英灵是玩家的收藏，不该跟某个存档绑定）</summary>
        public static string ValhallaDir => Path.Combine(RootDir, "valhalla");

        /// <summary>英灵名录外部档案（每行一条紧凑 JSON；同时充当内嵌存档的备份）</summary>
        public static string ValhallaArchivePath => Path.Combine(ValhallaDir, "英灵名录.json");

        static MeritPaths()
        {
            try
            {
                // 优先用游戏自身的 PlatformFileHelper 定位文档根目录（100%与游戏一致，
                // 支持玩家通过Windows库位置/符号链接/启动器重定向等任何方式迁移文档到D盘等）。
                // 游戏 PlatformFileHelperPC 内部用 SpecialFolder.Personal + ApplicationName，
                // 比我们自己调 SpecialFolder.MyDocuments 更可靠。
                string gameDocsRoot = GetGameDocumentsRoot();
                RootDir = Path.Combine(gameDocsRoot, "Configs", ModFolder);
                SavesDir = Path.Combine(RootDir, "saves");
                NamesDir = Path.Combine(RootDir, "names");
                MeritModSubModule.LogInfo(string.Format("MeritPaths数据根目录: {0}", RootDir));
            }
            catch (Exception ex)
            {
                // 极端情况下文档目录取不到，回退到游戏目录（保证不崩，但记录错误）
                MeritModSubModule.LogError("MeritPaths初始化异常，回退到游戏目录", ex);
                string fallback = Path.Combine(BasePath.Name, "Modules", ModFolder);
                RootDir = fallback;
                SavesDir = Path.Combine(fallback, "saves");
                NamesDir = Path.Combine(fallback, "ModuleData", "names");
            }
        }

        /// <summary>
        /// 通过游戏 Common.PlatformFileHelper 获取文档根目录（如 D:\Documents\Mount and Blade II Bannerlord）。
        /// 失败时回退到 SpecialFolder.Personal（与游戏 PlatformFileHelperPC 内部一致）。
        /// </summary>
        private static string GetGameDocumentsRoot()
        {
            try
            {
                IPlatformFileHelper helper = Common.PlatformFileHelper;
                if (helper != null)
                {
                    var dir = new PlatformDirectoryPath(PlatformFileType.User, "");
                    var file = new PlatformFilePath(dir, "");
                    string full = helper.GetFileFullPath(file);
                    if (!string.IsNullOrEmpty(full))
                    {
                        // GetFileFullPath 返回 "文档\Mount and Blade II Bannerlord"（末尾无文件名）
                        string root = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                        if (!string.IsNullOrEmpty(root))
                            return root;
                    }
                }
            }
            catch { /* 游戏API不可用时走兜底 */ }

            // 兜底：与游戏 PlatformFileHelperPC.DocumentsPath 完全一致
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.Personal);
            return Path.Combine(docs, GameDocsFolder);
        }

        /// <summary>旧版本数据根：游戏安装目录\Modules\MeritMod（仅用于一次性迁移）</summary>
        private static string LegacyRoot => Path.Combine(BasePath.Name, "Modules", ModFolder);

        public static void EnsureSavesDir()
        {
            Directory.CreateDirectory(SavesDir);
        }

        /// <summary>确保英灵名录目录存在（跨存档收藏）</summary>
        public static void EnsureValhallaDir()
        {
            try { Directory.CreateDirectory(ValhallaDir); }
            catch { }
        }

        // ============================================================
        // 按原生存档槽分离档案：同一战役(UniqueGameId)下，每个原生存档槽一份档案。
        // 修复"读旧档(SL回撤)时外部档案不回滚、与roster错位导致老兵被误判遣散"的问题。
        // ============================================================

        /// 本次"正在保存到"的槽名，由 SaveSlotPatch 从 MBSaveLoad.OverwriteSaveAux 捕获
        /// （自动存档不回写 ActiveSaveSlotName，只有这里能拿到真实目标槽 saveautoX）
        public static string CurrentSavingSlotName;

        /// 本次"正在读取"的槽名，由 SaveSlotPatch 从 MBSaveLoad.LoadSaveGameData 入口捕获。
        /// 必须用它而不是 ActiveSaveSlotName：SyncData(IsLoading) 触发时 ActiveSaveSlotName
        /// 尚未被赋成本次槽名（Load 完成后才赋值），仍是上一次的残留，会读错槽文件。
        public static string CurrentLoadingSlotName;

        private static string SanitizeSlotName(string slot)
        {
            if (string.IsNullOrEmpty(slot)) return "default";
            foreach (char ch in Path.GetInvalidFileNameChars()) slot = slot.Replace(ch, '_');
            return slot;
        }

        private static string ActiveSlotName()
        {
            try { if (!string.IsNullOrEmpty(MBSaveLoad.ActiveSaveSlotName)) return MBSaveLoad.ActiveSaveSlotName; }
            catch { }
            return "default";
        }

        /// 战役槽位根目录 saves/&lt;gameId&gt;/（每战役一个子目录，避免跨战役同名槽冲突）</summary>
        private static string CampaignSlotDir(string gameId)
        {
            string dir = Path.Combine(SavesDir, string.IsNullOrEmpty(gameId) ? "default" : gameId);
            Directory.CreateDirectory(dir);
            return dir;
        }

        /// 保存用槽文件：优先本次捕获的保存槽，回退当前激活槽</summary>
        public static string GetSaveSlotFilePath(string gameId, string suffix)
        {
            string slot = SanitizeSlotName(!string.IsNullOrEmpty(CurrentSavingSlotName)
                ? CurrentSavingSlotName : ActiveSlotName());
            string path = Path.Combine(CampaignSlotDir(gameId), slot + suffix);
            MeritDebug.Log("存档槽", string.Format("[写槽] 捕获={0} Active={1} -> 槽={2} 文件={3}",
                CurrentSavingSlotName ?? "null", MBSaveLoad.ActiveSaveSlotName ?? "null", slot, path));
            return path;
        }

        /// 加载用槽文件：只认被读档的激活槽；槽文件缺失且旧扁平档存在时继承一次（旧档只读保留、不删）</summary>
        public static string GetLoadSlotFilePath(string gameId, string suffix, string legacyFlatPath)
        {
            string slot = SanitizeSlotName(!string.IsNullOrEmpty(CurrentLoadingSlotName)
                ? CurrentLoadingSlotName : ActiveSlotName());
            string slotPath = Path.Combine(CampaignSlotDir(gameId), slot + suffix);
            // 加载【只读】，绝不在读的时候写盘/生成槽文件。
            // 槽文件缺失但旧扁平档存在时，仅在内存回退读旧档（保留老兵履历），磁盘不变；
            // 玩家一旦点保存，才会把当前内存数据写成该槽文件。
            string result = slotPath;
            try
            {
                if (File.Exists(slotPath))
                {
                    MeritDebug.Log("存档槽", string.Format("[读槽] 捕获={0} -> 命中槽文件 {1}", slot, slotPath));
                }
                else if (!string.IsNullOrEmpty(legacyFlatPath) && File.Exists(legacyFlatPath))
                {
                    result = legacyFlatPath;
                    MeritDebug.Log("存档槽", string.Format("[读槽] 捕获={0} 槽文件缺失，内存回退旧扁平档(只读不写) {1}",
                        slot, legacyFlatPath));
                }
                else
                {
                    MeritDebug.Log("存档槽", string.Format("[读槽] 捕获={0} 槽文件与旧档均不存在，按空档案启动 {1}", slot, slotPath));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("读槽解析异常", ex); }
            return result;
        }

        public static void EnsureNamesDir()
        {
            Directory.CreateDirectory(NamesDir);
        }

        /// <summary>
        /// 一次性迁移单个文件：把旧mod目录下的文件搬到新文档目录，复制成功后删除旧文件。
        /// 幂等：重复调用安全。
        /// - 新无、旧有 → 复制到新并删旧
        /// - 新有、旧有 → 以新为准，直接删旧残留
        /// - 旧无 → 不做任何事
        /// </summary>
        /// <param name="legacyRelativePath">相对旧 Modules/MeritMod 的路径，如 saves\xxx.json 或 ModuleData/names/custom.txt</param>
        /// <param name="newFullPath">新位置完整路径</param>
        public static void MigrateLegacyFile(string legacyRelativePath, string newFullPath)
        {
            try
            {
                if (string.IsNullOrEmpty(legacyRelativePath) || string.IsNullOrEmpty(newFullPath))
                    return;

                string oldFull = Path.Combine(LegacyRoot, legacyRelativePath);
                if (!File.Exists(oldFull))
                    return; // 旧位置没有，无需迁移

                if (!File.Exists(newFullPath))
                {
                    // 新位置没有：复制旧文件过去
                    string newDir = Path.GetDirectoryName(newFullPath);
                    if (!string.IsNullOrEmpty(newDir))
                        Directory.CreateDirectory(newDir);
                    File.Copy(oldFull, newFullPath, false);
                    MeritDebug.Log("存档迁移", string.Format(
                        "已从旧位置迁移文件: {0} -> {1}", legacyRelativePath, newFullPath));
                }

                // 确认新位置已有文件后，删除旧文件（复制并删旧，不残留）
                if (File.Exists(newFullPath))
                {
                    File.Delete(oldFull);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MigrateLegacyFile异常: " + legacyRelativePath, ex);
            }
        }

        /// <summary>
        /// 尝试删除旧数据空目录（只删空目录，非空则保留，安全）。
        /// 在迁移完成后调用，清理 Modules/MeritMod/saves 与 ModuleData/names 空壳。
        /// </summary>
        public static void TryRemoveLegacyEmptyDirs()
        {
            string[] legacyDirs =
            {
                Path.Combine(LegacyRoot, "saves"),
                Path.Combine(LegacyRoot, "ModuleData", "names"),
                Path.Combine(LegacyRoot, "ModuleData")
            };
            foreach (var dir in legacyDirs)
            {
                try
                {
                    if (Directory.Exists(dir) && Directory.GetFiles(dir).Length == 0
                        && Directory.GetDirectories(dir).Length == 0)
                    {
                        Directory.Delete(dir, false);
                        MeritDebug.Log("存档迁移", "已删除旧空目录: " + dir);
                    }
                }
                catch { /* 非空或无权限则忽略 */ }
            }
        }

        /// <summary>
        /// 启动时一次性全量迁移：把旧 Modules/MeritMod 下的所有玩家数据文件
        /// （saves 下所有 .json、ModuleData/names 下所有文件）整体搬到文档新目录，复制并删旧，最后删空目录。
        /// 与“按当前存档懒迁移”不同，这里不依赖玩家打开哪个档，一次启动全部搬完。幂等，可重复调用。
        /// </summary>
        public static void MigrateAllLegacyData()
        {
            try
            {
                // 文档目录取不到时会回退到游戏目录，此时新旧根相同，不能自己搬自己
                if (string.Equals(RootDir, LegacyRoot, StringComparison.OrdinalIgnoreCase))
                    return;
                // 旧根根本不存在，说明是全新安装，无东西可迁
                if (!Directory.Exists(LegacyRoot))
                    return;

                int before = CountLegacyFiles();

                // 1) 主存档 + 侍从存档：旧 saves\*.json -> 新 saves\
                MigrateDirectoryFiles(Path.Combine(LegacyRoot, "saves"), SavesDir, "*.json");
                // 2) 名字库：旧 ModuleData\names\* -> 新 names\（custom.txt、文化id表等）
                MigrateDirectoryFiles(Path.Combine(LegacyRoot, "ModuleData", "names"), NamesDir, "*.*");
                // 3) 搬走后删除遗留的空目录
                TryRemoveLegacyEmptyDirs();

                int after = CountLegacyFiles();
                MeritDebug.Log("存档迁移", string.Format(
                    "全量迁移完成：旧目录文件 {0} -> {1}（新根: {2}）", before, after, RootDir));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MigrateAllLegacyData异常", ex);
            }
        }

        /// <summary>统计旧数据目录还剩多少玩家数据文件（仅saves与names，用于日志）</summary>
        private static int CountLegacyFiles()
        {
            int n = 0;
            string[] dirs =
            {
                Path.Combine(LegacyRoot, "saves"),
                Path.Combine(LegacyRoot, "ModuleData", "names")
            };
            foreach (var d in dirs)
            {
                try { if (Directory.Exists(d)) n += Directory.GetFiles(d).Length; }
                catch { }
            }
            return n;
        }

        /// <summary>
        /// 把旧目录下匹配模式的顶层文件逐个迁移到新目录：
        /// 新无旧有→复制并删旧；新有旧有→以新为准直接删旧；旧无→不动。
        /// </summary>
        private static void MigrateDirectoryFiles(string legacyDir, string newDir, string searchPattern)
        {
            try
            {
                if (!Directory.Exists(legacyDir))
                    return;
                Directory.CreateDirectory(newDir);

                foreach (string oldFile in Directory.GetFiles(legacyDir, searchPattern, SearchOption.TopDirectoryOnly))
                {
                    string fileName = Path.GetFileName(oldFile);
                    string newFile = Path.Combine(newDir, fileName);
                    try
                    {
                        if (!File.Exists(newFile))
                        {
                            File.Copy(oldFile, newFile, false);
                            MeritDebug.Log("存档迁移", string.Format("全量迁移文件: {0} -> {1}", fileName, newDir));
                        }
                        // 新位置已存在（以新为准）或刚复制成功后，删除旧文件
                        if (File.Exists(newFile))
                            File.Delete(oldFile);
                    }
                    catch (Exception fex)
                    {
                        MeritModSubModule.LogError("迁移单个文件失败: " + fileName, fex);
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MigrateDirectoryFiles异常: " + legacyDir, ex);
            }
        }
    }
}
