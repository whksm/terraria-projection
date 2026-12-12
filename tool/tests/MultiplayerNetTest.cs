// MultiplayerNetTest.cs —— #11 联机打印的纯逻辑测试（不需要游戏、不联网、不动游戏目录）
//
// 覆盖三件事：
//   ① 主机判定的纯函数：输入 netMode/dedServ/isHostAndPlay/serverIsLoopback → 角色 + 是否放行。
//      重点是 4 种角色 × 开关开/关（单人 / 进别人服务器 / 房主开房 / 专用服务端），
//      以及「默认开启、显式 false 仍然完全禁用」。
//   ② 同步攒批的合并算法：给定 N 个坐标，断言
//        · 合并后的矩形**覆盖全部坐标**（一格都不能漏）；
//        · 矩形数量**比逐格少**（密集区域必须真的合并出效果）；
//        · 每个矩形都在世界可同步范围内、单边不超过协议上限。
//   ③ 配置文件的容错：缺失 / 坏 JSON → 走默认（开启）；键在但值看不懂 → 当关闭；绝不抛异常。
//
// 只编译 tool/src/Multiplayer.cs（不依赖 Terraria / XNA）。
//
// 用法（不要手打 csc 命令行，走脚本）：
//   pwsh -NoProfile -File tool\tests\run-multiplayer-tests.ps1
// 退出码 0 = 全过，1 = 有失败项。

using System;
using System.Collections.Generic;
using System.IO;

namespace ProjectionMod
{
    public static class MultiplayerNetTest
    {
        private static int _pass;
        private static int _fail;
        private static string _dir;

        // 一个"正常尺寸"的小世界，用来测边界裁剪（真世界 8400x2400，这里用小的更好算）
        private const int WorldW = 1000;
        private const int WorldH = 600;
        private const int Pad = 3;          // 与 NetMessage 收包端的 WorldGen.InWorld(x, y, 3) 一致

        public static int Main(string[] args)
        {
            Console.Out.Flush();
            StreamWriter so = new StreamWriter(Console.OpenStandardOutput());
            so.AutoFlush = true;
            Console.SetOut(so);

            _dir = (args != null && args.Length > 0 && args[0].Length > 0)
                ? args[0]
                : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "work");
            if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
            Directory.CreateDirectory(_dir);

            try
            {
                Console.WriteLine("== #11 联机打印（主机判定 / 同步攒批 / 配置）测试 ==");
                TestClassifyFourCases();
                TestAllowsPrinting();
                TestBlockedText();
                TestModeName();
                TestSinglePlayerNeverBlocked();
                TestBatchDedupe();
                TestBatchDenseBlock();
                TestBatchScattered();
                TestBatchCoverageAndBounds();
                TestBatchWorldEdge();
                TestBatchEmptyAndOverflow();
                TestConfigParse();
                TestConfigDegraded();
                TestConfigFileIo();
                Console.WriteLine();
                Console.WriteLine(_fail == 0
                    ? ("全部通过：" + _pass + " 项")
                    : ("失败 " + _fail + " 项 / 共 " + (_pass + _fail) + " 项"));
                return _fail == 0 ? 0 : 1;
            }
            catch (Exception e)
            {
                Console.WriteLine("异常: " + e.GetType().FullName + ": " + e.Message);
                Console.WriteLine(e.StackTrace);
                return 2;
            }
            finally
            {
                try { Directory.Delete(_dir, true); } catch { }
            }
        }

        // ---------------------------------------------------------------- 基础工具

        private static void Title(string t)
        {
            Console.WriteLine();
            Console.WriteLine("=== " + t + " ===");
        }

        private static void Check(string name, bool ok)
        {
            Check(name, ok, "");
        }

        private static void Check(string name, bool ok, string extra)
        {
            if (ok) _pass++; else _fail++;
            Console.WriteLine((ok ? "  PASS  " : "  FAIL  ") + name +
                (string.IsNullOrEmpty(extra) ? "" : "   [" + extra + "]"));
        }

        private static string RectList(TileSyncRect[] rects)
        {
            string s = "";
            for (int i = 0; i < rects.Length; i++)
            {
                if (i > 0) s += " ";
                s += rects[i].ToString();
            }
            return s;
        }

