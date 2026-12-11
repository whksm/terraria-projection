# #2 材料清单 HUD 不认「法杖类」放置物品（蜂巢魔棒 → 蜂巢块）

## 症状

背包里只有**蜂巢魔棒**（item 1129）时，蓝图里有蜂巢块（tile 225）的缺失格，
`NumPad2` 的材料清单仍显示“缺 蜂巢块 x N”；而 `NumPad7` 打印机其实能放（上一轮已修：不扣魔棒数量）。

## 根因：统计口径是「物品 ID」而不是「方块类型」

`Renderer.RebuildMaterials`（旧实现）：

```csharp
int item = MapItem(_tileToItem, c.type);   // 方块类型 → “那一个”物品 ID
counts[item] += 1;                         // 按物品 ID 计数
...
if (counts.TryGetValue(it.type, out have))  // 只在物品 ID 完全相等时才扣
    counts[it.type] = have - it.stack;
```

`_tileToItem` 是“每个方块 ID 只记**第一个**能放它的物品”。蜂巢块 225 的普通材料是
“蜂巢块（Honey Block）”，于是 `_tileToItem[225] = 蜂巢块`；背包里只有魔棒时，
`it.type == 1129` 与 key `蜂巢块ID` 不相等 → **扣不掉** → 一直报缺。

“能不能放”的正确判据是 **`Item.createTile == 方块类型`**（墙是 `createWall`），
和 `consumable` 无关；`consumable` 只决定**放完扣不扣数量**。

## 现在的口径

`tool/src/Renderer.cs`：

1. **按类型统计**缺失格：`needTile[tile类型]` / `needWall[墙类型]` 两张表（同一个 ID 在两张表里含义不同，不能混）。
2. **按 `createTile` / `createWall` 扣背包**：
   ```csharp
   int supply = it.consumable ? it.stack : int.MaxValue;   // 法杖类：不消耗 → 视为无限
   if (it.createTile >= 0 && needTile.ContainsKey(it.createTile)) ConsumeNeed(needTile, it.createTile, supply);
   if (it.createWall >= 0 && needWall.ContainsKey(it.createWall)) ConsumeNeed(needWall, it.createWall, supply);
   ```
   - `consumable == true`（普通材料）能顶 `stack` 格；
   - `consumable == false`（魔棒/法杖）：原版放置**不扣数量** → 该类型直接算“够了”，不再报缺。
3. 显示名仍用 `_tileToItem` / `_wallToItem`，但建表改成**两遍**：
   先收 `consumable == true` 的普通材料（名字更像材料：蜂巢块、草种子…），
   第二遍再给没人认领的类型补上非消耗放置物（魔棒）。
4. `createTile/createWall` 的“不能放”是 **-1**，`0` 是泥土方块（TileID 0，见 `notes/bp-format-dirt.md`），
   所以判据从 `> 0` 改成 `>= 0`。

## 同类物品清单（不是只有蜂巢魔棒）

`Item.SetDefaults` 的复位块里 `consumable = false; createTile = -1; createWall = -1;` 是**默认值**
（反编译 `Terraria.exe` 1.4.6.2，`ilspycmd -t Terraria.Item`，第 41189-41191 行附近），
1461 个 case 显式写 `consumable = true`。于是
**`createTile >= 0 && !consumable` = “能放方块但不消耗”**，这一类就是会踩坑的：

按 case 逐个解析 `SetDefaults` 得到的静态清单（1.4.6.x，11 个）：

| item | 放置的 tile | 说明 |
|---|---|---|
| 213 | 2 草地 | 再生法杖（Staff of Regrowth） |
| 832 | 191 生命木 | 生命木魔棒 |
| 932 | 194 骨块 | 骨棒（Bone Wand） |
| 933 | 192 树叶 | 树叶魔棒 |
| 1129 | 225 蜂巢块 | **蜂巢魔棒（用户报的就是它）** |
| 2203 | 307 蒸汽朋克锅炉 | 蒸汽朋克锅炉 |
| 2204 | 308 蜂蜜分配机 | 蜂蜜分配机 |
| 3360 | 383 生命红木 | 生命红木魔棒 |
| 3361 | 384 红木树叶 | 红木树叶魔棒 |
| 4460 | 552 沙堡桶 | 沙堡桶 |
| 5295 | 2 草地 | 再生之斧（Axe of Regrowth，1.4.4+） |

> 早前 `notes/printer-objects.md` 里写的“骨棒(29) / 树叶魔棒(740)”是记错了：
> 29 没有任何 `createTile`（`notes` 里那两行请以本文为准），真正的骨棒是 **932**、树叶魔棒是 **933**。

上面这张表是**静态分析**（每个 `case` 块里 `createTile` 与是否显式 `consumable = true`）得到的，
版本升级后可能变。所以插件另外在**运行时**会打一条权威清单（只打一次）：

```text
材料清单: 非消耗放置物品（原版放置不扣数量）共 N 个: item=213 … tile=2 | item=832 … tile=191 | …
```

实现：`Renderer.LogNonConsumablePlaceables`（在 `EnsureItemMaps` 建表时调一次）。

## `Printer` 的选料逻辑：确认不需要改

- `Printer.BuildTileSlots`（方块）与 `BuildWallSlots`（墙）只按 `createTile` / `createWall` 建表，
  **完全没有**看 `consumable` —— 所以法杖类一直能被打印机选中（这也是上一轮“不扣数量”生效的前提）。
- `TryPlaceBlock` 拿到槽位后只校验 `type == want.type`；`Consume()` 里 `if (!it.consumable)` 不扣数量。
- 本轮只把 `createTile <= 0` 改成 `< 0`（泥土 = 0 才不会被排除），**选料语义没变**。

## 验证方法

1. 背包里**只留蜂巢魔棒**（把蜂巢块放箱子），蓝图里放 5 个蜂巢块；
2. `NumPad2` 材料清单：应显示 **“材料齐全 ✓”** 或不再列出蜂巢块（不再出现“缺 蜂巢块 x5”）；
3. 换成普通材料（土块）验证反向：背包不够时**必须照旧报缺**（不能被 `int.MaxValue` 逻辑误伤）；
4. 看一眼 `ProjectionMod.log` 里的 `材料清单: 非消耗放置物品…共 N 个` 那行，确认清单与上表一致；
5. `NumPad7` 打印：日志出现 `使用非消耗物品放置 type=225 item=1129（不扣数量）`，魔棒仍在背包。

## 复现命令（不需要游戏）

`Renderer.cs` 这部分依赖游戏的 `Item`/`ContentSamples`，无法脱离游戏跑单测，
只能靠上面的实机对照；格式/解析相关的回归见 `tool/tests/run-format-tests.ps1`。
