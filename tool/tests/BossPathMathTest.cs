// BossPathMathTest.cs —— Boss 轨迹预测的纯逻辑单元测试（不需要游戏、不动游戏目录）
//
// 覆盖 4 组：
//   A) 15 Hz 节流：60 帧 → 15 次触发，间隔严格 4 帧；Reset() 立刻到期
//   B) 90 帧轨迹连续性：正常曲线通过；插入跳变/NaN/点数不足 全部被抓到，且报出正确下标
//   C) 时间渐隐：线宽严格递减、alpha 严格递减、近远端取值在约定范围内
//   D) 影子克隆字段清单：无重复；把清单打印成 `clonefields: a,b,c` 交给 run-bosspath-tests.ps1
//      用 Mono.Cecil 对着真实 Terraria.exe 逐个核对（NPC 或基类 Entity 上的公有实例字段）
//
// 编译：run-bosspath-tests.ps1（csc /langversion:5 + 引用 tool\xna\Microsoft.Xna.Framework.dll）
// 兼容 .NET Framework 4.0（C# 5 语法）。

using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Xna.Framework;
using ProjectionMod;

internal static class BossPathMathTest
{
    private static int _pass, _fail;

    private static void Check(string name, bool ok, string detail)
    {
        if (ok)
        {
            _pass++;
            Console.WriteLine("  [PASS] " + name);
        }
        else
        {
            _fail++;
            Console.WriteLine("  [FAIL] " + name + (detail == null ? "" : " —— " + detail));
        }
    }

    private static int Main(string[] args)
    {
        Console.WriteLine("BossPathMath 单元测试（纯逻辑，无游戏依赖）");
        Console.WriteLine();

        TestConstants();
        TestThrottle();
        TestContinuity();
        TestRamp();
        TestManifest();

        Console.WriteLine();
        Console.WriteLine(string.Format("结果: {0} 通过 / {1} 失败", _pass, _fail));
        return _fail == 0 ? 0 : 1;
    }

    // ---------------------------------------------------------------- 常量
    private static void TestConstants()
    {
        Console.WriteLine("A0) 常量一致性");
        Check("视野 = 90 帧（1.5 秒 @60fps）", BossPathMath.HorizonFrames == 90,
            "实际 " + BossPathMath.HorizonFrames);
        Check("刷新 15 Hz", BossPathMath.RefreshHz == 15, "实际 " + BossPathMath.RefreshHz);
        Check("刷新间隔 = 60/15 = 4 帧", BossPathMath.RefreshIntervalTicks == 4,
            "实际 " + BossPathMath.RefreshIntervalTicks);
        Check("预算 < 2ms", BossPathMath.BudgetMs <= 2.0, "实际 " + BossPathMath.BudgetMs);
        Console.WriteLine();
    }

    // ---------------------------------------------------------------- 15 Hz 节流
    private static void TestThrottle()
    {
        Console.WriteLine("A) 15 Hz 节流逻辑");

        BossPathMath.RefreshThrottle th = new BossPathMath.RefreshThrottle();
        List<int> fires = new List<int>();
        for (int frame = 0; frame < 600; frame++)
            if (th.Tick()) fires.Add(frame);

        Check("600 帧 = 10 秒 → 触发 150 次（15 Hz）", fires.Count == 150,
            "实际 " + fires.Count);
        Check("第一帧就触发（进世界立刻预测）", fires.Count > 0 && fires[0] == 0,
            fires.Count > 0 ? "实际第一帧 " + fires[0] : "一次都没触发");

        bool spacing = true;
        int minGap = int.MaxValue, maxGap = 0;
        for (int i = 1; i < fires.Count; i++)
        {
            int gap = fires[i] - fires[i - 1];
            if (gap < minGap) minGap = gap;
            if (gap > maxGap) maxGap = gap;
            if (gap != BossPathMath.RefreshIntervalTicks) spacing = false;
        }
        Check("相邻两次间隔严格 4 帧", spacing && minGap == 4 && maxGap == 4,
            "间隔 min=" + minGap + " max=" + maxGap);
        Check("60 帧内不会被连续两帧都触发", spacing, null);

        // Reset：下一次调用立刻到期
        th.Tick();
        th.Tick();
        th.Tick();
        th.Reset();
        Check("Reset() 后立刻到期", th.Tick(), null);
        Check("到期后回到 4 帧节奏", !th.Tick() && !th.Tick() && !th.Tick() && th.Tick(), null);

        Console.WriteLine();
    }