        /// <summary>每个坐标必须至少被一个矩形覆盖。</summary>
        private static bool Covers(TileSyncRect[] rects, int x, int y)
        {
            for (int i = 0; i < rects.Length; i++)
                if (rects[i].Contains(x, y)) return true;
            return false;
        }

        private static TileSyncRect[] BuildFrom(int[][] pts, int targetRects)
        {
            TileSyncBatch b = new TileSyncBatch();
            for (int i = 0; i < pts.Length; i++) b.Add(pts[i][0], pts[i][1]);
            return b.Build(targetRects, WorldW, WorldH, Pad);
        }

        // ---------------------------------------------------------------- ① 主机判定

        private static void TestClassifyFourCases()
        {
            Title("主机判定：4 种组合");

            // 单人：netMode=0，既不是客户端也不是服务端
            Check("单人 (0,dedServ=false,host=false) → SinglePlayer",
                MultiplayerGuard.Classify(0, false, false, false) == NetRole.SinglePlayer);

            // 进别人房间：netMode=1 但没有房主标记
            Check("进别人房间 (1,false,host=false) → ClientOnForeignServer",
                MultiplayerGuard.Classify(1, false, false, false) == NetRole.ClientOnForeignServer);

            // 自己开房（Host & Play）：netMode=1 + Netplay.IsHostAndPlay
            Check("自己开房 (1,false,host=true) → HostAndPlay",
                MultiplayerGuard.Classify(1, false, true, true) == NetRole.HostAndPlay);

            // 专用服务端：netMode=2 / dedServ=true，没有本地玩家
            Check("专用服务端 (2,dedServ=true) → DedicatedServer",
                MultiplayerGuard.Classify(2, true, false, false) == NetRole.DedicatedServer);

            // 防御：netMode=2 但 dedServ 没置（不该出现），仍按专用服务端处理
            Check("netMode=2 且 dedServ=false → 仍 DedicatedServer",
                MultiplayerGuard.Classify(2, false, false, false) == NetRole.DedicatedServer);

            // 防御：连的是 127.0.0.1 但没有房主标记 → 不许翻成房主（“进别人的服务器”就是进别人的服务器）
            Check("连本机但无房主标记 (1,false,host=false,loopback=true) → 仍是 ClientOnForeignServer",
                MultiplayerGuard.Classify(1, false, false, true) == NetRole.ClientOnForeignServer);
        }

        private static void TestAllowsPrinting()
        {
            Title("放行判定：4 种角色 × 开关开/关（默认开启；进别人服务器也放行）");

            // 单人：开关怎么设都放行（单人路径完全不变）
            Check("单人 + 开关关 → 放行（单人路径不受开关影响）",
                MultiplayerGuard.AllowsPrinting(NetRole.SinglePlayer, false));
            Check("单人 + 开关开 → 放行",
                MultiplayerGuard.AllowsPrinting(NetRole.SinglePlayer, true));

            // 自己开房（房主）：看开关
            Check("房主 + 开关关 → 不放行",
                !MultiplayerGuard.AllowsPrinting(NetRole.HostAndPlay, false));
            Check("房主 + 开关开 → 放行",
                MultiplayerGuard.AllowsPrinting(NetRole.HostAndPlay, true));

            // 进别人的服务器：**也看开关**（用户明确要求，风险自负）
            Check("进别人服务器 + 开关关 → 不放行（显式 false 仍然完全禁用）",
                !MultiplayerGuard.AllowsPrinting(NetRole.ClientOnForeignServer, false));
            Check("进别人服务器 + 开关开 → 放行（有风险，HUD 常显警示）",
                MultiplayerGuard.AllowsPrinting(NetRole.ClientOnForeignServer, true));

            // 专用服务端：没有本地玩家，开关开也不放行
            Check("专用服务端 + 开关关 → 不放行",
                !MultiplayerGuard.AllowsPrinting(NetRole.DedicatedServer, false));
            Check("专用服务端 + 开关开 → 仍然不放行",
                !MultiplayerGuard.AllowsPrinting(NetRole.DedicatedServer, true));
        }

