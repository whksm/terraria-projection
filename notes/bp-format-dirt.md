# #10 蓝图格式支持泥土（TileID 0）：可选第 13 列

## 症状

蓝图里放不住泥土。编辑器画出泥土格、保存后重新打开变成空地；游戏里框选抓取到泥土格，
投影也不显示。

## 根因：`type=0` 有两个含义

`.bp` 一行一格：`x,y,type,wall,frameX,frameY,wire,actuator,slope,halfBrick,paint,wallPaint`（12 列）。

- 格式约定 **`type=0` = 这一格没有方块**（纯墙格、纯电线格都靠它）。
- 泰拉瑞亚里 **泥土的 TileID 恰好也是 0**（`TileID.Dirt = 0`）。

两者撞在一起，所以泥土写进去读出来就是“没有方块”。这不只是编辑器的问题：游戏端
`Blueprint.cs` 的 `BpCell.IsEmpty`、渲染/验证/打印机/自动补料/放置限制全都用 `type != 0`
判断“有没有方块”，一共 20 多处。**改语义（让 type=0 表示泥土）会破坏所有老蓝图**，
所以只能在格式上加显式标记。

## 方案选型

| 方案 | 说明 | 评价 |
|---|---|---|
| **A. 第 13 列 `hasTile`（可选）** | 1 = 本行 `type` 是真方块；缺省/0 = 老语义 | ✅ 采用 |
| B. 末尾追加 `# key=value` 注释行 | 例如 `#!dirt=3,17;9,4` 列出泥土坐标 | ❌ 丢一行就全错；坐标列表要跟着重命名/移动维护；与“先者为准/坏行跳过”的容错风格冲突 |
| C. 改语义（type=0 = 泥土） | — | ❌ 所有老蓝图立刻变成“全是泥土”，破坏兼容 |
| D. 用别的列夹带（如 frameY=-2 哨兵） | — | ❌ 隐式魔法值，帧是真实数据，工具链（编辑器、外部脚本）都会误读 |

**选 A 的关键理由：可以做到“老文件零改动”。**

- 列序不动，只**追加**在第 13 位：老读取器的分支是 `p.Length >= 6` / `>= 12`，
  多出来的列它看不见，**不会报错**。
- 只在**泥土行**才写这一列（`type==0 && hasTile`）。其余行输出与旧版**逐字节相同**，
  所以老蓝图 `load → save` 出来的文件一个字节都不变（自测里就是这么断言的）。
- 每行自带语义，不依赖文件级全局状态：单行就能读懂，删行/排序/合并都不会互相污染。
- 这个格式本来就允许每行列数不同（4 / 6 / 12 列混排是既有测试用例 `mixed.bp`），
  第 13 列只是这个宽容规则的又一次使用。

## 精确规则

读（`Blueprint.Load` / 编辑器 `parseBlueprint`）：

```text
c.hasTile = (type != 0)                       // 老语义：type != 0 就算有方块
if (列数 >= 13) {
    c.hasTile = (第 13 列 != "0")             // 与 actuator/halfBrick 同一个宽容规则：非 "0" 即为真
    if (type != 0) c.hasTile = true           // 13 列被手写成 0 也绝不丢方块
}
c.IsEmpty = (!c.hasTile && wall == 0)
```

写（`Blueprint.Save` / 编辑器 `serializeCells`）：

```text
line = x,y,type,wall,frameX,frameY,wire,actuator,slope,halfBrick,paint,wallPaint
if (hasTile && type == 0) line += ",1"        // 只有泥土追加第 13 列
```

所以：

| 格子 | 输出 |
|---|---|
| 石块 | `0,0,1,0,-1,-1,0,0,0,0,0,0` |
| **泥土** | `0,0,0,0,-1,-1,0,0,0,0,0,0,1` |
| 泥土 + 墙 + 斜坡 | `3,0,0,3,-1,-1,0,0,1,0,0,0,1` |
| 纯墙格（无方块） | `2,0,0,4,-1,-1,0,0,0,0,0,0` |
| 老文件里 `type=0` 的行 | 读成“没有方块”，保存仍是 12 列 |

## 兼容性

- **老文件 → 新代码**：4 / 6 / 12 列全部照旧，语义完全不变（`hasTile` 由 `type != 0` 推导）。
- **老文件 → 新代码 → 保存**：除“泥土无法表达”这一点外，输出与输入**逐字节相同**（自测 B/C 段）。
- **新文件 → 新代码**：泥土读回来仍是泥土（`hasTile=1, type=0`），墙/斜坡/漆等字段照常。
- **新文件 → 老版本程序**（1.3.0 及以前的 DLL、装过旧版的用户）：只读前 12 列，
  **不会崩、不会报错**，泥土格降级成“空地”显示（投影不画、打印机不铺）。这是有意接受的折衷：
  想要泥土就升级插件，不想升级就只是看不到那一层泥土。自测第 ⑤ 段用一个“老读取器”的复刻验证了这点。

