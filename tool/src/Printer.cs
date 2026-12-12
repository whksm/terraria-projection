// Printer.cs —— 打印机（自动放置蓝图）
// 打印顺序：① 简单方块 → ② 背景墙 → ③ 物件（frame-important）→ ④ 电线（四色）→ ⑤ 促动器。
// 全程消耗真实背包材料：方块=createTile 对应物品、墙=createWall 对应物品、
// 物件=createTile 对应物品（placeStyle 优先匹配）、电线=「电线」530、促动器=「促动器」849。
// 受手长（含手持物加成）、分层（L）与打印范围（NumPad8）三把限制。
//
// ★ #8 打印选区 / 暂停继续 / 断点续打：
//   · 状态机（NumPad7 循环）：关 → 待启动 → 运行中 → 已暂停 → 运行中 …；Ctrl+NumPad7 直接关。
//     多一个「待启动」是为了让“开始”和“继续”都不用一次按键就花材料，也顺手挡住误触。
//   · 打印范围（NumPad8 + 木剑右键两个角）：只在这个世界矩形内选格；和分层是**与**关系。
//   · 断点续打：蓝图/锚点/范围/上次是否在打存到游戏目录 ProjectionMod.printer.json，
//     进世界自动读；**恢复后一律停在「关」**（安全默认），按 NumPad7 才接着打。
//   详见 PrintRange.cs（范围与状态机）与 PrinterSave.cs（状态文件容错读写）。
//
// 多人客户端自动禁用（自动化行为请遵守服务器规则）。
// 兼容 .NET Framework 4.0（C# 5 语法）。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ObjectData;

namespace ProjectionMod
{
    public static class Printer
    {
        // ================= #8 状态机 / 打印范围 / 断点续打 =================

        /// <summary>打印机状态：关 / 待启动 / 运行中 / 已暂停（NumPad7 循环）。</summary>
        public static PrinterMode Mode = PrinterMode.Off;

        /// <summary>打印范围（世界坐标）。没有范围 = 全图。</summary>
        public static readonly PrintRange Range = new PrintRange();

        /// <summary>状态文件：游戏目录 ProjectionMod.printer.json（和日志/蓝图放一起）。</summary>
        public static string StatePath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ProjectionMod.printer.json"); }
        }

        /// <summary>兼容旧调用：只有「运行中」才真的放方块。</summary>
        public static bool Enabled { get { return Mode == PrinterMode.Running; } }

        private static string _lastSnapshot = "";
        private static DateTime _lastFlushCheck = DateTime.MinValue;
        private static bool _restoreTried;

        // HUD 状态行缓存（每帧拼字符串会白白分配，状态变了才重建）
        private static string[] _statusCache;
        private static int _statusVersion;
        private static int _statusCacheVersion = -1;
        private static string _statusPickTag;

        /// <summary>
        /// HUD 是否该显示打印机状态行。
        /// 默认（材料清单 HUD 开着）**一直显示** `打印机: 关/待启动/运行中/已暂停`，一眼能看出状态；
        /// 只有玩家用 NumPad2 关掉整个 HUD 时，才只在“打印机在动 / 设了范围 / 正在框选”时显示。
        /// #11：联机被拦下、或「进别人的服务器」带着风险警示时也一直显示那一行，别让玩家以为功能没了。
        /// </summary>
        public static bool HasStatus
        {
            get
            {
                return Mode != PrinterMode.Off || Range.Has || Selector.PickingRange ||
                       Renderer.HudEnabled || NetGate.Status.Length > 0;
            }
        }

        /// <summary>状态变化时调用：让 HUD 状态行缓存失效。</summary>
        public static void BumpStatus()
        {
            _statusVersion++;
            _statusCache = null;
        }

        /// <summary>HUD 状态行：`打印机: xxx` / 联机提示 / `打印范围: ...` / 框选提示（长度 0-4）。</summary>
        public static string[] StatusLines()
        {
            NetGate.Refresh();                       // 联机角色可能在游戏内变化，每次现算
            string gate = NetGate.Status;            // "" = 无话可说（单人恒为空）

            // 缓存键：状态版本 + 框选进行到哪一步 + 材料清单 HUD 开没开（NumPad2 会影响是否显示状态行）
            //        + 联机闸门文案（进/出联机、开/关开关都会变）
            string pickTag = (Renderer.HudEnabled ? "1" : "0") + "|" + gate + "|" + (Selector.PickingRange
                ? (Selector.HasRangeA ? "A" + Selector.rax + "," + Selector.ray : "A")
                : "");
            if (_statusCache != null && _statusCacheVersion == _statusVersion && _statusPickTag == pickTag)
                return _statusCache;

            List<string> lines = new List<string>();
            // 被挡住：闸门文案顶掉「打印机: 关」，免得同一个状态说两遍。
            // 只是警示（进别人服务器但允许打印）：模式行照常显示，警示再占一行，玩家仍看得到运行中/已暂停。
            if (gate.Length > 0 && NetGate.Blocked.Length > 0) lines.Add(gate);
            else
            {
                if (HasStatus) lines.Add(PrinterModeText.Line(Mode));
                if (gate.Length > 0) lines.Add(gate);
            }
            if (Range.Has) lines.Add(Range.Text);
            if (Selector.PickingRange)
            {
                lines.Add(Selector.HasRangeA
                    ? ("打印范围框选: A(" + Selector.rax + "," + Selector.ray + ") 已标记，右键点对角 B（NumPad8 取消）")
                    : "打印范围框选: 用木剑右键点两个角（NumPad8 取消）");
            }
            _statusCache = lines.ToArray();
            _statusCacheVersion = _statusVersion;
            _statusPickTag = pickTag;
            return _statusCache;
        }

        /// <summary>NumPad7：关 → 待启动 → 运行中 ⇄ 已暂停。</summary>
        public static void CycleMode()
        {
            switch (Mode)
            {
                case PrinterMode.Off: SetMode(PrinterMode.Armed); break;
                case PrinterMode.Armed: SetMode(PrinterMode.Running); break;
                case PrinterMode.Running: SetMode(PrinterMode.Paused); break;
                default: SetMode(PrinterMode.Running); break;
            }
        }

        /// <summary>Ctrl+NumPad7：不管在哪个状态都直接关（蓝图/锚点/范围/断点都留着）。</summary>
        public static void ForceOff()
        {
            if (Mode == PrinterMode.Off)
            {
                Bootstrap.Log("打印机: 已经是关闭状态");
                Renderer.SetHint("打印机: 原来是关的（NumPad7 待启动）");
                return;
            }
            SetMode(PrinterMode.Off);
        }

        private static void SetMode(PrinterMode next)
        {
            Mode = next;
            BumpStatus();

            if (next != PrinterMode.Off)
            {
                NetGate.Refresh();
                string blocked = NetGate.Blocked;
                if (blocked.Length > 0)
                {
                    Mode = PrinterMode.Off;
                    BumpStatus();
                    Bootstrap.Log(blocked);
                    Renderer.SetHint(blocked);
                    return;
                }
            }

            string line = PrinterModeText.Line(next);
            switch (next)
            {
                case PrinterMode.Armed:
                    Bootstrap.Log("打印机: 待启动（再按一次 NumPad7 开始打印，Ctrl+NumPad7 关闭）");
                    Renderer.SetHint("打印机: 待启动（再按一次 NumPad7 开始）");
                    break;
                case PrinterMode.Running:
                    Bootstrap.Log("打印机: 继续 / 运行中" + (Range.Has ? "（" + Range.Text + "）" : ""));
                    Renderer.SetHint("打印机: 运行中" + (Range.Has ? "（限范围内）" : ""));
                    break;
                case PrinterMode.Paused:
                    Bootstrap.Log("打印机: 已暂停（进度保留，NumPad7 继续）");
                    Renderer.SetHint("打印机: 已暂停（NumPad7 继续）");
                    break;
                default:
                    Bootstrap.Log("打印机: 关闭");
                    Renderer.SetHint(line);
                    break;
            }
            Flush(true);
        }

        /// <summary>NumPad8：没范围 → 开始框选；框选中 → 取消；有范围 → 清除（恢复全图）。</summary>
        public static void ToggleRangePick()
        {
            if (Selector.PickingRange)
            {
                Selector.CancelRangePick();
                BumpStatus();
                Bootstrap.Log("打印机: 取消打印范围框选（范围未变）");
                Renderer.SetHint("打印范围: 已取消框选");
                return;
            }
            if (Range.Has)
            {
                ClearRange();
                return;
            }
            Selector.BeginRangePick();
            BumpStatus();
            Bootstrap.Log("打印机: 开始框选打印范围（木剑右键点两个角；NumPad8 取消）");
            Renderer.SetHint("打印范围：用木剑右键点两个角");
        }

        /// <summary>两个角选满：范围生效，HUD 显示坐标与格数。</summary>
        public static void SetRange(int ax, int ay, int bx, int by)
        {
            Range.Set(ax, ay, bx, by);
            BumpStatus();
            Bootstrap.Log("打印机: " + Range.Text);
            Renderer.SetHint(Range.Text);
            Flush(true);
        }

        /// <summary>清除范围（恢复全图）。</summary>
        public static void ClearRange()
        {
            if (!Range.Has)
            {
                Renderer.SetHint("打印范围: 本来就是全图");
                return;
            }
            Range.Clear();
            Selector.CancelRangePick();
            BumpStatus();
            Bootstrap.Log("打印机: 打印范围已清除，恢复全图");
            Renderer.SetHint("打印范围已清除，恢复全图");
            Flush(true);
        }