        private static void TestBlockedText()
        {
            Title("提示文案：开关没开 / 进别人服务器的风险警示 / 服务端");

            const string switchOffClient =
                "打印机: 联机打印已在 ProjectionMod.json 里关闭（allowMultiplayerPrint=false）";
            const string clientWarning =
                "打印机: 联机模式（非房主）— 在公共服务器使用可能被判定为作弊";

            // 进别人服务器：开关关 → 提示去改配置；开关开 → 不挡，但 HUD 常显风险警示
            string off = MultiplayerGuard.BlockedText(NetRole.ClientOnForeignServer, false);
            Check("进别人服务器 + 开关关 → 文案与约定一字不差", off == switchOffClient, off);
            Check("进别人服务器 + 开关开 → 不挡（BlockedText 为空）",
                MultiplayerGuard.BlockedText(NetRole.ClientOnForeignServer, true) == "");
            Check("进别人服务器 + 开关开 → HUD 常显风险警示（一字不差）",
                MultiplayerGuard.StatusText(NetRole.ClientOnForeignServer, true) == clientWarning,
                MultiplayerGuard.StatusText(NetRole.ClientOnForeignServer, true));
            Check("进别人服务器 + 开关关 → HUD 显示改配置的提示",
                MultiplayerGuard.StatusText(NetRole.ClientOnForeignServer, false) == switchOffClient);

            // 房主：开关关有专属文案（提到 allowMultiplayerPrint）；开着不显示任何话（不刷噪音）
            string hostOff = MultiplayerGuard.BlockedText(NetRole.HostAndPlay, false);
            Check("房主但开关没开 → 有专属文案（提到 allowMultiplayerPrint）",
                hostOff.Length > 0 && hostOff.IndexOf("allowMultiplayerPrint") >= 0, hostOff);
            Check("房主 + 开关开 → 没有提示文案、HUD 也不显示警示（避免噪音）",
                MultiplayerGuard.BlockedText(NetRole.HostAndPlay, true) == "" &&
                MultiplayerGuard.StatusText(NetRole.HostAndPlay, true) == "");

            // 专用服务端：开关怎么设都提示
            Check("专用服务端 + 开关开 → 有提示文案",
                MultiplayerGuard.BlockedText(NetRole.DedicatedServer, true).Length > 0);
            Check("专用服务端 + 开关关 → 同样是服务端文案",
                MultiplayerGuard.StatusText(NetRole.DedicatedServer, false) ==
                MultiplayerGuard.BlockedText(NetRole.DedicatedServer, false));

            // 单人：HUD 一句话都不多显示
            Check("单人 → HUD 无联机文案（恒为空串）",
                MultiplayerGuard.StatusText(NetRole.SinglePlayer, true) == "" &&
                MultiplayerGuard.StatusText(NetRole.SinglePlayer, false) == "");
        }

        private static void TestModeName()
        {
            Title("日志用中文模式名（玩家一眼看懂当前模式）");
            Check("单人", MultiplayerGuard.ModeName(NetRole.SinglePlayer) == "单人");
            Check("房主", MultiplayerGuard.ModeName(NetRole.HostAndPlay).IndexOf("房主") >= 0);
            Check("进别人服务器（标明有限流）",
                MultiplayerGuard.ModeName(NetRole.ClientOnForeignServer).IndexOf("限流") >= 0);
            Check("专用服务端", MultiplayerGuard.ModeName(NetRole.DedicatedServer) == "专用服务端");
        }

        private static void TestSinglePlayerNeverBlocked()
        {
            Title("单人不变量：任何时候都没有提示、永远放行");
            bool ok = MultiplayerGuard.IsSinglePlayer(NetRole.SinglePlayer)
                && MultiplayerGuard.BlockedText(NetRole.SinglePlayer, false) == ""
                && MultiplayerGuard.BlockedText(NetRole.SinglePlayer, true) == ""
                && MultiplayerGuard.AllowsPrinting(NetRole.SinglePlayer, false);
            Check("单人 → BlockedText 恒空 + AllowsPrinting 恒真", ok);
            Check("反向：别的角色不是单人",
                !MultiplayerGuard.IsSinglePlayer(NetRole.HostAndPlay) &&
                !MultiplayerGuard.IsSinglePlayer(NetRole.ClientOnForeignServer) &&
                !MultiplayerGuard.IsSinglePlayer(NetRole.DedicatedServer));
        }

        // ---------------------------------------------------------------- ② 同步攒批