    // ---------------------------------------------------------------- 连续性
    private static void TestContinuity()
    {
        Console.WriteLine("B) 90 帧轨迹连续性");

        // 合成一条像样的 Boss 轨迹：朝玩家加速 + 轻微正弦摆动，单帧位移 ≤ 12px
        int n = BossPathMath.HorizonFrames;
        Vector2[] trace = new Vector2[n];
        Vector2 p = new Vector2(1000f, 500f);
        Vector2 v = new Vector2(6f, -2f);
        for (int i = 0; i < n; i++)
        {
            trace[i] = p;
            float t = i / (float)n;
            v = new Vector2(v.X + 0.4f, v.Y + (float)Math.Sin(t * 6.0) * 0.8f);
            p = p + v;
        }

        BossPathMath.ContinuityResult r =
            BossPathMath.CheckContinuity(trace, n, BossPathMath.MaxStepPx);
        Check("正常 90 帧曲线 → 通过", r.Ok, r.Reason);
        Check("报出的最大单帧位移合理（>0 且 ≤ 上限）",
            r.MaxStep > 0f && r.MaxStep <= BossPathMath.MaxStepPx,
            "MaxStep=" + r.MaxStep);

        // 跳变：第 47 帧突然 +200px
        Vector2[] jump = (Vector2[])trace.Clone();
        jump[47] = jump[47] + new Vector2(200f, 0f);
        BossPathMath.ContinuityResult rj =
            BossPathMath.CheckContinuity(jump, n, BossPathMath.MaxStepPx);
        Check("跳变被抓到", !rj.Ok, "居然通过了");
        Check("报出正确下标 47", rj.BadIndex == 47, "实际 " + rj.BadIndex);
        Check("报出跳变幅度 ≥ 200px", rj.BadStep >= 199f, "实际 " + rj.BadStep.ToString("F1"));
        Check("失败原因可读", rj.Reason != null && rj.Reason.Length > 0, null);

        // NaN
        Vector2[] nan = (Vector2[])trace.Clone();
        nan[30] = new Vector2(float.NaN, 0f);
        BossPathMath.ContinuityResult rn =
            BossPathMath.CheckContinuity(nan, n, BossPathMath.MaxStepPx);
        Check("NaN 被抓到", !rn.Ok && rn.NanIndex == 30, "NanIndex=" + rn.NanIndex);

        // 无限
        Vector2[] inf = (Vector2[])trace.Clone();
        inf[5] = new Vector2(0f, float.PositiveInfinity);
        Check("Infinity 被抓到",
            !BossPathMath.CheckContinuity(inf, n, BossPathMath.MaxStepPx).Ok, null);

        // 点数不足 / 越界 / 空数组
        Check("只有 1 帧 → 拒绝画线",
            !BossPathMath.CheckContinuity(trace, 1, BossPathMath.MaxStepPx).Ok, null);
        Check("count 超过数组长度 → 拒绝",
            !BossPathMath.CheckContinuity(trace, n + 10, BossPathMath.MaxStepPx).Ok, null);
        Check("null 数组 → 拒绝",
            !BossPathMath.CheckContinuity(null, 2, BossPathMath.MaxStepPx).Ok, null);
        Check("maxStep ≤ 0 → 拒绝",
            !BossPathMath.CheckContinuity(trace, n, 0f).Ok, null);

        // 静止的 Boss（每帧同一点）不应该被判跳变
        Vector2[] still = new Vector2[10];
        for (int i = 0; i < still.Length; i++) still[i] = new Vector2(100f, 100f);
        BossPathMath.ContinuityResult rs =
            BossPathMath.CheckContinuity(still, still.Length, BossPathMath.MaxStepPx);
        Check("静止不动 → 通过（不算跳变）", rs.Ok && rs.MaxStep == 0f,
            rs.Reason == null ? "MaxStep=" + rs.MaxStep : rs.Reason);

        // 刚好卡在阈值上不算跳变
        Vector2[] edge = new Vector2[2];
        edge[0] = Vector2.Zero;
        edge[1] = new Vector2(BossPathMath.MaxStepPx, 0f);
        Check("位移正好等于上限 → 通过",
            BossPathMath.CheckContinuity(edge, 2, BossPathMath.MaxStepPx).Ok, null);

        Console.WriteLine();
    }