## 代码改动

游戏端（`tool/src/`）：

- `Blueprint.cs`：`BpCell` 增加 `bool hasTile`；`IsEmpty => !hasTile && wall == 0`；
  `Load` 读第 13 列；`Save` 只在泥土行追加 `,1`。
- `WorldUtil.cs`：`CellFromTile` 用 `t.active()` 填 `hasTile`（框选抓取泥土不再丢）；
  `ItemMatches` / `CanLikelyPlace` 改用 `hasTile`。
- `Renderer.cs`：投影渲染的 `wantTile = cell.hasTile`；`Calibrate` 收集类型时用 `hasTile`；
  `TileTexture` 允许 `type == 0`（泥土用真实贴图，不再退化成物品图标）。
- `BlueprintOps.cs`：`Verify` 的缺块/错块判定改用 `hasTile`。
- `Printer.cs`：方块扫描 `if (!c.hasTile) continue;`；`RepairShapes` 同理；选料表 `createTile < 0` 才排除。
- `AutoFetch.cs` / `SnapPlace.cs` / `Restrictor.cs` / `GameHooks.cs`：缺料判定改 `hasTile`。

编辑器（`editor/blueprint-editor.html`）：

- 格子模型加了 `hasTile`（`emptyCell/cloneCell/cellsEqual/isBlankCell/CELL_KEYS`）；
  `parseBlueprint` 读第 13 列并额外统计 `dirt` 数量；`serializeCells` 只在泥土行补 `,1`。
- 渲染/悬停提示/统计/一键替换/映射表全部按 `hasTile` 判断“有没有方块”；
- “当前属性”里新增 **「有方块」勾选框**：勾上（默认）画方块，取消就只放墙/电线；
  `type` 填 `0` 且勾着 = 画泥土；从调色板点「土块(0)」也会自动勾上。
- 调色板里泥土(`0`) 一直是可选的，现在补了手工配色 `#7a5a42`（棕色）。

## `Item.createTile` 的同类坑（顺带修的）

泥土还暴露了一个隐蔽问题：`Item.createTile` 的“不能放方块”值是 **-1**，而 **0 是泥土**。
插件里原本有几处写的是 `createTile <= 0`，把泥土方块物品当成“不能放置”：

| 位置 | 原判断 | 改成 |
|---|---|---|
| `AutoFetch.DoFetch` | `createTile <= 0 && createWall <= 0` | `< 0` |
| `GhostHooks.TryDirectPlace`（`GameHooks.cs`） | `createTile <= 0` / `tileType <= 0` | `< 0` |
| `Printer.TryPlaceBlock` | `type <= 0` | `< 0` |
| `Printer.BuildTileSlots` | `createTile <= 0` | `< 0` |
| `Restrictor.AllowPlace` | `createTile <= 0 && createWall <= 0` | `< 0` |
| `Renderer.EnsureItemMaps` | `createTile > 0` | `>= 0` |
| `Renderer.RebuildMaterials` | 按物品 ID 扣 | 按 `createTile` 类型扣（见 `notes/material-list.md`） |

墙（`createWall`）不受影响：WallID 0 确实是“没有墙”。

## 测试（可复现）

游戏端（不需要游戏，`Blueprint.cs` 不依赖 Terraria/XNA）：

```powershell
pwsh -NoProfile -File tool\tests\run-format-tests.ps1     # 34 项
```

编辑器（无头 Chrome，从 HTML 里原样提取核心逻辑）：

```powershell
pwsh -NoProfile -File editor\_selftest\format-dirt-test.ps1   # 38 项
```

覆盖：

1. 老文件 4 / 6 / 12 列读入语义不变；12 列文件 `load → save` **逐字节相同**；
2. 泥土（第 13 列）能存、能读回、二次往返幂等，且**只有泥土行**多这一列；
3. 第 13 列写 `0` 时退回老语义，写 `0` 但 `type != 0` 也不丢方块；
4. 混合文件（泥土 + 老格式 + 坏行）往返稳定；
5. 编辑器侧画笔落格、吸管复制、一键替换（`0` 作源/作目标）、统计都认泥土；
6. 用“老读取器”的复刻验证新文件对老版本程序不崩、只是泥土降级。

## 手动验证（游戏里）

1. 用编辑器画一片泥土（调色板搜「土」，或 `type` 填 0），保存成 `.bp`；
2. 游戏里 NumPad6 加载，投影应显示泥土幽灵块（棕色贴图，不是空地）；
3. 手持土块走过去，`NumPad7` 打印机应能铺（日志 `打印机: 方块 (x,y) type=0`）；
4. 木剑框选一片含泥土的建筑保存（NumPad5），文件里泥土行带 `,1`；
5. 用旧版 DLL 加载同一个文件：不崩、不报错，泥土格显示为空地（预期）。
