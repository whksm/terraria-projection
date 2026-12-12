# #11 联机打印 —— 反编译调研

> 对象：`D:\steam\steamapps\common\Terraria\Terraria.exe`（**1.4.6.2**）
> 工具：`ilspycmd 8.2.0`，整程序集反编译；编译参考程序集仍是 `tool/build/Terraria.exe`（**1.4.5.8**）
> 结论一句话：**1.4 的「Host & Play」是子进程模型 —— 本进程永远是客户端，不可能是服务器；
> 但「我是不是房主」有可靠字段 `Netplay.IsHostAndPlay`，服务端对客户端发来的方块更新包（msg 20）
> 不做校验、直接接受并转发。所以 #11 的可行边界是「Host & Play 房主」，实现按这条走。**

---

## 1. 怎么可靠判断「主机」

### 1.1 先说结论（和原计划不一样的地方）

原计划假设「Host & Play 时本进程既是客户端又是服务器」。**1.4.6.2 不是这样**：

`Main.HostAndPlay()`（`Main.cs:53071`，`internal static void`）把服务端**拉成另一个进程**：

```csharp
// Main.cs:53091-53128（HostAndPlay 尾部）
tServer = new Process();
...
tServer.StartInfo.FileName = "TerrariaServer.exe";      // ← 独立进程
tServer.StartInfo.Arguments = text;
tServer.StartInfo.UseShellExecute = false;
tServer.StartInfo.CreateNoWindow = true;
if (SocialAPI.Network != null) SocialAPI.Network.LaunchLocalServer(tServer, MenuServerMode);
else tServer.Start();
...
Netplay.SetRemoteIP("127.0.0.1");
Netplay.ListenPort = 7777;
Netplay.IsHostAndPlay = true;                          // ← 唯一的「我是房主」标记
autoPass = true;
Netplay.StartTcpClient();                              // ← 本进程走客户端连接
menuMode = 10;
```

所以在一个 `Terraria.exe` 进程里：

| 场景 | `Main.netMode` | `Main.dedServ` | 本进程角色 |
|---|---|---|---|
| 单人 | `0` | `false` | 世界同时是「服务端 + 客户端」，没有网络 |
| 进别人房间 | `1` | `false` | 纯客户端 |
| **Host & Play（自己开房）** | **`1`** | `false` | **客户端**；服务端是子进程 `TerrariaServer.exe` |
| 专用服务端进程 | `2` | `true` | 纯服务端（没有本地玩家） |

`Main.netMode = 2` 只出现在两处，且都只在服务端进程里：
- `Main.Initialize()`：`if (dedServ) netMode = 2;`（`Main.cs:6728-6731`）
- `Netplay.InitializeServer()`：`Main.netMode = 2;`（`Netplay.cs:331`），只被 `Netplay.StartServer()`
  （`Netplay.cs:308`）调用，而 `StartServer()` 全程序集只有一个调用点 —— 专用服务端启动流程
  `Main.cs:5994`（那一段前面就是 `dedServ = true;`、`Console.Title = "Terraria Server ..."`）。

**⇒ 「本进程既是客户端又是服务器」在 1.4.6.2 里不存在，判定不出这种状态 —— 也不需要判它。
真正需要判的是「我是不是房主」，这一项有可靠依据。**

### 1.2 主机判定依据（用到的字段 + 反编译片段）

**主依据：`Netplay.IsHostAndPlay`（`public static bool`）**

```csharp
// Netplay.cs:83
public static bool IsHostAndPlay;
```

- 置 `true`：`Main.HostAndPlay()` 里 `Netplay.IsHostAndPlay = true;`（`Main.cs:53124`，**全程序集唯一置 true 处**，
  且紧跟在 `Netplay.SetRemoteIP("127.0.0.1")` 之后）。
- 置 `false`：`Netplay.ServerIP` 的 setter（`Netplay.cs:137-148`）

```csharp
public static IPAddress ServerIP
{
    get { return _serverIP; }
    private set { IsHostAndPlay = false; _serverIP = value; }
}
```

  即「任何一次重新指定服务器地址 = 不再是刚才那个房主」。Host & Play 里 `SetRemoteIP` 在**置 true 之前**
  调用，所以不冲突；玩家退回菜单/重连时会被自动清掉，正好是我们想要的语义。
