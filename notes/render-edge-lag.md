# #1 屏幕边缘幽灵块“移动时撕裂 / 跟不上”：**放弃修复**（时间盒到点，根因否掉了原假设）

结论先写：**没改渲染代码。** 按时间盒规则（改不到 20 行就放弃）这里遇到的问题更靠前——
代码里**没有**“用上一帧 `screenPosition` 做裁剪”这回事，反编译逐行核对后可以证明
游戏在同一帧里给“世界方块”和“DrawInterface”用的是**同一个** `screenPosition`。
所以原假设（裁剪用的相机位置是上一帧的）不成立，盲目加余量/重取相机只会掩盖症状。

## 1. 代码现状：相机状态是每帧在绘制回调里现读的

`tool/src/Renderer.cs`（`Draw()` 是 `Main.DrawInterface` 的 Harmony **prefix**）：

| 行 | 代码 | 说明 |
|---|---|---|
| 813-815 | `Vector2 zoom = Main.GameViewMatrix.Zoom;` | 缩放现读 |
| 817-820 | `vx0/vy0/vx1/vy1` = `screenPosition` ± `screenWidth/zoom`，**外面再各留 2 格** | 可见裁剪矩形：**每次调用现算**，没有缓存字段 |
| 268-269 / 936-937 / 1066-1067 / 224-225 | `dx = x * 16 - (int)Main.screenPosition.X` | 落笔位置也是现读 |
| 800 | 注释：`在 Main.DrawInterface 的 Prefix 中调用` | 与游戏世界绘制在同一帧 |

Renderer 里没有任何“上一帧的相机/视口”缓存：`_tileFrames` / `_wallFrames` 只缓存**贴图帧**
（内容），`_tileTexCache` / `_itemTexCache` 缓存贴图，都和位置无关。

## 2. 反编译核对：同一帧内世界与 UI 用的是同一个 camera

用 `ilspycmd` 反编译 **`D:\steam\steamapps\common\Terraria\Terraria.exe`（游戏当前 1.4.6.2）**：

```powershell
C:\Users\16356\.dotnet\tools\ilspycmd.exe -t Terraria.Main "D:\steam\steamapps\common\Terraria\Terraria.exe" > $env:TEMP\tc-decompile\Main.cs
```

（下面的行号是这个反编译产物的行号，换版本会漂。）

1. `Main.Draw(GameTime)`（第 62943 行）→ `DoDraw(gameTime)`，整帧绘制都在这一个方法里。
2. `DoDraw` 里第 **63327** 行 `Vector2 vector = screenPosition;` 先把相机存起来；
   接着第 **63331** 行 `screenPosition += BackgroundViewMatrix.Translation;` 只是**给背景视差临时加偏移**；
   第 **63409** 行 `screenPosition = vector;` **在画任何方块之前就恢复了**。
3. 第 **63526-63527** 行 `PlayerInput.SetZoom_World(); DoDraw_WallsTilesNPCs();` —— 这里画世界方块。
4. 第 **63736** 行 `DrawInterface(gameTime);` —— 在同一个 `DoDraw` 末尾调用，**中间再没有任何对
   `screenPosition` / `screenWidth` / `screenHeight` / `Zoom` 的写入**。
5. 第 **2942** 行 `public static Matrix Transform => GameViewMatrix.TransformationMatrix;`
   —— 世界绘制用的 `Transform` 与本插件用的 `Main.GameViewMatrix.TransformationMatrix`
   **是同一个属性**（都不含 `-screenPosition`，所以两边都手动减 `screenPosition`，
   见游戏自身的 `ParticleSystem_World_*.Settings.AnchorPosition = -screenPosition`、
   战斗文字 `position.X - screenPosition.X` 等写法）。

也就是说：`DrawInterface` prefix 里读到的 `Main.screenPosition`，和**同一帧**画方块用的是同一个值。
两次读取同一个静态字段、中间没有任何写入 —— “幽灵块比世界慢一帧”在几何上不可能由它产生。
`+= 2 格余量` 也已经存在（第 818-820 行）。

## 3. 那真正的原因是什么？（未验证，按优先级列）

唯一还能造成“只有边缘出问题、且只在移动时”的机制是：**世界方块不是直画，而是走渲染目标**。

`DoDraw_Tiles_Solid()`（第 64633 行）：