        private static void TestBatchDedupe()
        {
            Title("攒批：同一格重复 Add 只算一次（四色电线会撞同一格）");

            int[][] pts = new int[][]
            {
                new int[] { 100, 100 }, new int[] { 100, 100 },
                new int[] { 100, 100 }, new int[] { 100, 100 },
            };
            TileSyncBatch b = new TileSyncBatch();
            for (int i = 0; i < pts.Length; i++) b.Add(pts[i][0], pts[i][1]);
            Check("Count 记账 4 个坐标", b.Count == 4);
            TileSyncRect[] r = b.Build(4, WorldW, WorldH, Pad);
            Check("同格 4 次 → 1 个同步矩形", r.Length == 1, RectList(r));
            Check("同格 4 次 → 矩形就是那 1 格", r.Length == 1 && r[0].W == 1 && r[0].H == 1 &&
                r[0].X == 100 && r[0].Y == 100, RectList(r));
            b.Clear();
            Check("Clear 之后为空", b.IsEmpty && b.Count == 0);
        }

        private static void TestBatchDenseBlock()
        {
            Title("攒批：密集方块必须真的合并（20x20 = 400 格）");

            List<int[]> list = new List<int[]>();
            for (int y = 200; y < 220; y++)
                for (int x = 300; x < 320; x++)
                    list.Add(new int[] { x, y });
            TileSyncRect[] r = BuildFrom(list.ToArray(), 4);

            bool allCovered = true;
            for (int i = 0; i < list.Count; i++)
                if (!Covers(r, list[i][0], list[i][1])) { allCovered = false; break; }

            Check("400 格全部被覆盖", allCovered, RectList(r));
            Check("矩形数量比 400 少一个数量级（≤ 8）", r.Length <= 8, r.Length + " 个");
            Check("矩形数量确实更少（< 400）", r.Length < 400, r.Length + " 个");

            int area = 0;
            for (int i = 0; i < r.Length; i++) area += r[i].Area;
            Check("覆盖面积没有离谱膨胀（≤ 坐标数 x 2 + 8）", area <= 400 * 2 + 8,
                "面积 " + area + " / 400 格");
        }

        private static void TestBatchScattered()
        {
            Title("攒批：散得很开的坐标不许硬拼（会变成巨包）");

            int[][] pts = new int[][]
            {
                new int[] { 100, 100 },
                new int[] { 400, 100 },
                new int[] { 700, 100 },
                new int[] { 100, 400 },
                new int[] { 700, 400 },
            };
            TileSyncBatch b = new TileSyncBatch();
            for (int i = 0; i < pts.Length; i++) b.Add(pts[i][0], pts[i][1]);
            TileSyncRect[] r = b.Build(4, WorldW, WorldH, Pad);

            bool allCovered = true;
            for (int i = 0; i < pts.Length; i++)
                if (!Covers(r, pts[i][0], pts[i][1])) { allCovered = false; break; }

            int area = 0;
            for (int i = 0; i < r.Length; i++) area += r[i].Area;
            Check("5 个散点全部被覆盖", allCovered, RectList(r));
            Check("宁可多发几个小包，也不拼成一个巨矩形（面积 ≤ 5x2+8）", area <= 5 * 2 + 8,
                "面积 " + area + " / " + r.Length + " 个矩形");
            Check("矩形数量不超过坐标数", r.Length <= pts.Length, r.Length + " 个");
        }