        /// <summary>Ctrl+NumPad8：重置打印配置 —— 关打印机 + 清范围 + 删断点状态文件。</summary>
        public static void ResetAll()
        {
            bool hadRange = Range.Has;
            Mode = PrinterMode.Off;
            Range.Clear();
            Selector.CancelRangePick();
            BumpStatus();
            bool deleted = PrinterSave.Delete(StatePath);
            _lastSnapshot = "";
            _restoreTried = true;   // 本世界别再自己恢复回来
            Bootstrap.Log("打印机: 已重置 —— 关闭 + 打印范围" + (hadRange ? "已清除" : "本来为空") +
                " + 断点记录" + (deleted ? "已删除" : "删除失败") + "（" + Path.GetFileName(StatePath) + "）");
            Renderer.SetHint("打印机: 已重置（关 · 范围清除 · 断点记录删除）");
        }

        /// <summary>
        /// 进世界后调用：读断点状态 → 恢复蓝图/锚点/范围（打印机停在「关」）。
        /// 返回 false = 没有可用状态（调用方回退到默认蓝图 ProjectionMod.bp）。
        /// </summary>
        public static bool TryRestore()
        {
            if (_restoreTried) return false;
            _restoreTried = true;
            try
            {
                string world = SafeWorldName();
                PrinterSave s = PrinterSave.Load(StatePath);
                if (s == null)
                {
                    Bootstrap.Log("打印机: 没有断点状态（" + Path.GetFileName(StatePath) + "），按默认初始化");
                    return false;
                }

                // 世界不一致：别把 A 地图的绝对坐标套到 B 地图上
                if (!string.IsNullOrEmpty(s.WorldName) && !string.IsNullOrEmpty(world) &&
                    string.Compare(s.WorldName, world, StringComparison.OrdinalIgnoreCase) != 0)
                {
                    Bootstrap.Log("打印机: 断点属于其它世界（" + s.WorldName + " ≠ " + world + "），本世界不恢复");
                    return false;
                }

                if (string.IsNullOrEmpty(s.BlueprintPath) || !File.Exists(s.BlueprintPath))
                {
                    Bootstrap.Log("打印机: 断点蓝图文件不在（" + s.BlueprintPath + "），改用默认蓝图");
                    return false;
                }
                if (!BlueprintOps.LoadFileAt(s.BlueprintPath, s.OriginX, s.OriginY))
                {
                    Bootstrap.Log("打印机: 断点蓝图读不出来（" + s.BlueprintPath + "），改用默认蓝图");
                    return false;
                }

                if (s.Range.Has) Range.Set(s.Range.X0, s.Range.Y0, s.Range.X1, s.Range.Y1);
                else Range.Clear();

                // ★ 安全默认：重进游戏一律从「关」开始，蓝图/锚点/范围已经就位
                Mode = PrinterMode.Off;
                BumpStatus();
                _lastSnapshot = Snapshot();   // 别让 Tick 立刻又写一遍

                Bootstrap.Log("打印机: 断点恢复 蓝图=" + Path.GetFileName(s.BlueprintPath) +
                    " 锚点=(" + s.OriginX + "," + s.OriginY + ") " + Range.Text +
                    " 上次=" + (s.WasPrinting ? "在打（恢复后停在关闭）" : "没在打") +
                    " 保存于 " + s.SavedAt);
                Renderer.SetHint("打印机: 已恢复上次断点（" + (Range.Has ? "含范围 " + Range.Count + " 格" : "全图") +
                    "），按 NumPad7 继续");
                return true;
            }
            catch (Exception e)
            {
                Bootstrap.Log("打印机: 断点恢复失败（改用默认蓝图）: " + e.Message);
                return false;
            }
        }

        /// <summary>
        /// 状态变了就写盘（限频 0.5 秒 + 内容比较）。蓝图/锚点/范围/是否在打只要有一项变化就落盘，
        /// 所以玩家中途关游戏也不会丢断点。
        /// </summary>
        public static void Flush(bool force)
        {
            try
            {
                DateTime now = DateTime.UtcNow;
                if (!force && (now - _lastFlushCheck).TotalMilliseconds < 500) return;
                _lastFlushCheck = now;

                string snap = Snapshot();
                if (!force && snap == _lastSnapshot) return;

                Blueprint bp = Renderer.Current;
                string path = BlueprintOps.CurrentPath;
                // 既没蓝图也没范围 → 没什么可续的，别凭空造一个状态文件
                if (string.IsNullOrEmpty(path) && !Range.Has) return;

                PrinterSave s = new PrinterSave();
                s.BlueprintPath = path ?? "";
                if (bp != null) { s.OriginX = bp.OriginX; s.OriginY = bp.OriginY; }
                s.Range.Has = Range.Has;
                if (Range.Has)
                {
                    s.Range.X0 = Range.X0;
                    s.Range.Y0 = Range.Y0;
                    s.Range.X1 = Range.X1;
                    s.Range.Y1 = Range.Y1;
                }
                s.WasPrinting = PrinterModeText.IsPrinting(Mode);
                s.WorldName = SafeWorldName();
                s.SavedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

                if (s.Save(StatePath)) _lastSnapshot = snap;
                else if (force || CanLog())
                    Bootstrap.Log("打印机: 断点状态写盘失败（" + Path.GetFileName(StatePath) + "），不影响打印");
            }
            catch { /* 写盘失败不影响打印 */ }
        }

        /// <summary>用于“内容有没有变”的比较串（不含时间，省得每次都算不同）。</summary>
        private static string Snapshot()
        {
            StringBuilder sb = new StringBuilder();
            Blueprint bp = Renderer.Current;
            sb.Append(BlueprintOps.CurrentPath ?? "");
            sb.Append('|');
            if (bp != null) sb.Append(bp.OriginX).Append(',').Append(bp.OriginY);
            sb.Append('|');
            if (Range.Has) sb.Append(Range.X0).Append(',').Append(Range.Y0).Append(',')
                .Append(Range.X1).Append(',').Append(Range.Y1);
            sb.Append('|').Append(PrinterModeText.IsPrinting(Mode) ? "1" : "0");
            sb.Append('|').Append(SafeWorldName());
            return sb.ToString();
        }

        private static string SafeWorldName()
        {
            try
            {
                if (Main.gameMenu) return "";
                return Main.worldName ?? "";
            }
            catch { return ""; }
        }

        /// <summary>
        /// 候选格的两个过滤条件（分层 L + 打印范围 NumPad8），**与**关系。
        /// 所有选格（方块/墙/物件/电线/促动器/收尾修复）都必须先过这里，别各写一套。
        /// wx,wy 是这格换算后的世界坐标（调用方本来就要算，不重复乘加）。
        /// </summary>
        private static bool PassesCell(int bx, int by, int wx, int wy)
        {
            return PrintFilter.Passes(Range, wx - bx, wy - by, bx, by, LayerPasses);
        }

        /// <summary>分层回调（把 Renderer.PassesLayer 包一层，好塞进 PrintFilter 的参数）。</summary>
        private static readonly Func<int, int, bool> LayerPasses = _LayerPasses;

        private static bool _LayerPasses(int bx, int by)
        {
            return Renderer.PassesLayer(bx, by);
        }

        /// <summary>是否连电线/促动器一起打印（默认开）。</summary>
        public static bool PrintWiring = true;

        private const int WireItem = 530;      // 电线（四色共用）
        private const int ActuatorItem = 849;  // 促动器

        private static int _tick;
        private static DateTime _logTime = DateTime.MinValue;
        private static DateTime _wireLogTime = DateTime.MinValue;
        private static DateTime _missingLogTime = DateTime.MinValue;
        private static DateTime _wireMissingLogTime = DateTime.MinValue;
        private static DateTime _wallLogTime = DateTime.MinValue;
        private static DateTime _wallMissingLogTime = DateTime.MinValue;
        private static DateTime _objLogTime = DateTime.MinValue;
        private static DateTime _objMissingLogTime = DateTime.MinValue;
        private static DateTime _nonConsumeLogTime = DateTime.MinValue;   // 用非消耗物品（魔棒）放置的日志限频

        // 物件放置失败黑名单：同一物件 5 秒内不重试（避免每 tick 撞同一面缺支撑的墙）
        private static Dictionary<long, DateTime> _objFail = new Dictionary<long, DateTime>();
        private static Blueprint _objFailBp;

        // 收尾修复：SquareTileFrame 会框 3x3，后放的邻居会把先放的平台 frameX 重算掉。
        // 所有可放格都放完后，再统一按蓝图把 slope/halfBrick/frameX/frameY 写回一次。
        private static bool _shapeDirty;
        private static Blueprint _shapeBp;

