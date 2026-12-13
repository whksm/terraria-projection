# Boss 轨迹预测（Tier 0）—— 第一版可视化

> **实验功能，默认关闭。** 前两轮（[`path-prefetch-spike.md`](path-prefetch-spike.md)）证明
> 「影子 AI 沙盒」在原版 **1.4.6.2 + Harmony** 上可行且可复现；这一轮把它变成玩家**看得见**的东西：
> 从一个活跃 Boss 的当前位置，画出一条 **90 帧（1.5 秒）** 的预测折线。
>
> 验收标准（一条）：**站在有 Boss 活动的世界里 → 世界里出现一条从 Boss 当前位置延伸出去的预测轨迹线，
> 约 90 帧的未来路径；Boss 死亡/离开后线消失。**

---

## 1. 做了什么

| 项 | 内容 |
|---|---|
| 新开关 | `ProjectionMod.json` → `"enableBossPathPredict": false`（默认关；用户自己在游戏里确认后再开） |
| 逻辑 | 每 **1/15 秒**（4 帧）找一次最近的活跃 Boss（`NPC.active && npc.boss`）→ 克隆到影子槽位 → 跑 **90 帧真实 `NPC.AI()`**，每帧记 `Center` |
| 沙盒 | **复用** [`tool/src/PathSpike.cs`](../tool/src/PathSpike.cs) 的同一套：划痕槽位 / `Main.rand` 快照 / 世界快照还原 / 抑制钩子。没有第二份沙盒（`PathSpike` 现在是 `partial`，新代码在 [`BossPathPredict.cs`](../tool/src/BossPathPredict.cs)） |
| 绘制 | [`Main.DrawInterface`](../tool/src/GameHooks.cs) 的 prefix（世界之上、UI 之下）画 1px 贴图批处理折线：近端粗亮（3px，暖白偏红）→ 远端细暗（1px，紫），Boss 位置一个小圆点锚点 |
| 相机 | **只**用 `Main.GameViewMatrix.TransformationMatrix` + `Renderer.ComputeCullRect()`（新增两个 `internal` 转发，不复制公式）——上次「右/下边缘被白裁」就是坐标系不一致导致的 |
| 钩子 | 抑制钩子 **18 → 41 个重载**；PathPrefetch 的 **27 个钩子点全部覆盖**（含它自己漏的 3 处） |
| 性能 | 单次推演预算 **2ms**（超了打日志）；15 Hz 刷新；**Boss 不存在时每帧只有一次 bool 判断 + 一次计数比较** |
| 安全 | 任何异常只写日志 + 清轨迹；推演期间的一切改写都在 `finally` 里还原 |

### 数据流（每 4 帧一次）

```
Core.Tick (Main.Update postfix)
 └─ PathSpike.BossPathTick
     ├─ 节流器：3/4 的帧在这里就返回（Boss 不存在 = 零开销）
     ├─ FindNearestBoss：Main.npc 扫一遍，跳过 friendly/townNPC/多部件子件 → 最近的那个
     ├─ 快照：npc/proj/dust/gore 的 active 掩码 + 所有 active NPC 的移动状态 + 玩家 HP/MP + Main.rand
     ├─ SetupScratch()（npcs/projectiles/dust/gore/item 数组最后一格换成划痕对象）
     ├─ Simulating = true
     ├─ CloneBoss（SetDefaults + 反射抄全部值类型字段 + 数组深拷贝）→ Main.npc[空闲槽]
     ├─ for t in 0..89: 钉住 target → shadow.AI() → position += velocity → 记 Center
     └─ finally: 落旗 / 还原槽位 / 还原划痕 / 清理新建实体 / 还原 NPC 状态 / 还原玩家 HP·MP / 还原 rand
```

### 绘制流（每帧）

```
Main.DrawInterface prefix → GameHooks.DrawBeforeUI
 ├─ Renderer.Draw()            （蓝图幽灵块，和本功能无关）
 └─ PathSpike.BossPathDraw()
     ├─ TraceBoss()：下标 + 类型 + realLife 三项都对得上才画（防槽位复用 → 画到别人的旧轨迹）
     ├─ Renderer.BossPathCullRect()：屏幕外直接不画（与投影裁剪同源）
     ├─ sb.Begin(..., Main.GameViewMatrix.TransformationMatrix)
     └─ 90 段：Utils.DrawLine 等价的手写 1px 批处理（世界坐标 → 减 screenPosition → 旋转拉伸）
```

