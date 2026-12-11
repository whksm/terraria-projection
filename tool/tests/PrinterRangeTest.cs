// PrinterRangeTest.cs —— #8 打印选区 / 断点续打的纯逻辑测试（不需要游戏）
//
// 覆盖两件事：
//   ① 打印范围过滤：100x100 蓝图 + 中间 10x10 范围 → 候选格必须**全部**落在范围内，
//      且与分层（L）过滤是“与”关系（两把尺子同时卡）。
//   ② 断点续打状态文件：正常写入→读回一致；字段缺失 / 类型不对 / 非法 JSON / 截断
//      → 一律降级或当成没有，**不抛异常**。
//
// 只编译 Blueprint.cs + PrintRange.cs + PrinterSave.cs（都不依赖 Terraria / XNA）。
//
// 用法（不要手打 csc 命令行，走脚本）：
//   pwsh -NoProfile -File tool\tests\run-printer-tests.ps1
// 退出码 0 = 全过，1 = 有失败项。

using System;
using System.Collections.Generic;
using System.IO;

namespace ProjectionMod
{
    public static class PrinterRangeTest
    {
        private static int _pass;
        private static int _fail;
        private static string _dir;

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
                Console.WriteLine("== #8 打印选区 / 暂停继续 / 断点续打 测试 ==");
                TestRangeBasics();
                TestRangeFilter100x100();
                TestRangeAndLayer();
                TestModeText();
                TestSaveRoundTrip();
                TestSaveDegraded();
                TestSaveIllegal();
                TestSaveBadValues();
                TestSaveIo();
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