        private static void TestBatchCoverageAndBounds()
        {
            Title("攒批：随机批次的不变量（覆盖 / 数量 / 边界 / 单边长度）");

            Random rnd = new Random(20260204);
            int violations = 0;
            int rounds = 200;
            long totalPoints = 0;
            long totalRects = 0;

            for (int round = 0; round < rounds; round++)
            {
                int n = 1 + rnd.Next(40);
                // 一半批次聚在附近（模拟真实 tick：都在玩家手长内），一半撒开
                int bx = 50 + rnd.Next(WorldW - 200);
                int by = 50 + rnd.Next(WorldH - 200);
                bool cluster = (round % 2) == 0;

                TileSyncBatch b = new TileSyncBatch();
                List<int[]> pts = new List<int[]>();
                for (int i = 0; i < n; i++)
                {
                    int x, y;
                    if (cluster) { x = bx + rnd.Next(16); y = by + rnd.Next(16); }
                    else { x = rnd.Next(WorldW); y = rnd.Next(WorldH); }
                    pts.Add(new int[] { x, y });
                    b.Add(x, y);
                }
                TileSyncRect[] rects = b.Build(4, WorldW, WorldH, Pad);

                // 去重后的坐标数
                Dictionary<long, bool> uniq = new Dictionary<long, bool>();
                for (int i = 0; i < pts.Count; i++)
                {
                    int x = pts[i][0], y = pts[i][1];
                    if (x < Pad || y < Pad || x >= WorldW - Pad || y >= WorldH - Pad) continue;
                    uniq[((long)x << 32) ^ (uint)y] = true;
                }

                for (int i = 0; i < pts.Count; i++)
                {
                    int x = pts[i][0], y = pts[i][1];
                    if (x < Pad || y < Pad || x >= WorldW - Pad || y >= WorldH - Pad) continue;
                    if (!Covers(rects, x, y)) { violations++; break; }
                }
                if (rects.Length > uniq.Count) violations++;

                for (int i = 0; i < rects.Length; i++)
                {
                    TileSyncRect q = rects[i];
                    if (q.W < 1 || q.H < 1) { violations++; break; }
                    if (q.W > 255 || q.H > 255) { violations++; break; }
                    if (q.X < Pad || q.Y < Pad) { violations++; break; }
                    if (q.Right >= WorldW - Pad || q.Bottom >= WorldH - Pad) { violations++; break; }
                }
                totalPoints += uniq.Count;
                totalRects += rects.Length;
            }

            Check("200 个随机批次：覆盖/数量/边界 全部满足", violations == 0, violations + " 次违规");
            Check("合计矩形数 ≤ 坐标数（永不比逐格差）", totalRects <= totalPoints,
                totalRects + " 个矩形 / " + totalPoints + " 个坐标");
            Console.WriteLine("  （合并率参考：坐标 " + totalPoints + " → 矩形 " + totalRects +
                "，减少 " + (totalPoints > 0 ? (100.0 * (totalPoints - totalRects) / totalPoints).ToString("F1") : "0") + "%）");
        }

        private static void TestBatchWorldEdge()
        {
            Title("攒批：世界边缘的格子（收包方要求左上角离边 ≥3 格）");

            int[][] pts = new int[][]
            {
                new int[] { 0, 0 }, new int[] { 1, 5 }, new int[] { 2, 5 },   // 左边 3 列：发不出去
                new int[] { WorldW - 1, 100 }, new int[] { WorldW - 2, 100 },// 右边 2 列
                new int[] { 500, 300 },                                      // 正常格
            };
            TileSyncBatch b = new TileSyncBatch();
            for (int i = 0; i < pts.Length; i++) b.Add(pts[i][0], pts[i][1]);
            TileSyncRect[] r = b.Build(4, WorldW, WorldH, Pad);

            Check("边缘 5 格被丢弃并计数", b.Dropped == 5, "Dropped=" + b.Dropped);
            Check("只同步剩下那 1 格", r.Length == 1 && r[0].X == 500 && r[0].Y == 300, RectList(r));

            // 边界内的格子必须能发出去
            TileSyncBatch b2 = new TileSyncBatch();
            b2.Add(Pad, Pad);
            b2.Add(WorldW - Pad - 1, WorldH - Pad - 1);
            TileSyncRect[] r2 = b2.Build(4, WorldW, WorldH, Pad);
            Check("刚好在留白边缘的两格不丢", r2.Length == 2 && b2.Dropped == 0,
                RectList(r2) + " dropped=" + b2.Dropped);
        }

        private static void TestBatchEmptyAndOverflow()
        {
            Title("攒批：空批次 / 容量上限");

            TileSyncBatch b = new TileSyncBatch();
            TileSyncRect[] r = b.Build(4, WorldW, WorldH, Pad);
            Check("空批次 → 0 个矩形（调用方据此跳过一次发包）", r.Length == 0 && b.IsEmpty);

            TileSyncBatch big = new TileSyncBatch();
            for (int i = 0; i < TileSyncBatch.MaxPoints; i++) big.Add(10 + (i % 50), 10 + (i / 50));
            Check("攒到上限时不涨了", !big.Add(1, 1) && big.Count == TileSyncBatch.MaxPoints);

            // 超大坐标不许崩、不许生成非法矩形
            TileSyncBatch wild = new TileSyncBatch();
            wild.Add(int.MaxValue, int.MaxValue);
            wild.Add(int.MinValue, int.MinValue);
            wild.Add(100, 100);
            TileSyncRect[] rw = wild.Build(4, WorldW, WorldH, Pad);
            bool sane = true;
            for (int i = 0; i < rw.Length; i++)
                if (rw[i].W < 1 || rw[i].H < 1 || rw[i].X < Pad || rw[i].Y < Pad) sane = false;
            Check("极端坐标不崩、矩形合法", sane, RectList(rw));
        }

