// BossPathMath.cs —— Boss 轨迹预测的**纯逻辑**（不引用 Terraria，可脱离游戏做单元测试）
//
// 只放三样东西：
//   1) 15 Hz 节流器（每帧调一次，每 4 帧返回一次 true —— 60 fps / 15 Hz）；
//   2) 90 帧轨迹的连续性判定（跳变 / NaN / 零长度）；
//   3) 折线的“时间渐隐”配色与线宽（近粗亮、远细暗）+ 影子克隆的关键字段清单。
//
// 真正的沙盒推演在 BossPathPredict.cs（partial PathSpike），绘制在同一个文件里；
// 两边共用这里的常量和判定，所以“测试里验证过的东西”就是游戏里跑的东西。
//
// 兼容 .NET Framework 4.0（C# 5 语法）。

using System;
using Microsoft.Xna.Framework;

namespace ProjectionMod
{
    public static class BossPathMath
    {
        /// <summary>每秒的游戏 tick（原版主循环固定 60）。</summary>
        public const int TicksPerSecond = 60;

        /// <summary>刷新频率：15 Hz（不是每帧）。</summary>
        public const int RefreshHz = 15;

        /// <summary>节流间隔 = 60/15 = 4 帧。</summary>
        public const int RefreshIntervalTicks = TicksPerSecond / RefreshHz;

        /// <summary>预测视野：90 帧 = 1.5 秒。</summary>
        public const int HorizonFrames = 90;

        /// <summary>单次推演的时间预算（毫秒）。超了要在日志里报出来。</summary>
        public const double BudgetMs = 2.0;

        /// <summary>相邻两帧之间允许的最大位移（px）。超过就当跳变（Boss 单 tick 位移通常 &lt; 20px）。</summary>
        public const float MaxStepPx = 64f;

        // ============================ 15 Hz 节流 ============================

        /// <summary>
        /// 帧计数节流器：每帧 <see cref="Tick"/> 一次，每 <see cref="RefreshIntervalTicks"/> 帧返回一次 true。
        /// 第一次调用就返回 true（进世界立刻开始预测），之后严格 4 帧一次。
        /// </summary>
        public sealed class RefreshThrottle
        {
            private int _countdown;

            /// <summary>返回 true = 这一帧该刷新了。</summary>
            public bool Tick()
            {
                if (_countdown > 0) { _countdown--; return false; }
                _countdown = RefreshIntervalTicks - 1;
                return true;
            }

            /// <summary>下次调用立刻到期（换世界/开关切换时用）。</summary>
            public void Reset() { _countdown = 0; }
        }

        // ============================ 轨迹连续性 ============================

        /// <summary>连续性判定的结果。</summary>
        public struct ContinuityResult
        {
            public bool Ok;          // 无跳变、无 NaN
            public int BadIndex;     // 第一个出问题的点（-1 = 没有）
            public float BadStep;    // 出问题时那一步的位移
            public float MaxStep;    // 整条轨迹上的最大位移
            public int NanIndex;     // 第一个 NaN 点（-1 = 没有）
            public string Reason;    // 人类可读原因（Ok 时为 null）
        }

