# MeritMod Fork 项目规则（维护者：阿著）

本文件是仓库的长期协作约定，适用于所有后续维护、修复、发布与文档更新。涉及冲突时，以用户当轮的明确要求为准，并同步回本文件。

## 1. 项目身份与署名

- 本仓库是 **MeritMod Fork**，是 MeritMod 的**独立分支版（完整 Mod，不依赖主版本作为前置）**，不是追加在原版上的轻量补丁。
- 分支显示名统一为 **MeritMod Fork**；分支维护者署名统一为 **阿著**。
- 上游原作者与项目署名保持原样：巴旦尼亚费奥纳总冠军（xyuan61）、小轩、小烬、小辕、小汐。不得删除或替换上游 `LICENSE` 的版权声明、MIT 许可正文，不得删除 `NOTICE.md` 的原署名。
- 公开材料（README、NOTICE、CHANGELOG、发布页、包内文档、玩家文档）中**不要写任何授权声明或授权范围说明**（用户已明确要求移除）。只写“基于 MeritMod（作者…）的分支/修改版”并保留署名与许可即可。
- 分支新增内容可补充 `Copyright (c) 2026 阿著`，但必须保留上游原版权行。

## 2. 技术标识冻结（避免存档/兼容破坏）

以下技术标识**保持不变**，不要为了换展示名而重命名：

- `Packaging/SubModule.xml`：`<Id value="MeritMod"/>`
- 安装目录 `Modules\MeritMod`、Zip 根目录 `MeritMod/`
- `Bannerlord.ModuleLoader.MeritMod.dll` 与 `MeritMod.v*.dll` 程序集名、`LoaderFilter`
- C# 命名空间/类型名 `MeritMod.*`、Prefab 名/XML 资源名
- 存档序列化键、MCM 设置 `Id => "MeritMod_GlobalSettings"`、`FolderName => "MeritMod"`
- 日志路径 `Modules\MeritMod\logs\MeritMod.log`（文件名可保留技术名；文件头写分支显示名与版本）

只改**展示层**：`SubModule.xml` 的 `<Name>` 与 `<Version>`、启动横幅、日志前缀/文件头、MCM `DisplayName`、README/发布包名称及文档。若确实需要改技术 Id/目录/程序集，必须先向用户说明存档与兼容影响并获得明确同意。

- **MCM 菜单显示名必须使用中文说明**：当前为 `MeritMod Fork 功勋晋升`，不能只写英文分支名 `MeritMod Fork`；MCM 的 `Id`（`MeritMod_GlobalSettings`）与 `FolderName`（`MeritMod`）是技术标识，保持不变。

## 3. 版本号规则

- 实际格式：**`v{上游主.次.修订}.{分支发布序号}`**；当前首版为 **`v0.6.14.1`**（前 3 段 = 上游基线 MeritMod v0.6.14，第 4 段 = 本分支第 1 次发布）。
- **Bannerlord 引擎限制**：`SubModule.xml` 的 `<Version>` 由 `ApplicationVersion.FromString` 解析，只接受“首字符前缀字母 + 3 或 4 段纯数字（点分隔）”；带 `-fork`、字母后缀等会被判为 `Wrong version as string`，导致启动报错。分支身份由显示名 **MeritMod Fork**、上游基线说明和本文档体现，不要再往 `<Version>` 里加连字符或字母。
- 当前上游基线：**MeritMod v0.6.14**（commit `495f758`）。将来适配/合并上游新的主版本时，前 3 段改为新的上游版本号，第 4 段从 1 重新计（例如 `v0.7.0.1`）；并在 README/发布说明记录新的上游基线 commit。
- 第 4 段（分支发布序号）只在正式发布或里程碑时递增（1 → 2 → 3 …）；不要给日常修复递增它。
- **不再每次修改/每个提交/每次打包都升版本号。** 日常 bug 修复、功能调整、文档改动只提交代码与测试；不要动 `SubModule.xml` 版本、README 当前版本、CHANGELOG 版本条目标题或 zip 版本名。
- 只有用户明确要求“发布/升版本/一个里程碑”时，才做一次完整发版：改版本号 + 更新 README 当前版本 + 更新 CHANGELOG + 检查更新功能区别文档 + 构建/打包/打标签。
- 同一版本号内重新构建或重新打包**不算新版本**，不要改版本号，也不强求更新功能区别文档。
- 权威版本值在 `Packaging/SubModule.xml` 的 `<Version>`；C# 统一引用 `MeritModSubModule.ModVersion`（`MeritModCrashDiag` 不得再写第二份），`build_pack_v1.5.7.ps1` 会校验 XML、源码常量、README 当前版本三者一致。