- 校验点也印证了它的含义：`Main.cs:49693`
  `else if (Netplay.IsHostAndPlay && tServer != null && tServer.HasExited) statusText = Lang.menu...ServerStartFailed;`
  —— 游戏自己就是拿它和「房主那个子进程」配对的。

**辅助依据（用于降噪，不作为唯一判据）：`Netplay.ServerIP`**
`public static IPAddress`（1.4.5.8 参考程序集里就存在）。Host & Play 一定是 `127.0.0.1`（`Main.cs:53122`）。
拿它和 `IPAddress.Loopback` 比较，可以发现「flag 被清掉但确实连的是本机」的漏判；
**不使用** `Netplay.TcpListener` / `Netplay.IsListening`：这两个在专用服务端进程里才有意义，
客户端进程里 `TcpListener` 恒为 `null`（`Netplay.cs:87`，只在 `InitializeServer()` 里 new，`Netplay.cs:340`），
拿它当客户端线索只会造成误判。

**明确不用的线索**（记录一下免得以后又绕回去）：

| 线索 | 为什么不用 |
|---|---|
| `Main.netMode` 单独 | 单人 `0` / 客户端 `1` / 服务端 `2`，Host & Play 与「进别人房间」都是 `1`，区分不了 |
| `Main.dedServ` | 只在专用服务端进程为 `true`，客户端恒 `false`，与「房主」无关 |
| `Main.myPlayer` | 客户端是本玩家槽位（常为 0）、专用服务端是 255；只能区分「有没有本地玩家」，区分不了房主 |
| `Netplay.TcpListener` / `IsListening` | 见上，客户端进程里恒 `null` / `true`，无区分力 |
| `Netplay.Clients[i].State` | 客户端进程里这个数组虽然存在，但从不被填 —— 它是服务端用的 |
| `Main.tServer`（房主子进程） | 是 `private static Process`（`Main.cs:976`），读它只能靠反射，太脆 |

### 1.3 判定条件（最终实现）

纯函数，四输入一输出，可单测（见 `tool/src/Multiplayer.cs` 的 `NetRole` / `MultiplayerGuard`）：

```
Classify(netMode, dedServ, isHostAndPlay, serverIsLoopback) →
    netMode == 0                                → SinglePlayer
    netMode == 2 || dedServ                     → DedicatedServer      （没有本地玩家，打印机不可能跑）
    isHostAndPlay                               → HostAndPlay          （房主）
    其他（netMode == 1 且不是房主）              → ClientOnForeignServer（进别人的服务器；v1.4.1 及以前叫 RemoteClient）
```

`serverIsLoopback` 只用于日志里说明「房主标记丢失但连的是本机」，**不参与放行判定** ——
它只能说明“连的是本机”，不能说明“我是房主”。

---

## 2. `NetMessage.SendTileSquare` 的语义与限制

### 2.1 它是什么

`NetMessage.SendTileSquare`（`NetMessage.cs:2780-2796`）有三个重载，全部打到网络消息 **20（TileSquare）**：

```csharp
// NetMessage.cs:2780 —— 左上角 + 宽高
public static void SendTileSquare(int whoAmi, int tileX, int tileY, int xSize, int ySize,
                                  TileChangeType changeType = TileChangeType.None)
{
    SendData(20, whoAmi, -1, null, tileX, tileY, xSize, ySize, (int)changeType);
}

// NetMessage.cs:2785 —— 左上角 + 正方形边长（居中）
public static void SendTileSquare(int whoAmi, int tileX, int tileY, int centeredSquareSize, ...)

// NetMessage.cs:2791 —— 单格（1x1，现有代码用的就是这个）
public static void SendTileSquare(int whoAmi, int tileX, int tileY, ...)
{
    int num = 1; int num2 = (num - 1) / 2;      // = 0，所以就是 (x, y, 1, 1)
    SendTileSquare(whoAmi, tileX - num2, tileY - num2, num, num, changeType);
}
```

`whoAmi = -1` 表示「发给服务器（客户端）/ 广播给所有人（服务端）」。

### 2.2 一次能同步多大范围

- **硬上限：每个方向 255 格。** 尺寸在网络包里是 `byte`：

