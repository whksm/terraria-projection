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
