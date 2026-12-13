# 影子 AI 沙盒 spike（PathSpike）—— 1.4.6.2 技术验证

> 这是**独立实验**，不是投影 mod 的功能。默认关闭；整份实现只在
> `tool/src/PathSpike.cs` 一个文件里，外加两行调用；删掉这三处就能完全移除。
>
> **后续（Tier 0）**：同一个沙盒已经扩展成「Boss 轨迹预测的第一版可视化」
> （`PathSpike` 改成 `partial`，新代码在 `tool/src/BossPathPredict.cs`，抑制钩子 18 → 41 个重载），
> 见 [`boss-path-predict.md`](boss-path-predict.md)。本文档记录的是 spike 两轮的环境与结论，保持不变。

## 一句话

按一次 `Ctrl + Shift + F9`，克隆一个克苏鲁之眼（NPC 4），临时改成**午夜**、放到**玩家附近 50 格**，
跑 60 个 tick 的**真实 `NPC.AI()`**，然后：
把 60 tick 连跑两遍**逐 tick 逐比特**比对（确定性）、再换一份 `Main.rand` 快照跑第三遍，
最后检查「是否朝玩家靠近 / 最大速度 / `ai[]` 是否变化 / 有没有瞬移」，
并把 `Main.dayTime`、`Main.time`、`Main.rand`、npc 槽位、模拟期间冒出来的
projectile/npc/dust/gore 全部还原。