        public static void Tick()
        {
            try
            {
                if (Main.gameMenu)
                {
                    // 回到菜单：运行中的打印机不跨世界继续跑；下次进世界要重新读断点
                    _restoreTried = false;
                    _syncBatch.Clear();      // 退世界时丢弃没发出去的同步（对端已经不在这个世界了）
                    if (Mode != PrinterMode.Off)
                    {
                        Mode = PrinterMode.Off;
                        BumpStatus();
                        Flush(true);
                    }
                    return;
                }

                // 断点状态：按需（限频 0.5 秒 + 内容变化）落盘，玩家中途关游戏也不丢进度
                Flush(false);

                NetGate.Refresh();

                if (Mode != PrinterMode.Running) return;   // 关 / 待启动 / 已暂停 都不放方块

                // #11：联机时只有「房主 + allowMultiplayerPrint=true」才继续往下走。
                //      单人（Main.netMode == 0）这里恒为空串，行为和以前一模一样。
                string blocked = NetGate.Blocked;
                if (blocked.Length > 0)
                {
                    Mode = PrinterMode.Off;
                    BumpStatus();
                    Bootstrap.Log(blocked);
                    Renderer.SetHint(blocked);
                    return;
                }

                if (++_tick < 6) return;   // 约 10 次/秒
                _tick = 0;

                Blueprint bp = Renderer.Current;
                if (bp == null) return;
                if (_shapeDirty && _shapeBp != bp)
                {
                    _shapeDirty = false;
                    _shapeBp = null;
                }
                if (_objFailBp != bp)
                {
                    _objFail.Clear();
                    _objFailBp = bp;
                }
                Player pl = WorldUtil.LocalPlayer;
                if (pl == null || pl.dead) return;

                bool hasPlaceable;
                if (TryPlaceBlock(pl, bp, out hasPlaceable)) return;
                bool hasObject;
                // ② 墙：方块放完才轮到墙（挂墙物件要靠背景墙）
                if (TryPlaceWall(pl, bp)) return;
                // ③ 物件：方块和墙都补齐才放（物件的锚点判的就是实体块/墙）
                if (TryPlaceObject(pl, bp, out hasObject)) return;
                if (!hasPlaceable && !hasObject && _shapeDirty)
                {
                    RepairShapes(bp);
                    _shapeDirty = false;
                    _shapeBp = null;
                }
                // ④ 电线 / ⑤ 促动器：放在物件之后，避免重框覆盖刚放好的物件帧
                if (PrintWiring) TryPlaceWire(pl, bp);
            }
            catch { /* 打印失败不影响游戏 */ }
            finally
            {
                // #11：把这一 tick 攒下的放置坐标一次性同步出去。
                // 放在 finally 里是因为上面有好几个 return —— 漏 flush 就等于漏同步。
                // 单人（netMode == 0）时批次恒为空，这里只做一次 IsEmpty 判断，路径和以前一样。
                FlushSync();
            }
        }

        // ---------------- ① 方块 ----------------
        private static bool TryPlaceBlock(Player pl, Blueprint bp, out bool hasPlaceable)
        {
            hasPlaceable = false;
            int ptx = (int)((pl.position.X + pl.width * 0.5f) / 16f);
            int pty = (int)((pl.position.Y + pl.height * 0.5f) / 16f);
            Rectangle body = new Rectangle((int)pl.position.X, (int)pl.position.Y, pl.width, pl.height);
            int reachBoost = pl.blockRange + HeldBoost(pl);

            // 背包只建一次 createTile -> slot 表；扫描循环里只查字典，不逐格 FindItem。
            Dictionary<int, int> tileSlots = BuildTileSlots(pl);

            int bestX = -1, bestY = -1, bestD = int.MaxValue;
            BpCell want = new BpCell();
            int anyX = -1, anyD = int.MaxValue;
            Dictionary<int, int> missing = new Dictionary<int, int>();

            foreach (BpEntry e in bp.Entries)
            {
                BpCell c = e.cell;
                if (!c.hasTile) continue;                               // 没有方块（纯墙格/电线格）
                int x = bp.OriginX + e.bx;
                int y = bp.OriginY + e.by;
                if (!PassesCell(e.bx, e.by, x, y)) continue;             // 分层 + 打印范围
                if (c.type >= Main.tileFrameImportant.Length) continue;
                bool platform = WorldUtil.IsPlatform(c.type);
                if (Main.tileFrameImportant[c.type] && !platform) continue; // 家具/火把交给手动；平台放行

                Tile t;
                if (!WorldUtil.TryTile(x, y, out t)) continue;
                if (t.active()) continue;
                if (body.Intersects(new Rectangle(x * 16, y * 16, 16, 16))) continue;
                if (!pl.IsInTileInteractionRange(x, y, TileReachCheckSettings.Simple, reachBoost)) continue;

                int dx = x - ptx, dy = y - pty;
                int d = dx * dx + dy * dy;
                hasPlaceable = true;

                // 所有空格中最近的一格：只用于“完全没料”时提示
                if (d < anyD)
                {
                    anyD = d;
                    anyX = x;
                }

                int slot;
                if (tileSlots.TryGetValue(c.type, out slot))
                {
                    // 材料有的格子里最近的一格：真正要放的那个
                    if (d < bestD)
                    {
                        bestD = d;
                        bestX = x;
                        bestY = y;
                        want = c;
                    }
                }
                else
                {
                    int n;
                    missing.TryGetValue(c.type, out n);
                    missing[c.type] = n + 1;
                }
            }

            if (bestX < 0)
            {
                if (anyX >= 0)
                {
                    // 有空格但所有待放类型的材料都没有
                    string hintTypes = BuildMissingTypeList(missing, 5);
                    Renderer.SetHint("打印机：范围内缺少材料：" + hintTypes);
                    if (CanLogMissing())
                        Bootstrap.Log("打印机: 缺少材料，范围内无法放置: " + BuildMissingSummary(missing, 8, "tile="));
                }
                else if (CanLog())
                {
                    Bootstrap.Log("打印机: 没有可放的方块空位（占用/超距/分层/打印范围过滤）" +
                        (Range.Has ? "，" + Range.Text : ""));
                }
                return false;
            }

            int useSlot = tileSlots[want.type];
            Item it = pl.inventory[useSlot];
            int type = it.createTile;
            if (type < 0 || it.stack <= 0) return false;   // -1 = 不是放置物；0 = 泥土，合法
            if (type != want.type) return false;

            bool isPlatform = WorldUtil.IsPlatform((ushort)type);
            int style = isPlatform ? PlatformStyle(want) : 0;
            if (!WorldGen.PlaceTile(bestX, bestY, type, false, false, pl.whoAmI, style)) return false;

            ApplyCellShape(bestX, bestY, want, isPlatform, style);
            _shapeDirty = true;
            _shapeBp = bp;

            Consume(pl, useSlot, type, "");           // 法杖类（蜂巢魔棒等）不扣数量；普通方块照常 -1
            Sync(bestX, bestY);
            if (CanLog())
            {
                Item after = pl.inventory[useSlot];
                Bootstrap.Log("打印机: 方块 (" + bestX + "," + bestY + ") type=" + type +
                    " 剩余=" + (after != null && after.stack > 0 ? after.stack.ToString() : "0"));
                if (isPlatform)
                {
                    Bootstrap.Log("打印机: 平台 (" + bestX + "," + bestY + ") type=" + type +
                        " style=" + style +
                        " frameX=" + want.frameX +
                        " frameY=" + want.frameY +
                        " slope=" + want.slope +
                        " half=" + (want.halfBrick ? 1 : 0));
                }
            }
            return true;
        }

        /// <summary>背包 createTile → 第一个非空槽位（-1 = 不放方块；0 = 泥土也算）。</summary>
        private static Dictionary<int, int> BuildTileSlots(Player pl)
        {
            Dictionary<int, int> map = new Dictionary<int, int>();
            if (pl.inventory == null) return map;
            int n = Math.Min(58, pl.inventory.Length);
            for (int i = 0; i < n; i++)
            {
                Item it = pl.inventory[i];
                if (it == null || it.stack <= 0 || it.createTile < 0) continue;
                if (!map.ContainsKey(it.createTile)) map[it.createTile] = i;
            }
            return map;
        }

