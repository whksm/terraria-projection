// BlueprintFormatTest.cs —— .bp 文本格式的“前后兼容”测试（只依赖 Blueprint.cs，不需要游戏）
//
// 覆盖两件事：
//   ① 老文件（4 / 6 / 12 列，没有第 13 列）→ 新代码读 → 不改 → 存 → **语义不变**；
//      12 列文件的输出还与输入**逐字节相同**。
//   ② 新格式（第 13 列 hasTile=1）能表示泥土（TileID 0）→ 存 → 再读回来仍然是泥土。
//
// 用法（不要手打 csc 命令行，走脚本）：
//   pwsh -NoProfile -File tool\tests\run-format-tests.ps1
// 退出码 0 = 全过，1 = 有失败项。

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ProjectionMod
{
    public static class BlueprintFormatTest
    {
        private static int _fail;
        private static int _pass;
        private static string _dir;

        public static int Main(string[] args)
        {
            Console.Out.Flush();
            System.IO.StreamWriter so = new System.IO.StreamWriter(Console.OpenStandardOutput());
            so.AutoFlush = true;
            Console.SetOut(so);
            _dir = (args != null && args.Length > 0 && args[0].Length > 0)
                ? args[0]
                : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "work");
            if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
            Directory.CreateDirectory(_dir);
            try
            {
                Console.WriteLine("== .bp 格式前后兼容测试 ==");
                TestLegacyColumns();
                TestLegacyRoundTrip();
                TestDirtFormat();
                TestMixedFile();
                TestOldReaderOnNewFile();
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

        private static void Check(string name, bool ok, string extra)
        {
            if (ok) _pass++; else _fail++;
            Console.WriteLine((ok ? "  PASS  " : "  FAIL  ") + name +
                (string.IsNullOrEmpty(extra) ? "" : "   [" + extra + "]"));
        }

        private static int _seq;

        /// <summary>把文本写成 .bp 文件并返回路径（LF 行尾，无 BOM，与游戏端 File.WriteAllLines 一致）。</summary>
        private static string WriteBp(string text)
        {
            _seq++;
            string p = Path.Combine(_dir, "case" + _seq + ".bp");
            File.WriteAllText(p, text.Replace("\r\n", "\n"), new UTF8Encoding(false));
            return p;
        }

        private static string ReadAll(string path)
        {
            return File.ReadAllText(path, Encoding.UTF8).Replace("\r\n", "\n").TrimEnd('\n');
        }

        /// <summary>逐字段比对两格（含 hasTile / hasFrame）。</summary>
        private static bool SameCell(BpCell a, BpCell b)
        {
            return a.type == b.type && a.wall == b.wall &&
                   a.frameX == b.frameX && a.frameY == b.frameY &&
                   a.hasFrame == b.hasFrame && a.hasTile == b.hasTile &&
                   a.wire == b.wire && a.actuator == b.actuator &&
                   a.slope == b.slope && a.halfBrick == b.halfBrick &&
                   a.paint == b.paint && a.wallPaint == b.wallPaint;
        }

        private static string Dump(BpCell c)
        {
            return string.Format("x{0} type={1} wall={2} fr={3},{4} hasFrame={5} hasTile={6} wire={7} act={8} slope={9} half={10} paint={11} wpaint={12}",
                "", c.type, c.wall, c.frameX, c.frameY, c.hasFrame, c.hasTile, c.wire,
                c.actuator, c.slope, c.halfBrick, c.paint, c.wallPaint).Substring(2);
        }

        /// <summary>两张蓝图逐格比对（坐标 + 12 个字段 + 尺寸）。</summary>
        private static string Diff(Blueprint a, Blueprint b)
        {
            if (a.Cells.Count != b.Cells.Count)
                return "格数不同 " + a.Cells.Count + " vs " + b.Cells.Count;
            if (a.Width != b.Width || a.Height != b.Height)
                return "尺寸不同 " + a.Width + "x" + a.Height + " vs " + b.Width + "x" + b.Height;
            foreach (BpEntry e in a.Entries)
            {
                BpCell other;
                if (!b.TryGet(e.bx, e.by, out other)) return "缺少格 (" + e.bx + "," + e.by + ")";
                if (!SameCell(e.cell, other))
                    return "格 (" + e.bx + "," + e.by + ") 不同: " + Dump(e.cell) + " vs " + Dump(other);
            }
            return "";
        }

        // ---------------------------------------------------------------- ① 老列数

        private static void TestLegacyColumns()
        {
            Title("① 老文件 4 / 6 / 12 列照旧可读");
            string p = WriteBp(
                "0,0,1,0\n" +                                        // 4 列
                "1,0,18,21\n" +                                      // 4 列 + 墙
                "2,0,19,0,0,0\n" +                                   // 6 列
                "3,0,21,0,36,36\n" +                                 // 6 列
                "4,0,1,0,0,0,1,1,2,1,3,4\n" +                        // 12 列
                "5,0,0,0,-1,-1,0,0,0,0,0,0\n" +                      // 12 列：type=0 = 没有方块
                "6,0,0,5,-1,-1,0,0,0,0,0,0\n");                      // 12 列：纯墙格
            Blueprint bp = Blueprint.Load(p);

            Check("7 格全部读入", bp.Cells.Count == 7, "cells=" + bp.Cells.Count);
            BpCell c;
            bp.TryGet(0, 0, out c);
            Check("4 列行：type=1 且 hasTile", c.type == 1 && c.hasTile, Dump(c));
            Check("4 列行：帧未知 = -1，其余字段 0",
                c.frameX == -1 && c.frameY == -1 && !c.hasFrame && c.wire == 0 && !c.actuator &&
                c.slope == 0 && !c.halfBrick && c.paint == 0 && c.wallPaint == 0, Dump(c));
            bp.TryGet(1, 0, out c);
            Check("4 列行：墙读进来", c.type == 18 && c.wall == 21, Dump(c));
            bp.TryGet(2, 0, out c);
            Check("6 列行：帧读到 0,0 且 hasFrame", c.frameX == 0 && c.frameY == 0 && c.hasFrame, Dump(c));
            bp.TryGet(3, 0, out c);
            Check("6 列行：家具帧 36,36", c.frameX == 36 && c.frameY == 36, Dump(c));
            bp.TryGet(4, 0, out c);
            Check("12 列行：全部字段", c.wire == 1 && c.actuator && c.slope == 2 && c.halfBrick &&
                c.paint == 3 && c.wallPaint == 4, Dump(c));
            bp.TryGet(5, 0, out c);
            Check("12 列行：老语义 type=0 = 没有方块（hasTile=false）", !c.hasTile && c.type == 0, Dump(c));
            Check("12 列行：type=0 且无墙 → IsEmpty", c.IsEmpty, Dump(c));
            bp.TryGet(6, 0, out c);
            Check("12 列行：纯墙格 type=0/wall=5 不算空", !c.hasTile && c.wall == 5 && !c.IsEmpty, Dump(c));
        }

        // ---------------------------------------------------------------- ② 老文件往返不变

        private static void TestLegacyRoundTrip()
        {
            Title("② 老文件（12 列）→ 新代码读 → 存 → 逐字节相同 & 语义不变");
            // 混合各种字段，一条真实形态的 12 列老文件
            const string src =
                "0,0,1,0,0,0,0,0,0,0,0,0\n" +
                "1,0,19,0,0,0,0,0,1,0,0,0\n" +          // 平台坡
                "2,0,1,0,0,0,0,0,0,1,0,0\n" +           // 半砖
                "3,0,1,0,0,0,15,1,0,0,0,0\n" +          // 四色电线 + 促动器
                "4,0,4,0,22,0,0,0,0,0,0,0\n" +          // 火把（带帧）
                "5,0,0,3,-1,-1,0,0,0,0,0,0\n" +         // 纯墙格
                "6,0,38,0,0,0,4,0,0,0,13,0\n";          // 漆 + 绿线
            string p1 = WriteBp(src);
            Blueprint a = Blueprint.Load(p1);
            Check("6 列以上字段全读入", a.Cells.Count == 7, "cells=" + a.Cells.Count);

            string p2 = Path.Combine(_dir, "out1.bp");
            a.Save(p2);
            Check("保存结果与原文件逐字节相同", ReadAll(p2) == ReadAll(p1),
                ReadAll(p2) == ReadAll(p1) ? "" : ("ours=" + ReadAll(p2).Split('\n')[0] + " / orig=" + ReadAll(p1).Split('\n')[0]));

            Blueprint b = Blueprint.Load(p2);
            string d = Diff(a, b);
            Check("读 → 存 → 再读 语义不变", d == "", d);

            // 再存一次，仍然一样（幂等）
            string p3 = Path.Combine(_dir, "out2.bp");
            b.Save(p3);
            Check("二次往返幂等", ReadAll(p2) == ReadAll(p3), "");
        }

        // ---------------------------------------------------------------- ③ 泥土（第 13 列）

        private static void TestDirtFormat()
        {
            Title("③ 泥土（TileID 0）用第 13 列表示：能存、能读回、不污染其它行");

            Blueprint bp = new Blueprint();
            BpCell dirt;
            dirt.type = 0;          // 泥土 = TileID 0
            dirt.wall = 0;
            dirt.frameX = -1;
            dirt.frameY = -1;
            dirt.hasFrame = false;
            dirt.hasTile = true;    // ★ 这一列告诉读取方“type=0 是泥土，不是空格”
            dirt.wire = 0;
            dirt.actuator = false;
            dirt.slope = 0;
            dirt.halfBrick = false;
            dirt.paint = 0;
            dirt.wallPaint = 0;
            bp.Add(0, 0, dirt);

            BpCell stone = dirt;    stone.type = 1;
            bp.Add(1, 0, stone);

            BpCell wallOnly = dirt; wallOnly.hasTile = false; wallOnly.wall = 4;
            bp.Add(2, 0, wallOnly);

            BpCell dirtWall = dirt; dirtWall.wall = 3;
            bp.Add(3, 0, dirtWall);

            BpCell slopeDirt = dirt; slopeDirt.slope = 1;
            bp.Add(4, 0, slopeDirt);

            string p = Path.Combine(_dir, "dirt.bp");
            bp.Save(p);
            string[] lines = ReadAll(p).Split('\n');

            Check("泥土行写出第 13 列 =1", lines[0] == "0,0,0,0,-1,-1,0,0,0,0,0,0,1", "line=" + lines[0]);
            Check("普通方块行仍是 12 列（与旧版逐字节相同）", lines[1] == "1,0,1,0,-1,-1,0,0,0,0,0,0", "line=" + lines[1]);
            Check("纯墙行仍是 12 列、没有多余列", lines[2] == "2,0,0,4,-1,-1,0,0,0,0,0,0", "line=" + lines[2]);
            Check("泥土 + 墙：仍然是第 13 列", lines[3] == "3,0,0,3,-1,-1,0,0,0,0,0,0,1", "line=" + lines[3]);
            Check("斜坡泥土：形状字段照常保留", lines[4] == "4,0,0,0,-1,-1,0,0,1,0,0,0,1", "line=" + lines[4]);

            Blueprint back = Blueprint.Load(p);
            BpCell c;
            back.TryGet(0, 0, out c);
            Check("读回：泥土 hasTile=true / type=0", c.hasTile && c.type == 0, Dump(c));
            Check("读回：泥土格不是 IsEmpty", !c.IsEmpty, Dump(c));
            back.TryGet(2, 0, out c);
            Check("读回：纯墙格 hasTile=false", !c.hasTile && c.wall == 4, Dump(c));
            back.TryGet(4, 0, out c);
            Check("读回：斜坡泥土 slope=1 且 hasTile", c.hasTile && c.slope == 1, Dump(c));

            string d = Diff(bp, back);
            Check("泥土蓝图 存→读 语义不变", d == "", d);

            // 第 13 列写 0 / 写非 0 的容错
            string p5 = WriteBp("0,0,0,0,-1,-1,0,0,0,0,0,0,0\n" +     // 13 列但值 0 = 老语义
                                "1,0,1,0,-1,-1,0,0,0,0,0,0,0\n");      // type=1 但第 13 列 0
            Blueprint e = Blueprint.Load(p5);
            e.TryGet(0, 0, out c);
            Check("第 13 列 =0 → 视为没有方块（老语义）", !c.hasTile, Dump(c));
            e.TryGet(1, 0, out c);
            Check("第 13 列 =0 但 type!=0 → 仍然有方块（不丢块）", c.hasTile && c.type == 1, Dump(c));
        }

        // ---------------------------------------------------------------- ④ 混合文件

        private static void TestMixedFile()
        {
            Title("④ 混合文件：泥土行与老行混排，往返都稳定");
            string src =
                "# 注释行照旧跳过\n" +
                "0,0,1,0\n" +
                "1,0,0,0,-1,-1,0,0,0,0,0,0,1\n" +          // 泥土（新格式）
                "2,0,0,7,-1,-1,0,0,0,0,0,0\n" +            // 纯墙（老格式）
                "3,0,19,0,0,0,0,0,3,0,0,0\n" +             // 平台（老格式）
                "\n";
            string p1 = WriteBp(src);
            Blueprint a = Blueprint.Load(p1);
            Check("4 行数据读入（注释/空行跳过）", a.Cells.Count == 4, "cells=" + a.Cells.Count);

            string p2 = Path.Combine(_dir, "mixed-out.bp");
            a.Save(p2);
            Blueprint b = Blueprint.Load(p2);
            string d = Diff(a, b);
            Check("混合文件 读→存→读 语义不变", d == "", d);
            string outText = ReadAll(p2);
            Check("老格式的行没有被加上第 13 列",
                outText.IndexOf("2,0,0,7,-1,-1,0,0,0,0,0,0\n") >= 0 || outText.EndsWith("2,0,0,7,-1,-1,0,0,0,0,0,0"),
                outText.Replace("\n", " | "));
            Check("泥土行仍然带第 13 列",
                Array.IndexOf(outText.Split('\n'), "1,0,0,0,-1,-1,0,0,0,0,0,0,1") >= 0,
                outText.Replace("\n", " | "));

            string p3 = Path.Combine(_dir, "mixed-out2.bp");
            b.Save(p3);
            Check("混合文件二次往返幂等", ReadAll(p2) == ReadAll(p3), "");
        }

        // ---------------------------------------------------------------- ⑤ 前向兼容（老程序读新文件）

        /// <summary>老程序（只有 4/6/12 列逻辑，没有 hasTile）的读取器，用来验证新文件不会把老版本读崩。</summary>
        private static Dictionary<string, string[]> LegacyRead(string path)
        {
            Dictionary<string, string[]> map = new Dictionary<string, string[]>();
            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                string[] p = line.Split(',');
                if (p.Length < 4) continue;
                string k = p[0].Trim() + "," + p[1].Trim();
                if (!map.ContainsKey(k)) map[k] = p;
            }
            return map;
        }

        private static void TestOldReaderOnNewFile()
        {
            Title("⑤ 老程序读“带泥土的新文件”：不报错、行数一致，泥土降级成空格（已知折衷）");
            string src =
                "0,0,0,0,-1,-1,0,0,0,0,0,0,1\n" +
                "1,0,1,0,-1,-1,0,0,0,0,0,0\n";
            string p = WriteBp(src);
            Dictionary<string, string[]> legacy = LegacyRead(p);
            Check("老读取器认得 2 行", legacy.Count == 2, "行数=" + legacy.Count);
            string[] row;
            legacy.TryGetValue("0,0", out row);
            Check("老读取器：泥土行前 12 列原样可见（type=0 会被当成空格）",
                row != null && row.Length == 13 && row[2] == "0" && row[3] == "0", row == null ? "missing" : string.Join(",", row));
            Check("老读取器：多出来的列被忽略而不是解析失败", row != null && row.Length > 12, "");
        }
    }
}