参照 tModLoader 的 [PathPrefetch](https://github.com/dyx3364738934-dev/Terraria-PathPrefetch)。
它验证的是同一件事：**原版 1.4.6.2 能不能在主线程里跑真实 AI 得到未来轨迹，而世界不动**。

---

# 第一轮（2026-12-13）：能跑

| 结论 | 证据 |
|------|------|
| 影子沙盒跑通 | 60 tick 真实 `NPC.AI()`，7 项零副作用全 PASS（projectile/npc/dust/gore 活动数、玩家周围+影子周围 tile 哈希、玩家 HP、`Main.rand` 还原后读回一致） |
| 18/18 抑制钩子 | Harmony 按名字枚举运行时重载挂载；`Main.PlaySound` 在 1.4.6.2 已移除（音效走 `SoundEngine.PlaySound`，4 个重载全拦） |
| **但轨迹退化** | `ai[0..3]` 全程 0，60 tick 只位移 4.6 格，速度 `(0, -0.04·t)` —— 这是**白天离场分支**，不是 bug |

反编译定位（`Terraria.exe` 1.4.6.2，`NPC.AI()` 的 `aiStyle == 4` 块）：

```csharp
if (Main.rand.Next(5) == 0) { ... Dust.NewDust(...) }      // 唯一的 rand 消耗
reflectsProjectiles = false;
if (Main.IsItDay() || dead)
{
    velocity.Y -= 0.04f;
    EncourageDespawn(10);
    return;                                                 // ← 第一轮走的就是这里
}
```

而 `Main.IsItDay()` 的实现就是 `return dayTime;`（`remixWorld` 时为 false）。
所以「夜里跑」只需要临时把 `Main.dayTime` 置 false。

---

# 第二轮（2026-12-14）：跑得对

## A. 有意义的模拟条件

1. 快照 `Main.dayTime` / `Main.time`，临时改写为 `false` / `0.0`（午夜）→ EoC 进攻击分支；
2. 影子放到玩家**同一行水平偏移 50 格**（世界边界会钳制，日志写实际距离），
   `shadow.target = Main.myPlayer`，**每 tick 在 `AI()` 之前强制写回**，并统计「AI 内部改写 target 被钉回」的次数；
3. 跑 60 tick，每 tick 记 `pos`/`vel`/`ai[0..3]`/`rotation`/到玩家距离，然后按 `position += velocity` 积分
   （不做 tile 碰撞，轨迹是"理想飞行"）；
4. `finally` 里还原 `Main.dayTime`/`Main.time`，并重新校验：world 的 tile 哈希 / 玩家 HP /
   projectile·npc·dust·gore 活动数 / `Main.rand` 与基线一致 —— **这条 FAIL 就整体 FAIL**；
5. 若改写 `Main.dayTime` 后 `AI()` 抛异常，**立刻放弃这条路**，日志里如实写「放弃夜间改写路线」并把世界还原。

## B. 确定性检验（最有价值）

* **B1 同一份 rand 快照连跑两遍**：每遍开头都把 `Main.rand` 重新注入同一份快照（`SetDefaults` 前后各注入一次，
  把"造影子"消耗的随机数也抹平），逐 tick **逐比特**（`BitConverter.ToInt32(BitConverter.GetBytes(f))`）比较
  `pos`/`vel`/`ai[0..3]`/`rotation`，并比较两遍的 rand 末态。不一致 = 沙盒存在未受控全局状态 → 直接否定"1:1 预测"前提。
* **B2 另一份 rand 快照**：把 B1 的快照还原后**前进 137 次**再拍一份，跑第三遍，看轨迹是否变化、rand 末态是否变化。

> B2 的**如实解释**：EoC 的 `aiStyle==4` 在阶段 1（`ai[0]==0`，满血 60 tick 内到不了阶段 2）里只用
> `Main.rand.Next(5)` 决定「这一 tick 要不要冒一颗 dust」，而 dust 被钩子拦掉了 —— 所以**轨迹本来就与 rand 无关**，
> 第三遍轨迹应当与第一遍相同。这**不是失败**；「随机被隔离、不是被固定成常数」的证据是：
> ① 每遍模拟都真的消耗了随机数（rand 末态 ≠ 起始）；
> ② 两遍同快照的 rand 末态**逐比特相同**（消耗次数与序列一致，可回放）；
> ③ 换一份快照后 rand 末态**变了**（说明 AI 读的是注入的那条随机流，不是写死的常数）。

## C. 合理性检查（代替实战对比）

| 检查 | 判定 | 日志 |
|------|------|------|
| 朝玩家靠近 | 最终距离 < 初始距离（>1px）**或** 速度·指向玩家 的平均点积 > 0 | 初始/最终距离、Δ、平均点积 |
| 最大速度 | `(1, 60)` px/tick 之外判可疑（参考：EoC 冲刺 8~20） | 数值 + 出现在第几 tick |
| `ai[]` 变化 | 任一 `ai[i]` 与初始不同（不再全 0）→ 攻击分支生效 | 四个分量 初始→末值 |
| 瞬移 | `AI()` **自己**直接挪 `position` > 64px 而速度 < 8 → 记一次 | 次数 + 最后一次的 tick |

## 日志格式

每个子检验一条 `[PathSpike]` 段，末行给 `PASS`/`FAIL` + 原因。轨迹不打 60 行：**t0、每 5 tick、最后一 tick**。

```
[PathSpike] ===== 影子 AI 沙盒实验（第二轮：预测质量检验）=====
[PathSpike] 前置: 世界中=是 单人=是(netMode=0, dedServ=False) 玩家#0 位置格=(5862,1361) HP=316/410 游戏时间 dayTime=True time=...
[PathSpike] 基线: projectile活动=2 npc活动=37 dust活动=71 gore活动=0 玩家HP=316
[PathSpike] Main.rand: 快照 S1 成功 inext=37 seedHash=0x...
[PathSpike] 影子: NPC#4(克苏鲁之眼) 槽位=37 落点=(...) 距玩家=50.0 格（要求 40~60 格）aiStyle=4 life=4641/4641
[PathSpike] --- 检验 A：有意义的模拟条件（夜间 + 玩家附近 + target 钉住）+ finally 还原 ---
[PathSpike] A: 时间改写 Main.dayTime=True→False  Main.time=...→0（午夜）→ 已生效
[PathSpike] A: run#1 target=玩家#0；AI 内部改写 target 被钉回 0 次；tick=60/60
[PathSpike] A: 轨迹 t0: pos=(...) vel=(0.00,0.00) ai=[0,0,0,0] 距玩家=50.0格
[PathSpike] A: 轨迹 t5: ... / t10 / ... / t55 / t59
[PathSpike] A: run#1 拦截计数 NewProjectile=0 NewNPC=0 Dust=N Gore=0 音效=N 文本=0 震动=0
[PathSpike] A: 还原 Main.dayTime=已还原（True→True）  Main.time=已还原（...→...）
[PathSpike] A: 世界零副作用 projectile 2→2 | npc 37→37 | dust 71→71 | gore 0→0 | HP 316→316 | tile哈希 玩家一致/影子一致 | rand 已还原
[PathSpike] A: PASS（夜间攻击分支生效；run#1 60/60 tick 真实 AI；dayTime/time/rand/槽位全部还原；世界零副作用）
[PathSpike] --- 检验 B：确定性（同一 rand 快照连跑两遍，逐 tick 逐比特比较）---
[PathSpike] B: run#1 起 ine... → 末 ine...
[PathSpike] B: run#2 起 ine... → 末 ine...
[PathSpike] B: 逐 tick 比较 60/60 tick：pos=逐比特相等 vel=逐比特相等 ai=逐比特相等 rotation=逐比特相等
[PathSpike] B: 两遍的 rand 起始快照相同、末态相同=是（随机数消耗一致）
[PathSpike] B: run#3 起 ... （S1 前进 137 次，与 run#1 不同）→ 末 ...
[PathSpike] B: run#3 轨迹与 run#1 逐比特相同；rand 末态与 run#1 不同
[PathSpike] B: PASS（...）
[PathSpike] --- 检验 C：合理性（代替实战对比）---
[PathSpike] C: 靠近玩家 初始距离=50.0 格 → 最终=... 格（Δ=...）；速度·指向玩家 平均点积=... → 朝玩家靠近
[PathSpike] C: 最大速度=... px/tick（第 N tick）；参考 EoC 冲刺 8~20，可疑区间 <1 或 >60 → 合理
[PathSpike] C: ai[] 变化 ai[0] 0.00→0.00 | ai[1] 0.00→0.00 | ai[2] 1.00→60.00 | ai[3] 0.00→0.00 → 已不再全 0
[PathSpike] C: 瞬移检查 ... 次数=0 → 无瞬移
[PathSpike] C: 轨迹统计 tick=60/60 起点=(...) 终点=(...) 总位移=...
[PathSpike] C: PASS（...）
[PathSpike] 结论: PASS（A 夜间 60 tick 真实 AI + B 逐 tick 逐比特一致 + C 合理；世界零副作用；耗时 N ms）
```

`FAIL` 时最后一行直接写失败项；另外还有一行 `分项: A=... B=... C=...`，方便一眼定位是哪一段挂了。

## 常见 FAIL 及含义

| 失败项 | 可能原因 |
|--------|----------|
| `A: 时间改写 失败` | 1.4.6.2 里 `Main.dayTime`/`Main.time` 不再是可写静态字段（游戏更新）→ 放弃夜间路线，把日志发回来 |
| `A: ai[] 全程等于初始值（仍是离场分支）` | 夜间改写没生效，或 `Main.IsItDay()` 逻辑变了（例如 remixWorld 世界） |
| `A: 世界零副作用 ... 不一致` | 有创建路径没被拦住、快照兜底也没清干净；或对比期间别的东西动了数组。看拦截计数/新建清理 |
| `A: Main.dayTime/time 未还原` | 还原写入被异常打断（理论上不该发生）；世界时间可能停在午夜，**重要发现**，发日志 |
| `B: 两遍轨迹不一致` | 沙盒存在未受控全局状态（某个静态量/别的实体被 AI 读了又变）→ **直接否定 1:1 预测前提**，这是本轮最有价值的负面结果，务必把第一个分歧 tick 发回来 |
| `B: AI 没有消耗 Main.rand` | AI 没读 `Main.rand`（或 `Main.rand` 被替换）→ "随机被隔离"无法证实 |
| `B: 换 rand 快照后随机数末态没变` | 随机流被固定成常数（说明还原/注入逻辑没生效） |
| `C: 最大速度 落在可疑区间` | AI 数值跑飞或压根没动（<1） |
| `C: 出现瞬移` | 某个分支直接写 `position`；说明"AI 只管 velocity"的假设不成立，积分模型要改 |
| `结论: 未运行（前置不满足）` | 不在世界里 / 联机 / 主菜单。**不算跑过**，进世界后可以再按一次 |

## 热键说明（已反编译确认）

* 原版 `Shift + F9` = `Main.DoUpdate_F9_ToggleLighting`（切换光照模式，会播一个音效）。
* 所以 `Ctrl + Shift + F9` 会**顺带**触发它；本 spike 挂了一个前缀：按住 Ctrl 时压住
  这个原版分支（只在 Ctrl+Shift+F9 这个组合下），因此按热键不再切光照。
* 其它热键（NumPad0-9 / L / PgUp/PgDn / 方向键）没有冲突；本实验只在
  `enablePathSpike == true` 时才会碰到这些钩子。

---

# 实现要点（两轮共用）

## 为什么钩子不能简单 `return false`

EoC 的 AI 会把 `NPC.NewNPC` / `Dust.NewDust` 的**返回值当下标**写回数组：

```csharp
int num22 = NewNPC(...);
Main.npc[num22].velocity.X = vector3.X;   // ← 返回 0 就会改到 Main.npc[0]
int num9 = Dust.NewDust(...);
Main.dust[num9].velocity.X *= 0.5f;
```

所以拦截时：

* `int` 返回值 → `__result` 指向该数组的**最后一格**（npc 200 / projectile 1000 / dust 5999 / gore 199），
  这一格在每遍模拟前都被换成新的"划痕对象"，模拟后整格还原；
* 返回 `Dust` / `Gore` 对象的重载 → 返回划痕实例；
* `void` 或返回 `SoundEffectInstance` 的音效 → 直接跳过；
* **兜底**：模拟前记录 npc/projectile/dust/gore 的 active 快照，还原后把"新变 active"的一律灭掉并计数。

## 钩子清单（1.4.6.2 运行时逐个确认，共 13 组 18 个重载）

| 目标 | 1.4.6.2 签名 | 处理 |
|------|--------------|------|
| `Projectile.NewProjectile` ×2 | `(IEntitySource, ...)` 两种 | 拦，返回划痕 projectile 下标 |
| `NPC.NewNPC` ×1 | `(IEntitySource, int, int, int, int, float, float, float, float, int)` | 拦，返回划痕 npc 下标 |
| `Dust.NewDust` ×1 / `NewDustDirect` / `NewDustPerfect` | | 拦（int→划痕下标；对象→划痕实例） |
| `Gore.NewGore` ×1 / `NewGoreDirect` / `NewGorePerfect` | | 同上 |
| `SoundEngine.PlaySound` ×4 | `(int, Vector2, int, float)` 等 | 全拦（模拟期间静音） |
| `Main.NewText` ×2 / `NewTextMultiline` ×1 | | 拦（聊天栏不刷） |
| `CameraModifierStack.Add` ×1 | `(ICameraModifier)` | 拦（屏幕震动） |
| `Main.DoUpdate_F9_ToggleLighting` ×1 | private static | 只在按住 Ctrl 时压住原版分支 |

### 拦不住 / 没拦的（记录在案）

| 项 | 结论 |
|----|------|
| `Main.PlaySound` | **1.4.6.2 已不存在**（1.4.4 移除，改 `SoundEngine.PlaySound`），不是漏拦 |
| `Item.NewItem` / `Main.item` | **未挂**。EoC 的 `AI()` 不产生掉落；换会掉东西的 Boss 之前必须补 |
| `CombatText.NewText` | 未拦，属视觉 |
| `NetMessage.*` | 未拦；前置强制单人 `netMode==0` |
| **JIT 内联** | Harmony 对已内联的副本绕不过去；真发生由 active 快照兜底 |
| 其它静态副作用 | 没有枚举全 `Terraria` 的静态写操作。这是 spike，不是完整沙盒 |

---

# 怎么移除

1. 删 `tool/src/PathSpike.cs`
2. 删 `tool/src/GameHooks.cs` 里的 `PathSpike.Init();`
3. 删 `tool/src/Hotkeys.cs` 里的 `PathSpike.HotkeyTick();`
4. `ProjectionMod.json` 里的 `enablePathSpike` 留着无副作用
5. 重新 `tool\build.ps1` + 部署

---

# 代码级验证（没有游戏环境时能做到的）

* `tool\build.ps1`：**0 error / 0 warning**，19 个源文件（不含 `Patcher.cs`）；产物 148,480 字节
* `tool\verify-dll.ps1` 全过：程序集名 `ProjectionMod` / 0Harmony 2.4.3.0 与游戏目录一致 /
  Terraria 1.4.5.8 引用 / 图标 4 帧像素 SHA256 命中
* `Mono.Cecil` 读游戏目录 `Terraria.exe`（1.4.6.2）：13 组 **18 个重载**全部存在且有方法体
* **第二轮新增的成员引用逐个解析**（`.mesh-out/verify-pathspike2-members.ps1`，不进仓库）：
  `PathSpike` 引用的 **270 个** Terraria 成员全部能在 1.4.6.2 的 `Terraria.exe` 里找到
  （含本轮新用的 `Main.dayTime`、`Main.time`、`Entity.Center`；唯一被工具标红的是
  `Terraria.Tile[,].Get(int,int)`——多维数组下标访问器，误报）
* Harmony 2.4.3 补丁形状冒烟测试：形态（`static bool Prefix()`、`ref int __result`、
  `ref Dust/Gore __result`、实例方法）全部能挂上（`.mesh-out/hooktest/`，不进仓库）
* `tool\tests\run-multiplayer-tests.ps1`：79 项全过（默认配置里 `enablePathSpike: false` 没破坏 JSON 往返）

## 部署

```
pwsh -File tool\build.ps1 -Deploy -BackupTag pathspike2
```

* 产物 SHA256 `1AFE63152B2617BFF11FF4E78555432DC79C255C17470FB4D2810CBE53D1C36D`
* 备份：`D:\steam\steamapps\common\Terraria\ProjectionMod.dll.bak-pathspike2-235327`
* 回滚：`Copy-Item '<备份>' 'D:\steam\steamapps\common\Terraria\ProjectionMod.dll' -Force`

---

# 风险与边界

* 默认关闭；**单次**；仅单人；不改世界；只写日志文件；所有异常都 try/catch 兜住。
* `Main.dayTime`/`Main.time` 只在**同一帧内**临时改写，`finally` 立刻还原并读回校验，
  不会渲染到屏幕上，也不影响下一次 `Main.Update`。
* 影子跑在 `Main.Update` 的 postfix 里，同步 3 遍 × 60 tick，正常情况下几毫秒；
  如果游戏里出现卡顿，看日志里的 `耗时`。
* 这不是通用沙盒：只对 EoC 的 AI 路径做过逐条副作用排查。换 Boss/换实体前，
  先按"拦不住/没拦的"那张表补齐，再扩展。