        // ---------------- ② 墙 ----------------
        /// <summary>
        /// 每 tick 最多补一面背景墙。选格与方块同一套：蓝图有墙、世界无墙、在手长内、过 L 分层；
        /// 纯墙格（type=0）也算目标，不再被跳过。背包建 createWall → slot 表，
        /// 同时维护“材料有的最近格”和“所有最近格”，缺料按墙类型聚合（5 秒限频）。
        /// </summary>
        private static bool TryPlaceWall(Player pl, Blueprint bp)
        {
            int ptx = (int)((pl.position.X + pl.width * 0.5f) / 16f);
            int pty = (int)((pl.position.Y + pl.height * 0.5f) / 16f);
            int reachBoost = pl.blockRange + HeldBoost(pl);

            Dictionary<int, int> wallSlots = BuildWallSlots(pl);

            int bestX = -1, bestY = -1, bestD = int.MaxValue;
            int wantWall = 0;
            int anyX = -1, anyD = int.MaxValue;
            int pending = 0;                       // 蓝图范围内还缺墙的格数（只用于“够不着”提示，避免刷屏）
            Dictionary<int, int> missing = new Dictionary<int, int>();

            foreach (BpEntry e in bp.Entries)
            {
                BpCell c = e.cell;
                if (c.wall == 0) continue;                          // 该格蓝图没有墙
                int x = bp.OriginX + e.bx;
                int y = bp.OriginY + e.by;
                if (!PassesCell(e.bx, e.by, x, y)) continue;         // 分层 + 打印范围

                Tile t;
                if (!WorldUtil.TryTile(x, y, out t)) continue;
                if (t.wall != 0) continue;                          // 已有墙就不覆盖
                pending++;
                if (!pl.IsInTileInteractionRange(x, y, TileReachCheckSettings.Simple, reachBoost)) continue;

                int dx = x - ptx, dy = y - pty;
                int d = dx * dx + dy * dy;

                // 所有缺墙格中最近的一格：只用于“完全没料”提示
                if (d < anyD)
                {
                    anyD = d;
                    anyX = x;
                }

                int slot;
                if (wallSlots.TryGetValue(c.wall, out slot))
                {
                    // 材料有的格子里最近的一格：真正要放的那个
                    if (d < bestD)
                    {
                        bestD = d;
                        bestX = x;
                        bestY = y;
                        wantWall = c.wall;
                    }
                }
                else
                {
                    int n;
                    missing.TryGetValue(c.wall, out n);
                    missing[c.wall] = n + 1;
                }
            }

            if (bestX < 0)
            {
                if (anyX >= 0)
                {
                    // 有缺墙格但所有待放墙类型的材料都没有
                    Renderer.SetHint("打印机：范围内缺少墙材料：" + BuildMissingTypeList(missing, 5));
                    if (CanLogWallMissing())
                        Bootstrap.Log("打印机: 缺少墙材料，范围内无法放置: " +
                            BuildMissingSummary(missing, 8, "wall="));
                }
                else if (pending > 0 && CanLogWallMissing())
                {
                    Bootstrap.Log("打印机: 墙未放置 " + pending + " 面（不在手长/交互范围内）");
                }
                // pending == 0：蓝图墙已补齐（或蓝图里根本没墙）→ 不打扰日志
                return false;
            }

            int useSlot = wallSlots[wantWall];
            Item it = pl.inventory[useSlot];
            int wall = it.createWall;
            if (wall <= 0 || it.stack <= 0) return false;
            if (wall != wantWall) return false;

            // 1.4.5.8 实测签名：WorldGen.PlaceWall(int i, int j, int type, bool mute = false) 返回 void。
            // 它只在 t.wall == 0 时写入并自动 SquareWallFrame，不扣物品、不判手长 ——
            // 所以成功与否只能读回世界确认，材料由这里扣。
            WorldGen.PlaceWall(bestX, bestY, wall, true);

            Tile placed;
            if (!WorldUtil.TryTile(bestX, bestY, out placed) || placed == null || placed.wall != wantWall)
                return false;                                       // 放失败（边界/被占用）：不扣材料

            Consume(pl, useSlot, wall, "墙");          // 墙纸/墙类物品都是消耗品，正常 -1
            Sync(bestX, bestY);
            if (CanLogWall())
            {
                Item after = pl.inventory[useSlot];
                Bootstrap.Log("打印机: 墙 (" + bestX + "," + bestY + ") wall=" + wall +
                    " 剩余=" + (after != null && after.stack > 0 ? after.stack.ToString() : "0"));
            }
            return true;
        }

        /// <summary>背包 createWall → 第一个非空槽位；语义同 BuildTileSlots。</summary>
        private static Dictionary<int, int> BuildWallSlots(Player pl)
        {
            Dictionary<int, int> map = new Dictionary<int, int>();
            if (pl.inventory == null) return map;
            int n = Math.Min(58, pl.inventory.Length);
            for (int i = 0; i < n; i++)
            {
                Item it = pl.inventory[i];
                if (it == null || it.stack <= 0 || it.createWall <= 0) continue;
                if (!map.ContainsKey(it.createWall)) map[it.createWall] = i;
            }
            return map;
        }

        // ---------------- ③ 物件（frame-important：火把/门/箱子/压力板/计时器/传送机…） ----------------
        // 这些类型不能走 PlaceTile（PlaceTile 只处理简单方块），必须 WorldGen.PlaceObject。
        // 关键点（反编译见 notes/printer-objects.md）：
        //   · PlaceObject 的 x,y 是“放置基准格”= 左上角 + TileObjectData.Origin，不是左上角；
        //   · PlaceObject 返回值不可信（Place 失败也返回 true）→ 必须读回世界确认；
        //   · 它不调 HookPostPlaceMyPlayer → 箱子/人偶等要自己补一次 CallPostPlacementPlayerHook。
        private static bool TryPlaceObject(Player pl, Blueprint bp, out bool hasPlaceable)
        {
            hasPlaceable = false;
            int ptx = (int)((pl.position.X + pl.width * 0.5f) / 16f);
            int pty = (int)((pl.position.Y + pl.height * 0.5f) / 16f);
            Rectangle body = new Rectangle((int)pl.position.X, (int)pl.position.Y, pl.width, pl.height);
            int reachBoost = pl.blockRange + HeldBoost(pl);

            Dictionary<long, int> objSlots = BuildObjectSlots(pl);

            int bestX = -1, bestY = -1, bestD = int.MaxValue;
            int bestType = 0, bestStyle = 0, bestW = 1, bestH = 1, bestOffX = 0, bestOffY = 0, bestSlot = -1;
            int anyX = -1, anyD = int.MaxValue;
            int blocked = 0;
            Dictionary<int, int> missing = new Dictionary<int, int>();
            HashSet<long> seen = new HashSet<long>();

            foreach (BpEntry e in bp.Entries)
            {
                BpCell c = e.cell;
                if (!IsObjectType(c.type)) continue;
                if (!Renderer.PassesLayer(e.bx, e.by)) continue;

                int ox, oy, w, h, style;
                if (!TryObjectLayout(c, e.bx, e.by, out ox, out oy, out w, out h, out style))
                {
                    // 没有 TileObjectData（本来就不该出现）：只记一条，别每 tick 刷
                    if (CanLogObjMissing())
                        Bootstrap.Log("打印机: 物件无 TileObjectData type=" + c.type + "，跳过");
                    continue;
                }

                // 同一个物件的多格只算一个候选（origin + type 去重）
                long seenKey = ((long)c.type << 40) ^ ((long)ox << 20) ^ (uint)oy;
                if (seen.Contains(seenKey)) continue;
                seen.Add(seenKey);

                // 分层只打印当前层、范围只打范围内的：多格物件以“左上角”为准，不跨层/跨范围拆放
                if (!PassesCell(ox, oy, bp.OriginX + ox, bp.OriginY + oy)) continue;

                int offX = 0, offY = 0;
                TileObjectData od = GetObjectData(c.type);
                if (od != null) { offX = od.Origin.X; offY = od.Origin.Y; }

                // 物件格必须在蓝图内（不在蓝图外补半扇门）
                bool complete = true;
                for (int i = 0; i < w && complete; i++)
                {
                    for (int j = 0; j < h; j++)
                    {
                        BpCell cc;
                        if (!bp.TryGet(ox + i, oy + j, out cc) || cc.type != c.type) { complete = false; break; }
                    }
                }
                if (!complete)
                {
                    if (CanLogObjMissing())
                        Bootstrap.Log("打印机: 物件跨蓝图边界，跳过 type=" + c.type + " 蓝图格=(" + e.bx + "," + e.by + ")");
                    continue;
                }

                int wx = bp.OriginX + ox;
                int wy = bp.OriginY + oy;

                long failKey = ((long)c.type << 40) ^ ((long)wx << 20) ^ (uint)wy;
                DateTime failUntil;
                if (_objFail.TryGetValue(failKey, out failUntil) && DateTime.UtcNow < failUntil) continue;

                // 已放？左上角已是同类型 → 当成已完成
                Tile t0;
                if (WorldUtil.TryTile(wx, wy, out t0) && t0 != null && t0.active() && t0.type == c.type) continue;

                // 其它格被占（包括同类型但不完整）→ 记占用，跳过
                bool occupied = false;
                for (int i = 0; i < w && !occupied; i++)
                {
                    for (int j = 0; j < h; j++)
                    {
                        Tile tt;
                        if (!WorldUtil.TryTile(wx + i, wy + j, out tt)) { occupied = true; break; }
                        if (tt.active()) { occupied = true; break; }
                        if (body.Intersects(new Rectangle((wx + i) * 16, (wy + j) * 16, 16, 16))) { occupied = true; break; }
                    }
                }
                if (occupied) { blocked++; continue; }

                int px = wx + offX;
                int py = wy + offY;
                if (!pl.IsInTileInteractionRange(px, py, TileReachCheckSettings.Simple, reachBoost)) continue;

                int dx = px - ptx, dy = py - pty;
                int d = dx * dx + dy * dy;

                if (d < anyD)
                {
                    anyD = d;
                    anyX = px;
                }

                int slot;
                if (objSlots.TryGetValue(ObjSlotKey(c.type, style), out slot))
                {
                    // 有料才算“还能放” —— 否则缺物件料时会把收尾帧修复一直挡住
                    hasPlaceable = true;
                    if (d < bestD)
                    {
                        bestD = d;
                        bestX = wx;
                        bestY = wy;
                        bestType = c.type;
                        bestStyle = style;
                        bestW = w;
                        bestH = h;
                        bestOffX = offX;
                        bestOffY = offY;
                        bestSlot = slot;
                    }
                }
                else
                {
                    int n;
                    missing.TryGetValue(c.type, out n);
                    missing[c.type] = n + 1;
                }
            }

            if (bestX < 0)
            {
                if (anyX >= 0)
                {
                    Renderer.SetHint("打印机：范围内缺少物件材料：" + BuildMissingTypeList(missing, 5));
                    if (CanLogObjMissing())
                        Bootstrap.Log("打印机: 缺少物件材料，范围内无法放置: " +
                            BuildMissingSummary(missing, 8, "item="));
                }
                else if (blocked > 0 && CanLogObjMissing())
                {
                    Bootstrap.Log("打印机: 物件有 " + blocked + " 个待放位置被占用/超距，跳过");
                }
                return false;
            }

            Item it = pl.inventory[bestSlot];
            if (it == null || it.stack <= 0 || it.createTile != bestType) return false;

            int px2 = bestX + bestOffX;
            int py2 = bestY + bestOffY;

            // dir 两个方向都试：有朝向的家具（床/椅/马桶）只用其中一个方向能通过锚点判定
            TileObject objData;
            int dir = 1;
            if (!TileObject.CanPlace(px2, py2, bestType, bestStyle, dir, out objData))
            {
                dir = -1;
                if (!TileObject.CanPlace(px2, py2, bestType, bestStyle, dir, out objData))
                {
                    FailObject(bestType, bestX, bestY, bestStyle, dir, "CanPlace 拒绝（缺支撑/被占用/空间不够）", bestW, bestH);
                    return false;
                }
            }

            // mute=true：不每放一个响一次
            bool ok = WorldGen.PlaceObject(px2, py2, bestType, true, bestStyle, 0, -1, dir);
            if (!ok)
            {
                FailObject(bestType, bestX, bestY, bestStyle, dir, "PlaceObject 返回 false", bestW, bestH);
                return false;
            }

            Tile placed;
            if (!WorldUtil.TryTile(bestX, bestY, out placed) || placed == null ||
                !placed.active() || placed.type != bestType)
            {
                FailObject(bestType, bestX, bestY, bestStyle, dir, "放置后读回不符", bestW, bestH);
                return false;
            }

            // 箱子/梳妆台/人偶/感应器等需要建立实体数据（PlaceObject 不会调这个钩子）
            try
            {
                TileObjectData.CallPostPlacementPlayerHook(px2, py2, bestType, bestStyle, dir,
                    objData.alternate, objData);
            }
            catch { /* 钩子异常不影响已经放好的方块 */ }

            // 立刻把蓝图帧写回：火把朝向（frameX 22/44）、门的随机列都要靠这个
            WriteObjectFrames(bp, bestX, bestY, bestW, bestH);
            _shapeDirty = true;
            _shapeBp = bp;

            Consume(pl, bestSlot, bestType, "物件");   // 火把/家具等是消耗品；魔棒类不扣
            Sync(bestX, bestY);
            if (CanLogObj())
            {
                Item after = pl.inventory[bestSlot];
                Bootstrap.Log("打印机: 物件 (" + bestX + "," + bestY + ") type=" + bestType +
                    " style=" + bestStyle + " 尺寸=" + bestW + "x" + bestH +
                    " 剩余=" + (after != null && after.stack > 0 ? after.stack.ToString() : "0"));
            }
            return true;
        }