## 4. 功能区别文档

- 文件：**`功能区别.md`**（仓库根）。用通俗易懂的话说明本分支相对主版本 MeritMod 的功能区别，不写实现细节、类名、代码路径。
- **每次发布新版本（版本号变更）前，必须检查并更新 `功能区别.md`**；在文末版本记录表中追加/修改对应版本，并核对新增、调整、移除、已知限制。
- 仅重新打包同一版本不需要更新本文档；日常日常修复除非用户要求，不要顺手给本文档加未发布版本号。
- 玩家可见的行为变化若尚未到发版，先记到 `CHANGELOG.md` 的 `[Unreleased]` 区；正式发版时并入版本条目，并同步进 `功能区别.md`。
- 文档里不要写内部验证限制之外的“保证未验证功能”；玩家向措辞只描述已落地行为。

## 5. 文档与变更记录

- `CHANGELOG.md`：`[Unreleased]` 记录日常玩家可感知的改动；只有发版才生成版本标题和日期。
- 行为变化时同步修改对应的 `技术文档/` 功能篇与源码注释；不要只改功能区别文档。
- 历史章节中的 `v0.6.23`–`v0.6.35` 是分支正式命名前的历史版本号，只作历史记录保留，不用于新发布、不在新文档页头继续沿用。
- 当前对外入口：`README.md`、`AGENTS.md`（本文件）、`NOTICE.md`、`功能区别.md`、`CHANGELOG.md`。
- 不把原作者的官网、QQ 群、爱发电写成当前分支的支持渠道；这些只放在上游致谢链接中。分支反馈走当前仓库 Issue。

## 6. 构建、测试与打包

- 当前工作目录为仓库根；临时文件只放 `$env:TEMP` 并及时清理，不写入 `E:\Wrok` 或 `D:\Wrok` 等父目录。
- **每次代码修改后必须做本地 git commit**（提交说明写清现象/根因/改法/判据），推送按当前流程执行；提交前确保无关文件回归干净。
- 测试（当前分支基线应保持通过）：
  `& 'C:\Users\nijia\.dotnet\dotnet.exe' run --project 'Tests\FormationTests\FormationTests.csproj' -c Release`
- 构建（Bannerlord 1.5.7，Release/x64）：
  `& 'C:\Users\nijia\.dotnet\dotnet.exe' msbuild 'Projects\MeritMod_v1.5.7.csproj' /t:Build /p:Configuration=Release /p:Platform=x64 /p:TargetFrameworkRootPath='C:\Users\nijia\.nuget\packages\microsoft.netframework.referenceassemblies.net48\1.0.3\build' /p:RefDllDir='E:\Wrok\game\mount & blade 2\版本参考DLL\v1.5' /v:minimal /nologo`
- 打包（仅发版/用户要求时运行，会删除旧包只保留最新包）：
  `powershell.exe -NoProfile -ExecutionPolicy Bypass -File '.\build_pack_v1.5.7.ps1' -DotNet 'C:\Users\nijia\.dotnet\dotnet.exe' -TargetFrameworkRootPath 'C:\Users\nijia\.nuget\packages\microsoft.netframework.referenceassemblies.net48\1.0.3\build' -RefDllDir='E:\Wrok\game\mount & blade 2\版本参考DLL\v1.5'`
- 包名：`BuildOutput\MeritModFork_{SubModule.Version}_Bannerlord1.5.7.zip`（当前版本即 `MeritModFork_v0.6.14.1_Bannerlord1.5.7.zip`）；包内根目录仍为 `MeritMod/`，保留 Loader/DLL 名，并包含 `LICENSE`、`NOTICE.md`、`README.md`、`CHANGELOG.md`、`功能区别.md`。
- 编译通过不等于实机通过。没有实际进入游戏验证时，必须写“尚未实机验证”，不要写成已验证。
- 发布新版本时的检查清单：
  1. 确认版本号/上游基线（`AGENTS.md` §3、README 元信息）。
  2. 检查并更新 `功能区别.md`，在版本记录表加入本版本。
  3. 整理 `CHANGELOG.md`（把 Unreleased 归入本版本）。
  4. 跑 `FormationTests` 与 Release/x64 构建。
  5. 运行 `build_pack_v1.5.7.ps1`，验证 zip 的版本、文件、许可/署名/功能区别文档与旧包清理。
  6. 本地 git commit；需要时打发布 tag 并推送。