```csharp
// NetMessage.cs:587-591（写方向）
writer.Write((short)num16);
writer.Write((short)num17);
writer.Write((byte)num18);     // ← 宽，byte
writer.Write((byte)num19);     // ← 高，byte
writer.Write((byte)number5);   // ← TileChangeType
```
  写成 256 会被截断成 0（静默发一个空方块区）。

- **发送前有世界边界钳制**（`NetMessage.cs:571-586`，仅 `case 20` 的写方向）：
```csharp
if (num16 < num18) num16 = num18;
if (num16 >= Main.maxTilesX + num18) num16 = Main.maxTilesX - num18 - 1;
...
```
- **接收端只检查左上角**（`MessageBuffer.cs:1394`）：
```csharp
if (!WorldGen.InWorld(num81, num82, 3)) break;      // 左上角必须离世界边缘 ≥3 格
```
  `WorldGen.InWorld(x, y, fluff)`（`WorldGen.cs:9625-9632`）= `x >= fluff && x < maxTilesX - fluff && ...`。
  **注意：接收端不钳宽高**。所以如果我们发一个越界的矩形，收包方会按声明的宽高逐格读写
  `Main.tile[x, y]` → 越界。**⇒ 我们必须自己把矩形裁到 `[3, maxTilesX-4] × [3, maxTilesY-4]`。**
  （现有每格一次 `SendTileSquare` 的写法在 x<3 的边界格上本来也发不出去，属于原有的小缺口。）

- **单包字节数**：每格至少 3 字节位标记，有方块再加 type(2) + 可能的 frame(4)/漆(2)，
  典型 4–9 字节。缓冲区 `writeBuffer` 是 128 KB（`MessageBuffer.cs:40`），不是瓶颈；
  真正的手感瓶颈是「包数量」而不是「单包大小」。
  **本实现取 128×128 为单矩形上限（远低于 255），每 tick 每次 flush 目标 ≤ 4 个矩形。**

### 2.3 覆盖哪些内容

`MessageBuffer.cs:1387-1490` 逐格写回：

| 内容 | 是否同步 | 依据 |
|---|---|---|
| `active` / `type` | ✅ | `tile4.active(bitsByte21[0]); tile4.type = reader.ReadUInt16();` |
| `frameX/frameY` | ✅ 仅 `Main.tileFrameImportant[type]` | 其余类型发 `-1` 让客户端重算（`tile4.frameX = -1`） |
| **墙** | ✅ | `if (tile4.wall > 0) tile4.wall = reader.ReadUInt16();`（`MessageBuffer.cs:1479-1482`） |
| **电线四色** | ✅ | `wire / wire2 / wire3 / wire4` 四个位 |
| **促动器** | ✅ | `tile4.actuator(bitsByte21[6]); tile4.inActive(bitsByte21[7]);` |
| `halfBrick` / `slope` | ✅ | `tile4.halfBrick(...)`, `tile4.slope(b6)` |
| 漆（block/wall paint） | ✅ | `color` / `wallColor` 位 |
| 液体 | 客户端收（`Main.netMode != 2` 时写 `liquid`），**服务端不收客户端报的 liquid** | `if (Main.netMode != 2) tile4.liquid = ...` |
| `fullbright / invisible` | ✅ | `bitsByte23` |

收包后还会 `WorldGen.RangeFrame(num81, num82, num81 + num83, num82 + num84);`（`MessageBuffer.cs:1490`）
统一重算帧 —— 这正是本项目「收尾 RepairShapes」在网络侧的对偶，不冲突。

### 2.4 有没有更合适的批量 API

| API | 结论 |
|---|---|
| `NetMessage.SendTileSquare(-1, x, y, w, h, TileChangeType.None)` | **选它**。唯一的「矩形区域 + 客户端→服务器」批量接口，尺寸 `byte`，语义正好是「把我这边这几格现在的样子同步出去」 |
| `NetMessage.SendTileSection` | ❌ 不存在。相近的是 `NetMessage.SendSection(whoAmi, sectionX, sectionY)`（`NetMessage.cs:2850`）和 `NetMessage.ResyncTiles(Rectangle)`（`NetMessage.cs:2828`）—— 这两个**只有服务端能用**（`if (Main.netMode != 2) return` / 遍历 `Netplay.Clients`），客户端调等于空转 |
| `TileChangeType` | 只是液体变化的**音效/特效标签**（`WorldGen.PlayLiquidChangeSound`，`WorldGen.cs:4531`），不改变同步范围。收包端 `Enum.IsDefined` 校验（`MessageBuffer.cs:1399`）。我们放方块/墙/线 → 保持 `None` |

