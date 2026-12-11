// PrintRange.cs —— 打印范围 + 打印机状态机（纯逻辑，不依赖 Terraria / XNA）
//
// 为什么单独一个文件：
//   `tool\tests\run-printer-tests.ps1` 要脱离游戏验证「100x100 蓝图 + 中间 10x10 范围
//   → 候选格必须全落在范围内」和「分层 + 范围是“与”关系」，所以这一层不许碰 Main.tile。
//   打印机（Printer.cs）只把世界坐标算出来，然后问这里“能不能选”。
//
// 兼容 .NET Framework 4.0（C# 5 语法）。

using System;

namespace ProjectionMod
{
    /// <summary>
    /// 打印机状态机（NumPad7 循环：关 → 待启动 → 运行中 → 已暂停 → 运行中 …；
    /// Ctrl+NumPad7 直接回「关」）。
    /// 为什么不做成「开/关」两态：暂停之后要能“接着打”，而两态里「开」既表示开始又表示继续，
    /// 一按就会立刻继续放方块，等于没有暂停。多一个「待启动」还顺手挡住误触：
    /// 按一次只是就绪，再按一次才真的开始消耗材料。
    /// </summary>
    public enum PrinterMode
    {
        Off = 0,      // 关（默认；进世界一律从关开始，见断点续打）
        Armed = 1,    // 待启动：已就绪，等玩家再按一次确认
        Running = 2,  // 运行中
        Paused = 3    // 已暂停：进度留在世界里，再按一次继续
    }

    /// <summary>
    /// 世界坐标的矩形打印范围（四个边界都“含”）。没有范围时 <see cref="Contains"/> 恒为 true，
    /// 调用方不用到处判空 —— 这正是“恢复全图”的实现方式。
    /// </summary>
    public sealed class PrintRange
    {
        public bool Has;
        public int X0;
        public int Y0;
        public int X1;
        public int Y1;

        /// <summary>用两个对角格设定范围（谁上谁下、谁左谁右都行，自动归一化）。</summary>
        public void Set(int ax, int ay, int bx, int by)
        {
            Has = true;
            X0 = Math.Min(ax, bx);
            Y0 = Math.Min(ay, by);
            X1 = Math.Max(ax, bx);
            Y1 = Math.Max(ay, by);
        }

        /// <summary>清除范围 = 恢复全图。</summary>
        public void Clear()
        {
            Has = false;
            X0 = 0;
            Y0 = 0;
            X1 = 0;
            Y1 = 0;
        }

        /// <summary>世界格是否在范围内（没有范围时恒 true）。</summary>
        public bool Contains(int wx, int wy)
        {
            if (!Has) return true;
            return wx >= X0 && wx <= X1 && wy >= Y0 && wy <= Y1;
        }

        /// <summary>范围内的格数（没有范围时 0，只用于显示）。</summary>
        public int Count
        {
            get { return Has ? (X1 - X0 + 1) * (Y1 - Y0 + 1) : 0; }
        }

        public int Width { get { return Has ? (X1 - X0 + 1) : 0; } }
        public int Height { get { return Has ? (Y1 - Y0 + 1) : 0; } }

        /// <summary>HUD / 日志统一文案：`打印范围: (x1,y1)-(x2,y2) 共 N 格`。</summary>
        public string Text
        {
            get
            {
                if (!Has) return "打印范围: 全图";
                return "打印范围: (" + X0 + "," + Y0 + ")-(" + X1 + "," + Y1 + ") 共 " + Count + " 格";
            }
        }

        public bool SameAs(PrintRange o)
        {
            if (o == null) return false;
            if (Has != o.Has) return false;
            if (!Has) return true;
            return X0 == o.X0 && Y0 == o.Y0 && X1 == o.X1 && Y1 == o.Y1;
        }

        public override string ToString() { return Text; }
    }

    /// <summary>
    /// 打印机候选格过滤。两个条件（分层 L / 打印范围 NumPad8）是**与**关系：
    /// 一个格必须既在当前层、又在范围内，才会被选为放置目标。
    /// </summary>
    public static class PrintFilter
    {
        /// <summary>世界坐标是否落在范围内（range 为 null 或没有范围 → 放行）。</summary>
        public static bool InRange(PrintRange range, int wx, int wy)
        {
            if (range == null || !range.Has) return true;
            return range.Contains(wx, wy);
        }

        /// <summary>
        /// 蓝图格 (bx,by) 是否可被打印机选中。
        /// layerPasses 为分层回调（null = 不分层），原点用来把蓝图坐标换算成世界坐标。
        /// </summary>
        public static bool Passes(PrintRange range, int originX, int originY, int bx, int by,
            Func<int, int, bool> layerPasses)
        {
            if (layerPasses != null && !layerPasses(bx, by)) return false;
            return InRange(range, originX + bx, originY + by);
        }
    }

    /// <summary>状态机的显示文案（HUD 与日志共用，保证两处永远一致）。</summary>
    public static class PrinterModeText
    {
        public static string Of(PrinterMode m)
        {
            switch (m)
            {
                case PrinterMode.Armed: return "待启动";
                case PrinterMode.Running: return "运行中";
                case PrinterMode.Paused: return "已暂停";
                default: return "关";
            }
        }

        /// <summary>是否“在打/准备打”（断点续打里“上次是否在打”就按这个记）。</summary>
        public static bool IsPrinting(PrinterMode m)
        {
            return m == PrinterMode.Armed || m == PrinterMode.Running;
        }

        /// <summary>HUD 那一行的完整文案：`打印机: 运行中`。</summary>
        public static string Line(PrinterMode m)
        {
            return "打印机: " + Of(m);
        }
    }
}
