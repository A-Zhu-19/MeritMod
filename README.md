# MeritMod · 荣誉系统（Bannerlord Mod）

> ⚠️ **这份 README 是骨架**：带 `ⓘ 待维护者确认` 的地方请维护者本人拍板后替换，其余内容都是从代码/文档实测整理的事实。

---

## 这是什么

给《骑马与砍杀2：霸主》加一整套**「士兵有名有姓」**的玩法：

- **全士兵建档 + 战功**：每个兵一条档案，战功决定谁先死、谁先升级、谁先被遣散；受伤越多越容易死，战功越高越命硬。
- **侍从体系**：把功臣兵晋为侍从（可独立带队、听指令烧村/巡逻/驻守/斩首/募兵，回来会向你汇报）。
- **荣军院**：安置侍从、驻军、护民队、忠诚度、酒馆收入（驻军不吃粮草，只扣军饷）。
- **附庸家族 / 骑士领**：封出去的家族真正建队打仗，骑士领有独立驻军与调动。
- **村庄扩展**：武力占领村庄、村庄主权、大地图号牌刷新。
- **军务台**：从部队界面一键打开侍从档案 / 士兵功勋 / 战斗职位 / 调度台。

## 兼容的游戏版本

`v1.3.15` / `v1.4.5` / `v1.4.6` / `v1.4.7` / `v1.4.8`（同一份源码编译出五个 dll，按你的游戏版本放对应的那一个）。

## 前置 Mod

`Bannerlord.Harmony` · `Bannerlord.ButterLib` · `Bannerlord.UIExtenderEx` · `Bannerlord.MBOptionScreen`（MCM）

## 安装

1. 把 `MeritMod` 文件夹放进 `Mount & Blade II Bannerlord\Modules\`。
2. 启动器里把 MeritMod 排在前置四件之后。
3. ⚠️ **面板与 dll 只在游戏启动时读一次**：更新后必须**完全退出游戏再启动**（读档 / 重开面板都不算）。

## 反馈问题

请用仓库的 **Issue** 模板，务必带上：

- Mod 版本（启动器里显示的版本号）
- 日志：`Modules\MeritMod\logs\MeritMod.log`，以及 `C:\ProgramData\Mount and Blade II Bannerlord\logs\rgl_log_*.txt`
- 复现步骤：做了什么 → 看到什么 → 期望什么
- 你的 Mod 列表（尤其是同样改战斗/部队/上限的 Mod）

## 想参与开发

读 [`CONTRIBUTING.md`](CONTRIBUTING.md)。项目内部有完整的技术文档、功能树与验证链，**外人也能只改一小块而不炸全局**。

## 为什么仓库里有二进制文件

`packages\Newtonsoft.Json*\`（csproj 用 HintPath 引用）与 `LoaderLib\Bannerlord.ModuleLoader.MeritMod.dll`（按游戏版本加载对应 dll 的 loader）是**编译/运行必需**，刻意留在仓库里以保证「clone 下来就能编、装上就能跑」。
它们不是本项目的原创代码；游戏本体 DLL 与反编译源码**不在本仓库**。

## 致谢

- TaleWorlds 与《骑马与砍杀2》本体 API
- Harmony / ButterLib / UIExtenderEx / MBOptionScreen 四个前置的作者
- 所有提交日志、反馈 Bug、帮忙测试的玩家

---

## 元信息（ⓘ 待维护者确认）

| 项 | 内容 |
|---|---|
| 作者 | ⓘ 巴旦尼亚费奥纳冠军（B站 / 爱发电） |
| 社区主页 | ⓘ 骑砍中文网 / B站 / 爱发电 链接 |
| 当前版本 | ⓘ 见 `内部资料` 顶部（开发者版）与 `内部资料`（玩家版） |
| 许可 | ⓘ **待定**：若允许他人二次分发/整合，请在此写明（常见选择：MIT / 保留所有权利但允许 PR 回贡 / CC BY-NC-SA 用于美术） |
| 下载 | ⓘ Releases 页（每个版本附五个 dll 的 zip 与说明） |