---

## 3. 主机本地直接 `WorldGen.PlaceTile` 会被服务端拒绝吗

**不会。`WorldGen.PlaceTile` 里完全没有 `Main.netMode`，也不发包、不校验权限。**

`WorldGen.PlaceTile`（`WorldGen.cs:59819-60787`，约 970 行）里：
- 全文没有任何 `Main.netMode`、没有 `SendTileSquare`、没有 `Netplay.XXX`（已逐行扫过）；
- 只有纯本地判定：`TileID.Count` 越界、`Collision.EmptyTile`、`Main.tileSolid`、支撑/水/草皮等一堆
  `tile.type == ...` 特例，返回 `bool`；
- 也就是说它**只改本进程的 `Main.tile`**，然后返回成功与否。`WorldGen.PlaceWall` / `PlaceWire` /
  `PlaceActuator` 同理。

**同步是调用方自己的责任** —— 原版客户端就是这么干的（`Player.cs` 里成片的
`NetMessage.SendTileSquare(-1, x, y)`，例如 `Player.cs:41167` 放方块后 `SendTileSquare(-1, x, y, 5)`）。

那么**服务端收到客户端发来的 msg 20 会怎么处理**？—— 直接接受，然后转发给别的客户端，
**没有任何范围/权限/合法性校验**（这就是 Terraria 一直存在客户端改世界类 mod 的根本原因）：

```csharp
// MessageBuffer.cs:1488-1495（收到 msg 20 的最后一步）
        }
    }
    WorldGen.RangeFrame(num81, num82, num81 + num83, num82 + num84);
    if (Main.netMode == 2)
    {
        NetMessage.TrySendData(b, -1, whoAmI, null, num81, num82,
                               (int)num83, (int)num84, b5);      // ← 原样转发给其他客户端
    }
    break;
```

唯一的前置门槛是「客户端得是连好的状态」（`MessageBuffer.cs:164-174`）：
```csharp
if (Main.netMode == 2)
{
    if (Netplay.Clients[whoAmI].State < 10 && b > 12 && ... ) NetMessage.BootPlayer(...);   // 20 > 12，会被踢
    if (Netplay.Clients[whoAmI].State == 0 && b != 1) NetMessage.BootPlayer(...);
}
```
进世界后 `State == 10`，正常打印不受影响。

> ⚠️ 顺带更正 ROADMAP 里的一句旧判断：`#11` 章节写的「客户端强行发方块更新包只会被服务端拒绝
> 或造成不一致」**不成立** —— 服务端不拒绝、会照单全收并转发。真正的限制是：**进别人的房间时，
> 房主没有授权你自动化改他的世界**（这条“授权”是服务器规则问题，技术上拦不住）。

---

## 4. 由此确定的实现边界

1. **默认开启（v1.4.2 起）**：`ProjectionMod.json` 里 `allowMultiplayerPrint: true`，缺文件/没有这个键
   → 默认 `true`；键在但值看不懂 → `false`（宁可不生效）。显式写 `false` 一定完全禁用。
2. **v1.4.2 起 `ClientOnForeignServer`（进别人的服务器）也放行**（用户明确要求、知情并接受风险），
   HUD 常显风险警示、非房主同步攒批收紧到 ≤2 区域；`DedicatedServer` 恒禁用。
3. **判断不出房主 → 按“进别人的服务器”处理**（`serverIsLoopback` 只写日志，不作为放行依据）。
4. **同步攒批**：一个 tick 内的所有放置攒成一个批次，按 region 合并后一次 `SendTileSquare`，
   矩形自行裁到 `[3, maxTilesX-4] × [3, maxTilesY-4]`、单边 ≤128。
5. **单人 `Main.netMode == 0` 路径一行都不动**（`Printer.Sync` 首行 `if (Main.netMode != 1) return;` 保持原样，
   在它之后才进攒批逻辑）。
6. **未实机验证**：本文所有结论来自反编译，联机行为（尤其是「别人的客户端能不能正确看到帧」）
   **必须在两台机器上实跑**才算数，验证步骤见 README 的「联机打印（试验性，未实机验证）」一节。