        // ---------------------------------------------------------------- ③ 配置文件

        private static void TestConfigParse()
        {
            Title("配置：allowMultiplayerPrint 解析（缺省 = 开启）");

            MultiplayerConfig c = MultiplayerConfig.FromJson("{\r\n  \"allowMultiplayerPrint\": true\r\n}\r\n");
            Check("true → 打开", c.AllowMultiplayerPrint);

            c = MultiplayerConfig.FromJson("{ \"allowMultiplayerPrint\": false }");
            Check("false → 关闭（显式 false 必须生效）", !c.AllowMultiplayerPrint);

            c = MultiplayerConfig.FromJson("{ \"allowMultiplayerPrint\" : 1 }");
            Check("1 → 打开", c.AllowMultiplayerPrint);
            c = MultiplayerConfig.FromJson("{ \"allowMultiplayerPrint\" : 0 }");
            Check("0 → 关闭", !c.AllowMultiplayerPrint);

            c = MultiplayerConfig.FromJson("{ \"allowMultiplayerPrint\" : True }");
            Check("True（大写）→ 打开", c.AllowMultiplayerPrint);

            c = MultiplayerConfig.FromJson("{ \"other\": true }");
            Check("没有这个字段 → 默认开启（true）", c.AllowMultiplayerPrint);

            c = MultiplayerConfig.FromJson("");
            Check("空文本 → 默认开启", c.AllowMultiplayerPrint);

            c = MultiplayerConfig.FromJson("{ \"comment\": \"allowMultiplayerPrint\", \"x\": 1 }");
            Check("字段名只出现在别的字符串里 → 默认开启", c.AllowMultiplayerPrint);

            // 空配置（全新安装、插件刚写出的默认文件）必须是开启
            Check("Default() 默认就是开启", MultiplayerConfig.Default().AllowMultiplayerPrint);
            Check("new MultiplayerConfig() 字段初始化就是开启", new MultiplayerConfig().AllowMultiplayerPrint);

            // 往返：默认配置写成 JSON 再读回来，还是开启
            MultiplayerConfig round = MultiplayerConfig.FromJson(MultiplayerConfig.Default().ToJson());
            Check("默认配置 ToJson → FromJson 往返仍是开启", round.AllowMultiplayerPrint);

            MultiplayerConfig on = new MultiplayerConfig();
            on.AllowMultiplayerPrint = true;
            Check("打开状态 ToJson → FromJson 往返仍是打开",
                MultiplayerConfig.FromJson(on.ToJson()).AllowMultiplayerPrint);

            MultiplayerConfig off = new MultiplayerConfig();
            off.AllowMultiplayerPrint = false;
            Check("关闭状态 ToJson → FromJson 往返仍是关闭（玩家写的 false 不被默认值顶掉）",
                !MultiplayerConfig.FromJson(off.ToJson()).AllowMultiplayerPrint);

            // 默认模板里必须写清“默认 true”和风险，不许再出现“默认 false”
            string tpl = MultiplayerConfig.Default().ToJson();
            Check("默认配置模板写的是 true（不是 false）",
                tpl.IndexOf("\"allowMultiplayerPrint\": true") >= 0, tpl.Replace("\r\n", " ").Trim());
            Check("默认配置模板的说明里提到默认开启",
                tpl.IndexOf("默认 true") >= 0 || tpl.IndexOf("默认开启") >= 0);
        }

