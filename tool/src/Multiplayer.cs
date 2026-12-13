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
        SinglePlayer = 0,          // Main.netMode == 0：单人，打印机老路径，一切照旧
        ClientOnForeignServer = 1, // netMode == 1 且不是房主：进别人的服务器 → 放行但限流 + HUD 常显风险提示
        HostAndPlay = 2,           // netMode == 1 且 Netplay.IsHostAndPlay：自己开房 → 可开关
        DedicatedServer = 3        // netMode == 2 / Main.dedServ：专用服务端，没有本地玩家 → 恒禁用
    }

    /// <summary>
    /// 联机打印的放行策略（纯函数，可单测）。
    /// 设计原则：**开关是唯一闸门** —— 开关开着就放行（单人/房主/进别人服务器），
    /// 只有专用服务端恒禁用（没有本地玩家）。判不出房主时按“进别人的服务器”处理。
    /// </summary>
    public static class MultiplayerGuard
    {
        /// <summary>开关关闭时「进别人服务器」的固定文案（HUD 与日志共用，措辞别乱改）。</summary>
        public const string TextSwitchOffClient =
            "打印机: 联机打印已在 ProjectionMod.json 里关闭（allowMultiplayerPrint=false）";

        /// <summary>是房主但开关没打开时的文案（指向具体文件与字段）。</summary>
        public const string TextSwitchOff =
            "打印机: 已判定为房主，但 ProjectionMod.json 里 allowMultiplayerPrint 还是 false";

        /// <summary>专用服务端（没有本地玩家，打印机本就不该跑）。</summary>
        public const string TextDedicated = "打印机: 专用服务端没有本地玩家，不支持打印";

        /// <summary>
        /// 「进别人服务器」放行时 HUD 上**常显**的警示行。
        /// 房主模式不显示这一句（自己房里有权限，没必要报风险噪音）。
        /// </summary>
        public const string TextClientWarning =
            "打印机: 联机模式（非房主）— 在公共服务器使用可能被判定为作弊";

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
            // 所以这里不因为它翻成 HostAndPlay —— 进别人的服务器就是进别人的服务器。
            return NetRole.ClientOnForeignServer;
        }

        /// <summary>单人吗？单人路径必须完全不变，所有联机判断都要先问这个。</summary>
        public static bool IsSinglePlayer(NetRole role)
        {
            return role == NetRole.SinglePlayer;
        }

        /// <summary>
        /// 是否允许执行打印（放方块 + 发包）。
        /// 单人恒 true（不看开关）；联机只看开关 ——
        /// **进别人的服务器也放行**（用户明确要求，知情并接受风险，见 README 的警告），
        /// 唯一恒禁用是专用服务端（没有本地玩家，本来就不该跑）。
        /// </summary>
        public static bool AllowsPrinting(NetRole role, bool allowMultiplayerPrint)
        {
            if (role == NetRole.SinglePlayer) return true;
            if (role == NetRole.DedicatedServer) return false;
            return allowMultiplayerPrint;   // HostAndPlay 与 ClientOnForeignServer 都看开关
        }

        /// <summary>被挡住时的提示文案；允许时为 ""（调用方据此决定要不要显示）。</summary>
        public static string BlockedText(NetRole role, bool allowMultiplayerPrint)
        {
            if (AllowsPrinting(role, allowMultiplayerPrint)) return "";
            switch (role)
            {
                case NetRole.DedicatedServer: return TextDedicated;
                case NetRole.HostAndPlay: return TextSwitchOff;
                default: return TextSwitchOffClient;
            }
        }

        /// <summary>
        /// HUD 上要显示的那一行（"" = 不显示）。
        /// 与 <see cref="BlockedText"/> 的区别：允许打印时**也可能**有话说 ——
        /// 进别人的服务器时给一条常显的风险警示；房主 / 单人不给（避免噪音）。
        /// </summary>
        public static string StatusText(NetRole role, bool allowMultiplayerPrint)
        {
            if (role == NetRole.SinglePlayer) return "";
            string blocked = BlockedText(role, allowMultiplayerPrint);
            if (blocked.Length > 0) return blocked;
            if (role == NetRole.ClientOnForeignServer) return TextClientWarning;
            return "";
        }

        /// <summary>角色的中文说明（只用于日志，让玩家一眼看懂当前模式）。</summary>
        public static string ModeName(NetRole role)
        {
            switch (role)
            {
                case NetRole.SinglePlayer: return "单人";
                case NetRole.HostAndPlay: return "自己开房（房主）";
                case NetRole.ClientOnForeignServer: return "进别人的服务器（非房主，有限流）";
                default: return "专用服务端";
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
    /// ★ 默认 **开启**（用户明确要求默认可用，风险见 README 的警告段落）。
    /// ★ 容错是硬要求：文件缺失 / 不是 JSON / 字段缺失 → 走默认（开启），绝不抛异常；
    ///   但**写了这个键、值却看不懂**（`"false"` 带引号、`tru`、缺值）→ 当 false，
    ///   宁可关掉也不要把玩家的“关闭”误读成“开启”。
    /// </summary>
    public sealed class MultiplayerConfig
    {
        public const string FileName = "ProjectionMod.json";
        public const string KeyAllow = "allowMultiplayerPrint";

        /// <summary>影子 AI 沙盒 spike 的开关（默认 false；只由 PathSpike 读取，这里只负责写进默认文件）。</summary>
        public const string KeyPathSpike = "enablePathSpike";

        /// <summary>Boss 轨迹预测（Tier 0）的开关（默认 false；同样只由 PathSpike 读取）。</summary>
        public const string KeyBossPath = "enableBossPathPredict";

        /// <summary>联机打印总开关（**默认 true**：单人 / 自己开房 / 进别人的服务器都允许；专用服务端恒禁用）。</summary>
        public bool AllowMultiplayerPrint = true;

        public static MultiplayerConfig Default()
        {
            return new MultiplayerConfig();
        }

        /// <summary>
        /// 从 JSON 文本解析。找不到键 → 默认（开启）；键在但值/语法不认识 → false（关）。
        /// 任何异常情况都不抛。
        /// </summary>
        public static MultiplayerConfig FromJson(string text)
        {
            MultiplayerConfig c = new MultiplayerConfig();
            bool v;
            bool keySeenWithBadValue;
            if (TryFindBool(text, KeyAllow, out v, out keySeenWithBadValue)) c.AllowMultiplayerPrint = v;
            else if (keySeenWithBadValue) c.AllowMultiplayerPrint = false;
            return c;
        }

        public string ToJson()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{\r\n");
            sb.Append("  \"//\": \"ProjectionMod 配置。allowMultiplayerPrint 默认 true（联机打印默认开启）：");
            sb.Append("单人、自己开房、进别人的服务器都允许；专用服务端恒禁用。");
            sb.Append("进公共或他人的服务器可能被管理员判定为作弊（踢人/封禁），风险自负；");
            sb.Append("写成 false 可完全关闭联机打印。联机打印仍是试验功能，未实机验证。");
            sb.Append("enablePathSpike 默认 false：影子 AI 沙盒 spike（独立实验，默认关闭；");
            sb.Append("启用后 Ctrl+Shift+F9 触发一次，临时克隆 Boss 跑 60 tick 真实 AI 再还原世界）。");
            sb.Append("enableBossPathPredict 默认 false：Boss 轨迹预测的第一版可视化（Tier 0 实验功能，默认关闭；");
            sb.Append("启用后世界里会从最近的活跃 Boss 身上画出一条 90 帧（1.5 秒）的预测折线）。");
            sb.Append("改完重启游戏生效，见 notes/path-prefetch-spike.md 与 notes/boss-path-predict.md。\",\r\n");
            sb.Append("  \"").Append(KeyAllow).Append("\": ");
            sb.Append(AllowMultiplayerPrint ? "true" : "false").Append(",\r\n");
            sb.Append("  \"").Append(KeyPathSpike).Append("\": false,\r\n");
            sb.Append("  \"").Append(KeyBossPath).Append("\": false\r\n");
            sb.Append("}\r\n");
            return sb.ToString();
        }

        /// <summary>
        /// 读配置：文件不存在/读不动 → 返回默认（开启）；文件内容不对 → 见 <see cref="FromJson"/>。不抛异常。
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
        /// 返回 true = 找到了并解析成功（value 有效）；false = 没找到 / 值不认识。
        /// </summary>
        public static bool TryFindBool(string text, string key, out bool value)
        {
            bool keySeenWithBadValue;
            return TryFindBool(text, key, out value, out keySeenWithBadValue);
        }

        /// <summary>
        /// 同 <see cref="TryFindBool(string,string,out bool)"/>，额外告诉调用方
        /// 「这个键出现了、但值/语法看不懂」—— 这种情况宁可当 false（关），也不当默认（开）。
        /// </summary>
        public static bool TryFindBool(string text, string key, out bool value, out bool keySeenWithBadValue)
        {
            value = false;
            keySeenWithBadValue = false;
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
                if (tok.Length == 0) { keySeenWithBadValue = true; return false; }
                if (string.Compare(tok, "true", true, CultureInfo.InvariantCulture) == 0 ||
                    tok == "1") { value = true; return true; }
                if (string.Compare(tok, "false", true, CultureInfo.InvariantCulture) == 0 ||
                    tok == "0") { value = false; return true; }
                keySeenWithBadValue = true;                                       // 不认识的值
                return false;
            }
            return false;
        }

        private static bool IsWs(char c)
        {
            return c == ' ' || c == '\t' || c == '\r' || c == '\n' || c == '\uFEFF';
        }
    }
}
