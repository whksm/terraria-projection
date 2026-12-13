# 移植评估：PathPrefetch → 原版 1.4.6.2 + Harmony + .NET Framework 4.0 + C# 5

> 本文档只做评估，**不改动投影 mod 的代码**，也**不包含对方的源码**（只引用两三段片段并标注出处与 MIT 归属）。
> 被评估对象：[dyx3364738934-dev/Terraria-PathPrefetch](https://github.com/dyx3364738934-dev/Terraria-PathPrefetch)，
> commit `3c67ff6`（`feat: initial release v0.6.0`），**MIT License，Copyright (c) 2026 Koko**。
> 源码拉取位置：`C:\Users\16356\Documents\deepseek-harness\default-workspace\_thirdparty\PathPrefetch`
> （仓库**之上**的兄弟目录，不在 `terraria-projection` 里，未提交）。

---

## 0. 一句话结论

对方是 **17,857 行 C# / 17 个源文件**的完整成品：**只有 8.3% 的行是 tML 框架绑定**（27 个 `On_*` 钩子、
2 个 `ModSystem`、1 个 `ModPlayer`、1 个 `ModConfig`），剩下 91.7% 是纯原版类型的推演/几何/渲染逻辑；
但其中 **688 行用了 .NET 8 / C# 7.2+ 的语法或 API**（`Span`、`in`、`ref readonly`、`MathF`、`Math.Clamp`、
`UnsafeAccessor`），这部分必须降级。

所以**真正的拦路虎不是"tML 框架"，是"现代 C# + 新版 BCL"和"1.4.4.9 → 1.4.6.2 的原版签名漂移"**。

全量移植 ≈ **45–60 人天**（单人 9–12 周，属「很大」）。建议**不全量移植**，按 §9 的 Tier 0 → Tier 1 走：
先把我们 spike 从「1 个 Boss / 60 tick / 只写日志」升级成「27 钩子全集 + 影子作用域 + 一个 Boss 的轨迹渲染」，
约 **10–14 人天**；再决定要不要吃掉弹幕/多部件/二十来个王的状态机。

---

## 1. 评估对象、方法与边界

| 项 | 内容 |
|---|---|
| 源码 | `dyx3364738934-dev/Terraria-PathPrefetch` @ `3c67ff6`（v0.6.0），MIT，Copyright (c) 2026 Koko |
| 目标平台 | tModLoader **1.4.4.9** / .NET 8 / C# 12 |
| 我方平台 | 原版 **1.4.6.2** + Harmony 2.4.3 + `.NET Framework 4.0` + `csc /langversion:5`（见 [`tool/build.ps1`](tool/build.ps1)） |
| 规模 | 17 个 `.cs`，**17,857 行**（含 1,644 空行、490 行纯注释 → 有效代码 ≈ 15,723 行） |

三种取证方式（都能复现，脚本在仓库外）：

1. **逐文件读码 + 行级统计**：每个文件的行数、类/方法清单、依赖的 tML 符号（见 §3、§4）。
2. **Mono.Cecil 直接读游戏本体**：对 `D:\steam\steamapps\common\Terraria\Terraria.exe`（实测
   `ProductVersion = 1.4.6.2`，25.45 MB）逐个核对 27 个钩子目标的方法签名、`Tile`/`UnifiedRandom`/`WorldItem`
   的成员布局（见 §6、§5.5）。这是本文档最有价值的部分——**签名不是猜的，是从二进制里读出来的**。
3. **对照我方 spike**：[`tool/src/PathSpike.cs`](tool/src/PathSpike.cs)（当前工作区版本，1,722 行）与
   [`notes/path-prefetch-spike.md`](notes/path-prefetch-spike.md)。

统计口径（重要）：

* **A / B 互斥**，按"块"划分：一个方法块的存在理由若就是为了接框架（`ModSystem` 生命周期、钩子回调、
  `ModConfig` 字段、`Mod.Call`），整块记 **B**；否则记 **A**。
* **C 叠加**，按"行"划分：一行里只要出现必须改写才能过 `csc /langversion:5` 的语法/API，就记一次 **C**。
  C 与 A/B **会重叠**（例如钩子回调里也有 `?.`），所以三行数字不是简单相加，§4 给了两套读法。

---

## 2. 它的架构（先理解再谈移植）

```
                       ┌─────────────────────────── 表现层 ───────────────────────────┐
                       │ PrefetchWorldRenderer (3,284 行)                              │
                       │ 世界空间魔法光带 / 法阵 / 16 种预警几何 / 程序化纹理            │
                       └──────────────▲───────────────────────────────────────────────┘
                                      │ 读 PrefetchTrack[] + TelegraphZone[]
                       ┌──────────────┴──────────── 编排层 ───────────────────────────┐
                       │ PrefetchEngineSystem (3,245 行) 每帧：                        │
                       │ 并查集聚类 → 影子推演 → 弹幕链路展开 → 门控/分级 → 预警相交      │
                       └──────┬───────────────────────▲──────────────────────────────┘
                              │ 调用                  │ 捕获结果
        ┌─────────────────────▼──────────┐   ┌────────┴─────────────────────────────┐
        │ 推演层                          │   │ 数据层                                │
        │ ShadowBossSimulator   (2,386)   │   │ PrefetchContracts (646): Track/Point  │
        │ ShadowProjectileSim   (1,323)   │   │ HazardProvenance  (412): 溯源          │
        │ VanillaBossPredictors (2,785)   │   │ BossObserverCache (104): 运动学        │
        │ ProjectilePredictor   (988)     │   │ TileCollisionHelper (192)             │
        │ ModdedBeamDetector    (406)     │   │                                       │
        │ AdaptiveBossPredictor (185)     │   │                                       │
        └──────────────┬──────────────────┘   └───────────────────────────────────────┘
                       │ 受保护地执行真实 AI()
        ┌──────────────▼──────────────────────────────────────────────────────────────┐
        │ ShadowSimGuard (1,450 行)：27 个 On_* 副作用拦截网 + 嵌套影子作用域(8 层)     │
        │ + Main.rand 无损快照 + 世界全局槽位保存/还原 + 哨兵槽返回下标                  │
        └─────────────────────────────────────────────────────────────────────────────┘
```

四个关键设计（决定了移植难度，也决定了哪些可以砍）：

1. **哨兵槽（sentinel slot）**：拦截 `NewProjectile`/`NewNPC`/`NewDust`/`NewGore` 后不能只 `return 0`——
   原版 AI 会把返回值当下标写回数组（`Main.npc[num].velocity.X = ...`）。它的做法是把返回值指向
   `Main.npc[Main.maxNPCs]` 这类**数组最后一格**（原版预留的 dummy 槽），先在哨兵里填好生成参数，
   AI 写回来的东西落到这里，模拟结束整格还原。**我们 spike 已经是同一套做法**，互通。
2. **嵌套影子作用域**：`MaxScopeDepth = 8`、`MaxChainDepth = 10`、每次 `Main.rand` 只在最外层快照/还原，
   内层靠"作用域帧"记录 tick 偏移与来源实体，用于把「Boss → 弹幕 → 子弹幕」串成链。
3. **固定弹幕一次性烘焙**：确定性弹幕第一次出现就把整条轨迹算完（`MaxBakedTicks = 120`），
   之后每帧 O(1) 推进游标（`AdvanceBakedHeadToTick`）——这是它敢说"低配也跑得动"的根。
4. **双随机种子一致性过滤**：同一份状态用两个不同 rand 种子各跑一遍，若轨迹分叉（`DivergeTick`）就判定
   该招式依赖随机分支，**不画**（抑制假预警）。这条比"多跑一遍比比特"更进一步。

---

## 3. 逐文件清单（17 个 `.cs` / 17,857 行）

| 文件 | 行数 | 职责 | 依赖的 tML API | A | B |
|---|---:|---|---|---:|---:|
| `Predictors/VanillaBossPredictors.Hardmode.cs` | 1,476 | 肉后 10 王手写状态机（史后/机械三王/世花/石巨人/猪鲨/光女/拜月/月总/鹦鹉螺/南瓜王） | 无（纯原版类型 + `NPCID`） | 1,476 | 0 |
| `Predictors/VanillaBossPredictors.PreHardmode.cs` | 1,309 | `TryPredict` 总路由 + 肉前 8 王状态机 + 目标化补充预警 | 无 | 1,309 | 0 |
| `Predictors/ShadowBossSimulator.cs` | 2,386 | 多部件装配体联合推演、双种子过滤、逐类型异常隔离（3 次降级）、影子 NPC 池 | `ModNPC`、`NPCLoader.CanFallThroughPlatforms`、`ModProjectile` 式反射复制 | 2,341 | 45 |
| `Predictors/ShadowProjectileSimulator.cs` | 1,323 | 弹幕影子推演：`extraUpdates` 子步、撞墙分支复刻、尾迹数组、精确伤害盒、子生成捕获 | `ProjectileLoader.OnKill/OnTileCollide/TileCollideStyle/ShouldUpdatePosition/ModifyDamageHitbox`、`ModProjectile` | 1,263 | 60 |
| `Predictors/ProjectilePredictor.cs` | 988 | 特殊几何体大招（长枪/太阳舞/光女激光/鲨卷风柱）1:1 预测 + 标准弹幕降级推演 | 无 | 988 | 0 |
| `Predictors/ModdedBeamDetector.cs` | 406 | 第三方扫射激光探测：4 轴快筛 + 指数二分长度 + 法向宽度 | `ProjectileLoader.Colliding/ShouldUpdatePosition`、`ModProjectile` 反射 | 381 | 25 |
| `Predictors/IBossPredictor.cs` | 213 | `PredictionContext`（玩家惯性代理/帧号/难度）+ `BossClassifier`（主 Boss/武器部件/衍生判定） | `NPCID.Sets.ProjectileNPC` | 209 | 4 |
| `Predictors/AdaptiveBossPredictor.cs` | 185 | 没有状态机时的通用曲率外推兜底（+ `Mod.Call` 外部回调消费） | `PathPrefetch.TryGetExternalPredictor` | 184 | 1 |
| `Core/ShadowSimGuard.cs` | 1,450 | **27 个 `On_*` 拦截网**（第 184–210 行注册、第 947–1450 行回调，共 504 行）+ 嵌套作用域 + rand/世界全局量快照 + 哨兵槽 | `ModSystem`、27×`On_*`、`Program.IsMainThread`、`[UnsafeAccessor]`×3 | 864 | 586 |
| `Core/PrefetchContracts.cs` | 646 | 数据契约：`PathPoint`/`TelegraphZone`/`PrefetchTrack`（`MaxHorizon = 144`）/三段预警梯度 | 无 | 646 | 0 |
| `Core/HazardProvenanceRegistry.cs` | 412 | `EntitySource_Parent` 多跳溯源（`MaxProvenanceHops = 8`），Boss→弹幕→衍生 NPC 归属 | `ModSystem`、`NPCID.Sets.ProjectileNPC` | 352 | 60 |
| `Core/BossObserverCache.cs` | 104 | 按槽位维护运动学 EMA（加速度/角速度/相位跳变） | 无 | 104 | 0 |
| `Core/TileCollisionHelper.cs` | 192 | 零分配 tile 探针、箱体步进碰撞、线段-实心判定 | 无（但用了 `Tile.HasUnactuatedTile`/`Tile.TileType`） | 192 | 0 |
| `Systems/PrefetchEngineSystem.cs` | 3,245 | 每帧编排：并查集装配体聚类、捕获队列展开、Tier 门控、缓存复用、帧预算、预警相交、误差门控 | `ModSystem`、`ModPlayer.ProcessTriggers`、`ModContent.GetInstance<T>` | 3,126 | 119 |
| `Systems/PrefetchWorldRenderer.cs` | 3,284 | 世界空间渲染：魔法光带/蓄力法阵/星芒/扫掠包络/16 种预警几何/程序化纹理 | `ModSystem`、`ModifyInterfaceLayers`、`GameInterfaceLayer`/`InterfaceScaleType` | 2,946 | 338 |
| `PathPrefetch.cs` | 74 | Mod 入口、2 个 `ModKeybind`（`P`/`O`）、`Mod.Call` 扩展 API | `Mod`、`ModKeybind`、`Mod.Call` | 0 | 74 |
| `PathPrefetchConfig.cs` | 164 | **31 项**配置（+3 个由档位派生的内部属性）+ 三档性能预设（15/30/60 Hz → 刷新间隔 4/2/1 tick） | `ModConfig`、`ConfigScope`、`[DefaultValue]`/`[Range]`/`[Increment]`/`[Header]` | 0 | 164 |
| **合计** | **17,857** | | | **16,382** | **1,475** |

行数分布很集中：**最大的 4 个文件占 10,391 行（58%）**——渲染器 3,284、引擎 3,245、Boss 影子推演 2,386、肉后状态机 1,476；再加肉前状态机 1,309，前 5 个文件就是 66%。

---

## 4. A / B / C 分类统计

### 4.1 主表

| 类 | 判据 | 行数 | 占比 | 移植动作 |
|---|---|---:|---:|---|
| **A 纯逻辑** | 只碰原版 `Terraria.*` 类型：影子克隆、快照/还原、`Main.rand`、轨迹记录、误差计算、渲染数学、几何 | **16,382** | **91.7%** | 算法结构可整个搬，边界处按 §5.5 换 API |
| **B 框架绑定** | 存在理由就是 tML：`Mod`/`ModSystem`/`ModPlayer`/`ModConfig`/`ModKeybind`/`Mod.Call`/27 个 `On_*` 回调/loader 注入点 | **1,475** | **8.3%** | **必须改写**（换 Harmony + 我们自己的时机/配置） |
| **C 现代语法/API**（叠加统计，与 A/B 交叉） | `MathF.*`、`Math.Clamp`、`Span`/`ReadOnlySpan`/`stackalloc`、`in` 参数、`ref readonly`、`readonly struct/member`、`?.`、`$""`、`??=`、`out var`、target-typed `new()`、`[UnsafeAccessor]`、`Environment.CurrentManagedThreadId`、模式匹配 | **688** | **3.9%** | **逐行降级到 C# 5 / .NET 4.0** |

**换算成"互斥三分"**（把含现代语法的行从 A 里抽出来）：

| A（纯逻辑且无语法债） | B（框架） | C（需降级） | 合计 |
|---:|---:|---:|---:|
| 15,721 (88.0%) | 1,475 (8.3%) | 661 (3.7%) | 17,857 |

（B 区里另有 27 行也含现代语法，但既然整块要重写，就不重复计。）

### 4.2 C 类细分（688 行都花在哪）

| 特征 | 行数 | 我们的替代 |
|---|---:|---|
| `MathF.*`（`Abs/Round/Max/Min/Sqrt/PI`） | 343 | `(float)Math.Xxx(...)`，机械替换 |
| `Math.Clamp` | 118 | 自写 `float Clamp(float,float,float)`（`.NET 4.0` 没有 `Math.Clamp`，它是 Core 2.0+） |
| `Span<T>` / `ReadOnlySpan<T>` / `stackalloc` | 77 | 回退成「数组 + count」或预分配 static 缓冲 |
| `in` 参数 / `ref readonly` / `readonly struct` / `readonly` 成员 | 125 | 普通值参数/普通返回（值类型本来就按值拷） |
| `?.` / `$""` / `??=` / 模式匹配 / `out var` / target-typed `new()` | 约 60 | 展开成 `if(x!=null)` / 字符串拼接 |
| `[UnsafeAccessor]` / `Environment.CurrentManagedThreadId` | 7 | 反射（spike 已有）／`Thread.CurrentThread.ManagedThreadId`（4.0 可用） |

> 各特征**互相重叠**（同一行可能同时有 `MathF` 和 `Math.Clamp`），上表合计 730 次命中、**去重后 688 行**。

> 注：`LINQ` 在这个代码库里基本没用（`Enumerable.*` 0 处），所以"LINQ 要降级"这条**不成立**——
> .NET 4.0 本来就带 LINQ；真正卡住的是 C# 6+ 语法糖和 Core 版 BCL 新 API。

---

## 5. tML API 全量清单 + 映射表

### 5.1 框架类型（B 类的地基）

| tML API | 出现处 | 我们这边的替代方案 | 难度 |
|---|---|---|---|
| `Mod`（`PathPrefetch : Mod`） | `PathPrefetch.cs` | 我们的 `Bootstrap`/`Core`（已是"从 `Terraria.exe` 注入启动"模型） | 小 |
| `ModSystem`（`Load/Unload/OnWorldLoad/OnWorldUnload/PostUpdateEverything/PostDrawTiles/PostDrawInterface/ModifyInterfaceLayers`） | `ShadowSimGuard`、`HazardProvenanceRegistry`、`PrefetchEngineSystem`、`PrefetchWorldRenderer` | Harmony 挂 `Main.Update(GameTime)` postfix（**已有**）、`Main.DrawInterface` prefix（**已有**）、`WorldGen.*` 事件；生命周期用我们自己的 `Bootstrap` 状态机 | 中 |
| `ModPlayer.ProcessTriggers` | `PathPrefetchPlayer` | [`tool/src/Hotkeys.cs`](tool/src/Hotkeys.cs) 的每帧热键泵（**已有**） | 小 |
| `ModConfig` + `ConfigScope.ClientSide` + `[DefaultValue]/[Range]/[Increment]/[Header]`（48 行） | `PathPrefetchConfig.cs` | `ProjectionMod.json`（我们**已有**同一套"JSON 配置"机制），但没有游戏内 UI | 中（要 UI 则大） |
| `ModKeybind`（`RegisterKeybind`） | `PathPrefetch.cs` | `Hotkeys.cs` 里手写按键组合（**已有**） | 小 |
| `Mod.Call` / `ModLoader.TryGetMod` | `PathPrefetch.cs`（74 行） | **没有等价物**。原版 mod 之间没有进程内 API 互调 | 不移植 |
| `GameInterfaceLayer` / `LegacyGameInterfaceLayer` / `InterfaceScaleType.Game` | `PrefetchWorldRenderer.ModifyInterfaceLayers` | 我们已把世界空间绘制放在 `Main.DrawInterface` 的 prefix 里，并且已做过同一套「`sb.End()` → `Begin(..., Main.GameViewMatrix.TransformationMatrix)` → 画 → 恢复」的批次舞蹈（见 [`tool/src/Renderer.cs:213`](tool/src/Renderer.cs)）。**这是最省的一块** | 小 |
| `Terraria.ModLoader.Config` 命名空间 | 配置 | 删 | 小 |

### 5.2 loader 扩展点（第三方模组兼容层）

| tML API | 用途 | 我们的替代方案 | 结论 |
|---|---|---|---|
| `ProjectileLoader.Colliding` | 判定弹幕是否重写了自定义碰撞（找模组激光） | **原版没有"模组弹幕"概念** | 删（406 行里的核心 25 行） |
| `ProjectileLoader.OnTileCollide / TileCollideStyle / ShouldUpdatePosition / OnKill / ModifyDamageHitbox` | 影子弹幕步进时尊重模组钩子 | 直接调原版 `Projectile.TileCollide` 等价逻辑 | 改成原版分支（约 60 行） |
| `NPCLoader.CanFallThroughPlatforms` | 影子 NPC 是否穿平台 | 自己复刻 `Collision.DecideFallThroughPlatforms` 的判定表 | 中（要按 1.4.6.2 数值重校） |
| `ModNPC` / `ModProjectile`（+ 反射复制其值类型字段，21 处反射） | 影子实例同步模组状态 | 原版没有 | 删（约 100 行） |
| `NPCID.Sets.ProjectileNPC` / `ProjectileID.Sets.IsAGolfBall` / `TrailingMode` | 数据表查询 | 1.4.6.2 **没有** `NPCID.Sets`；`ProjectileID.Sets.TrailingMode` 也没有（已用 Mono.Cecil 确认缺 `NPCAIStyleID`，同族） | 自己建 3 张小表 |

### 5.3 tML 运行时

| tML | 用途 | 替代 | 难度 |
|---|---|---|---|
| 27 个 `On_*` 强类型委托 | 拦截副作用 | Harmony `Prefix`/`Postfix`（`__result`/`__instance`/`ref` 参数手写），**按名字枚举挂载**（我们 spike 的 `PatchGroup` 已有） | **大**（见 5.5） |
| `Program.IsMainThread`（3 处） | 影子作用域只在主线程 | `Thread.CurrentThread.ManagedThreadId == 主线程 id`（在 `Bootstrap` 里记一次） | 小 |
| `Terraria.ModLoader.Config` / `Mod.Logger` | 日志 | 我们的 `Bootstrap.Log`（已有） | 小 |
| `.tmix`/本地化 `Localization/*.hjson`（153×2 行） | 中英文界面 | 不需要（我们没有语言系统） | 删 |

### 5.4 新版 BCL / 编译器（其实不是 tML，但同样卡人）

| 用了什么 | 出处 | .NET 4.0 / C# 5 状态 |
|---|---|---|
| `Span<T>`/`ReadOnlySpan<T>`/`AsSpan`/`stackalloc→Span` | 60 + 17 行 | **不可用**（需 `System.Memory`，且 C# 5 不支持 ref struct） |
| `in` 参数 / `ref readonly` / `readonly struct` / `readonly` 成员 | 202 行 | C# 7.2+，全部要退 |
| `Math.Clamp` / `MathF` | 461 行 | 4.0 没有，自写/强转 |
| `[UnsafeAccessor]` | 3 行（rand 字段） | .NET 8 专属，退反射（spike 已有） |
| `Environment.CurrentManagedThreadId` | 4 行 | 4.5+；4.0 用 `Thread.CurrentThread.ManagedThreadId` |
| `Array.Clear(arr)` 单参重载 | 若干 | Core 2.0+；4.0 用 `Array.Clear(arr,0,len)` |

### 5.5 原版 API 的版本差异（1.4.4.9 → 1.4.6.2，**Mono.Cecil 实测**）

这一组不是 tML 的问题，而是"它编译时的原版"和"我们要跑的原版"不是同一份：

| API | tML 1.4.4.9（它编译时） | 原版 1.4.6.2（我们要跑） | 影响 |
|---|---|---|---|
| `Projectile.NewProjectile` | 12 参，末位 `ai2` | **13 参**，末尾多一个 `NewProjectileModifier` | 钩子签名要重对；**按名字枚举挂载**可以躲掉 |
| `Gore.NewGore` | `(IEntitySource, Vector2, Vector2, int, float)` | **`(Vector2, Vector2, int, float)`**（没 `IEntitySource`） | 同上 |
| `Item.NewItem_Inner` | 存在（tML 专用内部入口） | **不存在**；只有 `Item.NewItem(IEntitySource, int,int,int,int, int, int=, bool=, int=, NewItemOwnership=, Vector2?=, NewItemModifier=)` | 钩子 #27 必须**改拦 `Item.NewItem`** |
| `Main.item` | `Item[]` | **`WorldItem[]`**（`WorldItem.inner` 里才是 `Item` 字段） | 任何"遍历掉落物"的代码要改 |
| `SoundEngine.PlaySound(ref SoundStyle, Vector2?, SoundUpdateCallback)` | 有（`SoundStyle` 结构） | **没有**；只有 `LegacySoundStyle` 系 4 个重载 | 钩子 #7 无对应物，用 LegacySoundStyle 3 个重载覆盖 |
| `Tile.HasTile` / `HasUnactuatedTile` / `TileType` | 有（tML 1.4.4 属性） | **没有**；`Tile` 是 1.3 风格：`active()`、`inActive()`、字段 `type`/`wall`/`sTileHeader` | `TileCollisionHelper` 6 行要改 |
| `NPCAIStyleID`（`Flying`/`Bat`/…） | 有 | **不存在** | 自己定义 12 个 `const int` |
| `NPCID.Sets` / `ProjectileID.Sets` | 有 | **不存在** | 自己建小表 |
| `UnifiedRandom` | `inext: int`、`inextp: int`、`SeedArray: int[56]` | **`inext: uint`、无 `inextp`**、`SeedArray: int[56]` + `MBIG/MSEED/MZ` | 它的 `RngSnapshot` 结构要改（我们 spike 已经是 `uint inext + int[56]`，**可直接复用**） |
| `NPC.SetDefaults(int, NPCSpawnParams)` | 2 参 | **`SetDefaults(int)`**（无 `NPCSpawnParams` 类型） | 影子克隆初始化那几行要改 |
| `Collision.TileCollision` | 6 参调用 | 10 参（后 6 个有默认值 `false,false,1,false,false,true`） | 源码级兼容，**不用改** |
| `Collision.SlopeCollision` | 6 参 | 7 参（末位有默认） | 同上 |
| `Collision.up/down/left/right` | 有 | `up`、`down` 有（实测）；`left`、`right` **无** | 小 |

> **结论**：`Projectile.NewProjectile`、`Gore.NewGore`、`Item.NewItem_Inner` 这三个"签名对不上"，
> 正好是我们 spike 用「**按方法名枚举全部重载再挂**」策略的用武之地——路径已经验证过能挂 18/18。

### 5.6 最麻烦的 3 项（Top-3）

**① `On_*` 强类型委托 → Harmony 手写补丁（18 个新钩子）**

tML 的 `On_Xxx.Yyy` 会替我们生成 `orig_...` 委托，参数表一个不差；Harmony 里我们要自己写
`__result` / `__instance` / 命名实参，还要处理「返回值是数组下标」这种改写（见 §2 哨兵槽）。
更麻烦的是**它对返回值的假设**：`Hook_NewProjectile` 返回 `Main.maxProjectiles`（哨兵下标），
而 `Projectile.Kill` 是**实例方法**、`WorldGen.PlaceTile` 有 `bool` 返回值、`NetMessage.SendData` 是
11 个参数且中间夹着 `NetworkText` —— 这四种形态的补丁写法完全不同，一个都不能照抄。
工作量：18 个新钩子 ≈ 500 行回调 + 逐个验证，**3–5 天**。

**② `Span`/`in`/`ref readonly` 的"零 GC 通道" → 数组 + count**

这不只是 202 行替换。看 `ShadowBossSimulator.TrySimulateAssembly` 的签名：一次调用就带
`ReadOnlySpan<int>`、`ReadOnlySpan<PrefetchTrack>`、`ReadOnlySpan<Action<TelegraphZone>>`、
**两次 `Span<...>` 输出**、`Span<PathPointKind>`、`Span<bool>`。回到 C# 5 只能改成
「数组 + count + 预先分配」，于是：
`EnterShadowScope(...)` 的返回 `readonly struct` 作用域句柄要改成普通 struct（`using` 还能用），
引擎里 17 处 `stackalloc` 要改成 static 缓冲池，`AsSpan(0,n)` 要改成 `(array, n)` 双参传递。
牵动 6 个文件、4 个公开签名，**2–3 天，而且容易漏**。

**③ `ModSystem` 生命周期（尤其"画在屏幕滤镜之后"这个卖点）**

它的渲染卖点是 `ModifyInterfaceLayers` 插在 `"Vanilla: Interface Logic 1"` 后面，从而**不吃月总/星柱的
全屏滤镜扭曲**。我们没有这个插入点，只有：
`Main.DrawInterface(GameTime)` 的 prefix（**已是**世界画完、UI 之前的唯一稳定时机）+
`Main.GameViewMatrix.TransformationMatrix` 的手动 `sb.Begin`（**已有**同一套代码）。
功能能保住，但**"滤镜之后"这件事要靠实测确认**（我们 ROADMAP 里 #1 的"边缘撕裂"就是同一类问题）。
另外 `PostUpdateEverything`（它的每帧驱动）要落在 `Main.Update` postfix——**注意时序**：
`Main.Update` 之后才是 `DoUpdate`/绘制，影子推演必须在那之前跑完，否则会用到半帧状态。
工作量：外壳 338 行重写 + 时序验证，**2–3 天**。

---

## 6. 27 个 `On_*` 钩子 → 原版 1.4.6.2 签名

> **2026-12-14 更新（Tier 0 已落地）**：下表 27 个钩子点**已经全部覆盖**，共 **41 个重载**
> （18 → 41，新增 23 个；含 PathPrefetch 自己漏的 3 处），逐项状态与"补不上的如实记录"见
> [`boss-path-predict.md`](boss-path-predict.md) §3。下表"我方状态"一列记录的是 Tier 0 之前的状态。

注册在 `Core/ShadowSimGuard.cs` 第 184–210 行（**正好 27 行**），回调在第 947–1450 行（504 行）。
下表"1.4.6.2 实测签名"是用 Mono.Cecil 从 `D:\steam\steamapps\common\Terraria\Terraria.exe` 读出来的。
"我方状态"对照 [`tool/src/PathSpike.cs`](tool/src/PathSpike.cs) 的 `InstallPatches()`（18 个重载 / 11 组）。

| # | tML 目标 | 1.4.6.2 实测签名 | 我方状态 |
|---:|---|---|---|
| 1 | `Projectile.NewProjectile` | `int (IEntitySource, float X, float Y, float SpeedX, float SpeedY, int Type, int Damage, float KnockBack, int Owner, float ai0, float ai1, float ai2, NewProjectileModifier modifier)` | **已有**（2 个重载全挂） |
| 2 | `Projectile.Kill` | `void Kill()`（实例） | 需新增 |
| 3 | `NPC.NewNPC` | `int (IEntitySource, int X, int Y, int Type, int Start, float ai0, float ai1, float ai2, float ai3, int Target)` | **已有** |
| 4 | `NPC.PopAllAttachedProjectilesAndTakeDamageForThem` | `void ()`（实例） | 需新增 |
| 5 | `Dust.NewDust` | `int (Vector2 Position, int Width, int Height, int Type, float SpeedX, float SpeedY, int Alpha, Color newColor, float Scale)` | **已有**（另有 `NewDustDirect`/`NewDustPerfect` 也挂了） |
| 6 | `Gore.NewGore` | `int (Vector2 Position, Vector2 Velocity, int Type, float Scale)` ← **少 `IEntitySource`** | **已有**（另有 `Direct`/`Perfect`） |
| 7 | `SoundEngine.PlaySound(ref SoundStyle, Vector2?, SoundUpdateCallback)` | **不存在**；等价物为 `LegacySoundStyle` 系 3 个重载 | **已有**（4 个重载全挂） |
| 8 | `SoundEngine.PlaySound(int,int,int,int,float,float)` | 同签名 | **已有** |
| 9 | `Lighting.AddLight(int i, int j, float r, float g, float b)` | 同签名 | 需新增 |
| 10 | `Lighting.AddLight(int i, int j, int torchID, float lightAmount)` | 同签名 | 需新增（**它漏了 3 个 `Vector2` 重载，原版 AI 大量用**，建议一并拦） |
| 11 | `CombatText.NewText(Rectangle, Color, string, bool, bool)` | 同签名（另有 `(Rectangle, Color, int, bool, bool)`） | 需新增（建议两个都挂） |
| 12 | `Main.NewText(string, byte, byte, byte)` | 同签名（另有 `(string, Color)`） | **已有**（2 个重载） |
| 13 | `Main.NewTextMultiline(string, bool, Color, int)` | 同签名 | **已有** |
| 14 | `NetMessage.SendData` | `void (int msgType, int remoteClient, int ignoreClient, NetworkText text, int number, float number2, float number3, float number4, int number5, int number6, int number7)` | 需新增 |
| 15 | `WorldGen.KillTile` | `void (int i, int j, bool fail, bool effectOnly, bool noItem)` | 需新增 |
| 16 | `WorldGen.PlaceTile` | `bool (int i, int j, int Type, bool mute, bool forced, int plr, int style)` | 需新增（**我们已在此方法挂了一个诊断 postfix**，可共存但要合并逻辑） |
| 17 | `CameraModifierStack.Add(ICameraModifier)` | `void Add(ICameraModifier modifier)`（实例） | **已有** |
| 18 | `ParticleOrchestrator.RequestParticleSpawn` | `void (bool clientOnly, ParticleOrchestraType type, ParticleOrchestraSettings settings, int? overrideInvokingPlayerIndex)` | 需新增 |
| 19 | `ParticleOrchestrator.SpawnParticlesDirect` | `void (ParticleOrchestraType, ParticleOrchestraSettings)` | 需新增 |
| 20 | `ParticleOrchestrator.BroadcastParticleSpawn` | `void (ParticleOrchestraType, ParticleOrchestraSettings)` | 需新增 |
| 21 | `ParticleOrchestrator.BroadcastOrRequestParticleSpawn` | `void (ParticleOrchestraType, ParticleOrchestraSettings)` | 需新增 |
| 22 | `ChatHelper.DisplayMessage` | `void (NetworkText, Color, byte messageAuthor)` | 需新增 |
| 23 | `ChatHelper.BroadcastChatMessageAs` | `void (byte, NetworkText, Color, int excludedPlayer)` | 需新增 |
| 24 | `ChatHelper.SendChatMessageToClientAs` | `void (byte, NetworkText, Color, int playerId)` | 需新增 |
| 25 | `ChatHelper.DisplayMessageOnClient` | `void (NetworkText, Color, int playerId)` | 需新增 |
| 26 | `Player.AddBuff` | `void AddBuff(int type, int time, bool fromNetPvP)`（实例） | 需新增 |
| 27 | `Item.NewItem_Inner` | **不存在** → 改拦 `Item.NewItem(IEntitySource, int,int,int,int,int,int<sub>opt</sub>,bool<sub>opt</sub>,int<sub>opt</sub>,NewItemOwnership<sub>opt</sub>,Vector2?<sub>opt</sub>,NewItemModifier<sub>opt</sub>)` / `(IEntitySource, Vector2, ...)` | 需新增（**重定向**，且 `Main.item` 是 `WorldItem[]`） |

**小结**

* **已有 9 个**（#1、3、5、6、7、8、12、13、17）：其中 #6 的签名少了 `IEntitySource`、#7 的目标在 1.4.6.2 已不存在——
  这两条正好证明"按名字枚举"策略是必需的，照抄签名会挂不上。
* **需新增 18 个**（#2、4、9–11、14–16、18–27）。
* 我们 spike 多挂了 8 个它没挂的（`NewDustDirect`/`NewDustPerfect`/`NewGoreDirect`/`NewGorePerfect`、
  3 个额外 `PlaySound` 重载、`Main.DoUpdate_F9_ToggleLighting` 热键门），这些**不要丢**。
* 它自己还有 3 处覆盖缺口：`Lighting.AddLight` 的 3 个 `Vector2` 重载、`CombatText.NewText` 的 `int` 重载、
  `Item.NewItem` 的 `Vector2` 重载。移植时顺手补上比"照抄"更省事。

---

## 7. 它和我们 spike 的差距

我们 spike 现状（`PathSpike.cs`，1,722 行）：`enablePathSpike=true` 时按配置挂 **18 个重载**，
`Ctrl+Shift+F9` 一次性触发，克隆 EoC（NPC 4）跑 **60 tick 真实 `NPC.AI()`**，
临时改 `Main.dayTime/Main.time` 让它进攻击分支，**同一 rand 快照跑两遍逐比特比对**，
`finally` 还原 rand/槽位/世界，并核对 5 类副作用（projectile/npc/dust/gore 活动数、tile 哈希、玩家 HP）。
**它验证的是"能不能"；PathPrefetch 是"能之后做成产品"。**

| # | 能力 | 我们 spike | PathPrefetch |
|---:|---|---|---|
| 1 | 单实体影子克隆 + 真实 `AI()` | ✅ 1 个 Boss / 60 tick | ✅ 任意原版 NPC / 可配 20–140 tick |
| 2 | 副作用拦截钩子 | 18 个重载（11 组） | **27 个**（+ 3 处它还漏着） |
| 3 | `Main.rand` 快照/还原 | ✅ 反射 `uint inext + int[56]` | ✅（`UnsafeAccessor`，布局同族） |
| 4 | 哨兵槽返回下标 | ✅ 最后一格 dummy | ✅ + **按嵌套作用域分槽** |
| 5 | 嵌套作用域 / 链路深度 | ❌ 单层 | ✅ 8 层作用域 / 10 层链路 |
| 6 | 确定性双跑比对 | ✅ 同快照跑两遍逐比特 | ✅ **双随机种子** + 分叉 tick 判定 → 抑制假预警 |
| 7 | 弹幕未来轨迹 | ❌ | ✅ 1,323 行（子步/撞墙/尾迹/伤害盒） |
| 8 | 未来弹幕链路递归展开 | ❌ | ✅ 捕获队列 + `MaxChainDepth=10` |
| 9 | 固定弹幕一次性烘焙 + O(1) 回放 | ❌ | ✅ `MaxBakedTicks=120` |
| 10 | 多部件并查集装配体 | ❌ | ✅ `MaxAssemblyMembers=16`（骷髅王+双手/石巨人+双拳/机械骷髅王四肢/肉山） |
| 11 | 衍生伤害 NPC 溯源 | ❌ | ✅ `EntitySource_Parent` 多跳，`MaxProvenanceHops=8` |
| 12 | 经验误差自校验门控 | ❌ | ✅ 历史预测位 vs 真实位，超差缩距/静默 |
| 13 | 三段式预警分级（黄→橙→红→实伤） | ❌ | ✅ `WarningProgression` 统一阈值 0.45/0.80 |
| 14 | 世界空间渲染 | ❌（只写日志） | ✅ **3,284 行**：魔法光带/法阵/星芒/16 种预警几何/程序化纹理 |
| 15 | 视野分级 / 相关性裁剪 | ❌ | ✅ Tier-1 全轨迹 / Band-B 包络 / Band-C 极短微须 / 隐藏 |
| 16 | 性能分档 + 帧预算 | ❌ | ✅ 15/30/60 Hz 三档 + `FrameBudgetMs=0.8` + 独立 Boss/弹幕预算 |
| 17 | 异常隔离 | 全局 try/catch | ✅ 逐类型 3 次报错自动隔离（`QuarantinedNpcTypes`） |
| 18 | 配置 | 1 个布尔开关（JSON） | ✅ 31 项 + 3 档预设（游戏内 UI） |
| 19 | 手写 Boss 状态机 | ❌ | ✅ **2,785 行**，25 个预测函数 / 约 20 个 Boss 与形态 |
| 20 | 第三方模组兼容 | ❌（原版没有这套） | ✅ `Mod.Call` + loader 钩子 + 反射复制 |

**一句话**：它多出来的东西里，**真正有移植价值的是 #5–#14（影子沙盒的"通用化"和"看得见"）**；
#19（手写状态机）是**和影子沙盒功能重叠的备份路线**——有影子推演时它的价值只剩"低配兜底"，
却要占 2,785 行和每次游戏更新的校准成本；#20 在原版无对应物。

---

## 8. 工作量估计

按我们的实际约束（csc 4.0 / C# 5 / 无 Span / Harmony 2.4.3 / 无 tML 生命周期）估：

| # | 工作项 | 体量依据 | 量级 |
|---:|---|---|---|
| 1 | 语法/API 降级（`MathF`/`Clamp`/`Span`/`in`/`readonly`/`?.`/`$""`/`UnsafeAccessor`） | 688 行 | **中**（2–3 天） |
| 2 | 27 个钩子迁移（新增 18、改签名 5、与现有 11 组合并） | ~500 行回调 | **中**（3–5 天） |
| 3 | 影子作用域内核（嵌套 8 层、哨兵槽、rand/世界全局量 save/restore） | A 区 864 行 | **大**（5–7 天） |
| 4 | 影子 NPC 步进（`UpdateCollision`/重力/穿平台复刻） | ~200 行 | **中**（2–3 天，1.4.6.2 数值要重校） |
| 5 | 弹幕影子模拟 | 1,323 行 | **大**（5–8 天） |
| 6 | 多部件并查集装配体 | ~400 行 | **大**（3–6 天） |
| 7 | 衍生 NPC 溯源 | 412 行 | **中**（2–3 天） |
| 8 | 约 20 个 Boss 的手写状态机（25 个预测函数） | 2,785 行 | **大**（5–8 天，逐王校准才是大头） |
| 9 | 世界空间渲染器 | 3,284 行 | **中**（3–5 天，我们已有同样 batch 姿势） |
| 10 | 引擎每帧编排（分级/预算/缓存/队列） | 3,245 行 | **很大**（6–9 天） |
| 11 | 配置（31 项 → `ProjectionMod.json`；要做游戏内 UI 另算） | 164 行 | **小**（0.5–1 天；+UI 则 3–5 天） |
| 12 | `Mod.Call` 扩展 API / 第三方兼容层 | 74 + 约 100 行 | **小**（0.5 天）／建议不移植 |
| 13 | 联机与兼容回归（`NetMessage` 拦截、1.4.6.2 逐项自检） | — | **中**（2–3 天） |
| 14 | 验收（多 Boss 无头沙盒、性能预算、实战校准） | — | **大**（5–8 天） |

### 总评

| 路线 | 内容 | 人天 | 量级 |
|---|---|---:|---|
| **全量移植** | 上表 1–14 全做 | **45–60** | **很大**（单人 9–12 周；两人并行 5–6 周） |
| **只移植核心（Tier 1）** | 1、2、3、4、9、14（+ 单 Boss 轨迹 + 弹幕烘焙的最小版 5） | **25–35** | **大**（5–7 周） |
| **先验证（Tier 0）** | 2（钩子全集）+ 3（作用域）+ 单 Boss 轨迹 + 一个简化渲染 + 验收 | **10–14** | **中偏大**（2–3 周） |

最容易低估的三件事：

1. **引擎编排（#10）不是"搬 3,245 行"，是"把 Span 化管线改回数组管线再调通"** —— 6–9 天里一半是重构。
2. **手写状态机（#8）的校准成本远大于书写**：1.4.6.2 里 Boss 的 `aiStyle` 分支和数值与 1.4.4.9 有差异，
   二十来个 Boss/形态逐个实战对拍，才算完。
3. **验收（#14）没有捷径**：它 README 里"16 个大师 Boss 场景比特级零副作用一致性全部通过"是**它的**战绩，
   换到 1.4.6.2 + Harmony 上要**重跑一遍**，而这恰恰是唯一能证明"影子推演可信"的东西。

---

## 9. 建议

### 结论：**不全量移植；走「只移植核心」，并且先做 Tier 0 验证**

理由（按权重）：

1. **产品定位不同**。我们是**建造投影 / 蓝图打印** mod（`README.md`：把蓝图以幽灵块投到世界里照着摆），
   PathPrefetch 是**战斗预警叠层**。它一半以上（渲染器 3,284 + 引擎 3,245 + 手写状态机 2,785 ≈ 52%）的代码服务于一个我们**目前没有的功能**。
2. **它的框架耦合很薄（8.3%），但"减法"比"加法"划算**。核心三件套（27 钩子 + 影子作用域 + 轨迹渲染）
   才是不可替代的知识；`VanillaBossPredictors`(2,785)、`ModdedBeamDetector`(406)、
   loader/反射槽位（约 160）、`Mod.Call`(74) 合计 **3,400+ 行（19%）可以整块砍掉**，
   而且砍掉后影子沙盒反而更"通用"（不依赖任何手写状态机也能跑）。
3. **Tier 0 就能回答关键问题**：「原版 1.4.6.2 + Harmony 能不能稳定跑真实 AI 且零副作用」。
   我们的 spike 已经在 1 个 Boss 上回答了"能"，Tier 0 是把它扩到 27 钩子 + 3 个 Boss（世吞/骷髅王/机械骷髅王）
   + 一条可视化轨迹。**做不出来的话，后面 40 人天都是白花。**

### 分阶段（建议写进 ROADMAP，不写进 README）

| 阶段 | 内容 | 产出 | 人天 |
|---|---|---|---|
| **Tier 0** | 27 钩子从 spike 的 18 扩到全集（+3 处补漏）；作用域从单层扩到"可嵌套 + 每 tick 偏移"；3 个 Boss 无头沙盒 0 副作用验收；把轨迹画成一条单色折线 | 一个**能拿数据说话**的实验分支（`notes/` 一篇报告 + `tool/src/PathSpike.cs` 扩展） | 10–14 |
| **Tier 1** | 三段式预警配色 + 真实碰撞盒宽度的世界空间渲染；固定弹幕一次性烘焙；帧预算/性能档；JSON 配置项 | 可用的"单人 Boss 预警"体验 | 再加 15–20 |
| **Tier 2（可选）** | 多部件装配体、衍生 NPC 溯源、弹幕链路递归、弹幕级 Tier 分级 | 对齐 PathPrefetch 主功能 | 再加 15–20 |
| **永不** | 约 20 王的手写状态机、`Mod.Call`、loader/ModNPC 反射层、`ModdedBeamDetector` | — | 省 3,400+ 行 |

### 如果决定要移植（Tier ≥1），三条硬要求

1. **先改 Spike 的架构，再搬代码**：`ShadowSimGuard` 的"嵌套作用域 + 捕获缓冲 + 哨兵槽"必须先在我们
   现有 `PathSpike.cs` 里立住（Tier 0），否则直接搬 1,450 行会因为 Span 和 Harmony 的双重改动变成不可调试。
2. **钩子一律"按名字枚举 + Prefix/Postfix"**，绝不写死签名：本次评估实测已经出现 `NewProjectile` 多一个
   `NewProjectileModifier`、`Gore.NewGore` 少一个 `IEntitySource`、`Item.NewItem_Inner` 消失三个反例。
   我们 spike 的 `PatchGroup(Type, methodName, ...)` 就是为此写的，保留它。
3. **许可证动作**：PathPrefetch 是 **MIT / Copyright (c) 2026 Koko**。一旦有任何文件是从它派生/翻译而来：
   * 在 [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md) 的"一览"表里加一行（组件 / 位置 / MIT / 版权 / 用途）；
   * 派生文件头部保留 `Copyright (c) 2026 Koko` + MIT 声明；
   * 本文档这种"只做分析、引用少量片段"的形态**不算派生**（片段已标明出处与许可），但片段不要再扩散到 `src/`。

---

## 10. 附：证据与复现

| 证据 | 位置 / 命令 |
|---|---|
| 源码快照 | `_thirdparty\PathPrefetch`（`git log` 只有一条 `3c67ff6 feat: initial release v0.6.0`） |
| 行级统计 | `_thirdparty\analyze.ps1`（行数/空行/注释/语法标记）、`analyze2.ps1`（A/B/C 行级分类 + 特征直方图）、`analyze3.ps1`（27 个钩子签名 + 标识符普查） |
| 1.4.6.2 签名核对 | `_thirdparty\api-probe.ps1` / `api-probe2.ps1` / `api-probe3.ps1`：Mono.Cecil 读 `D:\steam\steamapps\common\Terraria\Terraria.exe`（`ProductVersion=1.4.6.2`） |
| 我方钩子现状 | [`tool/src/PathSpike.cs`](tool/src/PathSpike.cs) 的 `InstallPatches()`（第 1,605–1,706 行）与 [`notes/path-prefetch-spike.md`](notes/path-prefetch-spike.md) |
| 我方渲染姿势对照 | [`tool/src/Renderer.cs:213`](tool/src/Renderer.cs)（`sb.Begin(..., Main.GameViewMatrix.TransformationMatrix)`）、[`tool/src/GameHooks.cs:63`](tool/src/GameHooks.cs)（`Main.DrawInterface` prefix/postfix） |

复现步骤（在仓库外执行，不影响 `terraria-projection`）：

```powershell
# 1) 取源码（443 不通就用 codeload zip）
git clone --depth 1 https://github.com/dyx3364738934-dev/Terraria-PathPrefetch.git _thirdparty\PathPrefetch
# 2) 行数 / A-B-C / 钩子普查
pwsh -NoProfile -File _thirdparty\analyze2.ps1
pwsh -NoProfile -File _thirdparty\analyze3.ps1
# 3) 对游戏本体核 27 个钩子的签名
pwsh -NoProfile -File _thirdparty\api-probe.ps1
```

> 引用片段说明：本文只转述逻辑（§2 的"哨兵槽"与 §5 的签名事实），未复制对方的实现代码；
> 文中出现的类名/方法名为事实性引用，归属 **MIT © 2026 Koko**。
