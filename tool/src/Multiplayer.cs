// Multiplayer.cs —— #11 联机打印的**纯逻辑**部分（判定 / 配置 / 同步攒批）
//
// 为什么要单独一个文件：
//   `tool\tests\run-multiplayer-tests.ps1` 要脱离游戏验证「主机判定」和「同步区域合并」，
//   所以这一层**不许出现 Terraria / XNA 的任何类型**。读写游戏字段的那层薄封装在
//   Printer.cs 的 NetGate 里（它只负责把 Main.netMode / Netplay.IsHostAndPlay 翻译成这里的入参）。
//
// 结论来源见 notes/multiplayer-print.md（1.4.6.2 反编译）：
//   · 1.4 的 Host & Play 是「客户端 + 子进程 TerrariaServer.exe」，本进程不可能是服务器；
//   · 「我是不是房主」唯一可靠依据是 Netplay.IsHostAndPlay；
//   · 客户端发 msg 20（TileSquare）服务端不校验、直接收下并转发 → 所以同步必须自己攒批。
//
// 兼容 .NET Framework 4.0（C# 5 语法）。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace ProjectionMod
{
    /// <summary>本进程在网络里的角色（由 NetGate 从游戏字段翻译过来）。</summary>
    public enum NetRole
    {
        SinglePlayer = 0,     // Main.netMode == 0：单人，打印机老路径，一切照旧
        RemoteClient = 1,     // netMode == 1 且不是房主：进别人的房间 → 禁用
        HostAndPlay = 2,      // netMode == 1 且 Netplay.IsHostAndPlay：自己开房 → 可开关
        DedicatedServer = 3   // netMode == 2 / Main.dedServ：专用服务端，没有本地玩家 → 禁用
    }

    /// <summary>
    /// 联机打印的放行策略（纯函数，可单测）。
    /// 设计原则：**宁可少放行，也不误放行** —— 判不出房主时按 RemoteClient 处理。
    /// </summary>
    public static class MultiplayerGuard
    {
        /// <summary>不是房主时的固定文案（HUD 与日志共用，长度和措辞别乱改，用户照着它找答案）。</summary>
        public const string TextNotHost = "打印机: 多人联机仅支持主机模式（请由房主开启）";

        /// <summary>是房主但开关没打开时的文案（指向具体文件与字段）。</summary>
        public const string TextSwitchOff =
            "打印机: 已判定为房主，但 ProjectionMod.json 里 allowMultiplayerPrint 还是 false";

        /// <summary>专用服务端（没有本地玩家，打印机本就不该跑）。</summary>
        public const string TextDedicated = "打印机: 专用服务端没有本地玩家，不支持打印";

        /// <summary>
        /// 角色判定。四个输入都是纯值（不碰游戏字段），
        /// 顺序有意义：先排除单人、再排除专用服务端，最后才看房主标记。
        /// </summary>
        /// <param name="netMode">Main.netMode：0 单人 / 1 客户端 / 2 服务端</param>
        /// <param name="dedServ">Main.dedServ</param>
        /// <param name="isHostAndPlay">Netplay.IsHostAndPlay</param>
        /// <param name="serverIsLoopback">Netplay.ServerIP 是不是 127.0.0.1（只用于日志，不参与放行）</param>
        public static NetRole Classify(int netMode, bool dedServ, bool isHostAndPlay, bool serverIsLoopback)
        {
            if (netMode == 0) return NetRole.SinglePlayer;
            if (netMode == 2 || dedServ) return NetRole.DedicatedServer;
            if (isHostAndPlay) return NetRole.HostAndPlay;
            // serverIsLoopback 单独不足以证明「我是房主」（可能只是连了本机的另一个服务端），
            // 所以这里不因为它翻成 HostAndPlay —— 少放行。
            return NetRole.RemoteClient;
        }

        /// <summary>单人吗？单人路径必须完全不变，所有联机判断都要先问这个。</summary>
        public static bool IsSinglePlayer(NetRole role)
        {
            return role == NetRole.SinglePlayer;
        }

        /// <summary>
        /// 是否允许执行打印（放方块 + 发包）。
        /// 单人恒 true（不看开关）；联机必须「是房主」且「开关打开」。
        /// </summary>
        public static bool AllowsPrinting(NetRole role, bool allowMultiplayerPrint)
        {
            if (role == NetRole.SinglePlayer) return true;
            if (role != NetRole.HostAndPlay) return false;
            return allowMultiplayerPrint;
        }

        /// <summary>被挡住时的提示文案；允许时为 ""（调用方据此决定要不要显示）。</summary>
        public static string BlockedText(NetRole role, bool allowMultiplayerPrint)
        {
            if (AllowsPrinting(role, allowMultiplayerPrint)) return "";
            switch (role)
            {
                case NetRole.DedicatedServer: return TextDedicated;
                case NetRole.HostAndPlay: return TextSwitchOff;
                default: return TextNotHost;
            }
        }
    }

    /// <summary>
    /// 一个待同步的矩形（左上角 + 宽高，宽高都 ≥1）。
    /// 语义对应 `NetMessage.SendTileSquare(-1, X, Y, W, H, TileChangeType.None)`。
    /// </summary>
    public struct TileSyncRect
    {
        public int X;
        public int Y;
        public int W;
        public int H;

        public TileSyncRect(int x, int y, int w, int h)
        {
            X = x; Y = y; W = w; H = h;
        }

        public int Right { get { return X + W - 1; } }
        public int Bottom { get { return Y + H - 1; } }
        public int Area { get { return W * H; } }

        /// <summary>这一格是否被矩形覆盖（测试用）。</summary>
        public bool Contains(int x, int y)
        {
            return x >= X && x <= Right && y >= Y && y <= Bottom;
        }

        public override string ToString()
        {
            return "(" + X + "," + Y + " " + W + "x" + H + ")";
        }
    }

    /// <summary>
    /// 同步攒批：一个 tick 内的放置坐标先攒起来，最后合并成尽量少的矩形一次性发出去。
    ///
    /// 为什么需要（见 notes/multiplayer-print.md 第 2 节）：
    ///   · 现在每格一次 `SendTileSquare` —— 同一个 tick 里四色电线各自发一次（同格发 4~5 次）；
    ///   · msg 20 的尺寸是 byte（≤255），且**接收端不钳边界**，越界会导致对方按声明的宽高
    ///     逐格读写 Main.tile → 越界。所以矩形必须自己裁到世界可同步范围内。
    ///
    /// 合并策略（确定性、可单测）：
    ///   1. 去重（同格多色电线会重复 Add 同一个坐标）；
    ///   2. 丢掉根本发不出去的格子（离世界边缘不足 pad 的）；
    ///   3. 按 `bucket x bucket` 的格子分桶，每个桶取「紧贴实际坐标的包围盒」，
    ///      再把排序后**两个方向上都贴着/压着**的盒子合并（不把大片空格子包进来）；
    ///   4. bucket 从 1 试到 128，挑「矩形数量最少」且「面积浪费不超过 2 倍」的那档。
    ///      都挑不出来就退回 bucket=1，也就是**最差等于原来的行为**。
    ///
    /// 保证：合并后的矩形一定覆盖所有入参坐标，且矩形数量 ≤ 坐标数量（永不比原来差）。
    /// </summary>
    public sealed class TileSyncBatch
    {
        /// <summary>单边上限：留足余量（协议上限 255），避免一个巨包把别人的 RangeFrame 拖爆。</summary>
        public const int MaxRectSide = 128;

        /// <summary>允许的面积浪费倍数：矩形覆盖的总格数 ≤ 坐标数 × 该值。</summary>
        public const int MaxAreaWaste = 2;

        /// <summary>最多攒多少个点（防御：万一 flush 没跑到，别无限涨内存）。</summary>
        public const int MaxPoints = 4096;

        private static readonly int[] BucketSizes = new int[] { 1, 2, 4, 8, 16, 32, 64, 128 };

        private readonly List<int> _xs = new List<int>();
        private readonly List<int> _ys = new List<int>();

        /// <summary>攒了多少个坐标（未去重）。</summary>
        public int Count { get { return _xs.Count; } }

        public bool IsEmpty { get { return _xs.Count == 0; } }

        /// <summary>上次 Build 时因为太靠世界边缘而发不出去的坐标数（只用于日志）。</summary>
        public int Dropped { get; private set; }

        public void Clear()
        {
            _xs.Clear();
            _ys.Clear();
            Dropped = 0;
        }

        /// <summary>攒一个坐标。满了就丢（只记日志，不影响已攒的）。</summary>
        public bool Add(int x, int y)
        {
            if (_xs.Count >= MaxPoints) return false;
            _xs.Add(x);
            _ys.Add(y);
            return true;
        }

        /// <summary>
        /// 生成本次要发的矩形列表。
        /// </summary>
        /// <param name="targetRects">希望合并到多少个以内（软目标，做不到就按实际最优给）</param>
        /// <param name="worldW">Main.maxTilesX</param>
        /// <param name="worldH">Main.maxTilesY</param>
        /// <param name="pad">世界边缘留白；协议里收包方要求左上角离边缘 ≥3 格</param>
        public TileSyncRect[] Build(int targetRects, int worldW, int worldH, int pad)
        {
            if (targetRects < 1) targetRects = 1;
            if (pad < 0) pad = 0;

            // 1) 去重 + 过滤掉根本发不出去的格子（收包方的 WorldGen.InWorld(x, y, 3) 会整包丢掉）
            List<int> px = new List<int>();
            List<int> py = new List<int>();
            Dictionary<long, bool> seen = new Dictionary<long, bool>();
            int dropped = 0;
            for (int i = 0; i < _xs.Count; i++)
            {
                int x = _xs[i], y = _ys[i];
                if (x < pad || y < pad || x >= worldW - pad || y >= worldH - pad) { dropped++; continue; }
                long key = PackKey(x, y);
                if (seen.ContainsKey(key)) continue;
                seen[key] = true;
                px.Add(x);
                py.Add(y);
            }
            Dropped = dropped;
            if (px.Count == 0) return new TileSyncRect[0];

            // 2) 依次试不同桶大小，挑矩形最少且面积不浪费的那档
            TileSyncRect[] best = null;
            int bestArea = 0;
            long pointCount = px.Count;
            for (int s = 0; s < BucketSizes.Length; s++)
            {
                TileSyncRect[] rects = Bucket(px, py, BucketSizes[s]);
                if (rects.Length == 0) continue;
                int area = 0;
                for (int i = 0; i < rects.Length; i++) area += rects[i].Area;
                if (area > pointCount * MaxAreaWaste + 8) continue;      // 太浪费，跳过
                if (best == null || rects.Length < best.Length ||
                    (rects.Length == best.Length && area < bestArea))
                {
                    best = rects;
                    bestArea = area;
                }
            }
            if (best == null) best = Bucket(px, py, 1);                   // 兜底：绝不比“一格一个矩形”更差
            // targetRects 只是软目标：挑不出来就按实际最优给，**绝不因为凑数量而漏同步**。
            return best;
        }

        // ---------------- 内部分桶 ----------------

        private sealed class Box
        {
            public int MinX, MinY, MaxX, MaxY;
            public Box(int x, int y) { MinX = x; MinY = y; MaxX = x; MaxY = y; }
            public void Grow(int x, int y)
            {
                if (x < MinX) MinX = x;
                if (y < MinY) MinY = y;
                if (x > MaxX) MaxX = x;
                if (y > MaxY) MaxY = y;
            }
        }

        /// <summary>分桶 + 桶行内相邻桶合并 + 裁到 MaxRectSide。</summary>
        private static TileSyncRect[] Bucket(List<int> px, List<int> py, int size)
        {
            Dictionary<long, Box> boxes = new Dictionary<long, Box>();
            for (int i = 0; i < px.Count; i++)
            {
                int bx = px[i] / size;
                int by = py[i] / size;
                long key = PackKey(bx, by);
                Box b;
                if (!boxes.TryGetValue(key, out b))
                {
                    b = new Box(px[i], py[i]);
                    boxes[key] = b;
                }
                else
                {
                    b.Grow(px[i], py[i]);
                }
            }

            // 按 (by, bx) 排序，好把同一行里连续的桶并成一条
            List<KeyValuePair<long, Box>> list = new List<KeyValuePair<long, Box>>(boxes);
            list.Sort(delegate (KeyValuePair<long, Box> a, KeyValuePair<long, Box> b)
            {
                if (a.Value.MinY != b.Value.MinY) return a.Value.MinY.CompareTo(b.Value.MinY);
                if (a.Value.MinX != b.Value.MinX) return a.Value.MinX.CompareTo(b.Value.MinX);
                return 0;
            });

            List<TileSyncRect> rects = new List<TileSyncRect>();
            int curMinX = 0, curMinY = 0, curMaxX = 0, curMaxY = 0;
            bool open = false;
            for (int i = 0; i < list.Count; i++)
            {
                Box b = list[i].Value;
                if (!open)
                {
                    curMinX = b.MinX; curMinY = b.MinY; curMaxX = b.MaxX; curMaxY = b.MaxY;
                    open = true;
                    continue;
                }
                int nMinX = Math.Min(curMinX, b.MinX);
                int nMinY = Math.Min(curMinY, b.MinY);
                int nMaxX = Math.Max(curMaxX, b.MaxX);
                int nMaxY = Math.Max(curMaxY, b.MaxY);
                // 只合并「两个方向上都贴着或压着」的盒子：
                // 这样合出来的矩形不会把大片空格子包进来（不然一个包能把别人的 RangeFrame 拖爆）。
                bool touch = b.MinX <= curMaxX + 1 && b.MaxX + 1 >= curMinX &&
                             b.MinY <= curMaxY + 1 && b.MaxY + 1 >= curMinY;
                bool fits = (nMaxX - nMinX + 1) <= MaxRectSide && (nMaxY - nMinY + 1) <= MaxRectSide;
                if (!touch || !fits)
                {
                    rects.Add(new TileSyncRect(curMinX, curMinY,
                        curMaxX - curMinX + 1, curMaxY - curMinY + 1));
                    curMinX = b.MinX; curMinY = b.MinY; curMaxX = b.MaxX; curMaxY = b.MaxY;
                    continue;
                }
                curMinX = nMinX; curMinY = nMinY; curMaxX = nMaxX; curMaxY = nMaxY;
            }
            if (open)
            {
                rects.Add(new TileSyncRect(curMinX, curMinY,
                    curMaxX - curMinX + 1, curMaxY - curMinY + 1));
            }
            return rects.ToArray();
        }

        private static long PackKey(int a, int b)
        {
            // a/b 可能是负数（分桶前的坐标都 ≥0，桶索引也 ≥0；这里只是防御）
            return ((long)a << 32) ^ (uint)b;
        }
    }

    /// <summary>
    /// 联机打印的配置（游戏目录 `ProjectionMod.json`）。
    ///
    /// ★ 只读为主：本 mod **不会**覆盖玩家改过的值；文件不存在时才写一份默认的。
    /// ★ 容错是硬要求：文件缺失 / 不是 JSON / 字段缺失 / 类型不对 / 值被写成字符串 —— 
    ///   一律当 `false`（= 禁用），绝不抛异常。宁可功能不生效，也不能误开。
    /// </summary>
    public sealed class MultiplayerConfig
    {
        public const string FileName = "ProjectionMod.json";
        public const string KeyAllow = "allowMultiplayerPrint";

        /// <summary>联机打印总开关（默认 false：未实机验证的试验功能）。</summary>
        public bool AllowMultiplayerPrint;

        public static MultiplayerConfig Default()
        {
            return new MultiplayerConfig();
        }

        /// <summary>从 JSON 文本解析。任何异常情况都退回默认（禁用）。</summary>
        public static MultiplayerConfig FromJson(string text)
        {
            MultiplayerConfig c = new MultiplayerConfig();
            bool v;
            if (TryFindBool(text, KeyAllow, out v)) c.AllowMultiplayerPrint = v;
            return c;
        }

        public string ToJson()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{\r\n");
            sb.Append("  \"//\": \"ProjectionMod 配置。allowMultiplayerPrint 默认 false：");
            sb.Append("联机打印是试验功能，未实机验证，只在你自己开房（Host & Play）时才建议打开。\",\r\n");
            sb.Append("  \"").Append(KeyAllow).Append("\": ");
            sb.Append(AllowMultiplayerPrint ? "true" : "false").Append("\r\n");
            sb.Append("}\r\n");
            return sb.ToString();
        }

        /// <summary>
        /// 读配置：文件不存在/读不动/内容不对 → 返回默认（禁用）。不抛异常。
        /// </summary>
        public static MultiplayerConfig Load(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return Default();
                if (!File.Exists(path)) return Default();
                FileInfo fi = new FileInfo(path);
                if (fi.Length <= 0 || fi.Length > 64 * 1024) return Default();
                return FromJson(File.ReadAllText(path, Encoding.UTF8));
            }
            catch
            {
                return Default();
            }
        }

        /// <summary>
        /// 文件不存在时写一份默认配置（存在就一个字都不动，绝不给玩家添乱）。
        /// 返回 true = 这次真的写了。
        /// </summary>
        public static bool EnsureExists(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || File.Exists(path)) return false;
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(path, Default().ToJson(), new UTF8Encoding(false));
                return true;
            }
            catch
            {
                return false;   // 目录只读之类：忽略，功能就是不启用
            }
        }

        // ---------------- 手写的最小 JSON 取值（只认一个扁平 key） ----------------

        /// <summary>
        /// 在文本里找 `"key" : true/false`（也接受 1/0、True/False）。
        /// 找不到 / 值被写成字符串 / 值不认识 → 返回 false（调用方保留默认值）。
        /// </summary>
        public static bool TryFindBool(string text, string key, out bool value)
        {
            value = false;
            if (text == null || key == null || key.Length == 0) return false;

            string needle = "\"" + key + "\"";
            int from = 0;
            while (from < text.Length)
            {
                int k = text.IndexOf(needle, from, StringComparison.Ordinal);
                if (k < 0) return false;
                int p = k + needle.Length;
                while (p < text.Length && IsWs(text[p])) p++;
                if (p >= text.Length || text[p] != ':') { from = p; continue; }   // 不是 key，是别处的同名文本
                p++;
                while (p < text.Length && IsWs(text[p])) p++;

                int s = p;
                while (p < text.Length && (char.IsLetter(text[p]) || char.IsDigit(text[p]))) p++;
                string tok = text.Substring(s, p - s).Trim();
                if (tok.Length == 0) return false;
                if (string.Compare(tok, "true", true, CultureInfo.InvariantCulture) == 0 ||
                    tok == "1") { value = true; return true; }
                if (string.Compare(tok, "false", true, CultureInfo.InvariantCulture) == 0 ||
                    tok == "0") { value = false; return true; }
                return false;                                                     // 不认识的值：保持默认
            }
            return false;
        }

        private static bool IsWs(char c)
        {
            return c == ' ' || c == '\t' || c == '\r' || c == '\n' || c == '\uFEFF';
        }
    }
}