        /// <summary>
        /// 检查一条已采样的轨迹是否“连续”：
        ///   · 点数在 [2, HorizonFrames]；
        ///   · 没有 NaN / Infinity；
        ///   · 相邻两帧位移 ≤ maxStepPx（超过说明 AI 直接挪了 position 或推演串了帧）。
        /// </summary>
        public static ContinuityResult CheckContinuity(Vector2[] points, int count, float maxStepPx)
        {
            ContinuityResult r = new ContinuityResult();
            r.BadIndex = -1;
            r.NanIndex = -1;

            if (points == null) { r.Reason = "轨迹数组为 null"; return r; }
            if (count < 2) { r.Reason = "采样点不足（" + count + " < 2）"; return r; }
            if (count > points.Length) { r.Reason = "count 超出数组长度（" + count + " > " + points.Length + "）"; return r; }
            if (maxStepPx <= 0f) { r.Reason = "maxStepPx 必须为正"; return r; }

            for (int i = 0; i < count; i++)
            {
                float x = points[i].X, y = points[i].Y;
                if (float.IsNaN(x) || float.IsNaN(y) || float.IsInfinity(x) || float.IsInfinity(y))
                {
                    r.NanIndex = i;
                    r.Reason = "第 " + i + " 帧坐标是 NaN/Infinity";
                    return r;
                }
            }

            for (int i = 1; i < count; i++)
            {
                float step = Vector2.Distance(points[i - 1], points[i]);
                if (step > r.MaxStep) r.MaxStep = step;
                if (step > maxStepPx)
                {
                    r.BadIndex = i;
                    r.BadStep = step;
                    r.Reason = "第 " + (i - 1) + "→" + i + " 帧跳变 " + step.ToString("F1")
                        + "px（上限 " + maxStepPx.ToString("F1") + "px）";
                    return r;
                }
            }

            r.Ok = true;
            return r;
        }

        // ============================ 时间渐隐（近粗亮 / 远细暗） ============================

        /// <summary>第 i 帧处的归一化时间 [0,1]（0 = 现在，1 = 视野末端）。</summary>
        public static float NormalizedTime(int index, int count)
        {
            if (count <= 1) return 0f;
            float t = (float)index / (float)(count - 1);
            if (t < 0f) t = 0f;
            if (t > 1f) t = 1f;
            return t;
        }

        /// <summary>线宽（px）：近端 3.0 → 远端 1.0，线性变细。</summary>
        public static float SegmentWidth(int index, int count)
        {
            return 3.0f + (1.0f - 3.0f) * NormalizedTime(index, count);
        }

        /// <summary>颜色：近端暖白偏红 → 远端紫，alpha 235 → 80（越远越暗）。</summary>
        public static Color SegmentColor(int index, int count)
        {
            float t = NormalizedTime(index, count);
            int rr = LerpInt(255, 120, t);
            int gg = LerpInt(150, 60, t);
            int bb = LerpInt(110, 200, t);
            int aa = LerpInt(235, 80, t);
            return new Color(rr, gg, bb, aa);
        }

        private static int LerpInt(int a, int b, float t)
        {
            int v = (int)Math.Round(a + (b - a) * t);
            if (v < 0) v = 0;
            if (v > 255) v = 255;
            return v;
        }

        // ============================ 影子克隆的关键字段清单 ============================

        /// <summary>
        /// 影子克隆必须逐字段带过来的状态（BossPathPredict 用反射按这份清单自检，
        /// 单元测试用 Mono.Cecil 对着真实 Terraria.exe 再核一遍）。
        /// 名字必须是 <c>Terraria.NPC</c> 或基类 <c>Terraria.Entity</c> 上的**公有实例字段**。
        ///
        /// 分两组：AI 读的运动学状态 + AI 读的战斗状态。位置/速度/朝向在 Entity 基类上。
        /// </summary>
        public static readonly string[] KeyCloneFields = new string[]
        {
            // —— 运动学（Entity 基类 + NPC 自身）——
            "position", "velocity", "oldPosition", "oldVelocity",
            "direction", "oldDirection", "width", "height",
            "rotation", "spriteDirection",
            // —— AI 状态 ——
            "ai", "localAI", "aiStyle", "target",
            // —— 战斗 / 生命周期 ——
            "life", "lifeMax", "realLife", "type", "netID", "boss",
            "damage", "defense", "knockBackResist", "scale",
            "timeLeft", "alpha", "color",
            // —— 物理标记（影响碰撞/穿墙判断）——
            "noGravity", "noTileCollide", "wet", "shimmerWet", "honeyWet", "lavaWet",
            "behindTiles", "dontTakeDamage", "takenDamageMultiplier",
            // —— buff 表（AI 会读/写，必须深拷贝，不能共享数组）——
            "buffType", "buffTime", "immune"
        };
    }
}