        private static void TestConfigDegraded()
        {
            Title("配置：坏值一律当关闭（键在、值看不懂 → 宁可不生效）");

            string[] bad = new string[]
            {
                "{ \"allowMultiplayerPrint\": \"true\" }",   // 值写成字符串 → 不认
                "{ \"allowMultiplayerPrint\": tru }",        // 写错的布尔
                "{ \"allowMultiplayerPrint\": }",            // 缺值
                "{\"allowMultiplayerPrint\": yes}",
            };
            bool allOff = true;
            for (int i = 0; i < bad.Length; i++)
            {
                try
                {
                    if (MultiplayerConfig.FromJson(bad[i]).AllowMultiplayerPrint) allOff = false;
                }
                catch { allOff = false; }
            }
            Check("4 种“键在但值不认识” → 全部当关闭且不抛异常", allOff);

            // 没有这个键 = 走默认（开启）；这些输入一个异常都不许抛
            string[] noKey = new string[]
            {
                "{ \"allowMultiplayerPrint\" }",             // 缺冒号 → 不算键
                "allowMultiplayerPrint: true",               // 不是 JSON 对象
                "{ 半个 ",                                   // 截断
                "null",
                "\u0000\u0001\u0002",
            };
            bool allDefaultOn = true;
            for (int i = 0; i < noKey.Length; i++)
            {
                try
                {
                    if (!MultiplayerConfig.FromJson(noKey[i]).AllowMultiplayerPrint) allDefaultOn = false;
                }
                catch { allDefaultOn = false; }
            }
            Check("5 种“没有这个键”的坏输入 → 走默认（开启），不抛异常", allDefaultOn);

            bool nullOk = false;
            try { nullOk = MultiplayerConfig.FromJson(null).AllowMultiplayerPrint; }
            catch { nullOk = false; }
            Check("null 文本 → 默认开启且不抛异常", nullOk);

            // 显式 false 在“带注释 + 额外字段”的真实文件里也必须生效
            string real = "{\r\n  \"//\": \"默认 true，我这里关掉\",\r\n  \"allowMultiplayerPrint\": false,\r\n" +
                          "  \"other\": true\r\n}\r\n";
            Check("带注释/额外字段的真实文件里 false 仍然生效",
                !MultiplayerConfig.FromJson(real).AllowMultiplayerPrint);
        }

        private static void TestConfigFileIo()
        {
            Title("配置：文件读写（不存在就写默认 / 存在就一个字都不动）");

            string path = Path.Combine(_dir, MultiplayerConfig.FileName);
            Check("文件不存在时 Load → 默认开启", MultiplayerConfig.Load(path).AllowMultiplayerPrint);

            bool wrote = MultiplayerConfig.EnsureExists(path);
            Check("EnsureExists 写出默认文件", wrote && File.Exists(path));
            Check("写出的默认文件里是 true（不是 false）",
                MultiplayerConfig.Load(path).AllowMultiplayerPrint);
            Check("写出的文件正文含 \"allowMultiplayerPrint\": true",
                File.ReadAllText(path).IndexOf("\"allowMultiplayerPrint\": true") >= 0);

            Check("第二次 EnsureExists 不再写（不覆盖玩家改动）", !MultiplayerConfig.EnsureExists(path));

            // 玩家手动关闭：必须完全生效，而且不会被插件改回去
            File.WriteAllText(path, "{ \"allowMultiplayerPrint\": false }\r\n");
            Check("玩家改成 false 后能读到关闭", !MultiplayerConfig.Load(path).AllowMultiplayerPrint);
            Check("EnsureExists 不会把 false 改回 true",
                !MultiplayerConfig.EnsureExists(path) &&
                !MultiplayerConfig.Load(path).AllowMultiplayerPrint);

            // 再手动打开
            File.WriteAllText(path, "{ \"allowMultiplayerPrint\": true }\r\n");
            Check("玩家改成 true 后能读到打开", MultiplayerConfig.Load(path).AllowMultiplayerPrint);

            File.WriteAllText(path, "这不是 JSON");
            Check("文件被改成非 JSON（没有这个键）→ 走默认开启",
                MultiplayerConfig.Load(path).AllowMultiplayerPrint);

            File.Delete(path);
            Check("删掉文件 → 默认开启", MultiplayerConfig.Load(path).AllowMultiplayerPrint);

            Check("空路径不崩、按默认开启", MultiplayerConfig.Load("").AllowMultiplayerPrint);
            Check("不存在的目录不崩、按默认开启", MultiplayerConfig.Load(
                Path.Combine(_dir, "no-such-dir", "x.json")).AllowMultiplayerPrint);
        }
    }
}