    // ---------------------------------------------------------------- 渐隐
    private static void TestRamp()
    {
        Console.WriteLine("C) 时间渐隐（近粗亮 / 远细暗）");
        int n = BossPathMath.HorizonFrames;

        Check("时间归一化: 首 0 末 1",
            BossPathMath.NormalizedTime(0, n) == 0f &&
            Math.Abs(BossPathMath.NormalizedTime(n - 1, n) - 1f) < 1e-6f, null);
        Check("时间归一化: 越界被夹住",
            BossPathMath.NormalizedTime(-5, n) == 0f &&
            BossPathMath.NormalizedTime(999, n) == 1f, null);

        Check("近端线宽 3.0 / 远端 1.0",
            Math.Abs(BossPathMath.SegmentWidth(0, n) - 3.0f) < 1e-5f &&
            Math.Abs(BossPathMath.SegmentWidth(n - 1, n) - 1.0f) < 1e-5f,
            BossPathMath.SegmentWidth(0, n) + " → " + BossPathMath.SegmentWidth(n - 1, n));

        bool widthMono = true, alphaMono = true;
        for (int i = 1; i < n; i++)
        {
            if (!(BossPathMath.SegmentWidth(i, n) < BossPathMath.SegmentWidth(i - 1, n))) widthMono = false;
            if (!(BossPathMath.SegmentColor(i, n).A < BossPathMath.SegmentColor(i - 1, n).A)) alphaMono = false;
        }
        Check("线宽严格递减（近粗远细）", widthMono, null);
        Check("alpha 严格递减（近亮远暗）", alphaMono, null);
        Check("近端 alpha 235 / 远端 80",
            BossPathMath.SegmentColor(0, n).A == 235 && BossPathMath.SegmentColor(n - 1, n).A == 80,
            BossPathMath.SegmentColor(0, n).A + " → " + BossPathMath.SegmentColor(n - 1, n).A);

        bool inRange = true;
        for (int i = 0; i < n; i++)
        {
            Color c = BossPathMath.SegmentColor(i, n);
            if (c.R < 0 || c.R > 255 || c.G < 0 || c.G > 255 || c.B < 0 || c.B > 255) inRange = false;
        }
        Check("所有颜色分量在 0..255", inRange, null);

        Console.WriteLine();
    }

    // ---------------------------------------------------------------- 克隆字段清单
    private static void TestManifest()
    {
        Console.WriteLine("D) 影子克隆字段清单");
        string[] f = BossPathMath.KeyCloneFields;
        Check("清单非空且至少 30 项", f != null && f.Length >= 30,
            f == null ? "null" : "实际 " + f.Length);

        HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
        StringBuilder dup = new StringBuilder();
        for (int i = 0; i < f.Length; i++)
        {
            if (string.IsNullOrEmpty(f[i])) { dup.Append("<空> "); continue; }
            if (!seen.Add(f[i])) dup.Append(f[i]).Append(' ');
        }
        Check("没有重复/空项", dup.Length == 0, dup.ToString());

        // 交给 PowerShell 用 Mono.Cecil 核对真实 Terraria.exe
        Console.WriteLine("clonefields: " + string.Join(",", f));
        Console.WriteLine();
    }
}