        /// <summary>frame-important 且非平台 = 物件（平台已由 ① 处理）。</summary>
        private static bool IsObjectType(int type)
        {
            if (type <= 0 || Main.tileFrameImportant == null) return false;
            if (type >= Main.tileFrameImportant.Length) return false;
            if (!Main.tileFrameImportant[type]) return false;
            return !WorldUtil.IsPlatform((ushort)type);
        }

        /// <summary>取物件数据；越界/异常一律 null（类型没有物件数据时不能放）。</summary>
        private static TileObjectData GetObjectData(int type)
        {
            try { return TileObjectData.GetTileData(type, 0); }
            catch { return null; }
        }

        /// <summary>
        /// 从蓝图帧反推物件：蓝图内左上角 (ox,oy)、宽高、style。
        /// 算法照抄 TileObjectData.TryGetTileBounds（回溯）与 GetTileData(Tile)（style 逆运算）。
        /// 返回 false = 该类型没有 TileObjectData。
        /// </summary>
        private static bool TryObjectLayout(BpCell c, int bx, int by,
            out int ox, out int oy, out int w, out int h, out int style)
        {
            ox = bx;
            oy = by;
            w = 1;
            h = 1;
            style = 0;

            TileObjectData data = GetObjectData(c.type);
            if (data == null) return false;

            int fw = data.CoordinateFullWidth; if (fw <= 0) fw = 1;
            int fh = data.CoordinateFullHeight; if (fh <= 0) fh = 1;
            int cw = data.CoordinateWidth; if (cw <= 0) cw = 1;
            w = data.Width; if (w <= 0) w = 1;
            h = data.Height; if (h <= 0) h = 1;

            int fx = c.hasFrame ? c.frameX : 0;
            int fy = c.hasFrame ? c.frameY : 0;
            if (fx < 0) fx = 0;
            if (fy < 0) fy = 0;

            // ① 回溯原点：按一格的坐标宽/高累计回退，余量不足一格即停
            int remX = fx - (fx / fw) * fw;
            int backX = 0;
            while (remX >= cw && backX < w) { remX -= cw; backX++; }
            int remY = fy - (fy / fh) * fh;
            int backY = 0;
            int[] hs = data.CoordinateHeights;
            if (hs != null)
            {
                for (int i = 0; i < hs.Length && backY < h; i++)
                    if (remY >= hs[i]) { remY -= hs[i]; backY++; }
            }
            ox = bx - backX;
            oy = by - backY;

            // ② style：GetTileData(Tile) 的逆运算
            int unitX = fx / fw;
            int unitY = fy / fh;
            int wrap = data.StyleWrapLimit > 0 ? data.StyleWrapLimit : 1;
            int mult = data.StyleMultiplier > 0 ? data.StyleMultiplier : 1;
            int unit = data.StyleHorizontal ? (unitY * wrap + unitX) : (unitX * wrap + unitY);
            style = unit / mult;
            int skip = data.StyleLineSkip;
            if (skip > 1)
            {
                // 门/栅栏这类：一个 style 占 skip 条帧线，frameX/frameY 里含随行列号，必须除回去
                style = data.StyleHorizontal
                    ? (unitY / skip) * wrap + unitX
                    : (unitX / skip) * wrap + unitY;
            }
            if (style < 0) style = 0;
            return true;
        }

        /// <summary>背包 createTile(+placeStyle) → 槽位：先精确 (type,placeStyle)，再退化同 type。</summary>
        private static Dictionary<long, int> BuildObjectSlots(Player pl)
        {
            Dictionary<long, int> map = new Dictionary<long, int>();
            if (pl.inventory == null) return map;
            int n = Math.Min(58, pl.inventory.Length);
            for (int i = 0; i < n; i++)
            {
                Item it = pl.inventory[i];
                if (it == null || it.stack <= 0 || it.createTile <= 0) continue;
                long exact = ObjSlotKey(it.createTile, it.placeStyle);
                if (!map.ContainsKey(exact)) map[exact] = i;
                long any = ObjSlotKey(it.createTile, -1);
                if (!map.ContainsKey(any)) map[any] = i;
            }
            return map;
        }

        /// <summary>(type, style) 打包成 long；style=-1 表示“同类型任意款式”。</summary>
        private static long ObjSlotKey(int type, int style)
        {
            long s = style < 0 ? 0xFFFFFL : (long)(style & 0xFFFFF);
            return ((long)type << 20) | s;
        }

        /// <summary>把蓝图帧写回物件所有格（火把朝向 / 门的随机列 / 床的方向都靠它）。</summary>
        private static void WriteObjectFrames(Blueprint bp, int wx, int wy, int w, int h)
        {
            for (int i = 0; i < w; i++)
            {
                for (int j = 0; j < h; j++)
                {
                    BpCell cc;
                    if (!bp.TryGetWorld(wx + i, wy + j, out cc)) continue;
                    if (!cc.hasFrame) continue;
                    Tile t;
                    if (!WorldUtil.TryTile(wx + i, wy + j, out t) || t == null) continue;
                    if (!t.active() || t.type != cc.type) continue;
                    t.frameX = cc.frameX;
                    t.frameY = cc.frameY;
                }
            }
        }

        /// <summary>物件放置失败：日志限频 + 5 秒内不再重试同一物件。</summary>
        private static void FailObject(int type, int wx, int wy, int style, int dir, string reason, int w, int h)
        {
            long key = ((long)type << 40) ^ ((long)wx << 20) ^ (uint)wy;
            _objFail[key] = DateTime.UtcNow.AddSeconds(5);
            if (_objFail.Count > 256)
            {
                DateTime now = DateTime.UtcNow;
                List<long> dead = new List<long>();
                foreach (KeyValuePair<long, DateTime> kv in _objFail)
                    if (kv.Value <= now) dead.Add(kv.Key);
                for (int i = 0; i < dead.Count; i++) _objFail.Remove(dead[i]);
            }
            if (CanLogObjMissing())
            {
                Bootstrap.Log("打印机: 物件放置失败 type=" + type + " 目标=(" + wx + "," + wy + ")" +
                    " style=" + style + " 尺寸=" + w + "x" + h + " dir=" + dir + " 原因=" + reason);
            }
        }