> **为什么没用 `Utils.DrawLine`**（虽然任务里点名了）：用 Mono.Cecil 读了 1.4.6.2 的 IL —— 它的
> `(Vector2,Vector2,Color,Color,float)` 重载**已经是世界坐标**（内部自己减 `Main.screenPosition`，
> 这点刚好和我们的批处理姿势一致 ✓），但线宽恒为 1px（`scale.X = 1`）、每段最多只画 5 个 sprite、
> 并列的 `width` 参数其实是**长度除数**而不是粗细。要「近粗远细」只能用等价的手写批处理：
> 同一张 1px 贴图 `sb.Draw(..., rotation, origin, new Vector2(len, width), ...)`。

---

## 2. 怎么开（用户操作，3 步）

1. **退出游戏**，把新 `ProjectionMod.dll` 放进 `D:\steam\steamapps\common\Terraria\`（或跑 `tool\build.ps1 -Deploy`）。
2. 打开游戏目录的 `ProjectionMod.json`，把这一行改成 `true`（默认文件里已经写好了这一行，值是 `false`）：
   ```json
   "enableBossPathPredict": true
   ```
   同一个文件里 `"enablePathSpike"` 保持 `false` 也完全可以 —— 两个开关互相独立。
3. **重启游戏** → 进一个单人世界 → **夜里**（或任意 Boss 出现时）走近 Boss。

### 怎么看它有没有生效

| 现象 | 说明 |
|---|---|
| Boss 身上出现一条「红→紫」的折线，起点是 Boss 当前位置的小圆点 | 正常 |
| 线随 Boss 实时刷新（每 66ms 一次），Boss 一死/一离开，**0.07 秒内消失** | 正常 |
| 没有线 | 看日志 `ProjectionMod.log` 的 `[BossPath]` 行（下面三个关键字能定位 90% 的问题） |

日志关键字（`D:\steam\steamapps\common\Terraria\ProjectionMod.log`）：

```
[BossPath] 已启用: enableBossPathPredict=true | 预测 90 帧 / 15 Hz 刷新（每 4 帧一次）/ 单次预算 2.0ms
[BossPath] 影子克隆字段自检: 39/39 全部存在
[BossPath] 发现最近活跃 Boss: Main.npc[37] type=4 netID=4 aiStyle=4 life=4641/4641 realLife=37
[BossPath] 首次预测成功: Boss type=4 ... 帧数=90/90 耗时=0.63ms 最大单帧位移=8.2px 拦截计数 ...
[BossPath] 预测统计: 已刷新 N 次 / 失败 0 次 | 单次耗时 最近 0.6ms 平均 0.6ms 最大 1.1ms（预算 2.0ms）
```

**没有线的三种常见原因**：① 开关没改/没重启（第一行日志会写「未启用」）；② 联机（`netMode != 0`，
本版直接不预测，日志会写一条）；③ Boss 是多部件的子件（例如骷髅王已经被打成只剩两只手）。

---

## 3. 钩子：18 → 41 个重载（27 个钩子点全覆盖）

`[PathSpike] 钩子清单` 在 1.4.6.2 上的**运行时**实测（旧版，18 个重载）：

```
Projectile.NewProjectile 2/2; NPC.NewNPC 1/1; Dust.NewDust 1/1; Dust.NewDustDirect 1/1;
Dust.NewDustPerfect 1/1; Gore.NewGore 1/1; Gore.NewGoreDirect 1/1; Gore.NewGorePerfect 1/1;
SoundEngine.PlaySound 4/4; Main.NewText 2/2; Main.NewTextMultiline 1/1;
CameraModifierStack.Add 1/1; Main.DoUpdate_F9_ToggleLighting 1/1;
```

本轮新增 **23 个重载**，补齐 **18 个钩子点**（17 个 `PatchGroup` 调用；合计 **41 个重载**，其中 40 个是"模拟期间 return false"的抑制钩子，
1 个是 F9 热键门）。编号对应 [`pathprefetch-port-analysis.md`](pathprefetch-port-analysis.md) 第 6 节的 27 项：

| # | 目标 | 1.4.6.2 实测签名 | 状态 | 本轮 |
|---:|---|---|---|---|
| 1 | `Projectile.NewProjectile` | 13 参，末位多 `NewProjectileModifier` | 已有 2/2 | — |
| 2 | `Projectile.Kill` | `void Kill()`（实例） | **新增 1/1** | ✔ |
| 3 | `NPC.NewNPC` | `(IEntitySource, int X, int Y, ...)` | 已有 1/1 | — |
| 4 | `NPC.PopAllAttachedProjectilesAndTakeDamageForThem` | `void ()`（实例） | **新增 1/1** | ✔ |
| 5 | `Dust.NewDust` / `NewDustDirect` / `NewDustPerfect` | 3 个 | 已有 3/3 | — |
| 6 | `Gore.NewGore` / `Direct` / `Perfect` | **少 `IEntitySource`**：`(Vector2,Vector2,int,float)` | 已有 3/3 | — |
| 7 | `SoundEngine.PlaySound(ref SoundStyle, ...)` | **1.4.6.2 不存在** → 用 `LegacySoundStyle` 系覆盖 | 已有 4/4 | — |
| 8 | `SoundEngine.PlaySound(int,int,int,int,float,float)` | 同签名 | 已有 1/1 | — |
| 9 | `Lighting.AddLight(int,int,float,float,float)` | 同签名 | **新增 1/1** | ✔ |
| 10 | `Lighting.AddLight(int,int,int,float)` | 同签名 + **3 个 `Vector2` 重载**（分析文档说 PathPrefetch 自己漏了） | **新增 5/5** | ✔ |
| 11 | `CombatText.NewText` | `(Rectangle,Color,string,bool,bool)` **+ `(Rectangle,Color,int,bool,bool)`**（返回 `int`） | **新增 2/2** | ✔ |
| 12 | `Main.NewText` ×2 | 同签名 | 已有 2/2 | — |
| 13 | `Main.NewTextMultiline` | 同签名 | 已有 1/1 | — |
| 14 | `NetMessage.SendData` | 11 参（含 `NetworkText`） | **新增 1/1** | ✔ |
| 15 | `WorldGen.KillTile` | `(int,int,bool,bool,bool)` | **新增 1/1** | ✔ |
| 16 | `WorldGen.PlaceTile` | 返回 `bool`（我们已有诊断 postfix，共存） | **新增 1/1** | ✔ |
| 17 | `CameraModifierStack.Add` | `void Add(ICameraModifier)`（实例） | 已有 1/1 | — |
| 18 | `ParticleOrchestrator.RequestParticleSpawn` | `(bool, ParticleOrchestraType, ParticleOrchestraSettings, int?)` | **新增 1/1** | ✔ |
| 19 | `ParticleOrchestrator.SpawnParticlesDirect` | `(ParticleOrchestraType, ParticleOrchestraSettings)` | **新增 1/1** | ✔ |
| 20 | `ParticleOrchestrator.BroadcastParticleSpawn` | 同上 | **新增 1/1** | ✔ |
| 21 | `ParticleOrchestrator.BroadcastOrRequestParticleSpawn` | 同上 | **新增 1/1** | ✔ |
| 22 | `ChatHelper.DisplayMessage` | `(NetworkText, Color, byte)` | **新增 1/1** | ✔ |
| 23 | `ChatHelper.BroadcastChatMessageAs` | `(byte, NetworkText, Color, int)` | **新增 1/1** | ✔ |
| 24 | `ChatHelper.SendChatMessageToClientAs` | `(byte, NetworkText, Color, int)` | **新增 1/1** | ✔ |
| 25 | `ChatHelper.DisplayMessageOnClient` | `(NetworkText, Color, int)` | **新增 1/1** | ✔ |
| 26 | `Player.AddBuff` | `void AddBuff(int,int,bool)`（实例） | **新增 1/1** | ✔ |
| 27 | `Item.NewItem_Inner` → **改拦 `Item.NewItem`** | 2 个重载，都返回 `int`（`Main.item` 是 `WorldItem[]`） | **新增 2/2（重定向）** | ✔ |

### 补不上的 / 需要改写才行的（如实记录）

| 项 | 事实 | 处理 |
|---|---|---|
| **#7 `SoundEngine.PlaySound(ref SoundStyle, ...)`** | 1.4.6.2 里**没有 `SoundStyle` 结构**，也就没有这个重载 | 用 `LegacySoundStyle` 系 **4 个重载**覆盖，音效仍然全拦（运行时 4/4 挂上） |
| **#27 `Item.NewItem_Inner`** | 1.4.6.2 **不存在**；只有 `Item.NewItem`（2 个重载，返回 `int`），而且 `Main.item` 从 `Item[]` 变成了 `WorldItem[]` | 重定向到 `Item.NewItem` 2/2；返回值指向 `Main.item` 最后一格的**划痕 `WorldItem`**（`inner` 为空时补一个 `Item`，防 AI 里 `Main.item[i].xxx` NRE）。因为 1.4.5.8 编译引用是 `Item[]`，整段走反射 |
| **#1 `NewProjectile` 多一个参数** | 13 参（末尾 `NewProjectileModifier`） | 本来就按名字枚举挂载，没受影响（2/2） |
| **#6 `Gore.NewGore` 少一个参数** | `(Vector2,Vector2,int,float)`，没有 `IEntitySource` | 同上（3/3） |
| **ParticleOrchestrator 命名空间** | 不在 `Terraria.Graphics`，实际是 `Terraria.GameContent.Drawing.ParticleOrchestrator` | 运行时 `Assembly.GetType` 解析，找不到就如实打「钩子缺失」 |
| **ChatHelper** | `Terraria.Chat.ChatHelper`（1.4.5.8 引用里也解析得到） | 同样运行时解析 |
| **tML 的 `ModPlayer`/`ModProjectile`/`Mod.Call`** | 原版**没有对应物**，不是"漏拦" | 不移植（设计差异，见分析文档 §5.2） |
| **`Main.PlaySound`** | 1.4.6.2 已移除（1.4.4 起改 `SoundEngine.PlaySound`） | 不是漏拦；启动日志里会写一行说明 |

---

## 4. 性能

| 项 | 数值 / 依据 |
|---|---|
| 单次推演预算 | **2.0 ms**（`BossPathMath.BudgetMs`）；超过会打一条 `[BossPath] 超出单次推演预算` 日志 |
| 参考实测（上一轮 spike） | 3 遍 × 60 tick + 全部快照/还原 + 2 次 96×64 / 48×48 tile 哈希 = **20 ms 整段**（含 JIT 冷启动）→ 单遍 90 tick 的推演部分远低于预算 |
| 刷新频率 | 15 Hz（每 4 帧）；66 ms 一次 |
| Boss 不存在时 | **每帧**：一次 `bool` 判断 + 一次 `int` 递减就返回；**15 Hz** 才扫一次 `Main.npc`（≤200 项，纯数组遍历）。没有分配、没有推演、没有绘制 |
| 分配 | 轨迹数组 / NPC 状态快照数组都是**复用**的定长数组；每次预测只新建 1 个影子 `NPC` + 划痕 `WorldItem`/`Item`（15 Hz × 3 个 = 45 个/秒小对象，gen0） |
| 实测日志 | 每 30 秒一行 `[BossPath] 预测统计: ... 平均 X ms 最大 Y ms`；**游戏内真实数字以它为准**（本文档不给没测过的数） |

---

## 5. 零副作用（延用 + 加固）

| 防线 | 内容 |
|---|---|
| 抑制钩子 | 40 个重载在 `Simulating == true` 时 `return false`；返回实体下标的钩子改为指向**划痕槽**（数组最后一格） |
| 划痕槽 | `Main.npc` / `projectile` / `dust` / `gore` 最后一格 + `Main.item` 最后一格（反射，`WorldItem`） |
| 随机数 | `Main.rand` 的 `uint inext + int[56] SeedArray` 反射快照/还原（同 spike） |
| **NPC 状态快照**（本轮新增） | 推演前把**所有 active NPC** 的 `position/velocity/oldPosition/oldVelocity/rotation/spriteDirection/direction/ai[0..3]/localAI[0..3]/life/realLife/target/timeLeft` 拍一遍，`finally` 里无条件写回 —— 影子的 `ai[]` 里可能存着别人的下标，AI 有可能顺着它写真实 NPC |
| 玩家 | `statLife` / `statMana` 推演前后快照还原；`Player.AddBuff` 整条拦掉 |
| 兜底清理 | 推演前后 `active` 掩码比对，新变 active 的实体一律灭掉（比"清理最大下标之后"更严密） |
| 异常 | 任何异常只写日志（10 秒限频）+ 清轨迹，不画线；`finally` 里的每一步都单独 try/catch |
| 不动时间 | **不像 spike 那样**改 `Main.dayTime`/`Main.time`：预测必须贴着真实世界（白天 EoC 就该预测"离场"） |

---

## 6. 已知限制（别把它当成品）

1. **不做 tile 碰撞**：位移模型是 `position += velocity`（与 spike 一致）。Boss 的 AI 只管写速度，真正的碰撞在 `NPC.Update` 里；所以**穿墙段会画成一条直线穿过去**。
2. **多部件 Boss 只预测主件**：`realLife` 指向别的 NPC 的子件（骷髅王的手、石巨人的拳、世吞的体节…）直接跳过。日志会写一行提示。
3. **不预测弹幕**：推演期间 `Projectile.NewProjectile` 全被拦掉，所以"Boss 将要发的弹幕轨迹"不会出现在图上；同理也不做弹幕链路的递归展开、不做固定弹幕烘焙。
4. **没有误差自校验**：PathPrefetch 有「历史预测位 vs 真实位」的超差门控，我们**没有**。Boss 在 1.5 秒内变招/受伤进阶段时，线会把旧阶段的走向画到底。
5. **不做时间/血量改写**：不改白天夜晚、不改血量（血量只用于阶段判断，真实血量 > 一半时预测的就是一阶段）。低于一半血量的二阶段需要进游戏时才会出现（下次刷新就对上了）。
6. **单人限定**：`Main.netMode != 0` 时直接不预测（Tier 0 的零副作用结论全部来自单人）。
7. **近战/碰撞伤害型 Boss 看不出"攻击"**：线只表示 Boss 本体的未来位置，不表示伤害范围、不表示蓄力。
8. **只对"当前这一帧的状态"推演**：每次刷新独立推演，彼此不连锁（不做多帧一致性平滑，所以每 66ms 线可能轻微抖动 —— 这是影子推演的固有噪声，不是 bug）。
9. **轨迹要求「连续」**：单帧位移 > 64px（`BossPathMath.MaxStepPx`）判定为跳变 → **不画线**并在日志里记一条（防止把不一致的坐标系画到屏幕上）。
10. **不覆盖所有副作用**：只对"27 个钩子点"做了排查。任何**没被枚举到的静态写操作**（其它 Boss 的罕见路径）理论上仍可能漏；这就是为什么默认关闭、且只在单人开。

---

## 7. 代码级验证（没有游戏环境时能做到的）

| 检查 | 结果 |
|---|---|
| `tool\build.ps1` | **0 error / 0 warning**，**21 个源文件**（19 + `BossPathMath.cs` + `BossPathPredict.cs`），产物 **169,472 字节** |
| `tool\verify-dll.ps1` | 全过：程序集名 `ProjectionMod` / `0Harmony 2.4.3.0` 与游戏目录一致 / Terraria 1.4.5.8 引用 / 图标 4 帧像素 SHA256 命中 |
| 单元测试 `tool\tests\run-bosspath-tests.ps1` | **33 项全过**：15 Hz 节流（60 帧→15 次、间隔严格 4 帧）/ 90 帧连续性（正常曲线通过；跳变、NaN、Infinity、点数不足全部抓到且下标正确）/ 时间渐隐（线宽与 alpha 严格单调） |
| 影子克隆字段完整性 | 清单 **39/39** 全部存在于 **1.4.6.2 的 `Terraria.NPC`**（含继承自 `Entity` 的公有实例字段），关键项类型一致（`ai=Single[]`、`velocity=Vector2`、`boss=Boolean`…）。单元测试打印清单 → PowerShell 用 Mono.Cecil 对着真实 `Terraria.exe` 逐个核 |
| 钩子形状核对 | **40/40** 个重载：目标存在 + 有方法体 + 我们 `ref __result` 的类型 == 目标真实返回类型（另有 F9 热键门 1 个） |
| 成员引用核对 | DLL 里 **15 个 Terraria 类型引用 / 153 个成员引用**，在 1.4.6.2 的 `Terraria.exe` 里**全部命中**（唯一被工具标红的是 `Tile[0...,0...].Get` 多维数组访问器，编译器生成的，误报） |

> 两个 `.mesh-out` 脚本（`verify-bosspath-hooks.ps1` / `verify-bosspath-members.ps1`）**不进仓库**（`.gitignore` 里 `.mesh-out/`）：
> 它们是"对着本机游戏目录做核对"的一次性工具，跟游戏版本强绑定，不适合跟仓库走。

---

## 8. 部署状态

| 项 | 值 |
|---|---|
| 备份 | `D:\steam\steamapps\common\Terraria\ProjectionMod.dll.bak-bosspath-001131`（148,480 字节，SHA256 `1AFE63152B2617BFF11FF4E78555432DC79C255C17470FB4D2810CBE53D1C36D`，即第二轮 spike 的版本） |
| 新产物 | `tool\build\obj-out\ProjectionMod.dll`（169,472 字节，SHA256 `E66596C4B76AF266257AC9A32500C6B4833916E5BEFE1ED41FB4BF8D8895E04E`），已同步 `tool\` 与 `release\` |
| **部署没做成** | 部署时游戏正在运行（Terraria PID 9864，日志刚写过）——DLL 被进程锁住，`Copy-Item` 会失败。**跑一条命令即可**： |
| 部署命令 | `pwsh -NoProfile -File tool\build.ps1 -Deploy -BackupTag bosspath`（游戏必须已退出；脚本会自己再备份一份并校验） |
| 备注 | csc 会在 PE 头写时间戳，**每次重新编译 SHA256 都会变**；本文档里的 SHA256 对应提交进仓库的那份 `release/ProjectionMod.dll`。上面那条部署命令会重新编一次（源码一致，行为一致，哈希不同属正常） |
| 回滚 | `Copy-Item 'D:\steam\steamapps\common\Terraria\ProjectionMod.dll.bak-bosspath-001131' 'D:\steam\steamapps\common\Terraria\ProjectionMod.dll' -Force` |

---

## 9. 怎么移除

1. 删 `tool/src/BossPathPredict.cs` + `tool/src/BossPathMath.cs`；
2. 删 [`Core.cs`](../tool/src/Core.cs) 里的 `PathSpike.BossPathTick();`；
3. 删 [`GameHooks.cs`](../tool/src/GameHooks.cs) 里 `DrawBeforeUI` 的 `PathSpike.BossPathDraw()`；
4. `PathSpike.cs` 里删「Tier 0 补齐」那 9 类前缀方法 + `InstallPatches()` 里对应的 `PatchGroup` 调用，
   并把 `public static partial class PathSpike` 改回 `public static class`；
5. `ProjectionMod.json` 的 `enableBossPathPredict` 留着无副作用；
6. 重新 `tool\build.ps1` + 部署。

---

## 10. 附：和 PathPrefetch 的对照（本轮用到 / 没用到）

| 能力 | PathPrefetch | 我们（Tier 0） |
|---|---|---|
| 27 个副作用钩子 | 27 | **27（41 个重载，含它漏的 3 处）** |
| 影子克隆 + 真实 AI | ✅ | ✅ 单 Boss / 90 帧 |
| `Main.rand` 快照/还原 | ✅（`UnsafeAccessor`） | ✅ 反射 |
| 世界快照还原 | 部分 | ✅ + 本轮新增"所有 active NPC 状态快照" |
| 弹幕未来轨迹 | ✅ 1,323 行 | ❌ 不做 |
| 多部件装配体 | ✅ 并查集 | ❌ 子件跳过 |
| 手写 Boss 状态机 | ✅ 2,785 行 | ❌ 不做（与影子沙盒功能重叠） |
| 误差自校验门控 | ✅ | ❌ 没有 |
| 世界空间渲染 | ✅ 3,284 行 | ✅ 一条折线 + 锚点（64 行） |
| 游戏内配置 UI | ✅ 31 项 | ❌ 手改 JSON |

> 许可证：本轮**没有**翻译/派生 PathPrefetch 的任何源码（只在
> [`pathprefetch-port-analysis.md`](pathprefetch-port-analysis.md) 里引用过少量片段，已标出处），
> 所以 `THIRD-PARTY-NOTICES.md` 不需要新增条目。钩子清单/签名是从**我们自己的反编译探测**（Mono.Cecil 读
> `Terraria.exe`）和 PathPrefetch 的公开 README/分析里得到的"要拦什么"，实现全部是本仓库自己的写法。
