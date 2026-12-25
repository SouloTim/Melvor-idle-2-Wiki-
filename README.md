# Melvor Idle 2 — macOS arm64 Mod Pack（Tim QoL Suite）

面向 **Melvor Idle 2: A RuneScape Adventure**（Steam appid 3218350，Early Access 正式版，非 Demo）的 macOS Apple Silicon 模组加载器与 Tim QoL 套件。当前版本 **2026.12.25-r6**，已在游戏 `0.11.9-alpha.7`（plist `0.11.9`）实测通过。

> **仓库内容**：本仓库存放安装/使用/适配说明、部署脚本与可移植源码（csproj 路径已改为 `$(HOME)`）。预编译发布包 zip（约 32 MB，含 .NET 10 运行时与 DLL）在本机 `release/` 目录生成，不纳入 Git。

**文档索引**
- [安装说明](docs/安装说明.md) — 首次部署、Steam 启动、后台守护、卸载
- [使用说明](docs/使用说明.md) — 字体一致性、快捷键、F2 四标签功能
- [更新适配与故障诊断](docs/更新适配与故障诊断.md) — 游戏本体更新后如何自动发现并修复 Mod 不可用

## 核心特性

1. **与游戏一致的字体排版**：加载器启动时从游戏运行中的场景树采集实际字体（含中文回退）与正文字号（14px），所有 Mod 窗口统一使用；Mod 自身配色不变。游戏更新字体后自动跟随。
2. **F2 单一入口四标签**：概览 / 物品 / 挂机 / 设置，含角色开关（无敌、满血、战斗强化、自动畜牧）、速度档位（x1 / x64 / x200 默认 / x300）、一键启停、17 技能多开、角色属性工具、中英切换。
3. **物品总览与完成度**：单列满宽列表行（图标 + 名称 + 状态 + 来源）、实时搜索；完成度按游戏口径 **1794/1794**，补入走游戏正规 `AddQuantity(..., AddItemFlags.Found)` 路径，不解锁任务/等级/统计。
4. **官方 DebugMenu 入口（F9）**：首次进角色自动弹出一次，设置页可再次打开。
5. **「模组」快捷键窗口**：顶栏按钮打开，卡片化样式，可查看/改键/关闭快捷键与冲突提示；已去除「本菜单」自绑定行与重复语言按钮。
6. **游戏更新自动适配**：游戏内启动指纹自检 + 后台守护每小时巡检 + 源码级重编译与失败回滚 + 明确状态诊断（详见[更新适配与故障诊断](docs/更新适配与故障诊断.md)）。
7. **无本地备份功能**：仅保留用户自行维护的云端备份；不触碰 Steam 存档，不修改游戏原有文件。

## 快速开始

```bash
# 1. 退出游戏，解压发布包后进入 MelvorModPack/
./mod_guard.sh install       # 或双击 install.command 选 1

# 2. 从 Steam 启动（必须）
open "steam://rungameid/3218350"

# 3. 验证
./mod_guard.sh status
```

正常启动日志（`Melvor2.app/Contents/Resources/MelvorModLoader.log`）：

```
GameTheme: font=res://Assets/Fonts/Default/Static/Default_Regular.ttf body=14 fromTree=True
Compatibility: game DLL matches 2026.12.25-r6
[TimQoL] F8 bridge linked (Multitask.F8Bridge found).
[TimQoL] 就绪。 F2 打开面板。
2 mod(s) loaded
```

> ad-hoc 重签后 Finder 双击可能弹「已损坏」，**只点「取消」**，切勿点「移到废纸篓」；始终从 Steam 启动。游戏运行中写入日志会使签名封印暂时失效，退出后守护自动恢复。

## 如何发现 Mod 不可用

三层判据（任一命中即需适配）：

1. 游戏内弹出「游戏本体已更新，模组可能暂时不可用」或「This mod did not start」；
2. 顶栏「模组」按钮消失、F2 无反应，或日志出现 `Mod FAILED to load` / `frame handler threw an error`；
3. `./mod_guard.sh status` 结论不是「注入完整、签名有效、游戏指纹匹配（模组可用）」。

处理：退出游戏 → `./mod_guard.sh adapt`（或 install.command 选 2）→ `./mod_guard.sh status` → 从 Steam 启动。安装了后台守护时，Steam 更新后最多 1 小时自动完成适配。

## 目录结构

```
.
├── README.md
├── docs/                          # 安装 / 使用 / 更新适配与故障诊断
├── pack/
│   ├── build_pack.sh              # 生成自包含发布包
│   ├── mod_guard.sh               # 部署 / 适配 / 状态 / 守护 / 卸载
│   ├── install.command            # 双击交互入口
│   ├── com.timsouly.melvor2.modguard.plist
│   └── 使用说明.txt                # 包内随附说明
├── Loader/                        # 加载器源码（GameTheme / Hotkeys / Loader / Rescue / L10n / Api / Bootstrap）
├── Mods/TimQoL/                   # TimQoL 源码（四标签 / 速度 / 无敌 / 属性工具 / 补全）
├── Multitask/                     # Multitask（多开 / 物品总览 / 配方清单 / 完成度）
├── release/MelvorModPack/         # 自包含发布包（payload + src + 脚本 + manifest）
└── backup_*/                      # 本地改动前备份
```

游戏目录内仅新增：

```
Melvor2.app/Contents/
├── MacOS/override.cfg                         [新增] 指向 MelvorModLoader
└── Resources/
    ├── data_MelvorModLoader_macos_arm64/      [新增] 加载器 + .NET 10.0.16 运行时
    ├── MelvorModLoader.log                    [新增] 每次启动重写
    └── mods/
        ├── TimQoL/TimQoL.dll + settings.json
        ├── Multitask/Multitask.dll + 配置
        ├── lang.json / hotkeys.json
        └── .modpack_fingerprint.json          [新增] 游戏指纹与适配记录
```

## 源码编译

需将 .NET SDK 安装到 `~/.dotnet`（`export PATH="$HOME/.dotnet:$PATH"`），编译前**必须退出游戏**（DLL 被占用）。三个 csproj 的 OutputPath 已指向游戏目录，编译即部署：

```bash
cd Loader                 && dotnet build -c Release
cd Multitask/Multitask    && dotnet build -c Release
cd Mods/TimQoL            && dotnet build -c Release
```

加载器编译后需将 `MelvorModLoader.dll` 复制到 `Contents/Resources/data_MelvorModLoader_macos_arm64/`，再执行 `codesign --force --deep --sign - "$APP"`。

## 边界与风险

- 游戏本体 EA alpha 版存在 62 个图标 `.import` 未打包进 PCK，属开发商打包缺陷，与本 Mod 无关（表现为部分物品图标黑格/占位图）。
- 无敌覆盖战斗伤害，不覆盖偷窃被抓、灵巧失败等非战斗伤害；技能经验与货币修改通过游戏原生 API 会随自动存档写入，其余开关与属性配置不改动存档结构。
- 官方 Mod 支持上线后，本注入式方案需迁移到官方 API。

## 来源与参考

- 社区加载器（falorfrozen-cmd/MelvorModLoader）：https://github.com/falorfrozen-cmd/MelvorModLoader
- Modding 文档：https://falorfrozen-cmd.github.io/MelvorModLoader/
- macOS arm64 移植、GameTheme、Tim QoL 四标签面板、自动适配与守护为本项目新增。