        /// <summary>缺料日志：按待放格数降序，最多 8 种；prefix 区分 tile= / wall= / item=。</summary>
        private static string BuildMissingSummary(Dictionary<int, int> missing, int maxTypes, string prefix)
        {
            List<KeyValuePair<int, int>> list = new List<KeyValuePair<int, int>>(missing);
            list.Sort(delegate(KeyValuePair<int, int> a, KeyValuePair<int, int> b)
            {
                int cmp = b.Value.CompareTo(a.Value);
                if (cmp != 0) return cmp;
                return a.Key.CompareTo(b.Key);
            });

            StringBuilder sb = new StringBuilder();
            int count = 0;
            foreach (KeyValuePair<int, int> kv in list)
            {
                if (count >= maxTypes) break;
                if (count > 0) sb.Append(", ");
                sb.Append(prefix).Append(kv.Key).Append(" ×").Append(kv.Value);
                count++;
            }
            return sb.ToString();
        }

        /// <summary>提示里只列类型，最多 maxTypes 种。</summary>
        private static string BuildMissingTypeList(Dictionary<int, int> missing, int maxTypes)
        {
            List<KeyValuePair<int, int>> list = new List<KeyValuePair<int, int>>(missing);
            list.Sort(delegate(KeyValuePair<int, int> a, KeyValuePair<int, int> b)
            {
                int cmp = b.Value.CompareTo(a.Value);
                if (cmp != 0) return cmp;
                return a.Key.CompareTo(b.Key);
            });

            StringBuilder sb = new StringBuilder();
            int count = 0;
            foreach (KeyValuePair<int, int> kv in list)
            {
                if (count >= maxTypes) break;
                if (count > 0) sb.Append(", ");
                sb.Append(kv.Key);
                count++;
            }
            return sb.ToString();
        }

        /// <summary>平台款式：frameY / 18；旧蓝图没有帧时退回 0。</summary>
        private static int PlatformStyle(BpCell c)
        {
            if (!c.hasFrame || c.frameY < 0) return 0;
            int style = c.frameY / 18;
            return style < 0 ? 0 : style;
        }

        /// <summary>放完立即写 slope/halfBrick，重新框一次，再精确覆盖平台的 frameX/frameY。</summary>
        private static void ApplyCellShape(int x, int y, BpCell c, bool platform, int style)
        {
            Tile t;
            if (!WorldUtil.TryTile(x, y, out t) || t == null) return;

            byte sl = c.slope;
            if (sl > 4) sl = 0;
            bool half = c.halfBrick;
            // 平台可能合法地带 slope 3/4（block swap 保留），不能按普通块规则清零。
            if (!platform && half) sl = 0;
            t.slope(sl);
            t.halfBrick(half);

            // 先按当前邻居 + 当前 slope 框一次（普通块靠这一步更新纹理连接）
            WorldGen.SquareTileFrame(x, y, true);

            if (!platform) return;
            if (c.hasFrame && c.frameY >= 0)
            {
                t.frameY = c.frameY;             // 精确复制优先：不改写成 style*18
                if (c.frameX >= 0) t.frameX = c.frameX;
            }
            else
            {
                t.frameY = (short)(style * 18);
            }
        }

        /// <summary>
        /// 收尾修复：先把所有已放格的 slope/halfBrick 写回并按当前邻居框一次，
        /// 再统一覆盖平台的精确 frameX/frameY。第二遍之后绝不能再调 SquareTileFrame。
        /// </summary>
        private static void RepairShapes(Blueprint bp)
        {
            foreach (BpEntry e in bp.Entries)
            {
                if (!e.cell.hasTile) continue;
                int x = bp.OriginX + e.bx;
                int y = bp.OriginY + e.by;
                if (!PrintFilter.InRange(Range, x, y)) continue;   // 范围外不动（连形状也不碰）
                Tile t;
                if (!WorldUtil.TryTile(x, y, out t) || t == null) continue;
                if (!t.active() || t.type != e.cell.type) continue;

                byte sl = e.cell.slope;
                if (sl > 4) sl = 0;
                bool half = e.cell.halfBrick;
                bool isPlatform = WorldUtil.IsPlatform(e.cell.type);
                if (!isPlatform && half) sl = 0;
                t.slope(sl);
                t.halfBrick(half);

                if (isPlatform)
                    WorldGen.SquareTileFrame(x, y, true);
            }

            foreach (BpEntry e in bp.Entries)
            {
                if (!WorldUtil.IsPlatform(e.cell.type)) continue;
                if (!e.cell.hasFrame || e.cell.frameY < 0) continue;
                int x = bp.OriginX + e.bx;
                int y = bp.OriginY + e.by;
                if (!PrintFilter.InRange(Range, x, y)) continue;
                Tile t;
                if (!WorldUtil.TryTile(x, y, out t) || t == null) continue;
                if (!t.active() || t.type != e.cell.type) continue;

                t.frameY = e.cell.frameY;
                if (e.cell.frameX >= 0) t.frameX = e.cell.frameX;
            }

            // 第三遍：物件（frame-important 非平台）。放物件时 PlaceObject 会 SquareTileFrame 3x3，
            // 邻居重框可能把火把朝向/门的随机列改掉；所有物件放完后统一按蓝图帧再写一次。
            // 这一遍之后只放电线/促动器（它们不重框），所以帧不会再被覆盖。
            foreach (BpEntry e in bp.Entries)
            {
                if (!IsObjectType(e.cell.type)) continue;
                if (!e.cell.hasFrame) continue;
                int x = bp.OriginX + e.bx;
                int y = bp.OriginY + e.by;
                if (!PrintFilter.InRange(Range, x, y)) continue;
                Tile t;
                if (!WorldUtil.TryTile(x, y, out t) || t == null) continue;
                if (!t.active() || t.type != e.cell.type) continue;

                t.frameX = e.cell.frameX;
                t.frameY = e.cell.frameY;
            }
        }

        // ---------------- ④ 电线 / ⑤ 促动器 ----------------
        private static void TryPlaceWire(Player pl, Blueprint bp)
        {
            int ptx = (int)((pl.position.X + pl.width * 0.5f) / 16f);
            int pty = (int)((pl.position.Y + pl.height * 0.5f) / 16f);
            int reachBoost = pl.blockRange + HeldBoost(pl);

            int wireStack = CountItemByType(pl, WireItem);
            int actStack = CountItemByType(pl, ActuatorItem);

            int bestWireX = -1, bestWireY = -1, bestWireD = int.MaxValue;
            byte bestWireBits = 0;
            int anyWireX = -1, anyWireD = int.MaxValue;
            int wireCells = 0;

            int bestActX = -1, bestActY = -1, bestActD = int.MaxValue;
            int anyActX = -1, anyActD = int.MaxValue;
            int actCells = 0;

            foreach (BpEntry e in bp.Entries)
            {
                BpCell c = e.cell;
                if (c.wire == 0 && !c.actuator) continue;
                int x = bp.OriginX + e.bx;
                int y = bp.OriginY + e.by;
                if (!PassesCell(e.bx, e.by, x, y)) continue;   // 分层 + 打印范围（电线与促动器共用）

                Tile t;
                if (!WorldUtil.TryTile(x, y, out t)) continue;

                byte have = WorldUtil.PackWires(t);
                byte miss = (byte)(c.wire & ~have);
                bool missAct = c.actuator && !t.actuator();
                if (miss == 0 && !missAct) continue;
                if (!pl.IsInTileInteractionRange(x, y, TileReachCheckSettings.Simple, reachBoost)) continue;

                int dx = x - ptx, dy = y - pty;
                int d = dx * dx + dy * dy;

                if (miss != 0)
                {
                    wireCells++;
                    if (d < anyWireD)
                    {
                        anyWireD = d;
                        anyWireX = x;
                    }
                    // 本格所有缺色都要有足够的电线（同一物品 530，放一段消耗 1 个）
                    if (wireStack >= CountBits(miss) && d < bestWireD)
                    {
                        bestWireD = d;
                        bestWireX = x;
                        bestWireY = y;
                        bestWireBits = miss;
                    }
                }

                if (missAct)
                {
                    actCells++;
                    if (d < anyActD)
                    {
                        anyActD = d;
                        anyActX = x;
                    }
                    if (actStack > 0 && d < bestActD)
                    {
                        bestActD = d;
                        bestActX = x;
                        bestActY = y;
                    }
                }
            }

            // 电线：优先最近的“材料够本格所有缺色”的格子
            if (bestWireX >= 0)
            {
                for (int bit = 0; bit < 4; bit++)
                {
                    if ((bestWireBits & (1 << bit)) == 0) continue;
                    if (wireStack <= 0) break;
                    int slot = FindItemByType(pl, WireItem);
                    if (slot < 0) break;

                    bool ok;
                    switch (bit)
                    {
                        case 0: ok = WorldGen.PlaceWire(bestWireX, bestWireY); break;
                        case 1: ok = WorldGen.PlaceWire2(bestWireX, bestWireY); break;
                        case 2: ok = WorldGen.PlaceWire3(bestWireX, bestWireY); break;
                        default: ok = WorldGen.PlaceWire4(bestWireX, bestWireY); break;
                    }
                    if (!ok) return;
                    // 电线是消耗品（consumable=true）：必须真扣；万一没扣（改坏/魔改物品）就停，别无限放
                    if (!Consume(pl, slot, 0, "电线")) break;
                    wireStack--;
                    Sync(bestWireX, bestWireY);
                    if (CanLogWire())
                        Bootstrap.Log("打印机: 电线 (" + bestWireX + "," + bestWireY + ") 颜色=" + WireName(bit));
                }
            }
            else if (anyWireX >= 0)
            {
                Renderer.SetHint("打印机：范围内缺少电线材料（" + wireCells + " 格）");
                if (CanLogWireMissing())
                    Bootstrap.Log("打印机: 缺少电线材料，范围内无法补线: " + wireCells + " 格");
            }

            // 促动器：独立按最近且 849 有货的格子
            if (bestActX >= 0)
            {
                int aslot = FindItemByType(pl, ActuatorItem);
                if (aslot < 0) return;
                if (!WorldGen.PlaceActuator(bestActX, bestActY)) return;
                Consume(pl, aslot, 0, "促动器");        // 促动器是消耗品，正常 -1
                Sync(bestActX, bestActY);
                if (CanLogWire())
                    Bootstrap.Log("打印机: 促动器 (" + bestActX + "," + bestActY + ")");
            }
            else if (anyActX >= 0)
            {
                Renderer.SetHint("打印机：范围内缺少促动器（" + actCells + " 格）");
                if (CanLogWireMissing())
                    Bootstrap.Log("打印机: 缺少促动器，范围内无法放置: " + actCells + " 格");
            }
        }