```csharp
if (drawToScreen) { DrawTiles(solidLayer: true); }
else { spriteBatch.Draw(tileTarget.Texture, tileTarget.Position - screenPosition, Color.White); }
```

`drawToScreen = Lighting.UpdateEveryFrame`（`DoDraw` 第 63050 行赋值）。当它为 false（部分光照模式）时，
方块来自 `tileTarget` / `tile2Target` 这两个渲染目标，**它的内容有自己的重画节奏**，
合成时用 `tileTarget.Position - screenPosition` 贴回来。此时：
- 世界在屏幕边缘可能出现“内容还是上一次渲染的、位置却已经跟着相机挪了”的错位；
- 而插件画的幽灵块是**当帧直画**，于是看起来像“幽灵块撕了/跟不上了”——
  但其实是**世界那层在边缘落后**，幽灵块是对的。

这条假设可以零成本证伪/证实：**游戏设置里把光照模式切到「彩色」（Color）**，再走一段看看。
彩色模式下 `Lighting.UpdateEveryFrame == true` → `drawToScreen == true` → 方块直画，
如果边缘撕裂消失，就说明问题在世界那层渲染目标，而不是插件。

第二个待查项：`Main.screenWidth/Height` 的单位。反编译里它被当成**世界像素**用
（第 22741 行 `Rectangle((int)screenPosition.X - 800, ..., screenWidth + 1600, ...)`），
而插件第 819 行又除了一个 `zoom`。缩放 = 1 时无差别；缩放 ≠ 1 时余量会偏，
偏哪边取决于游戏怎么给它赋值（`screenWidth` 的每帧赋值不在 `Main.cs` 里，还没定位到）。
这条只会让**画面边缘多画/少画几个看不见的格**，不解释“撕裂”，但值得以后核一下。

## 4. 为什么不硬改

- 原假设被否掉后，剩下的候选原因都要**在游戏里看现象**才能定位；本会话不能启动游戏。
- 能想到的“小改”（把可见矩形余量从 2 格加到 4 格、或者每帧把 ops 缓存清一遍）都不对症：
  余量只影响**屏幕外**的格，缓存本来就没有。
- 真要按第 3 节的假设修，正确做法是让幽灵块跟随**渲染目标的位置**（读 `Main.tileTarget.Position`），
  但那是**只在 `drawToScreen == false` 时才该生效**的一条分支，改错方向会让所有光照模式下的投影
  整体偏移。这种改动必须先在游戏里 A/B 验证，不能盲提交。

## 5. 下次要怎么一次定位（建议的实测步骤）

1. 光照模式切「彩色」走一遍；再切「复古」走一遍，对比边缘撕裂是否只在其中一种出现；
2. 若要更硬的证据：临时在 `Renderer.Draw()` 里每秒打一行
   `Bootstrap.Log("cam: " + Main.screenPosition + " | zoom " + Main.GameViewMatrix.Zoom.X +
   " | drawToScreen " + ... )`，同时记录世界方块贴图来源（需要反射 `Main.drawToScreen`），
   看撕裂发生的那一帧两者是否一致；
3. 另一条 A/B：把 `Renderer.Draw()` 的调用点从 `DrawInterface` **prefix** 换到
   `Main.DoDraw` 的 postfix（或 `TileDrawing` 之后），如果撕裂消失，就锁定是“绘制阶段”问题
   （那属于游戏渲染目标的行为，插件这边只能跟随，不能消除）。

## 6. 涉及文件 / 状态

- `tool/src/Renderer.cs`：**未改动**（本批次只改了与泥土/材料相关的行）。
- 本文（`notes/render-edge-lag.md`）。
- 相关结论已同步到 `ROADMAP.md` 的「已知问题」。

---

# 第二次定位：**右/下边缘幽灵块缺失 = 裁剪坐标系算错**（已修）

上次（第 1 节）否掉的是「相机值慢一帧」，那个结论仍然成立。这次报的现象是**新的、静态的**：
幽灵方块**左侧/上侧正常、右侧和下侧缺一条**。这跟「移动时撕裂」不是同一个问题，
它不需要任何时序假设就能复现 —— 只要**缩放 ≠ 1**。

## 7. 矩阵语义（反编译确认，不是猜的）

反编译 `Terraria.Graphics.SpriteViewMatrix`（游戏当前 1.4.6.2）：