        /// <summary>100x100 全石块的蓝图（每格都有方块），锚点随便定。</summary>
        private static Blueprint MakeGrid(int w, int h, int originX, int originY)
        {
            Blueprint bp = new Blueprint();
            bp.OriginX = originX;
            bp.OriginY = originY;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    BpCell c = new BpCell();
                    c.type = 1;            // 石头
                    c.hasTile = true;
                    c.wall = 0;
                    c.frameX = -1;
                    c.frameY = -1;
                    bp.Add(x, y, c);
                }
            }
            return bp;
        }

        /// <summary>按打印机的口径数候选：分层回调 + 打印范围两个条件都要过。</summary>
        private static int CountPass(Blueprint bp, PrintRange range, Func<int, int, bool> layer)
        {
            int n = 0;
            foreach (BpEntry e in bp.Entries)
            {
                if (PrintFilter.Passes(range, bp.OriginX, bp.OriginY, e.bx, e.by, layer)) n++;
            }
            return n;
        }

        // ---------------------------------------------------------------- ① 范围

        private static void TestRangeBasics()
        {
            Title("打印范围：基本语义");
            PrintRange r = new PrintRange();

            Check("默认没有范围时 Contains 恒 true", r.Contains(0, 0) && r.Contains(-999, 123456) && !r.Has, "Has=false");
            Check("默认没有范围时 Count = 0", r.Count == 0);
            Check("默认文案是“打印范围: 全图”", r.Text == "打印范围: 全图", r.Text);

            r.Set(10, 20, 19, 29);
            Check("两角归一化后宽高 = 10x10", r.Width == 10 && r.Height == 10, r.Width + "x" + r.Height);
            Check("Count = 100", r.Count == 100);
            Check("四角都算在范围内",
                r.Contains(10, 20) && r.Contains(19, 20) && r.Contains(10, 29) && r.Contains(19, 29));
            Check("边界外一格不算",
                !r.Contains(9, 20) && !r.Contains(20, 20) && !r.Contains(10, 19) && !r.Contains(10, 30));
            Check("文案含坐标与格数",
                r.Text == "打印范围: (10,20)-(19,29) 共 100 格", r.Text);

            PrintRange rev = new PrintRange();
            rev.Set(50, 60, 41, 51);   // 反着点（先右下再左上）也要正常
            Check("反着点两个角同样归一化",
                rev.X0 == 41 && rev.Y0 == 51 && rev.X1 == 50 && rev.Y1 == 60,
                rev.X0 + "," + rev.Y0 + "-" + rev.X1 + "," + rev.Y1);

            PrintRange one = new PrintRange();
            one.Set(7, 7, 7, 7);
            Check("单格范围 Count = 1", one.Count == 1 && one.Contains(7, 7));

            r.Clear();
            Check("Clear 后恢复全图（Contains 恒 true 且 Has=false）", !r.Has && r.Contains(0, 0) && r.Count == 0);

            PrintRange other = new PrintRange();
            PrintRange a = new PrintRange(); a.Set(1, 2, 3, 4);
            PrintRange b = new PrintRange(); b.Set(1, 2, 3, 4);
            Check("SameAs 判定一致", a.SameAs(b) && !a.SameAs(other) && other.SameAs(new PrintRange()));

            Check("null 范围放行（不判空）", PrintFilter.InRange(null, 123, 456));
            Check("空对象放行", PrintFilter.InRange(new PrintRange(), 123, 456));
            PrintRange small = new PrintRange(); small.Set(0, 0, 9, 9);
            Check("有范围时只放行范围内的格",
                PrintFilter.InRange(small, 0, 0) && PrintFilter.InRange(small, 9, 9) &&
                !PrintFilter.InRange(small, 10, 5) && !PrintFilter.InRange(small, -1, 5));
        }

        private static void TestRangeFilter100x100()
        {
            Title("范围过滤：100x100 蓝图 + 中间 10x10 范围");
            Blueprint bp = MakeGrid(100, 100, 1000, 500);

            Check("蓝图共 100x100 = 10000 格", bp.Entries.Count == 10000, bp.Entries.Count.ToString());

            PrintRange full = new PrintRange();
            Check("没有范围时 10000 格全是候选", CountPass(bp, full, null) == 10000);

            // 蓝图内 45..54（10 格）→ 世界 1045..1054 / 545..554
            PrintRange r = new PrintRange();
            r.Set(1045, 545, 1054, 554);
            Check("范围 10x10 → 候选正好 100 格", r.Count == 100 && CountPass(bp, r, null) == 100,
                "Count=" + r.Count + " 候选=" + CountPass(bp, r, null));

            // 断言：通过的每一格都必须在范围内（这是“打印机只在这个范围内选格”的核心断言）
            int outside = 0;
            int insideTotal = 0;
            foreach (BpEntry e in bp.Entries)
            {
                int wx = bp.OriginX + e.bx;
                int wy = bp.OriginY + e.by;
                if (!PrintFilter.Passes(r, bp.OriginX, bp.OriginY, e.bx, e.by, null)) continue;
                insideTotal++;
                if (!r.Contains(wx, wy)) outside++;
            }
            Check("所有候选格的世界坐标都在范围内", outside == 0 && insideTotal == 100,
                "越界 " + outside + " 格");

            // 范围在蓝图之外：一格都不选（不是崩，也不是回退成全图）
            PrintRange away = new PrintRange();
            away.Set(5000, 5000, 5009, 5009);
            Check("范围完全在蓝图之外 → 0 个候选", CountPass(bp, away, null) == 0);

            // 范围只盖住蓝图一角：左上 3x3（蓝图 0..2 / 世界 1000..1002）
            PrintRange corner = new PrintRange();
            corner.Set(1000, 500, 1002, 502);
            Check("范围只盖左上 3x3 → 9 个候选", CountPass(bp, corner, null) == 9);
        }

        private static void TestRangeAndLayer()
        {
            Title("范围 + 分层 是“与”关系");
            Blueprint bp = MakeGrid(100, 100, 1000, 500);
            PrintRange r = new PrintRange();
            r.Set(1045, 545, 1054, 554);      // 蓝图 45..54 的中间 10x10

            // 分层：蓝图的 by % 3 == 0 那几趟（打印机里就是 Renderer.PassesLayer）
            Func<int, int, bool> layer = delegate(int bx, int by) { return by % 3 == 0; };

            Check("只用范围 → 100 格", CountPass(bp, r, null) == 100);
            Check("只用分层（无范围）→ 3400 格", CountPass(bp, new PrintRange(), layer) == 34 * 100,
                CountPass(bp, new PrintRange(), layer).ToString());
            // 范围内 by % 3 == 0：by = 45/48/51/54 共 4 趟 × 10 列 = 40
            Check("范围 ∩ 分层 → 40 格", CountPass(bp, r, layer) == 40, CountPass(bp, r, layer).ToString());

            int outsideRange = 0, outsideLayer = 0;
            foreach (BpEntry e in bp.Entries)
            {
                if (!PrintFilter.Passes(r, bp.OriginX, bp.OriginY, e.bx, e.by, layer)) continue;
                if (!r.Contains(bp.OriginX + e.bx, bp.OriginY + e.by)) outsideRange++;
                if (!layer(e.bx, e.by)) outsideLayer++;
            }
            Check("与关系下没有越界候选", outsideRange == 0 && outsideLayer == 0,
                "越范围 " + outsideRange + " / 越层 " + outsideLayer);
        }

        private static void TestModeText()
        {
            Title("打印机状态机文案");
            Check("关", PrinterModeText.Of(PrinterMode.Off) == "关");
            Check("待启动", PrinterModeText.Of(PrinterMode.Armed) == "待启动");
            Check("运行中", PrinterModeText.Of(PrinterMode.Running) == "运行中");
            Check("已暂停", PrinterModeText.Of(PrinterMode.Paused) == "已暂停");
            Check("HUD 行以“打印机: ”开头", PrinterModeText.Line(PrinterMode.Paused) == "打印机: 已暂停",
                PrinterModeText.Line(PrinterMode.Paused));
            Check("待启动算“在打/准备打”", PrinterModeText.IsPrinting(PrinterMode.Armed));
            Check("运行中算“在打”", PrinterModeText.IsPrinting(PrinterMode.Running));
            Check("关 不算在打", !PrinterModeText.IsPrinting(PrinterMode.Off));
            Check("已暂停 不算在打（重进游戏要提示“没在打”）", !PrinterModeText.IsPrinting(PrinterMode.Paused));
        }

        // ---------------------------------------------------------------- ② 状态文件

        private static string P(string name) { return Path.Combine(_dir, name); }

        private static string Write(string name, string text)
        {
            string p = P(name);
            File.WriteAllText(p, text, new System.Text.UTF8Encoding(false));
            return p;
        }

        private static PrinterSave Sample()
        {
            PrinterSave s = new PrinterSave();
            s.BlueprintPath = @"D:\steam\steamapps\common\Terraria\Blueprints\selection.bp";
            s.OriginX = 1234;
            s.OriginY = -56;
            s.Range.Set(1045, 545, 1054, 554);
            s.WasPrinting = true;
            s.WorldName = "示例世界 \"A\"\\B";
            s.SavedAt = "2026-12-01 12:34:56";
            return s;
        }

        private static void TestSaveRoundTrip()
        {
            Title("状态文件：正常写入 → 读回一致");
            string path = P("roundtrip.printer.json");
            PrinterSave s = Sample();

            Check("Save 返回成功", s.Save(path));
            Check("文件确实写出来了", File.Exists(path));

            PrinterSave back = PrinterSave.Load(path);
            Check("Load 能读出来", back != null);
            if (back == null) return;

            Check("蓝图路径一致", back.BlueprintPath == s.BlueprintPath, back.BlueprintPath);
            Check("锚点一致（含负数）", back.OriginX == 1234 && back.OriginY == -56,
                back.OriginX + "," + back.OriginY);
            Check("范围一致", back.Range.Has && back.Range.SameAs(s.Range),
                back.Range.X0 + "," + back.Range.Y0 + "-" + back.Range.X1 + "," + back.Range.Y1);
            Check("范围格数一致", back.Range.Count == 100);
            Check("上次是否在打一致", back.WasPrinting);
            Check("世界名一致（中文/引号/反斜杠转义往返）", back.WorldName == s.WorldName, back.WorldName);
            Check("保存时间一致", back.SavedAt == s.SavedAt, back.SavedAt);
            Check("版本号一致", back.Version == PrinterSave.CurrentVersion);

            // 文本本身应该是合法 JSON 的样子（能被同一份解析器再读一次）
            string json = File.ReadAllText(path);
            Check("写出来的是扁平的 JSON 对象",
                json.TrimStart().StartsWith("{") && json.TrimEnd().EndsWith("}"));
            Check("文件里没有 BOM", File.ReadAllBytes(path)[0] == (byte)'{');

            // 没有范围的版本
            PrinterSave s2 = new PrinterSave();
            s2.BlueprintPath = @"C:\x\y.bp";
            s2.OriginX = 1;
            s2.OriginY = 2;
            string p2 = P("norange.printer.json");
            Check("没有范围也能存", s2.Save(p2));
            PrinterSave b2 = PrinterSave.Load(p2);
            Check("没有范围读回仍是“全图”", b2 != null && !b2.Range.Has && b2.Range.Count == 0);
            Check("没有范围时读回的锚点正确", b2 != null && b2.OriginX == 1 && b2.OriginY == 2);
        }

        private static void TestSaveDegraded()
        {
            Title("状态文件：字段缺失 → 降级不崩");
            PrinterSave s;

            s = PrinterSave.Load(Write("only-bp.json",
                "{ \"blueprint\": \"C:\\\\a.bp\" }"));
            Check("只有 blueprint：其余字段降级为默认",
                s != null && s.BlueprintPath == @"C:\a.bp" && s.OriginX == 0 && s.OriginY == 0 &&
                !s.Range.Has && !s.WasPrinting && s.WorldName == "", s == null ? "null" : s.BlueprintPath);

            s = PrinterSave.Load(Write("no-range-x.json",
                "{ \"hasRange\": true, \"blueprint\": \"C:\\\\a.bp\" }"));
            Check("hasRange=true 但范围字段全缺：当成 (0,0)-(0,0) 单格，不崩",
                s != null && s.Range.Has && s.Range.Count == 1, s == null ? "null" : s.Range.Text);

            s = PrinterSave.Load(Write("empty-object.json", "{}"));
            Check("空对象 {} → 当成没有状态（null）", s == null);

            s = PrinterSave.Load(Write("only-version.json", "{ \"version\": 2 }"));
            Check("只有 version：能读出来、版本号保留",
                s != null && s.Version == 2 && !s.Range.Has, s == null ? "null" : s.Version.ToString());

            s = PrinterSave.Load(Write("reversed-range.json",
                "{ \"hasRange\": true, \"rangeX0\": 60, \"rangeY0\": 70, \"rangeX1\": 50, \"rangeY1\": 10 }"));
            Check("范围写反了 → 读回自动归一化",
                s != null && s.Range.X0 == 50 && s.Range.Y0 == 10 && s.Range.X1 == 60 && s.Range.Y1 == 70,
                s == null ? "null" : s.Range.Text);

            s = PrinterSave.Load(Write("nested.json",
                "{ \"meta\": { \"a\": [1,2,3] }, \"blueprint\": \"C:\\\\n.bp\" }"));
            Check("混进嵌套对象/数组也不影响其它字段", s != null && s.BlueprintPath == @"C:\n.bp",
                s == null ? "null" : s.BlueprintPath);
        }

        private static void TestSaveIllegal()
        {
            Title("状态文件：非法内容 → 当成没有，不崩");

            string[] bad = new string[]
            {
                "",
                "   \r\n\t ",
                "{",
                "{ this is not json",
                "hello world",
                "[1,2,3]",
                "\"just a string\"",
                "{ \"blueprint\": }",
                "{ \"blueprint\": \"C:\\\\a.bp\"",           // 少了右花括号（写一半断电）
                "{ \"blueprint\": \"C:\\\\a\\uZZZZ.bp\" }",  // 坏转义
                "\0\0\0\0\0\0"                              // 二进制垃圾
            };
            for (int i = 0; i < bad.Length; i++)
            {
                string p = Write("bad" + i + ".json", bad[i]);
                PrinterSave s = null;
                bool threw = false;
                try { s = PrinterSave.Load(p); } catch { threw = true; }
                Check("非法内容 #" + i + " → null 且不抛异常", !threw && s == null,
                    threw ? "抛异常了" : (s == null ? "" : "读成了对象"));
            }

            // 二进制垃圾（含非法 UTF-8 字节）也不能崩
            string pbin = P("binary.json");
            byte[] junk = new byte[512];
            for (int i = 0; i < junk.Length; i++) junk[i] = (byte)((i * 37 + 11) % 256);
            File.WriteAllBytes(pbin, junk);
            bool threw2 = false;
            PrinterSave s2 = null;
            try { s2 = PrinterSave.Load(pbin); } catch { threw2 = true; }
            Check("随机二进制文件 → null 且不抛异常", !threw2 && s2 == null);

            // 超长文件（> MaxBytes）直接拒绝，避免被大文件卡住
            string pbig = P("huge.json");
            string lng = new string('x', PrinterSave.MaxBytes + 100);
            File.WriteAllText(pbig, lng);
            Check("超过大小上限 → null", PrinterSave.Load(pbig) == null);

            Check("文件不存在 → null", PrinterSave.Load(P("nope.json")) == null);
            Check("路径为空 → null", PrinterSave.Load("") == null && PrinterSave.Load(null) == null);
        }

        private static void TestSaveBadValues()
        {
            Title("状态文件：字段类型/数值不对 → 逐项降级");
            string p = Write("badvalues.json",
                "{ \"version\": \"x\", \"originX\": \"abc\", \"originY\": 99999999999999," +
                " \"hasRange\": \"maybe\", \"wasPrinting\": 3, \"blueprint\": 12 }");
            PrinterSave s = PrinterSave.Load(p);
            Check("整体仍能读出来（不整份作废）", s != null);
            if (s == null) return;
            Check("version 不是数字 → 用默认版本", s.Version == PrinterSave.CurrentVersion, s.Version.ToString());
            Check("originX 不是数字 → 0", s.OriginX == 0);
            Check("originY 超出 int → 0", s.OriginY == 0);
            Check("hasRange 不是布尔 → false（当全图）", !s.Range.Has);
            Check("wasPrinting 是数字 3 → true（按非 0 处理）", s.WasPrinting);
            Check("blueprint 是数字 → 当成字符串 \"12\"", s.BlueprintPath == "12", s.BlueprintPath);
        }

        private static void TestSaveIo()
        {
            Title("状态文件：写盘/删除的容错");

            string nested = Path.Combine(_dir, "sub", "deep", "s.printer.json");
            PrinterSave s = Sample();
            Check("父目录不存在时自动创建", s.Save(nested) && File.Exists(nested));
            Check("写过一次后读回一致", PrinterSave.Load(nested) != null);

            // 写第二次（覆盖）
            s.OriginX = 777;
            Check("覆盖写成功", s.Save(nested));
            PrinterSave again = PrinterSave.Load(nested);
            Check("覆盖后读到新锚点", again != null && again.OriginX == 777);

            // 目标路径是目录 → 不能抛异常，只返回 false
            bool threw = false;
            bool ok = true;
            try { ok = s.Save(_dir); } catch { threw = true; }
            Check("写到目录路径上 → 返回 false 且不抛异常", !threw && !ok);

            // 删除
            Check("删除存在的状态文件", PrinterSave.Delete(nested) && !File.Exists(nested));
            Check("删完再读 → null", PrinterSave.Load(nested) == null);
            Check("删除不存在的文件也算成功", PrinterSave.Delete(nested));
            Check("Delete(null/空) 不抛异常", !PrinterSave.Delete(null) && !PrinterSave.Delete(""));

            // 残留的 .tmp 不该挡路
            string tp = P("tmp.printer.json");
            File.WriteAllText(tp + ".tmp", "{ trash");
            Check("有残留 .tmp 时照常写成功", s.Save(tp));
            Check("残留 .tmp 写成功后被清掉", !File.Exists(tp + ".tmp"));
            Check("读回来的还是正常状态", PrinterSave.Load(tp) != null);
        }
    }
}