        /// <summary>一个字节里 1 的个数（缺色数量）。</summary>
        private static int CountBits(byte b)
        {
            int n = 0;
            for (int i = 0; i < 8; i++)
                if ((b & (1 << i)) != 0) n++;
            return n;
        }

        // ---------------- 工具 ----------------
        private static int HeldBoost(Player pl)
        {
            Item h = WorldUtil.HeldItem(pl);
            return h != null ? h.tileBoost : 0;
        }

        private static int FindItemByType(Player pl, int type)
        {
            if (pl.inventory == null) return -1;
            int n = Math.Min(58, pl.inventory.Length);
            for (int i = 0; i < n; i++)
            {
                Item it = pl.inventory[i];
                if (it == null || it.stack <= 0) continue;
                if (it.type == type) return i;
            }
            return -1;
        }

        /// <summary>某 item 类型在所有背包槽里的总数量（电线/促动器可能分多堆）。</summary>
        private static int CountItemByType(Player pl, int type)
        {
            if (pl.inventory == null) return 0;
            int n = Math.Min(58, pl.inventory.Length);
            int total = 0;
            for (int i = 0; i < n; i++)
            {
                Item it = pl.inventory[i];
                if (it == null || it.stack <= 0) continue;
                if (it.type == type) total += it.stack;
            }
            return total;
        }

        /// <summary>
        /// 从背包扣 1 个材料，返回是否真的扣了。
        ///
        /// ★ 不消耗物品（法杖类：蜂巢魔棒 1129 / 骨棒 29 / 树叶魔棒 740 / 生命木魔棒 832 …，
        ///   原版 `Item.consumable == false`）放方块时不扣数量 —— 原版放蜂巢块就不消耗魔棒。
        ///   这里以前无条件 `stack--`，魔棒 stack=1 会被 `SetDefaults(0)` 直接吞掉（用户实测的丢物品 bug）。
        ///
        /// ★ 反向保证：`consumable == true` 的普通材料必须照常 -1（末尾 Debug.Assert 兜住），
        ///   不要一刀切“都不扣” —— 那会变成无限材料。
        /// </summary>
        private static bool Consume(Player pl, int slot, int placeType, string what)
        {
            if (pl.inventory == null || slot < 0 || slot >= pl.inventory.Length) return false;
            Item it = pl.inventory[slot];
            if (it == null || it.stack <= 0) return false;

            if (!it.consumable)
            {
                // 放置照样成功，只是不扣数量；限频记一条，方便以后确认行为
                if (CanLogNonConsume())
                {
                    Bootstrap.Log("打印机: 使用非消耗物品放置 " +
                        (string.IsNullOrEmpty(what) ? "" : what + " ") +
                        "type=" + placeType + " item=" + it.type + "（不扣数量）");
                }
                return false;
            }

            int before = it.stack;
            it.stack--;
            if (it.stack <= 0) it.SetDefaults(0);

            // 断言：可消耗材料必须真的少了 1 个（或整格被清空）。Debug 版才有；release 编译成空。
            Debug.Assert(it.type == 0 || it.stack == before - 1,
                "Consume: consumable=true 的物品没有扣数量，type=" + it.type);
            return true;
        }

        // ================= #11 联机同步（攒批） =================
        //
        // 背景（反编译见 notes/multiplayer-print.md）：
        //   · 客户端改完 Main.tile 必须自己发 msg 20（TileSquare）给服务端，服务端不校验、收下并转发；
        //   · msg 20 的宽高是 byte（≤255），**接收端不钳边界**，越界的矩形会让对端越界读 Main.tile。
        //
        // 所以：攒批 → 合并成尽量少的矩形 → 自己裁到 [pad, max-pad) → 逐个发包。
        // ★ 单人（Main.netMode == 0）时 Sync 第一行就 return，批次永远是空的 —— 老路径一行都没变。

        /// <summary>一个 tick 内的待同步坐标（合并逻辑在 Multiplayer.cs，不依赖 Terraria）。</summary>
        private static readonly TileSyncBatch _syncBatch = new TileSyncBatch();

        /// <summary>batch 内的坐标 → 期望合并到几个矩形（软目标，做不到就多几个，绝不漏）。房主用这个。</summary>
        private const int SyncTargetRects = 4;

        /// <summary>
        /// 非房主（进别人的服务器）时的同一目标，**调小到 2**：
        /// 包更少更大，少给服务端制造“每秒几十个 TileSquare”的观感 —— 降低被当成滥用/外挂的概率。
        /// 合并是软目标，做不到就多几个，绝不为凑数量而漏同步。
        /// </summary>
        private const int SyncTargetRectsClient = 2;

        /// <summary>矩形离世界边缘的留白：收包方 WorldGen.InWorld(x, y, 3) 的 3。</summary>
        private const int SyncEdgePad = 3;

        private static DateTime _syncLogTime = DateTime.MinValue;
        private static DateTime _syncFailLogTime = DateTime.MinValue;

        /// <summary>
        /// 记一个「这一格改了，需要同步」。
        /// **单人路径完全不变**：netMode != 1 立刻返回（和 #8 之前一模一样）。
        /// </summary>
        private static void Sync(int x, int y)
        {
            if (Main.netMode != 1) return;
            if (!NetGate.CanPrint) return;                  // 联机但没放行：不发包
            try
            {
                if (!_syncBatch.Add(x, y))
                {
                    // 批次满了（理论上不会：每 tick 最多几格）：先发出去再记这一格
                    FlushSync();
                    _syncBatch.Add(x, y);
                }
            }
            catch { /* 攒批失败只影响同步，不影响已放好的方块 */ }
        }

        /// <summary>
        /// 把攒下的坐标合并成尽量少的区域一次性发出去。每 tick 末尾（finally）调用一次。
        /// 任何异常都只记日志 —— 同步失败绝不能让游戏崩。
        /// </summary>
        private static void FlushSync()
        {
            if (_syncBatch.IsEmpty) return;
            try
            {
                // 单人/未放行：批次里不该有东西；万一有也直接丢掉，别往网上写
                if (Main.netMode != 1 || !NetGate.CanPrint) { _syncBatch.Clear(); return; }

                // 非房主时攒得更狠（≤2 个区域）：包更少，别让服务端觉得有人在高频刷方块
                int targetRects = NetGate.Role == NetRole.HostAndPlay
                    ? SyncTargetRects : SyncTargetRectsClient;
                TileSyncRect[] rects = _syncBatch.Build(
                    targetRects, Main.maxTilesX, Main.maxTilesY, SyncEdgePad);
                int points = _syncBatch.Count;
                int dropped = _syncBatch.Dropped;
                _syncBatch.Clear();

                if (dropped > 0 && CanLogSync())
                {
                    Bootstrap.Log("打印机: " + dropped + " 格太靠世界边缘，无法同步（协议要求离边 ≥" +
                        SyncEdgePad + " 格）");
                }

                int failed = 0;
                for (int i = 0; i < rects.Length; i++)
                {
                    try
                    {
                        NetMessage.SendTileSquare(-1, rects[i].X, rects[i].Y, rects[i].W, rects[i].H,
                            TileChangeType.None);
                    }
                    catch (Exception e)
                    {
                        failed++;
                        if (CanLogSyncFail())
                            Bootstrap.Log("打印机: 同步区域 " + rects[i] + " 失败: " +
                                e.GetType().Name + ": " + e.Message);
                    }
                }

                if (CanLogSync() && !Main.dedServ)
                {
                    Bootstrap.Log("打印机: 同步 " + points + " 格 → " + rects.Length + " 个区域（" +
                        MultiplayerGuard.ModeName(NetGate.Role) + "，目标 ≤" + targetRects + "）" +
                        (failed > 0 ? "（" + failed + " 个失败）" : "") + " " + SampleRects(rects));
                }
            }
            catch (Exception e)
            {
                if (CanLogSyncFail())
                    Bootstrap.Log("打印机: 同步攒批异常（已忽略）: " + e.GetType().Name + ": " + e.Message);
                try { _syncBatch.Clear(); } catch { }
            }
        }

        /// <summary>日志里最多列 4 个区域，避免刷屏。</summary>
        private static string SampleRects(TileSyncRect[] rects)
        {
            string s = "";
            int n = rects.Length < 4 ? rects.Length : 4;
            for (int i = 0; i < n; i++)
            {
                if (i > 0) s += " ";
                s += rects[i].ToString();
            }
            if (rects.Length > n) s += " …";
            return s;
        }