```csharp
// SpriteViewMatrix.Rebuild()
Vector2 vector  = new Vector2(viewport.Width, viewport.Height);      // 设备像素
Vector2 vector2 = Utils.Round(_zoom / (1f / 128f)) * (1f / 128f);    // 缩放量化到 1/128
Vector2 vector3 = vector * 0.5f;
Vector2 translation = Utils.Round(vector3 - vector3 / vector2);      // 整数像素的“收缩量” T
_zoomMatrix          = Matrix.CreateTranslation(-T) * Matrix.CreateScale(vector2);
_transformationMatrix = identity * _zoomMatrix * Matrix.CreateTranslation(0.00390625f, ...);
```

所以 `Main.GameViewMatrix.TransformationMatrix`：

| 量 | 值 | 含义 |
|---|---|---|
| M11 / M22 | `round(Zoom, 1/128)` | 纯缩放 |
| M41 / M42 | `-T·z + 0.0039` | 把缩放的中心钉在**屏幕中心**上 |
| `Translation` | `T = round(半屏 - 半屏/Zoom)` | 可见区域相对未缩放区域的收缩量 |

三个关键结论：

1. **矩阵里没有 `-screenPosition`**（上次的结论对）：所以插件自己减 `screenPosition` 是**必须的**，
   不是双重变换。绘制坐标 `x*16 - (int)screenPosition.X` 这一套是对的。
2. **矩阵的缩放是「以屏幕中心为轴」**，不是以 `screenPosition`（左上角）为轴。
3. 因此可见世界矩形 = `screenPosition + T` 起、宽高 `= 屏宽 - 2T`（= `屏宽/Zoom`），**居中收缩**。
   游戏的 `Camera.ScaledPosition` / `Camera.ScaledSize` 就是这么定义的，
   `Main.GetAreaToLight()`、`ClampScreenPositionToWorld()`、`PlayerInput.SetZoom_MouseInWorld()`
   全都用这套；`PlayerFocusedScreenPosition()` 也印证：`screenPosition = 玩家中心 - UnscaledSize/2`。

**旧裁剪错在哪**：它按「左对齐」算 —— `vx0 = screenPosition/16`、`vx1 = (screenPosition + 屏宽/Zoom)/16`。
缩放 = 1 时两者等价（所以以前在 1080p 上一直没暴露）；缩放 > 1 时可见框是居中收缩的，
于是旧算法**左侧/上侧多算**（无害，只是多画了屏外的格），**右侧/下侧少算** —— 那一条就是缺失的幽灵块。

缩放为什么常不等于 1：`Main.DoDraw` 每帧算
`ForcedMinimumZoom = max(1, screenWidth/1920, screenHeight/1200)`；
窗口比 1920×1200 大就**强制放大**，与玩家的「缩放」设置无关。4K 下 `Zoom` 直接是 2。

## 8. 实测数据（来自游戏目录 `ProjectionMod.log` 的 heartbeat 行）

日志里 `zoom=1.33` 与 `zoom=1.00` 交替出现 —— 也就是分辨率/缩放不同的时候现象应该不同，
可复现的就是 1.33 那一档（2560×1440 全屏，forced zoom = 2560/1920 = 1.333）。
用复刻 `SpriteViewMatrix.Rebuild` 的小程序（`tool/build/culltest/`，不进仓库）算出来的对比：

| 屏幕 | 缩放 | T | 旧裁剪（左对齐） | 新裁剪（居中，= 逆矩阵） | 差异 |
|---|---|---|---|---|---|
| 2560×1440 | 1.3333 | 322,181 | vx 3056..3180 / vy 178..250 | vx 3076..3200 / vy 190..261 | **右少 20 格、下少 11 格**（320/181 px）；左多 20、上多 12 |
| 2560×1440 | 2.0 | 640,360 | vx 3056..3140 / vy 178..227 | vx 3096..3180 / vy 201..250 | **右少 40 格、下少 23 格** |
| 1920×1080 | 1.0 | 0,0 | vx 3084..3208 | vx 3084..3208 | 0（这就是它一直没暴露的原因） |
| 3840×2160 | 2.0 | 960,540 | vx 6248..6372 / vy 310..382 | vx 6308..6432 / vy 344..415 | **右少 60 格、下少 33 格** |

