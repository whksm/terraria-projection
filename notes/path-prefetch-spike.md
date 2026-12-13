# 影子 AI 沙盒 spike（PathSpike）—— 1.4.6.2 技术验证

> 这是**独立实验**，不是投影 mod 的功能。默认关闭；整份实现只在
> `tool/src/PathSpike.cs` 一个文件里，外加两行调用；删掉这三处就能完全移除。

## 一句话

按一次 `Ctrl + Shift + F9`，克隆一个克苏鲁之眼（NPC 4），放进一个空 `Main.npc`
槽位，跑 60 个 tick 的**真实 `NPC.AI()`**，然后把 `Main.rand`、npc 槽位、以及模拟
期间冒出来的 projectile/npc/dust/gore 全部还原，最后在 `ProjectionMod.log` 里输出
`PASS` / `FAIL` 和每一项的差值。

参照 tModLoader 的 [PathPrefetch](https://github.com/dyx3364738934-dev/Terraria-PathPrefetch)
（27 个 `On_*` 钩子拦副作用 + `Main.rand` 快照）。它验证的是同一件事：**原版 1.4.6.2
能不能在主线程里跑真实 AI 得到未来轨迹，而世界不动**。

## 如何开启 / 关闭

默认 **false**，不写这个键也是关。

1. 打开游戏目录的 `ProjectionMod.json`（没有的话启动一次游戏会自动生成），加一行：

   ```json
   {
     "//": "...原有注释...",
     "allowMultiplayerPrint": false,
     "enablePathSpike": true
   }
   ```

2. **重启游戏**（配置只在启动时读一次）。

3. 进**单人**世界，按 `Ctrl + Shift + F9`。本会话只触发一次。

4. 看游戏目录的 `ProjectionMod.log`，搜 `[PathSpike]`。

关掉：改回 `false` 或删掉这一行，重启。`enablePathSpike` 不是 true 时，
`PathSpike.Init()` 只打一行"未启用"日志就返回，**一个钩子都不挂**，游戏行为和现在完全一致。

## 实验流程（每一步都写日志）

| # | 步骤 | 日志前缀 |
|---|------|----------|
| 0 | 前置检查：在世界里、`netMode==0`、非 `dedServ`、本地玩家 active、`Main.tile/rand` 可用 | `前置:` / `前置不满足:` |
| 1 | 基线：projectile/npc/dust/gore 活动数、玩家 HP、玩家周围 96x64 格 tile 哈希 | `基线:` |
| 2 | 拍 `Main.rand` 快照（`UnifiedRandom` 的 private `inext` + `int[56] SeedArray`，反射） | `Main.rand:` |
| 3 | 找空 `Main.npc` 槽位；把 npc/projectile/dust/gore 数组**最后一格**换成"划痕对象" | — |
| 4 | 快照四类实体的 active 位（兜底清理用） | — |
| 5 | 造影子：`NPC.SetDefaults(4, default)`，放到离玩家 3000 格外的槽位（世界不够宽就钳到边界并记录实际距离） | `影子:` |
| 6 | 60 tick：每 tick `shadow.AI()`，记 position/velocity/ai[]，然后 `position += velocity` | `模拟开始:` / `轨迹 t0..t9` |
| 7 | 还原：`Main.rand`、影子槽、划痕槽，再按 active 快照清掉所有"新变 active"的实体 | `还原:` |
| 8 | 对比 + 结论 | `对比:` / `结论:` |

> 第 6 步的 `position += velocity` 是**故意**的：原版 `NPC.UpdateNPC` 在 `AI()`
> 之后才做碰撞/位移；只调 `AI()` 不改 position 的话，60 个位置会完全一样、没法看。
> 这里用原版 `noTileCollide` 分支的做法、不做 tile 碰撞（不读世界、不改世界），
> 所以轨迹是"理想飞行"，用于核对数值合理性，不是精确落点。

## 关键设计：为什么钩子不能简单 `return false`

EoC 的 AI 会把 `NPC.NewNPC` / `Dust.NewDust` 的**返回值当下标**写回数组：

```csharp
int num22 = NewNPC(...);
Main.npc[num22].velocity.X = vector3.X;   // ← 返回 0 就会改到 Main.npc[0]
int num9 = Dust.NewDust(...);
Main.dust[num9].velocity.X *= 0.5f;
```

所以拦截时：

* `int` 返回值 → `__result` 指向该数组的**最后一格**（npc 200 / projectile 1000 /
  dust 5999 / gore 199）。这一格在模拟前被换成新的"划痕对象"，模拟后整格还原。
  原版这几个最后一格本身就是预留的 dummy 槽，不参与正常分配。
* 返回 `Dust` / `Gore` 对象的重载 → 返回划痕实例。
* `void` 或返回 `SoundEffectInstance` 的音效 → 直接跳过（跳过时引用返回为 null）。
* 另外还有一层**兜底**：模拟前记录 npc/projectile/dust/gore 的 active 快照，
  还原后把"新变 active"的一律灭掉并计数。即使某个钩子没挂上/被 JIT 内联绕过，
  世界状态也不会留下实体（音效/文字/震动这类非实体副作用没有兜底，见下）。

## 钩子清单（在 1.4.6.2 运行时程序集上逐个确认）

确认方式：`Mono.Cecil` 读游戏目录 `Terraria.exe`（1.4.6.2）元数据，按名字枚举
全部重载；下面 13 组共 **18 个重载**全部存在、都有方法体。补丁在运行时按名字枚举
挂载（不写死 `Type[]`），所以 1.4.5.8 编译引用和 1.4.6.2 运行时的细微差异不会漏挂。

| 目标 | 1.4.6.2 签名 | 返回 | 处理 |
|------|--------------|------|------|
| `Projectile.NewProjectile` ×2 | `(IEntitySource, Vector2, Vector2, int, int, float, int, float, float, float, NewProjectileModifier)` / `(IEntitySource, float, float, float, float, int, int, float, int, float, float, float, NewProjectileModifier)` | int | 拦，返回划痕 projectile 下标 |
| `NPC.NewNPC` ×1 | `(IEntitySource, int, int, int, int, float, float, float, float, int)` | int | 拦，返回划痕 npc 下标 |
| `Dust.NewDust` ×1 | `(Vector2, int, int, int, float, float, int, Color, float)` | int | 拦，返回划痕 dust 下标 |
| `Dust.NewDustDirect` ×1 | 同上 | Dust | 拦，返回划痕 Dust 实例 |
| `Dust.NewDustPerfect` ×1 | `(Vector2, int, int?, int, Color, float)` | Dust | 拦，返回划痕 Dust 实例 |
| `Gore.NewGore` ×1 | `(Vector2, Vector2, int, float)` | int | 拦，返回划痕 gore 下标 |
| `Gore.NewGoreDirect` ×1 | 同上 | Gore | 拦，返回划痕 Gore 实例 |
| `Gore.NewGorePerfect` ×1 | 同上 | Gore | 拦，返回划痕 Gore 实例 |
| `Terraria.Audio.SoundEngine.PlaySound` ×4 | `(int, Vector2, int, float)` / `(LegacySoundStyle, Vector2, float, float)` / `(LegacySoundStyle, int, int, float, float)` / `(int, int, int, int, float, float)` | void / SoundEffectInstance | 全部拦（模拟期间静音） |
| `Main.NewText` ×2 | `(string, Color)` / `(string, byte, byte, byte)` | void | 拦（聊天栏提示不刷） |
| `Main.NewTextMultiline` ×1 | `(string, bool, Color, int)` | void | 拦 |
| `CameraModifierStack.Add` ×1 | `(ICameraModifier)`，实例方法 | void | 拦（屏幕震动/相机 punch） |
| `Main.DoUpdate_F9_ToggleLighting` ×1 | `()`，private static | void | **不是**模拟期间拦：只在按住 Ctrl 时压住原版 `Shift+F9` 的光照切换，避免热键顺带切光照 |

### 拦不住 / 没拦的（记录在案）

| 项 | 结论 |
|----|------|
| `Main.PlaySound` | **1.4.6.2 已不存在**（0 个重载；官方在 1.4.4 移除，改为 `SoundEngine.PlaySound`）。所以"找不到签名"的不是漏拦，是这个 API 已经没了；音效由上一张表覆盖 |
| `Main.NewText`（legacy 音效风格的旧 API） | 同上，1.4.6.2 没有旧 `Main.PlaySound`，无需补 |
| `Item.NewItem` / `Main.item`（掉落物） | **未挂**。EoC 的 `AI()` 路径不产生掉落；换成会掉东西的 Boss 之前必须补上。`Main.item` 在 1.4.6.2 是 `WorldItem[]`，与 1.4.5.8 编译引用的类型不同，需要反射处理 |
| `CombatText.NewText` | 未拦。EoC 的 AI 不调它；战后飘字属于视觉，不在"世界状态"范畴 |
| `NetMessage.*`（联机发包） | 未拦。前置强制单人 `netMode==0`，AI 内部的发包分支不会进 |
| **JIT 内联** | 已知限制：Harmony 2.4.3 对已 JIT 的方法能打上补丁，但如果某个被调方法**已经内联进 `NPC.AI` 的机器码**，那个内联副本绕不过补丁。实测（`NoInlining` 对照）补丁形状本身没问题；内联是概率性的，且 EoC AI 用到的 `Dust.NewDust` / `NPC.NewNPC` 都是大方法，通常不会内联。真发生时：实体由 active 快照兜底清掉；音效/文字/震动可能漏拦（纯感官，不影响世界状态） |
| 其它静态副作用 | 只覆盖上表 + 快照兜底；没有枚举全 `Terraria` 的静态写操作。这是 spike，不是完整沙盒 |

## 日志怎么读

在 `ProjectionMod.log` 里搜 `[PathSpike]`。一次成功运行的骨架：

```
[PathSpike] ===== 影子 AI 沙盒实验开始（一次性 spike）=====
[PathSpike] 前置: 世界中=是 单人=是(netMode=0, dedServ=False) 玩家#0 位置格=(2100,340) HP=100/100 时间=夜晚
[PathSpike] 基线: projectile活动=3 npc活动=12 dust活动=845 gore活动=0 玩家HP=100
[PathSpike] 基线: 玩家周围 96x64 格 (2052,308)-(2147,371) tile哈希=0x9F3A...
[PathSpike] Main.rand: 快照成功 inext=12345 seedHash=0x51C0...
[PathSpike] 影子: NPC#4(克苏鲁之眼) 槽位=37 格坐标=(5100,340) 距玩家=3000.0 格 (目标≥3000；世界 8400x2400，越界会被钳制) aiStyle=4 life=2800/2800
[PathSpike] 影子周围 48x48 格 (5076,316)-(5123,363) tile哈希=0x77E1...
[PathSpike] 模拟开始: 60 tick，每 tick 调 真实 NPC.AI()，随后按原版 noTileCollide 分支做 position += velocity（让轨迹可读，不做 tile 碰撞）
[PathSpike] 轨迹 t0: pos=(81600.0,5440.0) vel=(-4.00,0.00) ai=[0.00,0.00,0.00,0.00]
[PathSpike] 轨迹 t1: pos=(81596.0,5440.0) vel=(-4.00,0.00) ai=[0.00,0.00,0.00,0.00]
... t2..t9 ...
[PathSpike] 还原: Main.rand=已还原
[PathSpike] 还原: Main.rand 状态校验=一致
[PathSpike] 还原: npc槽位=已恢复 划痕槽=已恢复 新建清理: npc=1 projectile=0 dust=10 gore=0
[PathSpike] 对比: projectile 活动数 3→3 一致 ✓
[PathSpike] 对比: npc 活动数 12→12 一致 ✓
[PathSpike] 对比: dust 活动数 845→845 一致 ✓
[PathSpike] 对比: gore 活动数 0→0 一致 ✓
[PathSpike] 对比: 玩家周围 tile 哈希 一致 ✓
[PathSpike] 对比: 影子周围 tile 哈希 一致 ✓（0x77E1...）
[PathSpike] 对比: 玩家 HP 未变 ✓
[PathSpike] 对比汇总: projectile 3→3 | npc 12→12 | dust 845→845 | gore 0→0 | HP 100→100 | rand 已还原
[PathSpike] 轨迹统计: tick=60/60 起点=(81600.0,5440.0) 终点=(81364.0,5420.0) 总位移=14.8 格 最大速度=4.20
[PathSpike] 拦截计数: NewProjectile=0 NewNPC=1 Dust=10 Gore=0 音效=3 文本=0 震动=0
[PathSpike] 结论: PASS（60 tick 真实 AI，世界零副作用；耗时 7 ms）
```

要点：

* `结论: PASS` —— 7 项全过：projectile / npc / dust / gore 活动数、两块 tile 哈希、
  玩家 HP、`Main.rand` 状态。
* `拦截计数` 是**证据**：说明 AI 真的调了 `NPC.NewNPC` / `Dust.NewDust` / 音效，
  而且都被钩子接住了（世界仍没变）。全是 0 也正常——白天、或离玩家太远时 EoC
  走离场分支，可能什么都不生成。
* `新建清理` 是兜底计数：这些是"漏过钩子、但被快照清理掉"的实体。正常情况下
  （钩子生效）应该都是 0；有数也不等于 FAIL，只要对比项都一致。
* 白天按热键时 EoC 会走 `Main.IsItDay()` 的离场分支，轨迹是一小段缓慢上升，
  这是**原版行为**，不是 bug。想看好玩的轨迹就在夜里按。

`FAIL` 时最后一行会直接写失败项，例如：

```
[PathSpike] 结论: FAIL（失败项: dust 活动数 845→857（+12）；Main.rand 状态未还原；耗时 9 ms）
```

### 常见 FAIL 及含义

| 失败项 | 可能原因 |
|--------|----------|
| `projectile/npc/dust/gore 活动数 变了` | 有创建路径没被拦住、快照兜底也没清干净（理论上不该发生）；或对比期间有别的东西动了数组。看 `新建清理` 和 `拦截计数` |
| `玩家周围/影子周围 tile 哈希 不一致` | AI 改了方块。EoC 的 AI 不写 tile；出现就是有意外路径，属于**重要发现**，把日志发回来 |
| `Main.rand 状态未还原` / `快照失败` | 反射字段名变了（游戏更新改了 `UnifiedRandom` 内部），或 `Main.rand` 被替换 |
| `模拟异常: 第 N tick 的 AI() 抛异常` | 游戏更新改变了 AI 的运行前提（比如新增了对某全局状态的依赖）；异常被 try/catch 兜住，游戏不会崩 |
| `轨迹出现 NaN/Inf` | AI 数值异常（速度/位置跑飞），通常伴随 `模拟异常` |
| `结论: 未运行（前置不满足）` | 不在世界里 / 联机 / 主菜单。**不算跑过**，进世界后可以再按一次 |

## 热键说明（已反编译确认）

* 原版 `Shift + F9` = `Main.DoUpdate_F9_ToggleLighting`（切换光照模式，会播一个音效）。
* 所以 `Ctrl + Shift + F9` 会**顺带**触发它；本 spike 挂了一个前缀：按住 Ctrl 时压住
  这个原版分支（只在 Ctrl+Shift+F9 这个组合下），因此按热键不再切光照。
* 其它热键（NumPad0-9 / L / PgUp/PgDn / 方向键）没有冲突；本实验只在
  `enablePathSpike == true` 时才会碰到这些钩子。

## 怎么移除

1. 删 `tool/src/PathSpike.cs`
2. 删 `tool/src/GameHooks.cs` 里的 `PathSpike.Init();` 那一行
3. 删 `tool/src/Hotkeys.cs` 里的 `PathSpike.HotkeyTick();` 那一行
4. `ProjectionMod.json` 里的 `enablePathSpike` 留着也无副作用（没人读）
5. 重新 `tool\build.ps1` + 部署

## 代码级验证（没有游戏环境时能做到的）

* `tool\build.ps1`：**0 error / 0 warning**，19 个源文件；`verify-dll.ps1` 全过
  （程序集名 / 0Harmony 2.4.3.0 / Terraria 1.4.5.8 引用 / 图标像素）
* `Mono.Cecil` 读游戏目录 `Terraria.exe`（1.4.6.2）：上表 13 组 **18 个重载**
  全部存在且都有方法体
* Harmony 2.4.3 补丁形状冒烟测试：`static bool Prefix()`、
  `static bool Prefix(ref int __result)`、`ref Dust/Gore __result`、实例方法、
  返回引用类型的 void 风格补丁 —— 全部能挂上、`Simulating` 时确实跳过原方法并改写返回值
  （测试源码在 `.mesh-out/hooktest/`，不进仓库）
* `tool\tests\run-multiplayer-tests.ps1`：79 项全过（默认配置里新增的
  `enablePathSpike: false` 没破坏 JSON 往返）

## 风险与边界

* 默认关闭；**单次**；仅单人；不改世界；只写日志文件；所有异常都 try/catch 兜住。
* 影子跑在 `Main.Update` 的 postfix 里（和本 mod 其它热键同一个时机），同步 60 tick，
  正常情况下几毫秒；如果游戏里出现卡顿，看日志里的 `耗时`。
* 这不是通用沙盒：只对 EoC 的 AI 路径做过逐条副作用排查。换 Boss/换实体前，
  先按"拦不住/没拦的"那张表补齐，再扩展。