        /// <summary>同步日志限频：5 秒一条。</summary>
        private static bool CanLogSync()
        {
            if ((DateTime.UtcNow - _syncLogTime).TotalSeconds < 5) return false;
            _syncLogTime = DateTime.UtcNow;
            return true;
        }

        /// <summary>同步失败日志限频：10 秒一条。</summary>
        private static bool CanLogSyncFail()
        {
            if ((DateTime.UtcNow - _syncFailLogTime).TotalSeconds < 10) return false;
            _syncFailLogTime = DateTime.UtcNow;
            return true;
        }

        /// <summary>方块日志限频：2 秒一条。</summary>
        private static bool CanLog()
        {
            if ((DateTime.UtcNow - _logTime).TotalSeconds < 2) return false;
            _logTime = DateTime.UtcNow;
            return true;
        }

        /// <summary>缺料聚合日志：5 秒最多一条。</summary>
        private static bool CanLogMissing()
        {
            if ((DateTime.UtcNow - _missingLogTime).TotalSeconds < 5) return false;
            _missingLogTime = DateTime.UtcNow;
            return true;
        }

        /// <summary>电线/促动器缺料聚合日志：5 秒最多一条。</summary>
        private static bool CanLogWireMissing()
        {
            if ((DateTime.UtcNow - _wireMissingLogTime).TotalSeconds < 5) return false;
            _wireMissingLogTime = DateTime.UtcNow;
            return true;
        }

        /// <summary>电线日志限频：3 秒一条（与方块日志各自独立）。</summary>
        private static bool CanLogWire()
        {
            if ((DateTime.UtcNow - _wireLogTime).TotalSeconds < 3) return false;
            _wireLogTime = DateTime.UtcNow;
            return true;
        }

        /// <summary>墙日志限频：2 秒一条（与方块/电线各自独立）。</summary>
        private static bool CanLogWall()
        {
            if ((DateTime.UtcNow - _wallLogTime).TotalSeconds < 2) return false;
            _wallLogTime = DateTime.UtcNow;
            return true;
        }

        /// <summary>缺墙材料聚合日志：5 秒最多一条。</summary>
        private static bool CanLogWallMissing()
        {
            if ((DateTime.UtcNow - _wallMissingLogTime).TotalSeconds < 5) return false;
            _wallMissingLogTime = DateTime.UtcNow;
            return true;
        }

        /// <summary>物件日志限频：2 秒一条（与方块/墙/电线各自独立）。</summary>
        private static bool CanLogObj()
        {
            if ((DateTime.UtcNow - _objLogTime).TotalSeconds < 2) return false;
            _objLogTime = DateTime.UtcNow;
            return true;
        }

        /// <summary>物件缺料/失败聚合日志：5 秒最多一条。</summary>
        private static bool CanLogObjMissing()
        {
            if ((DateTime.UtcNow - _objMissingLogTime).TotalSeconds < 5) return false;
            _objMissingLogTime = DateTime.UtcNow;
            return true;
        }

        /// <summary>“用了非消耗物品”日志限频：5 秒一条（蜂巢魔棒/骨棒这类，避免每格刷屏）。</summary>
        private static bool CanLogNonConsume()
        {
            if ((DateTime.UtcNow - _nonConsumeLogTime).TotalSeconds < 5) return false;
            _nonConsumeLogTime = DateTime.UtcNow;
            return true;
        }

        private static string WireName(int bit)
        {
            switch (bit)
            {
                case 0: return "红";
                case 1: return "蓝";
                case 2: return "绿";
                default: return "黄";
            }
        }
    }

    /// <summary>
    /// #11 联机闸门：把 Terraria 的网络字段翻译成 Multiplayer.cs 那套**纯逻辑**的入参。
    ///
    /// 判定依据（反编译见 notes/multiplayer-print.md 第 1 节）：
    ///   · 1.4 的 Host &amp; Play 是「客户端 + 子进程 TerrariaServer.exe」，本进程不可能是服务器；
    ///   · 「我是房主」唯一可靠标记是 `Netplay.IsHostAndPlay`（Main.HostAndPlay 里置 true）；
    ///   · `Netplay.ServerIP == 127.0.0.1` 只用来写日志，**不参与放行**。
    ///
    /// ★ 放行只看开关：单人恒放行；自己开房 / 进别人的服务器都看 `allowMultiplayerPrint`（默认 true）；
    ///   专用服务端恒禁用。进别人的服务器时 HUD 常显一条风险警示（`Status`），`Blocked` 仍为空。
    /// ★ 单人（netMode == 0）时 Blocked / Status 恒为空串、CanPrint 恒为 true，
    ///   而且连配置文件都不会去读 —— 单人行为零变化。
    /// </summary>
    internal static class NetGate
    {
        /// <summary>配置文件名（和日志、.bp 放一起，玩家好找好改）。</summary>
        public const string ConfigFileName = MultiplayerConfig.FileName;

        public static NetRole Role = NetRole.SinglePlayer;
        public static bool AllowMultiplayerPrint;      // ProjectionMod.json 里的开关（配置文件缺省 = true）
        public static bool HostFlag;                   // Netplay.IsHostAndPlay
        public static bool Loopback;                   // Netplay.ServerIP == 127.0.0.1

        /// <summary>被挡住时的文案（"" = 允许）——**只用于判断能不能打印**。</summary>
        public static string Blocked = "";

        /// <summary>HUD 上要显示的那一行（"" = 不显示）：被挡住时的文案，或进别人服务器时的风险警示。</summary>
        public static string Status = "";

        /// <summary>是否允许打印 + 发包。单人恒 true。</summary>
        public static bool CanPrint = true;

        private static DateTime _cfgCheckedAt = DateTime.MinValue;
        private static bool _cfgLoaded;
        private static string _lastSig = "\u0000";    // 用不可能出现的初始值，保证第一次一定触发日志

        public static string ConfigPath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ConfigFileName); }
        }

        /// <summary>
        /// 重新读取网络状态。玩家可以在游戏内进出联机，所以每帧都会调（全是静态字段读，很轻）。
        /// 只有角色/开关变化时才写日志，避免刷屏。
        /// </summary>
        public static void Refresh()
        {
            try
            {
                int netMode = Main.netMode;
                bool dedServ = Main.dedServ;

                // 单人：直接短路。不读文件、不碰 Netplay —— 单人路径一行都不多跑。
                if (netMode == 0)
                {
                    Blocked = "";
                    Status = "";
                    CanPrint = true;
                    if (Role != NetRole.SinglePlayer)
                    {
                        Role = NetRole.SinglePlayer;
                        HostFlag = false;
                        Loopback = false;
                        _lastSig = MakeSig();
                        try { Printer.BumpStatus(); } catch { }
                    }
                    return;
                }

                ReloadConfigIfStale();

                bool host = false;
                bool loopback = false;
                try { host = Netplay.IsHostAndPlay; } catch { host = false; }
                try
                {
                    IPAddress ip = Netplay.ServerIP;
                    loopback = ip != null && IPAddress.IsLoopback(ip);
                }
                catch { loopback = false; }

                HostFlag = host;
                Loopback = loopback;
                Role = MultiplayerGuard.Classify(netMode, dedServ, host, loopback);
                CanPrint = MultiplayerGuard.AllowsPrinting(Role, AllowMultiplayerPrint);
                Blocked = MultiplayerGuard.BlockedText(Role, AllowMultiplayerPrint);
                Status = MultiplayerGuard.StatusText(Role, AllowMultiplayerPrint);

                string sig = MakeSig();
                if (sig != _lastSig)
                {
                    _lastSig = sig;
                    Bootstrap.Log("打印机: 联机判定 → " + Role + "（" +
                        MultiplayerGuard.ModeName(Role) + "，netMode=" + netMode +
                        " dedServ=" + dedServ + " IsHostAndPlay=" + host +
                        " loopback=" + loopback + " allowMultiplayerPrint=" + AllowMultiplayerPrint +
                        "）" + (Blocked.Length > 0 ? " → " + Blocked
                                : (Status.Length > 0 ? " → 允许打印（" + Status + "）" : " → 允许打印")));
                    Printer.BumpStatus();
                }
            }
            catch
            {
                // 判定本身出错：按「最保守」处理（联机禁用、单人不受影响）
                try
                {
                    if (Main.netMode == 0)
                    {
                        Role = NetRole.SinglePlayer;
                        Blocked = "";
                        Status = "";
                        CanPrint = true;
                    }
                    else
                    {
                        Role = NetRole.ClientOnForeignServer;
                        CanPrint = false;
                        Blocked = MultiplayerGuard.TextSwitchOffClient;
                        Status = MultiplayerGuard.TextSwitchOffClient;
                    }
                }
                catch { }
            }
        }

        private static string MakeSig()
        {
            return ((int)Role).ToString() + "|" + (AllowMultiplayerPrint ? "1" : "0");
        }

        /// <summary>
        /// 配置每 2 秒最多重读一次（玩家手改文件后不用重启游戏）。
        /// 只在联机状态下调用 —— 单人连这个文件都不会去开。
        /// </summary>
        private static void ReloadConfigIfStale()
        {
            DateTime now = DateTime.UtcNow;
            if (_cfgLoaded && (now - _cfgCheckedAt).TotalSeconds < 2) return;
            _cfgCheckedAt = now;
            _cfgLoaded = true;
            AllowMultiplayerPrint = MultiplayerConfig.Load(ConfigPath).AllowMultiplayerPrint;
        }
    }
}