（对应 `screenPosition = (48938, 2891)`，即日志里 13:19:46 那一帧。）
第三列是独立证据：把屏幕四角用 `TransformationMatrix` 的逆矩阵打回世界得到的范围，
和「新算法」只差 ±2 格余量（±1 格浮动来自矩阵里那个 0.00390625 的 pixel-perfect 平移 + float 精度）。

## 9. 选了方案 B，以及为什么不是 A

- **B：绘制仍是「屏幕空间坐标 + `TransformationMatrix`」，裁剪改成矩阵反推出的世界范围。**
- 不选 A（`Matrix.Identity` + 纯屏幕坐标）：游戏自己画方块就是这个写法
  （`TileDrawing.DrawSingleTile` 全部是 `tileX*16 - screenPosition.X` 再套同一个矩阵），
  用恒等矩阵会让幽灵块在缩放 ≠ 1 时**整体错位**；要在 A 里对齐，就得自己把坐标乘一遍矩阵 ——
  那本质上就是 B，还多一份可能算错的变换。
- 实现上没有真的去求逆矩阵：`GameViewMatrix.Translation` 就是矩阵里那个平移量，
  直接用它反推可见范围，等价于游戏的 `Camera.ScaledPosition/ScaledSize`，**裁剪与绘制同源**且零额外成本。
  逆矩阵只在诊断日志里算，作为独立证据。

## 10. 改动清单（`tool/src/Renderer.cs`，+110 / −18）

| 位置 | 改动 |
|---|---|
| 新增 `CullMarginTiles = 2` | 余量常量，两处裁剪共用（原来是 ±1 / ±2 各写一套） |
| 新增 `ComputeCullRect()` | 唯一的裁剪来源：`screenPosition + Translation` 到 `screenPosition + 屏宽 - Translation` |
| `DrawWireOverlays()`（原 185–191） | 6 行旧裁剪 → 调用 `ComputeCullRect`（余量 ±1 → ±2 统一） |
| `Draw()`（原 817–824） | 8 行旧裁剪 → 调用 `ComputeCullRect` |
| 新增 `LogCullDiag()` | 限频诊断日志：`screen/pos/zoom/M11 M22 M41 M42` + 旧/新/逆矩阵三套范围 + 旧算法白裁格数 |
| 主循环 4 处 `> maxX` | 改成 `>= maxX`：`Main.tile` 合法下标是 `0..maxTilesX-1`，裁剪放宽到世界边缘后越界读会抛 IndexOutOfRange |

> 电线和促动器叠画那处（`DrawWireOverlays`）也一起改了 —— 它用的是同一个矩阵、同一个余量，
> 且是同一份 `ComputeCullRect`，不额外增加风险；难度只在「一处写错另一处对」上，共用函数正好消掉这个风险。

## 11. 怎么验（改完必须由人看画面，本会话看不到）

1. 进游戏，看游戏目录 `ProjectionMod.log` 里的 `cull:` 行（首次进入打一条，之后分辨率/缩放变了才再打）：
   - `新 vx .. vy` 与 `逆矩阵 vx .. vy` 应只差 **±2 格**（余量）；
   - `旧算法右/下各被白裁 N/N 格`：2560×1440 时应是 `20/11`，4K 全屏应是 `60/33`，1080p 应是 `0/0`。
     若你那行是 `0/0`，说明当时缩放是 1，**这条 bug 本来就该看不见**——那就把缩放调到 1.33/2 再看一次。
2. 站到蓝图**右侧边缘**：之前断掉的那一条（≈20 格 ≈ 屏幕宽的 1/8）应该补齐；**下边缘**同理。
3. 左右走一段，确认没有出现新的撕裂/错位（若有，说明第 3 节猜的渲染目标滞后还在，那是另一回事）。
4. 缩放调回 1.00 再看一眼：行为应与旧版完全一致（此时新旧裁剪相同）。

回滚：`Copy-Item 'D:\steam\steamapps\common\Terraria\ProjectionMod.dll.bak-边缘裁剪-132418' 'D:\steam\steamapps\common\Terraria\ProjectionMod.dll' -Force`

验证限制（如实）：本会话看不到游戏画面，所以**只做到了代码级验证** ——
编译 0 error / 0 warning、`verify-dll.ps1` 全项通过、裁剪公式与「矩阵逆推」在 5 组参数下逐格一致、
以及与游戏自身 `GetAreaToLight` 同源。**画面是否补齐、是否引入新撕裂，仍需第 11 节的实测确认。**

