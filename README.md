# 泰拉瑞亚 · 投影模组（Terraria Projection Mod）

[中文](README.md) | [English](README.en.md)

> 🎬 演示视频：[用 ai 做了一个简易的泰拉瑞亚投影 mod](https://www.bilibili.com/video/BV1kesU66ECR)

在原版泰拉瑞亚（**非 tModLoader**）里实现类似 Minecraft 生态中「投影 / 蓝图」类模组（如 Litematica、
Schematica）的建造辅助：把蓝图以幽灵块形式投影到世界里，照着摆就行。本项目为独立实现，
与上述项目没有隶属或授权关系，详见文末「灵感来源」。

> 铁律：**不无中生有**。所有放置都走游戏自身的放置逻辑，消耗真实背包物品；
> 投影、放置限制、蓝图验证都是纯客户端行为，多人联机也合法。

## 写在前面

这个模组是用 AI 辅助写出来的原型，bug 肯定不少，也还做不到一步到位地处理各种半砖、半砖衍生物块。

把它开源出来，主要是想抛砖引玉：希望有能力的大佬把它改好，或者干脆做一个更完善的高质量版本。

作者不是 mod 开发者，很多东西都是边学边试，代码里能看出明显的 AI 痕迹。有 bug、有想法，欢迎开 Issue，嘴下留情就行。

## 特性

- **幻影投影**：蓝图以半透明贴图 + 状态色描边叠在世界里 —— 白=缺方块、蓝=缺墙、红=放错、黄=多余
- **自由摆放**：Ctrl + 方向键拖动蓝图
- **自动补料**：光标悬停缺料格时自动切出背包里的对应材料
- **放置限制**：建造模式下只能放蓝图相同 / 同类物块（木材族、砖族可互替），有标准/严格两档
- **蓝图验证**：一键统计正确 / 缺失 / 错放 / 多余，并列出问题坐标
- **蓝图存取**：把建筑保存成 `.bp` 文件，支持多蓝图循环切换
- **框选抓取**：手持木剑右键框两个角，把现有建筑抓成蓝图
- **材料清单 HUD**：实时显示还差哪些材料（按 `createTile` 认料：**法杖类**如蜂巢魔棒也算，不再误报缺料）
- **投影吸附**：点投影附近，方块自动落到最近缺失格（手长内）
- **打印机**（可选，单机专用）：自动补方块、补背景墙、放**物件/家具**（火把、门、箱子、压力板、计时器、传送机…连朝向与款式）、补电线和促动器，消耗真实材料
- **打印选区 / 暂停 / 断点续打**：`NumPad8` 用木剑框一个世界矩形，打印机只在这个范围内干活（与 `L` 分层是「与」关系）；
  `NumPad7` 是 关 → 待启动 → 运行中 ⇄ 已暂停 的三态，暂停不丢进度；退出游戏再进来蓝图/锚点/范围自动恢复（打印机仍停在「关」，安全默认）

## 环境要求

- Windows 10 / 11
- Steam 版泰拉瑞亚 **1.4.6.1**（已实测可用：游戏日志里出现 `Harmony patches applied OK` 和
  `兼容自检 11/11`；1.4.5.8 也在兼容范围内。更老的版本或以后的新版本需要重新对签名）
- NumPad 热键需要开启 NumLock
- 不需要额外运行库（单文件 exe 自带 .NET 8 运行时；`setup.cmd` 走系统自带 .NET Framework）

## 安装

**最短版本是包里的 `安装前必读.txt`**（纯文本、一页纸，记事本直接能开）；完整版是
[release/使用说明.md](release/使用说明.md)（装好后游戏目录里叫 `投影MOD_使用说明.md`）。
本节与这两份说的是同一件事，不会出现两套说法。

> **直接下载**：[安装器 exe（64.3 MB）](https://github.com/whksm/terraria-projection/releases/download/v1.4.2/TerrariaProjection_Setup_v1.4.2.exe) ｜ [zip 包（1.1 MB）](https://github.com/whksm/terraria-projection/releases/download/v1.4.2/TerrariaProjection_v1.4.2.zip)

### 三步装好

1. **退出泰拉瑞亚**（Steam 里也不要让它显示「正在运行」）；
2. **双击 `TerrariaProjection_Setup_v1.4.2.exe`** → Windows 弹「是否允许此应用对你的设备进行更改」点 **【是】**
   → 窗口里确认游戏目录没错 → 点 **【开始安装】** → 弹「**安装完成！**」→ 点【确定】→ 点【关闭】；
3. 双击桌面上新出现的 **「启动泰拉瑞亚投影MOD」** 进游戏，按 **NumPad0** 开关投影（NumLock 要开）。

装不上、双击没反应、杀软报毒、装完进游戏没变化 → 见
[使用说明 · 第八节 常见问题](release/使用说明.md#八常见问题按你遇到的样子写的)。

### 方式一：单文件 exe（推荐，无需装 .NET）

1. 关掉正在运行的泰拉瑞亚；
2. 下载 **[TerrariaProjection_Setup_v1.4.2.exe](https://github.com/whksm/terraria-projection/releases/download/v1.4.2/TerrariaProjection_Setup_v1.4.2.exe)**（约 64 MB，把 .NET 运行时一起打包了，所以体积偏大），
   **双击运行**，在 UAC 提示框点「**是**」（没有弹窗就右键 → **以管理员身份运行**）；
3. 它会自动：找游戏目录（Steam 注册表 / `libraryfolders.vdf` / 常见盘符，找不到就弹目录选择框，点【浏览…】手动选）→
   按 exe 版本备份原版（`Terraria_backup_<版本>_vanilla.exe`）→ 给入口打补丁 →
   复制插件、卸载脚本、`安装前必读.txt`、`投影MOD_使用说明.md`、蓝图编辑器 → 在桌面建带图标的快捷方式；
4. 从桌面「启动泰拉瑞亚投影MOD」或 Steam 正常启动，进任意世界，出生点附近会看到演示投影。

命令行（脚本/自动化用）：

```bat
:: 静默安装，退出码 0=成功、非 0=失败
TerrariaProjection_Setup.exe --silent "D:\steam\steamapps\common\Terraria"

:: 只检测游戏目录，不写任何文件
TerrariaProjection_Setup.exe --detect-only

:: 快捷方式放到别的目录 / 换名字（测试或不想动桌面时）
TerrariaProjection_Setup.exe --silent --shortcut-dir "D:\tmp\lnk" --shortcut-name "投影MOD测试" "游戏目录"
```

- 日志：**exe 同目录的 `install.log`**（目录不可写时退到 `%TEMP%\install.log`），失败原因一定写在里面
  并弹窗提示；退出码 `0` 成功 / `3` 找不到游戏 / `4` 游戏正在运行 / `6` 打补丁失败 / `8` 没有同版本备份。
- 只想看状态不想写文件：`TerrariaProjection_Setup.exe --check "游戏目录"`（只读）；
  想还原：`--restore "游戏目录"`（只认同版本原版备份，见下面的「备份与还原」）。
- 快捷方式防撞名：默认名 **`启动泰拉瑞亚投影MOD`**（带「启动」前缀）。Windows 上如果桌面上同时有
  文件夹 `X` 和快捷方式 `X.lnk`（扩展名隐藏，看着同名），打开 `X` 会直接启动游戏而不是打开文件夹，
  所以安装器建之前会检查同名文件夹和同名别人的快捷方式，冲突就自动加 `(2)`、`(3)` 后缀，
  **绝不覆盖已经存在的快捷方式**。

### 方式二：zip + 安装.bat（回退方案，exe 打不开时用）

1. 关掉正在运行的泰拉瑞亚；
2. 下载 **[TerrariaProjection_v1.4.2.zip](https://github.com/whksm/terraria-projection/releases/download/v1.4.2/TerrariaProjection_v1.4.2.zip)**，**先完整解压**到任意文件夹
   （⚠️ 不要在压缩包预览窗口里直接双击里面的文件，那样装不上）；
3. 进解压后的文件夹，**右键 `安装.bat` → 以管理员身份运行**
   （`安装.bat` 是批处理，**不会自己弹 UAC**，必须右键提权；直接双击可能一闪而过）；
4. 它会自动：找游戏目录 → 按 exe 版本备份原版（`Terraria_backup_<版本>_vanilla.exe`）→
   打补丁 → 复制插件和说明 → **创建带图标的桌面快捷方式**；最后显示「安装完成！」；
5. 从桌面「启动泰拉瑞亚投影MOD」或 Steam 正常启动。

> 找不到游戏目录时会提示手动输入（或把游戏文件夹**拖进黑窗口**再回车）。
> 安装器支持静默参数：`setup.cmd "游戏目录" --silent`（供脚本/打包使用）。
> 只检查状态：`setup.cmd --check "游戏目录"`；还原：`setup.cmd --restore "游戏目录"`。

### 装好的样子（怎么确认成功）

- **桌面**多了快捷方式 **`启动泰拉瑞亚投影MOD`**（若与桌面已有文件夹撞名会自动变成 `… (2)`，不会覆盖已有东西）；
- **游戏目录**里出现 `ProjectionMod.dll`、`0Harmony.dll`、`卸载.bat`、`投影MOD_使用说明.md`、
  `安装前必读.txt`、`蓝图编辑器.html`，以及原版备份 `Terraria_backup_<版本>_vanilla.exe`（完整清单见使用说明第四节）；
- **验证**：进游戏按 `NumPad0` 有投影 / 没有投影；或看游戏目录 `ProjectionMod.log` 第一行有
  `=== ProjectionMod init ===`、附近一行 `兼容自检: 11/11 项通过`。
- **日志**：插件日志在游戏目录 `ProjectionMod.log`；安装器日志在 exe 同目录 `install.log`
  （不可写时退到 `%TEMP%\install.log`）——出问题这两份就够了。

卸载：双击游戏目录里的 `卸载.bat`（或 `setup.cmd --restore` / `TerrariaProjection_Setup_v1.4.2.exe --restore "游戏目录"`）。
**它只用与当前 exe 版本相同的原版备份**；找不到就明确报错并提示你去 Steam 校验完整性，绝不会拿旧版本的 exe 盖上去
（详见下一节）。

## 备份与还原（重要）

备份**按版本命名**：`Terraria_backup_<版本>_vanilla.exe`，版本取自 `Terraria.exe` 的 `FileVersion`
（例如 `Terraria_backup_1.4.6.1_vanilla.exe`）。规则是：

1. **只备份未打补丁的 exe**。已经打过补丁的 exe 不会被当成原版备份（否则「还原」等于没还原）。
2. **版本变了就重新备份**。游戏更新后重跑安装器，会为新版本再生成一份带新版本号的备份，
   旧版本的备份原样留着（只对各自版本有效，不会被混用）。
3. **还原只认同版本备份**。卸载/还原时只找与当前 exe 版本相同、且自身是原版的那一份；
   找不到就报错（退出码 `8`）并提示用 Steam 校验，**不会默默盖一个旧版本上去**——
   1.4.5.8 的 exe 配 1.4.6.1 的 `Content` 会直接崩。

安装器在「当前版本没有干净备份」时（安装前、安装后汇总、卸载时都会提示）不会假装没事，
会把目录里现有备份的版本和状态列出来。

> **已经踩过的坑**：老版本安装器的逻辑是「备份已存在就跳过」，而且备份名不带版本号。
> 游戏从 1.4.5.8 更新到 1.4.6.1 后，它看到旧的 1.4.5.8 备份还在就既不备份也不提示，
> 于是「还原」会把 1.4.5.8 的 exe 盖到 1.4.6.1 的游戏上。现在这条路径已经被堵死。

### 如果你现在没有当前版本的原版备份

Steam 更新过游戏、而 mod 还在旧版本上打的补丁，就属于这种情况。补救步骤：

1. 关掉游戏，在 Steam 库里右键泰拉瑞亚 → **属性 → 已安装文件 → 验证游戏文件完整性**；
2. 验证会把 `Terraria.exe` 恢复成**当前版本的原版**——同时**补丁会被清掉**，mod 暂时失效；
3. 重新运行一次安装器（`TerrariaProjection_Setup_v1.4.2.exe` 或 zip 里的 `安装.bat`），这次会生成
   `Terraria_backup_<当前版本>_vanilla.exe` 这份干净备份；
4. 从桌面快捷方式或 Steam 进游戏即可（`兼容自检 11/11`）。

不想验证完整性也行，但那样卸载时只能得到一句「没有同版本备份」，保证不会把游戏搞坏。

## 热键

| 按键 | 功能 |
|---|---|
| `NumPad0` | 投影显示 开/关 |
| `NumPad1` | 自动补料 开/关 |
| `NumPad2` | 材料清单 HUD 开/关 |
| `NumPad3` | 蓝图验证 |
| `NumPad4` | 建造模式循环：关 → 标准 → 严格 |
| `NumPad5` | 把当前区域保存为蓝图 |
| `NumPad6` | 切换蓝图 |
| `NumPad7` | 打印机 状态循环：**关 → 待启动 → 运行中 ⇄ 已暂停**（单机；方块 → 墙 → 物件/家具 → 电线 → 促动器） |
| `Ctrl + NumPad7` | 打印机 直接关（蓝图 / 锚点 / 打印范围 / 断点记录都留着） |
| `NumPad8` | 打印范围：按一次 → 手持木剑右键点两个角；有范围时再按 = 清除（恢复全图）；框选中按 = 取消 |
| `Ctrl + NumPad8` | 重置打印配置（关 + 清范围 + 删断点续打记录 `ProjectionMod.printer.json`） |
| `NumPad9` | 蓝图管理列表：↑↓ 选择 · PgUp/PgDn 翻页 · `R` 改名 · `Delete` 删除 · `/` 搜索 |
| `L` | 分层渲染循环（9 种：Y↓/Y↑/X→/X← × 单层/范围） |
| `PgUp` / `PgDn` | 层号 ±1（`Shift` 调范围厚度） |
| `Ctrl + 方向键` | 移动蓝图（`Shift` 每次 8 格） |

完整说明见 [release/使用说明.md](release/使用说明.md)，设计文档见 [DESIGN.md](DESIGN.md)。

## 联机打印（试验性，未实机验证）

> ⚠️ **这一条是反编译推理 + 纯逻辑测试的产物，联机行为没有在任何真实联机会话里跑过。**
> 单人（`Main.netMode == 0`）的打印路径一行都没改，所以它的风险是 0；
> 有风险的部分只在「联机（自己开房 / 进别人的服务器）时按 NumPad7」这条路上。

**默认开启。** 开关在游戏目录的 `ProjectionMod.json`：

```json
{
  "allowMultiplayerPrint": true
}
```

改成 `false` 可以**完全禁用**联机打印（改完不用重启游戏，最多 2 秒后生效）。文件不存在时插件会自己
写一份默认的（`true`）；**已经存在就一个字都不会动**，不会被插件覆盖 —— 你写的 `false` 一定生效。

### ⚠️ 风险警告（用之前请读）

> ⚠️ 在公共或他人服务器使用联机打印，可能被管理员视为自动建造外挂，导致被踢或封禁；
> 该功能也能被用来往他人建筑里刷方块。**风险自负**，建议只在朋友或自己的服务器使用。

| 你在哪 | 打印 | HUD 上写什么 |
|---|---|---|
| 单人 | ✅ 可用（和以前完全一样） | `打印机: 关/待启动/运行中/已暂停` |
| 自己开房（Host & Play） | ✅ 可用（**未实机验证**） | 同上（不显示警告，避免噪音） |
| 进别人的服务器（非房主） | ✅ 可用（**有风险**，见上面的警告） | `打印机: 联机模式（非房主）— 在公共服务器使用可能被判定为作弊` |
| 专用服务端 | ❌ 禁用（没有本地玩家） | `打印机: 专用服务端没有本地玩家，不支持打印` |
| 开关写成 `false`（任何联机场景） | ❌ 完全禁用 | 房主：`打印机: 已判定为房主，但 ProjectionMod.json 里 allowMultiplayerPrint 还是 false`<br>非房主：`打印机: 联机打印已在 ProjectionMod.json 里关闭（allowMultiplayerPrint=false）` |

**非房主额外限流**：同一 tick 内的同步攒批目标从 ≤4 个区域收紧到 **≤2 个区域**（包更少更大），
日志里会写明当前模式：`打印机: 同步 N 格 → M 个区域（进别人的服务器（非房主，有限流），目标 ≤2）`。

**批量同步**：一个 tick 内放的所有格子会先攒起来，按区域合并成尽量少的 `SendTileSquare`
（区域自动裁到离世界边缘 ≥3 格、单边 ≤128 格），而不是每格发一个包。
同步失败只写日志（`ProjectionMod.log` 里搜 `打印机: 同步`），不会让游戏崩。

**想帮我们把它变成「已实机验证」，请按这个步骤跑一遍（两台机器）：**

1. 房主：装好 mod（`allowMultiplayerPrint` 默认就是 `true`，不用改；以前手动关过的话改成 `true`）；
   客户端（朋友）**不用装 mod**。
2. 房主：主菜单 → 多人游戏 → **Host & Play** → 选一个世界 → 设密码/端口 → 开始。
3. 朋友：用「通过 IP 加入」连到房主（同机测试就用 `127.0.0.1`）。
4. 两人都进世界后，房主先按 `NumPad0` 关掉投影只看世界，再按 `NumPad7` 两次（待启动 → 运行中），
   让打印机开始放方块。
5. **要看的 4 件事**（任何一条不对都请把 `ProjectionMod.log` 发给我们）：
   - ① 房主屏幕上：方块照常一个个出现，物品照常被扣；
   - ② **朋友的屏幕上：同样的方块也出现了**（这一项是本功能唯一真正没验证过的地方）；
   - ③ 朋友那边看这些新方块**没有错帧/错位**（背景墙、电线颜色、促动器、平台形状各看一眼）；
   - ④ 两人都没被踢、没有 `NetMessage` 相关报错，房主的 `ProjectionMod.log` 里
     `打印机: 联机判定 → HostAndPlay … → 允许打印` 和 `打印机: 同步 N 格 → M 个区域` 都在刷。
6. 顺手记一下：`同步 N 格 → M 个区域` 里的 M 一般是 1～3（非房主 ≤2）；如果长期是几十，说明合并没生效，也请告诉我们。



## 目录结构

```
src/            早期源码
tool/
  src/          当前完整源码（Harmony 补丁 + 投影/打印/蓝图逻辑）
  tests/        蓝图格式 + 打印范围/断点续打的前后兼容测试（不需要游戏，见「构建」）
  Patcher.exe   给 Terraria.exe 打补丁的注入器
  build.ps1     构建 + 硬校验 + 同步（-Deploy 才部署）
  verify-dll.ps1 部署前硬校验（程序集名 / 依赖版本 / 图标像素）
  deploy.ps1    只打 exe 补丁 + 拷 DLL（不编译，老脚本）
  restore.ps1   还原原版 exe
  build/        构建时的游戏 exe 副本（不入库）
assets/         图标
data/           方块名称表（来自游戏内嵌语言资源，见 ROADMAP「版权灰区」）
editor/         蓝图编辑器（单文件 HTML）+ 自测
notes/          开发笔记与截图
release/        打包好的可安装版本（setup.cmd 方式）
installer/      单文件安装器源码（.NET 8 WinForms；publish.ps1 一键发布）
dist/           发布产物（exe / zip 不进 git，RELEASE_NOTES.md 进 git）
ROADMAP.md      路线图：已完成 / 计划中 / 明确不做 / 已知问题
```

## 构建

需要 .NET Framework 编译环境（`C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe`）和一份泰拉瑞亚
`Terraria.exe`（放到 `tool\build\Terraria.exe`，`build.ps1` 会校验它是 1.4.5.8 的元数据；
构建只按程序集名引用，不锁死运行时版本）。

### 构建依赖：XNA Framework 4.0（请自备）

`tool/src/` 的代码引用 **XNA Framework 4.0**，编译时需要这三个程序集放在 `tool/xna/`：

```
tool/xna/Microsoft.Xna.Framework.dll
tool/xna/Microsoft.Xna.Framework.Game.dll
tool/xna/Microsoft.Xna.Framework.Graphics.dll
```

获取方式（任选其一）：

1. **安装 XNA Framework Redistributable 4.0**（泰拉瑞亚运行时本来就依赖它）。装完程序集在 GAC：
   `%WINDIR%\Microsoft.NET\assembly\GAC_32\Microsoft.Xna.Framework*\v4.0_4.0.0.0__842cf8be1de50553\`，
   把这三个 `Microsoft.Xna.Framework*.dll` 复制到 `tool/xna/` 即可；
2. **从泰拉瑞亚游戏目录复制** —— 部分发行版/旧版本会把 `Microsoft.Xna.Framework*.dll` 直接放在游戏目录里，
   有就复制到 `tool/xna/`；没有的话用上面的方式一（1.4.6.x 的 Steam 版是从 GAC 加载的，目录里只有
   `Microsoft.Xna.Framework.Content.Pipeline.dll` / `Microsoft.Xna.Framework.Video.dll`）。

> 这三个 DLL 是 **Microsoft 的分发组件，不随本仓库分发**：`.gitignore` 已忽略 `tool/xna/`，
> 仓库里只有它们的引用（`build.ps1` 按 `tool/xna/*.dll` 通配引用），把文件放回去就能编译。
> 说明见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

```powershell
pwsh -NoProfile -File tool\build.ps1            # 编译 + 硬校验 + 同步 tool\ 与 release\
pwsh -NoProfile -File tool\build.ps1 -Deploy    # 再备份并部署到游戏目录
pwsh -NoProfile -File tool\tests\run-format-tests.ps1      # 蓝图 .bp 格式的前后兼容测试（不需要游戏）
pwsh -NoProfile -File tool\tests\run-printer-tests.ps1     # 打印范围过滤 + 断点续打状态文件测试（不需要游戏）
pwsh -NoProfile -File tool\tests\run-multiplayer-tests.ps1 # #11 主机判定 + 同步攒批 + 配置容错测试（不需要游戏）
```

蓝图格式的兼容测试只编译 `tool/src/Blueprint.cs`（不依赖 Terraria/XNA），验证
「4/6/12 列老蓝图读入语义不变、12 列文件逐字节不变」「泥土（TileID 0，第 13 列）能存能读回」
「新文件被老版本程序读不崩」。共 34 项，任一失败即退出码 1。

打印选区 / 断点续打的测试只编译 `Blueprint.cs` + `PrintRange.cs` + `PrinterSave.cs`（同样不依赖游戏），
验证「100×100 蓝图 + 中间 10×10 范围 → 候选格 `100/100` 全落在范围内」「范围与分层是“与”关系（40 格）」
「状态文件正常写入→读回一致；字段缺失 / 类型不对 / 非法 JSON / 截断 / 二进制垃圾 → 降级或当成没有，不抛异常」。
共 90 项，任一失败即退出码 1。

联机打印（#11）的测试只编译 `tool/src/Multiplayer.cs`（同样不依赖游戏），验证
「主机判定：单人 / 进别人房间 / 房主开房 / 专用服务端 4 种组合各自放不放行」
「**4 种角色 × 开关开/关**的放行矩阵（默认开启；显式 false 仍然完全禁用；专用服务端恒禁）」
「HUD 文案与“非房主常显风险警示”一字不差」「N 个坐标合并后的同步区域**覆盖全部坐标**、数量比逐格少、
矩形在可同步边界内且单边 ≤255」「200 组随机批次的不变量」
「`ProjectionMod.json` 缺省 = 开启；键在但值看不懂 → 当关闭；不抛异常」。
共 79 项，任一失败即退出码 1。

脚本用 csc 编译 `ProjectionMod.dll`（`/out:...\obj-out\ProjectionMod.dll`），编完立刻用
`tool\verify-dll.ps1` **硬校验**程序集名（Cecil 读 `AssemblyDefinition.Name.Name` 必须为
`ProjectionMod`）、`0Harmony` / `Terraria` 引用版本、图标像素；任一项不过就报错退出，
**不复制、不部署**。`-Deploy` 才会把 `Patcher.exe` 注入 exe 副本、备份旧 DLL 并替换到游戏目录。

> csc 的**程序集名 = `/out:` 的输出文件名**。别先编成别的名字再改名——PE 里的程序集名改不掉，
> 游戏会按 `ProjectionMod` 加载失败直接崩（`System.IO.FileLoadException`）。
> 2026-11-25 就是这么崩的，详见 [notes/printer-objects.md](notes/printer-objects.md) 的「程序集名事故与修复」。

## 已知限制

- 已在 **1.4.6.1 实机验证**（`Harmony patches applied OK`、`兼容自检 11/11`）；1.4.5.8 同样可用。
  游戏以后再更新（1.4.6.2+）需要重新对签名，`tool/src/Compat.cs` 的自检会指出缺了哪一项
- 备份按版本存；更新游戏后**必须重跑一次安装器**才会生成新版本的原版备份
- 打印机在多人模式下**默认开启**（`allowMultiplayerPrint` 默认 `true`）：单人 / 自己开房 / 进别人的服务器都能用，
  专用服务端恒禁用。**在公共或他人服务器使用可能被判定为作弊（踢/封），风险自负**；不想冒风险就写 `false`——
  见上面「[联机打印（试验性，未实机验证）](#联机打印试验性未实机验证)」，那条路**还没实机验证过**
- 打印范围 / 暂停状态 / 断点续打记录存在游戏目录 `ProjectionMod.printer.json`：换世界不串档（按世界名判断），
  状态文件坏了只会退回默认蓝图，不会崩；`Ctrl+NumPad8` 或 `Terraria.exe --printer-reset` 可以清掉它
- 蓝图目前不保存箱子内容 / 牌子文字
- 家具 / 火把等多格物块不做无支撑自动打印（避免生成非法 tile）
- 单文件安装器约 64 MB：体积主要是 **.NET 8 自包含运行时**（换了它就不用用户装 .NET），
  载荷本身只有约 3 MB；不想下大文件可以用 zip + `setup.cmd` 的回退方案
- **蓝图格式**：泥土（TileID 0）靠**可选的第 13 列**区分“泥土”和“没有方块”，详见
  [notes/bp-format-dirt.md](notes/bp-format-dirt.md)。不含泥土的老蓝图保存后逐字节不变；
  但**老版本插件**读带泥土的新蓝图时，泥土格会显示成空地（不崩、不报错）。
- 屏幕边缘幽灵块在相机移动时可能“滞后/撕裂”，**未修复**，原因与实测方法见
  [notes/render-edge-lag.md](notes/render-edge-lag.md) 与 [ROADMAP.md](ROADMAP.md)。
- `data/tile-names.json` 的中英文名称来自游戏内嵌语言资源（版权灰区，仅作显示用），
  见 [ROADMAP.md](ROADMAP.md#四已知问题--已知-bug)。

## 参与

这是一个原型，欢迎任何人接着改：

- 先看 [ROADMAP.md](ROADMAP.md)：**已完成 / 计划中（含前提）/ 明确不做（含原因）/ 已知问题** 都写在那儿
- 提 Issue：报 bug 请附上游戏版本、报错日志、复现步骤
- 提 PR：改兼容层（`tool/src/Compat.cs`）最值钱，游戏版本一变这里就要动
- 有新蓝图格式 / 功能想法，开讨论

## 免责

- 与 Re-Logic / 泰拉瑞亚官方无关
- 修改 `Terraria.exe` 属于非官方手段。**联机打印默认开启，但请自己判断要不要在这种场合用**：
  在公共或他人服务器上使用可能被管理员视为自动建造外挂（被踢或封禁），也能被用来往他人建筑里刷方块，
  **风险自负**；想关掉就把 `ProjectionMod.json` 的 `allowMultiplayerPrint` 写成 `false`
  （见上面「联机打印（试验性，未实机验证）」，那条路还没实机验证过）
- 请自行判断使用场景，风险自担

## 灵感来源

本项目受 Minecraft 生态中「投影 / 蓝图」类模组（如 Litematica、Schematica 等）的**思路启发**——
把设计图以半透明形式叠到世界里，照着它施工。向这些项目及其作者致意。

需要说明的是：本项目的代码、资源与实现**完全独立**完成，没有使用上述任何项目的代码或素材，
与它们也没有任何隶属或授权关系。泰拉瑞亚原版并没有这套功能，这里的实现是为泰拉瑞亚重新设计的。

如有作者认为此处表述不妥，欢迎开 Issue 联系，我们会调整。

## License

MIT

本项目及 `release/` 发布包里随附的第三方组件（**Lib.Harmony**、**Mono.Cecil** 等）遵循各自的许可证，
版权声明与许可证全文见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
其中**微软 XNA Framework 4.0 不随本仓库分发**，编译前需自行安装或从游戏目录复制（见「构建」章节）。

---

## 蓝图编辑器（可视化）

发布包里带一个单文件网页编辑器 蓝图编辑器.html：

- **双击用浏览器打开即可**，不需要联网、不需要安装任何东西（画面和脚本全在内置）
- 把 .bp 蓝图拖进去就能看：方块按类型着色、**斜坡画对角三角**、半砖画下半块、墙用斜纹、电线四色、促动器、油漆都能单独开关
- 能直接编辑：画笔 / 橡皮 / 吸管、笔刷 1×1 / 3×3 / 5×5、逐格设斜坡 0-4、四色电线、漆
- **泥土（TileID 0）能画了**：「当前属性」里 `方块` 填 `0`（或点调色板的「土块」）即可；
  想只放墙不放方块就把「有方块」勾掉。这条依赖 `.bp` 的第 13 列，见下
- **材质替换**：石头 → 大理石 这种规则可以存成映射表，也可以「点画布取源 → 一键替换全图」，先预览再应用，Ctrl+Z 能撤销
- 保存出来的 .bp 与游戏完全兼容（12 列格式，列序不变；**只有泥土行会多一个第 13 列 `,1`**）

> 格式扩展规则与兼容性见 [notes/bp-format-dirt.md](notes/bp-format-dirt.md)：
> 第 13 列 `hasTile` 表示“本行 `type` 是真实方块（`0` 即泥土）”，缺省时沿用老语义
> （`type=0` = 没有方块）。4 / 6 / 12 / 13 列都能读，不含泥土的蓝图保存后与旧版逐字节相同。

> 编辑器的源码、自测脚本在项目仓库 `editor/` 目录（`editor/_selftest/format-dirt-test.ps1` 是泥土/兼容测试）。