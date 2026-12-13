// PathSpike.cs —— 「影子 AI 沙盒」技术验证 spike（独立实验，**默认关闭**）
//
// 目的（不属于投影 mod 的功能，可随时整文件移除）：
//   克隆一个 Boss（NPC 4 克苏鲁之眼）→ 放进一个空 Main.npc 槽位 → 跑 60 个 tick 的
//   **真实 NPC.AI()** → 让世界状态零副作用。
//   参照 tModLoader 的 PathPrefetch（27 个 On_* 钩子 + Main.rand 快照）。
//
// 第一轮（已验证）：钩子 18/18、60 tick 真实 AI、世界零副作用；但**轨迹退化**——
//   白天 Main.IsItDay() 返回 true，EoC 的 aiStyle==4 分支只做
//   `velocity.Y -= 0.04f; EncourageDespawn(10); return;`（离场），ai[] 全程 0，
//   60 tick 只位移 4.6 格。第一轮日志与反编译逐行对得上。
//
// 第二轮（本文件）把实验从「能跑」推进到「跑得对」：
//   A) 有意义的模拟条件：快照并临时改写 Main.dayTime=false / Main.time=0（午夜）→
//      EoC 进攻击分支；影子放到玩家附近 40~60 格；每 tick 把 target 钉回 Main.myPlayer；
//      跑 60 tick，记 pos/vel/ai[]；**finally** 还原 Main.dayTime/Main.time，并重新校验
//      世界零副作用（tile 哈希 / 玩家 HP / projectile·npc·dust·gore 活动数 / Main.rand）。
//   B) 确定性：同一份 Main.rand 快照把 60 tick 连跑两遍，逐 tick **逐比特**比较
//      pos/vel/ai/rotation；再用一份「前进过若干次」的 rand 快照跑第三遍，观察轨迹差异
//      与随机数末态。两遍不一致 = 沙盒存在未受控全局状态 = 直接否定「1:1 预测」前提。
//   C) 合理性（代替实战对比）：是否朝玩家靠近 / 最大速度是否在 (1,60) / ai[] 是否不再
//      全 0 / 有没有「瞬移」（AI 单 tick 挪 >64px 而速度不大）。
//
// 启用方式（缺省 false，不写就是关）：
//   ProjectionMod.json 里加一行  "enablePathSpike": true   然后重启游戏。
//   启用后热键 Ctrl+Shift+F9 **只触发一次**（本会话内再按无效）。
//
// 设计要点（为什么这么写）：
//   1) 全部状态都在本文件里；不打 [HarmonyPatch] 属性 —— Bootstrap 的 PatchAll 不会碰它，
//      只有 Init() 里按配置显式挂钩子，删掉这个文件 + 两处调用即可完全移除。
//   2) 补丁按「名字枚举全部重载」挂载，不写死参数类型：
//      1.4.5.8（编译引用）与 1.4.6.2（实际运行）之间 Projectile/NewNPC 的签名变动过，
//      写死 Type[] 会挂不上；这里用反射拿运行时真实签名，并逐个打进日志。
//   3) 拦截「返回实体索引」的方法时不能简单 return false：原版 AI 会把返回值当下标写回
//      Main.npc[i]/Main.dust[i]（EoC 就写 Main.npc[num].velocity）——return 0 会改到别人的实体。
//      所以每个实体数组的**最后一格**被临时换成「划痕对象」，拦截时返回该下标，
//      AI 的写入全落进划痕对象，模拟结束后整格还原。这是本 spike 与世界隔离的关键。
//   4) 除了钩子，"新建实体" 还有一层**兜底**：模拟前记录 npc/projectile/dust/gore 的 active 快照，
//      还原后把"新变 active"的一律灭掉并计数（比"按最大索引之后清理"更严密，索引不连续也覆盖）。
//   5) Main.rand 的 UnifiedRandom 内部状态（private uint inext + private int[56] SeedArray）
//      用反射快照/还原；还原后再读一次做校验。每一遍模拟开始前都把 rand 重新注入同一份快照，
//      这样「两遍是否逐比特一致」才是干净的比较。
//   6) Main.dayTime/Main.time 只在**同一帧内**临时改写，runs 结束立刻在 finally 里还原并读回校验；
//      不会渲染到屏幕上，也不影响下一次 Main.Update。
//
// 兼容 .NET Framework 4.0（C# 5 语法）。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Terraria;

namespace ProjectionMod
{
    // 第二个 partial 部分在 BossPathPredict.cs（Tier 0 的 Boss 轨迹预测可视化）；
    // 两边共用同一套抑制钩子 / 划痕槽位 / Main.rand 快照 / 世界快照还原 —— 沙盒只有一份。
    public static partial class PathSpike
    {
        // ============================ 常量 / 状态 ============================

        /// <summary>ProjectionMod.json 里的开关键（缺省 / 非法值 = 关闭）。</summary>
        public const string ConfigKey = "enablePathSpike";

        /// <summary>每遍模拟的 tick 数。</summary>
        private const int SimTicks = 60;

        /// <summary>轨迹日志采样间隔（t0、每 5 tick、最后一 tick）。</summary>
        private const int TraceEvery = 5;

        /// <summary>影子 NPC 类型：4 = 克苏鲁之眼（Eye of Cthulhu，aiStyle 4）。</summary>
        private const int ShadowType = 4;

        /// <summary>影子离玩家的目标距离（格，1 格 = 16 px）。</summary>
        private const int ShadowTiles = 50;
        private const int ShadowTilesMin = 40;
        private const int ShadowTilesMax = 60;

        /// <summary>第三遍用的 rand 快照 = 第一份快照「前进」这么多次后拍下来。</summary>
        private const int RandDriftDraws = 137;

        private const string Tag = "[PathSpike] ";

        /// <summary>模拟中标志 —— 所有抑制钩子第一行都看它；模拟结束立即置 false，绝不留手。</summary>
        public static volatile bool Simulating;

        /// <summary>spike（Ctrl+Shift+F9 一次性实验）是否开启。</summary>
        public static bool SpikeEnabled { get; private set; }

        private static bool _installed;
        private static bool _done;          // 实验只跑一次
        private static bool _busy;          // 防重入
        private static bool _prevF9;
        private static Harmony _harmony;
        private static int _tried, _patched;
        private static readonly StringBuilder _hookSummary = new StringBuilder();

        // 每个族的拦截计数（模拟开始时清零，结束时打进日志；证明钩子真的被 AI 调用到了）
        private static int _hitProj, _hitNpc, _hitDust, _hitGore, _hitSound, _hitText, _hitShake;
        // Tier 0 新增的 9 个计数组（覆盖 PathPrefetch 27 个钩子点里剩下那 18 个钩子点）
        private static int _hitLight, _hitCombat, _hitNet, _hitWorld, _hitItem;
        private static int _hitParticle, _hitChat, _hitBuff, _hitKill;

        // 划痕槽位（实体数组最后一格）；-1 = 未启用
        private static int _scratchNpc = -1, _scratchProj = -1, _scratchDust = -1, _scratchGore = -1;
        private static NPC _savedScratchNpc;
        private static Projectile _savedScratchProj;
        private static Dust _savedScratchDust;
        private static Gore _savedScratchGore;
        private static Dust _scratchDustObj;
        private static Gore _scratchGoreObj;

        // Main.rand 反射字段
        private static FieldInfo _fInext, _fSeed;
        private static bool _randFieldsChecked;

        // ============================ 一遍模拟的结果 ============================

        /// <summary>一遍 60 tick 的完整记录（供 A/B/C 三个检验使用）。</summary>
        private sealed class SimRun
        {
            public string Name;
            public int Ticks;
            public string Error;
            public bool WentInactive;
            public int InactiveTick = -1;

            public Vector2 Start, End;
            public Vector2[] Pos = new Vector2[SimTicks];   // 第 t tick 开始时的位置（AI 调用前）
            public Vector2[] Vel = new Vector2[SimTicks];   // 第 t tick AI() 之后的 velocity
            public float[] Ai0 = new float[SimTicks];
            public float[] Ai1 = new float[SimTicks];
            public float[] Ai2 = new float[SimTicks];
            public float[] Ai3 = new float[SimTicks];
            public float[] Rot = new float[SimTicks];
            public float[] Dist = new float[SimTicks];      // 第 t tick 记录时到玩家的像素距离

            public float AiInitial0, AiInitial1, AiInitial2, AiInitial3;

            public float MaxSpeed;
            public int MaxSpeedTick = -1;
            public int NanTicks;
            public int TeleportTicks;
            public int LastTeleportTick = -1;

            public float DotSum;
            public int DotSamples;

            public float InitialDist;
            public float FinalDist;
            public int TargetRewrites;

            public uint RandInextStart, RandInextEnd;
            public int[] RandSeedStart, RandSeedEnd;
            public bool HaveRandEnd;

            public int HitsProj, HitsNpc, HitsDust, HitsGore, HitsSound, HitsText, HitsShake;
        }

        // ============================ 初始化（按配置注册） ============================

        /// <summary>
        /// 只在配置开启时调用：挂抑制钩子。由 GameHooks 的懒加载在
        /// 游戏真正跑起来后的第一帧调用（和 DrawInterface/PlaceThing 钩子同一时机）。
        ///
        /// 两个开关独立：
        ///   · <c>enablePathSpike</c>      —— Ctrl+Shift+F9 一次性沙盒实验（第二轮成果，保留）
        ///   · <c>enableBossPathPredict</c> —— Tier 0 的 Boss 轨迹预测可视化（默认关）
        /// 任何一个为 true 都要挂同一套抑制钩子（沙盒只有一份）；两个都关时这里什么都不挂，
        /// 游戏行为与不加这个文件时完全一致。
        /// </summary>
        public static void Init()
        {
            if (_installed) return;
            _installed = true;
            try
            {
                SpikeEnabled = ReadConfig(ConfigKey);
                BossPathEnabled = ReadConfig(BossPathConfigKey);
                if (!SpikeEnabled && !BossPathEnabled)
                {
                    Bootstrap.Log(Tag + "未启用：ProjectionMod.json 里 " + ConfigKey + " 与 "
                        + BossPathConfigKey + " 都不是 true（默认关闭，未挂任何钩子；改成 true 并重启游戏后生效）");
                    return;
                }

                InstallPatches();
                Bootstrap.Log(Tag + "已启用：钩子 " + _patched + "/" + _tried +
                    " 个重载挂载成功（" + ConfigKey + "=" + SpikeEnabled + " "
                    + BossPathConfigKey + "=" + BossPathEnabled + "）");
                Bootstrap.Log(Tag + "钩子清单: " + _hookSummary);

                if (BossPathEnabled) BossPathInit();
                if (SpikeEnabled)
                {
                    Bootstrap.Log(Tag + "热键 Ctrl+Shift+F9 触发一次实验（只跑一次；原版 Shift+F9 的"
                        + "光照切换会在按住 Ctrl 时被压住，避免冲突）");
                }
            }
            catch (Exception e)
            {
                SpikeEnabled = false;
                BossPathEnabled = false;
                Bootstrap.Log(Tag + "初始化失败（已自动停用，不影响游戏）: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private static bool ReadConfig(string key)
        {
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ProjectionMod.json");
                if (!File.Exists(path))
                {
                    Bootstrap.Log(Tag + "找不到 " + path + " → " + key + " 关闭");
                    return false;
                }
                bool v;
                if (MultiplayerConfig.TryFindBool(File.ReadAllText(path), key, out v)) return v;
                return false;
            }
            catch (Exception e)
            {
                Bootstrap.Log(Tag + "读配置 " + key + " 失败 → 关闭: " + e.Message);
                return false;
            }
        }

        // ============================ 热键（Ctrl+Shift+F9，一次） ============================

        /// <summary>每帧由 Hotkeys.Tick 调用（在 Main.gameMenu 之后）。</summary>
        public static void HotkeyTick()
        {
            if (!SpikeEnabled || _done) return;
            try
            {
                KeyboardState ks = Hotkeys.State;
                bool f9 = ks.IsKeyDown(Keys.F9);
                bool ctrl = Hotkeys.CtrlDown;
                bool shift = ks.IsKeyDown(Keys.LeftShift) || ks.IsKeyDown(Keys.RightShift);
                if (f9 && !_prevF9 && ctrl && shift && !_busy) Start();
                _prevF9 = f9;
            }
            catch (Exception e)
            {
                Bootstrap.Log(Tag + "热键检测异常: " + e.Message);
            }
        }

        // ============================ 实验主体 ============================

        private static void Start()
        {
            if (_busy) return;
            _busy = true;
            DateTime t0 = DateTime.UtcNow;
            try
            {
                Bootstrap.Log(Tag + "===== 影子 AI 沙盒实验（第二轮：预测质量检验）=====");

                string why;
                if (!Precheck(out why))
                {
                    // 前置不满足不算"跑过"：进世界后还能再按一次
                    Bootstrap.Log(Tag + "前置不满足: " + why);
                    Bootstrap.Log(Tag + "结论: 未运行（前置不满足；世界未被任何操作，可进世界后再按一次）");
                    return;
                }
                _done = true;   // 真正开始模拟 → 本会话不再触发

                Bootstrap.Log(Tag + "配置: " + ConfigKey + "=true；" + _hookSummary);
                Player pl = Main.player[Main.myPlayer];
                int ptileX = (int)(pl.Center.X / 16f);
                int ptileY = (int)(pl.Center.Y / 16f);
                Bootstrap.Log(Tag + string.Format(
                    "前置: 世界中=是 单人=是(netMode={0}, dedServ={1}) 玩家#{2} 位置格=({3},{4}) HP={5}/{6}"
                    + " 游戏时间 dayTime={7} time={8:F0}",
                    Main.netMode, Main.dedServ, Main.myPlayer, ptileX, ptileY,
                    pl.statLife, pl.statLifeMax, Main.dayTime, Main.time));

                // ---------------- 1) 基线 ----------------
                int baseProj = CountProjectiles();
                int baseNpc = CountNpcs();
                int baseDust = CountDusts();
                int baseGore = CountGores();
                int baseHp = pl.statLife;

                int px0, py0, px1, py1;
                RegionBounds(ptileX, ptileY, 96, 64, out px0, out py0, out px1, out py1);
                ulong baseHashPlayer = HashTiles(px0, py0, px1, py1);
                Bootstrap.Log(Tag + string.Format(
                    "基线: projectile活动={0} npc活动={1} dust活动={2} gore活动={3} 玩家HP={4}",
                    baseProj, baseNpc, baseDust, baseGore, baseHp));
                Bootstrap.Log(Tag + string.Format(
                    "基线: 玩家周围 {0}x{1} 格 ({2},{3})-({4},{5}) tile哈希=0x{6}",
                    px1 - px0 + 1, py1 - py0 + 1, px0, py0, px1, py1,
                    baseHashPlayer.ToString("X16", CultureInfo.InvariantCulture)));

                // ---------------- 2) Main.rand 快照（第一份，S1） ----------------
                uint randInext;
                int[] randSeed;
                bool randSnapOk = SnapshotRand(out randInext, out randSeed);
                if (randSnapOk)
                    Bootstrap.Log(Tag + "Main.rand: 快照 S1 成功 " + RandTag(randInext, randSeed));
                else
                    Bootstrap.Log(Tag + "Main.rand: 快照失败（UnifiedRandom 内部字段拍不到，无法还原/校验）");

                // ---------------- 3) 找空槽 + 划痕槽 ----------------
                int slot = FindFreeNpcSlot();
                if (slot < 0)
                {
                    Bootstrap.Log(Tag + "结论: FAIL（找不到空 Main.npc 槽位，未模拟）");
                    return;
                }

                // ---------------- 4) 前置快照（兜底清理用；必须在换划痕槽之前拍）----------------
                bool[] npcWas = SnapshotActiveNpcs();
                bool[] projWas = SnapshotActiveProjectiles();
                bool[] dustWas = SnapshotActiveDusts();
                bool[] goreWas = SnapshotActiveGores();

                string scratchErr;
                bool scratchOk = SetupScratch(out scratchErr);
                if (!scratchOk)
                {
                    RestoreScratch();   // 可能只换了一半，先把已经换了的格子还回去
                    Bootstrap.Log(Tag + "结论: FAIL（划痕槽位准备失败: " + scratchErr + "，未模拟）");
                    return;
                }

                NPC savedSlotNpc = Main.npc[slot];

                // ---------------- 5) 选影子落点（玩家附近 40~60 格）----------------
                NPC template = new NPC();
                template.SetDefaults(ShadowType, default(NPCSpawnParams));
                Vector2 startPos = PickShadowPosition(pl, template, ptileX, ptileY);
                float startDistTiles = Vector2.Distance(
                    ShadowCenter(startPos, template.width, template.height), pl.Center) / 16f;
                Bootstrap.Log(Tag + string.Format(
                    "影子: NPC#{0}(克苏鲁之眼) 槽位={1} 落点=({2:F0},{3:F0}) 距玩家={4:F1} 格"
                    + "（要求 {5}~{6} 格）aiStyle={7} life={8}/{9} 世界 {10}x{11}",
                    ShadowType, slot, startPos.X, startPos.Y, startDistTiles,
                    ShadowTilesMin, ShadowTilesMax, template.aiStyle, template.life, template.lifeMax,
                    Main.maxTilesX, Main.maxTilesY));

                int stx = (int)(ShadowCenter(startPos, template.width, template.height).X / 16f);
                int sty = (int)(ShadowCenter(startPos, template.width, template.height).Y / 16f);
                int shadowRegionX0, shadowRegionY0, shadowRegionX1, shadowRegionY1;
                RegionBounds(stx, sty, 48, 48, out shadowRegionX0, out shadowRegionY0,
                    out shadowRegionX1, out shadowRegionY1);
                ulong baseHashShadow = HashTiles(shadowRegionX0, shadowRegionY0, shadowRegionX1, shadowRegionY1);
                Bootstrap.Log(Tag + string.Format(
                    "影子周围 {0}x{1} 格 ({2},{3})-({4},{5}) tile哈希=0x{6}",
                    shadowRegionX1 - shadowRegionX0 + 1, shadowRegionY1 - shadowRegionY0 + 1,
                    shadowRegionX0, shadowRegionY0, shadowRegionX1, shadowRegionY1,
                    baseHashShadow.ToString("X16", CultureInfo.InvariantCulture)));

                // ---------------- 6) 夜间改写（快照 + 临时改写）----------------
                bool savedDay = Main.dayTime;
                double savedTime = Main.time;
                bool dayApplied = false;
                bool dayRewriteAttempted = false;
                string dayErr = null;
                try
                {
                    dayRewriteAttempted = true;
                    Main.dayTime = false;
                    Main.time = 0.0;
                    dayApplied = (Main.dayTime == false) && (Main.time == 0.0);
                    if (!dayApplied) dayErr = "写入后读回不一致（dayTime=" + Main.dayTime
                        + " time=" + Main.time.ToString("F0", CultureInfo.InvariantCulture) + "）";
                }
                catch (Exception ex)
                {
                    dayErr = ex.GetType().Name + ": " + ex.Message;
                }

                _hitProj = _hitNpc = _hitDust = _hitGore = _hitSound = _hitText = _hitShake = 0;

                // ---------------- 7) 三遍模拟（A/B 同快照，C 另一份快照）----------------
                SimRun runA = null, runB = null, runC = null;
                uint randInext2 = 0;
                int[] randSeed2 = null;
                bool rand2Ok = false;
                string simError = null;
                bool simSkipped = !randSnapOk || !dayApplied;
                string skipWhy = !randSnapOk ? "Main.rand 快照失败" : (!dayApplied ? "Main.dayTime/time 改写失败" : null);

                bool randRestored = false;
                bool slotsRestored = false;
                int cleanedNpc = 0, cleanedProj = 0, cleanedDust = 0, cleanedGore = 0;
                bool dayRestored = false, timeRestored = false;

                try
                {
                    if (!simSkipped)
                    {
                        Bootstrap.Log(Tag + string.Format(
                            "模拟: 夜间攻击分支（Main.dayTime=True→False, Main.time={0:F0}→0 午夜）；"
                            + "影子距玩家 {1:F1} 格；每 tick 把 target 钉回玩家#{2}；共 3 遍 × {3} tick",
                            savedTime, startDistTiles, Main.myPlayer, SimTicks));

                        runA = RunSim("run#1", slot, pl, startPos, randInext, randSeed);
                        runB = RunSim("run#2", slot, pl, startPos, randInext, randSeed);

                        // 第二份快照 S2：还原 S1 → 前进 RandDriftDraws 次 → 拍下来
                        if (RestoreRand(randInext, randSeed))
                        {
                            for (int i = 0; i < RandDriftDraws; i++) Main.rand.Next();
                            rand2Ok = SnapshotRand(out randInext2, out randSeed2);
                        }
                        if (rand2Ok)
                            runC = RunSim("run#3", slot, pl, startPos, randInext2, randSeed2);
                    }
                }
                catch (Exception ex)
                {
                    simError = "模拟阶段异常: " + ex.GetType().Name + ": " + ex.Message;
                }
                finally
                {
                    Simulating = false;

                    // ---------------- 8) 还原 ----------------
                    // 先还原时间：任何后续操作（包括 tile 哈希）都在原版时间下进行
                    try
                    {
                        if (dayRewriteAttempted)
                        {
                            Main.dayTime = savedDay;
                            Main.time = savedTime;
                        }
                        dayRestored = (Main.dayTime == savedDay);
                        timeRestored = (Main.time == savedTime);
                    }
                    catch (Exception ex)
                    {
                        Bootstrap.Log(Tag + "还原: Main.dayTime/time 还原异常: " + ex.Message);
                    }

                    randRestored = RestoreRand(randInext, randSeed);
                    if (randRestored && randSnapOk)
                    {
                        uint nowInext;
                        int[] nowSeed;
                        bool ok = SnapshotRand(out nowInext, out nowSeed);
                        bool same = ok && nowInext == randInext && SeedEqual(nowSeed, randSeed);
                        if (!same) randRestored = false;
                    }

                    try
                    {
                        Main.npc[slot] = savedSlotNpc != null ? savedSlotNpc : new NPC();
                        slotsRestored = true;
                    }
                    catch (Exception ex)
                    {
                        Bootstrap.Log(Tag + "还原: 影子槽位恢复失败: " + ex.Message);
                    }
                    try { RestoreScratch(); }
                    catch (Exception ex) { Bootstrap.Log(Tag + "还原: 划痕槽恢复失败: " + ex.Message); }

                    if (npcWas != null) cleanedNpc = CleanupNewNpcs(npcWas);
                    if (projWas != null) cleanedProj = CleanupNewProjectiles(projWas);
                    if (dustWas != null) cleanedDust = CleanupNewDusts(dustWas);
                    if (goreWas != null) cleanedGore = CleanupNewGores(goreWas);
                    Bootstrap.Log(Tag + string.Format(
                        "还原: npc槽位={0} 划痕槽={1} 新建清理: npc={2} projectile={3} dust={4} gore={5}",
                        slotsRestored ? "已恢复" : "恢复失败", slotsRestored ? "已恢复" : "失败",
                        cleanedNpc, cleanedProj, cleanedDust, cleanedGore));
                }

                // ---------------- 9) 世界状态对比（安全底线）----------------
                int nowProj = CountProjectiles();
                int nowNpc = CountNpcs();
                int nowDust = CountDusts();
                int nowGore = CountGores();
                int nowHp = pl.statLife;
                ulong nowHashPlayer = HashTiles(px0, py0, px1, py1);
                ulong nowHashShadow = HashTiles(shadowRegionX0, shadowRegionY0, shadowRegionX1, shadowRegionY1);

                // ======================= 检验 A =======================
                List<string> failsA = new List<string>();
                Bootstrap.Log(Tag + "--- 检验 A：有意义的模拟条件（夜间 + 玩家附近 + target 钉住）+ finally 还原 ---");

                if (!dayRewriteAttempted)
                    Bootstrap.Log(Tag + "A: 未改写 Main.dayTime（前置未满足）");
                else if (!dayApplied)
                {
                    failsA.Add("Main.dayTime/time 改写失败: " + (dayErr == null ? "未知" : dayErr));
                    Bootstrap.Log(Tag + "A: 时间改写 失败 → 放弃夜间改写路线: " + (dayErr == null ? "未知" : dayErr));
                }
                else
                    Bootstrap.Log(Tag + "A: 时间改写 Main.dayTime=True→False  Main.time="
                        + savedTime.ToString("F0", CultureInfo.InvariantCulture) + "→0（午夜）→ 已生效"
                        + "（Main.IsItDay() 只取决于 dayTime，EoC 因此走攻击分支）");

                if (startDistTiles < ShadowTilesMin || startDistTiles > ShadowTilesMax)
                    Bootstrap.Log(Tag + string.Format(
                        "A: 注意 影子距玩家 {0:F1} 格，不在 {1}~{2} 格目标区间内（世界边界钳制）",
                        startDistTiles, ShadowTilesMin, ShadowTilesMax));
                else
                    Bootstrap.Log(Tag + string.Format(
                        "A: 影子距玩家 {0:F1} 格（在 {1}~{2} 格目标区间内）", startDistTiles,
                        ShadowTilesMin, ShadowTilesMax));

                if (runA == null)
                {
                    failsA.Add("没有跑成（" + (simError != null ? simError : (skipWhy != null ? skipWhy : "未知原因")) + "）");
                    Bootstrap.Log(Tag + "A: 模拟未执行（" + (simError != null ? simError : skipWhy) + "）");
                }
                else
                {
                    Bootstrap.Log(Tag + string.Format(
                        "A: run#1 target=玩家#{0}；AI 内部改写 target 被钉回 {1} 次；tick={2}/{3}{4}",
                        Main.myPlayer, runA.TargetRewrites, runA.Ticks, SimTicks,
                        runA.Error == null ? "" : "；异常: " + runA.Error));
                    if (runA.Error != null) failsA.Add("AI 异常: " + runA.Error);
                    if (runA.Ticks < SimTicks) failsA.Add("只跑了 " + runA.Ticks + "/" + SimTicks + " tick");
                    if (runA.NanTicks > 0) failsA.Add("轨迹出现 NaN/Inf " + runA.NanTicks + " 次");
                    if (runA.WentInactive)
                        failsA.Add("影子在第 " + runA.InactiveTick + " tick 被 AI 置为 inactive（走了离场/死亡分支）");

                    LogTrace(runA);
                    Bootstrap.Log(Tag + string.Format(
                        "A: run#1 拦截计数 NewProjectile={0} NewNPC={1} Dust={2} Gore={3} 音效={4} 文本={5} 震动={6}",
                        runA.HitsProj, runA.HitsNpc, runA.HitsDust, runA.HitsGore,
                        runA.HitsSound, runA.HitsText, runA.HitsShake));
                }

                // 时间还原
                if (!dayRestored) failsA.Add("Main.dayTime 未还原（现在是 " + Main.dayTime + "，基线 " + savedDay + "）");
                if (!timeRestored) failsA.Add("Main.time 未还原（现在是 "
                    + Main.time.ToString("F0", CultureInfo.InvariantCulture) + "，基线 "
                    + savedTime.ToString("F0", CultureInfo.InvariantCulture) + "）");
                Bootstrap.Log(Tag + string.Format(
                    "A: 还原 Main.dayTime={0}（{1}→{2}）  Main.time={3}（{4:F0}→{5:F0}）",
                    dayRestored && timeRestored ? "已还原" : "还原失败",
                    savedDay, Main.dayTime, timeRestored ? "已还原" : "失败", savedTime,
                    Main.time));

                // 世界零副作用（FAIL 即整体 FAIL）
                List<string> worldFails = new List<string>();
                DiffInt(worldFails, "projectile 活动数", baseProj, nowProj);
                DiffInt(worldFails, "npc 活动数", baseNpc, nowNpc);
                DiffInt(worldFails, "dust 活动数", baseDust, nowDust);
                DiffInt(worldFails, "gore 活动数", baseGore, nowGore);
                if (baseHashPlayer != nowHashPlayer)
                    worldFails.Add("玩家周围 tile 哈希 0x" + baseHashPlayer.ToString("X16", CultureInfo.InvariantCulture)
                        + "→0x" + nowHashPlayer.ToString("X16", CultureInfo.InvariantCulture));
                if (baseHashShadow != nowHashShadow)
                    worldFails.Add("影子周围 tile 哈希 0x" + baseHashShadow.ToString("X16", CultureInfo.InvariantCulture)
                        + "→0x" + nowHashShadow.ToString("X16", CultureInfo.InvariantCulture));
                if (!randSnapOk) worldFails.Add("Main.rand 快照失败，无法还原/校验");
                else if (!randRestored) worldFails.Add("Main.rand 状态未还原");
                if (nowHp != baseHp)
                {
                    worldFails.Add("玩家 HP " + baseHp + "→" + nowHp);
                    try { pl.statLife = baseHp; } catch { }
                }

                Bootstrap.Log(Tag + string.Format(
                    "A: 世界零副作用 projectile {0}→{1} | npc {2}→{3} | dust {4}→{5} | gore {6}→{7}"
                    + " | HP {8}→{9} | tile哈希 玩家{10}/影子{11} | rand {12}",
                    baseProj, nowProj, baseNpc, nowNpc, baseDust, nowDust, baseGore, nowGore,
                    baseHp, nowHp,
                    baseHashPlayer == nowHashPlayer ? "一致" : "不一致",
                    baseHashShadow == nowHashShadow ? "一致" : "不一致",
                    randSnapOk ? (randRestored ? "已还原" : "未还原") : "快照失败"));
                failsA.AddRange(worldFails);

                LogVerdict("A", failsA, string.Format(
                    "夜间攻击分支生效；run#1 {0}/{1} tick 真实 AI；dayTime/time/rand/槽位全部还原；世界零副作用",
                    runA == null ? 0 : runA.Ticks, SimTicks));
                bool passA = failsA.Count == 0;

                // ======================= 检验 B：确定性 =======================
                List<string> failsB = new List<string>();
                Bootstrap.Log(Tag + "--- 检验 B：确定性（同一 rand 快照连跑两遍，逐 tick 逐比特比较）---");

                int sameTicksAB = 0;
                string diffAB = null;
                bool randEndABSame = false;
                string diffAC = null;
                int sameTicksAC = 0;
                bool randStartDiffer = false, randEndDiffer = false, randConsumedA = false;

                if (runA == null || runB == null)
                {
                    failsB.Add("两遍模拟没跑成");
                    Bootstrap.Log(Tag + "B: 未执行（" + (simError != null ? simError : (skipWhy != null ? skipWhy : "模拟未跑")) + "）");
                }
                else
                {
                    diffAB = CompareTrace(runA, runB, out sameTicksAB);
                    randEndABSame = runA.HaveRandEnd && runB.HaveRandEnd
                        && runA.RandInextEnd == runB.RandInextEnd
                        && SeedEqual(runA.RandSeedEnd, runB.RandSeedEnd);
                    randConsumedA = RandStateChanged(runA.RandInextStart, runA.RandSeedStart,
                        runA.RandInextEnd, runA.RandSeedEnd);

                    Bootstrap.Log(Tag + "B: run#1 起 " + RandTag(runA.RandInextStart, runA.RandSeedStart)
                        + " → 末 " + RandTag(runA.RandInextEnd, runA.RandSeedEnd));
                    Bootstrap.Log(Tag + "B: run#2 起 " + RandTag(runB.RandInextStart, runB.RandSeedStart)
                        + " → 末 " + RandTag(runB.RandInextEnd, runB.RandSeedEnd));
                    Bootstrap.Log(Tag + string.Format(
                        "B: 逐 tick 比较 {0}/{1} tick：pos={2} vel={3} ai={4} rotation={5}",
                        sameTicksAB, runA.Ticks,
                        diffAB == null ? "逐比特相等" : "不同",
                        diffAB == null ? "逐比特相等" : "不同",
                        diffAB == null ? "逐比特相等" : "不同",
                        diffAB == null ? "逐比特相等" : "不同"));
                    Bootstrap.Log(Tag + "B: 两遍的 rand 起始快照相同、末态相同="
                        + (randEndABSame ? "是（随机数消耗一致）" : "否"));
                    if (diffAB != null)
                    {
                        failsB.Add("两遍轨迹不一致（第一个分歧: " + diffAB + "）");
                        Bootstrap.Log(Tag + "B: 分歧 → " + diffAB);
                    }
                    if (!randConsumedA)
                    {
                        failsB.Add("AI 没有消耗 Main.rand（末态 == 起始），随机流未被真正读取");
                        Bootstrap.Log(Tag + "B: AI 未消耗 Main.rand（末态 == 起始）");
                    }
                    if (runA.HaveRandEnd && runB.HaveRandEnd && !randEndABSame)
                        failsB.Add("两遍的 rand 末态不同（随机消耗次数不一致）");

                    if (runC == null)
                    {
                        Bootstrap.Log(Tag + "B: 第三遍（另一份 rand 快照）未跑成: "
                            + (rand2Ok ? "模拟异常" : "拍不到第二份快照"));
                        failsB.Add("第三遍（另一份 rand 快照）没跑成");
                    }
                    else
                    {
                        diffAC = CompareTrace(runA, runC, out sameTicksAC);
                        randStartDiffer = !(runA.RandInextStart == runC.RandInextStart
                            && SeedEqual(runA.RandSeedStart, runC.RandSeedStart));
                        randEndDiffer = !(runA.HaveRandEnd && runC.HaveRandEnd
                            && runA.RandInextEnd == runC.RandInextEnd
                            && SeedEqual(runA.RandSeedEnd, runC.RandSeedEnd));
                        Bootstrap.Log(Tag + "B: run#3 起 " + RandTag(runC.RandInextStart, runC.RandSeedStart)
                            + "（S1 前进 " + RandDriftDraws + " 次，与 run#1 "
                            + (randStartDiffer ? "不同" : "相同") + "）→ 末 "
                            + RandTag(runC.RandInextEnd, runC.RandSeedEnd));
                        Bootstrap.Log(Tag + "B: run#3 轨迹与 run#1 "
                            + (diffAC == null ? "逐比特相同" : "不同（从 " + diffAC + " 起）")
                            + "；rand 末态与 run#1 " + (randEndDiffer ? "不同" : "相同"));

                        if (!randStartDiffer)
                            failsB.Add("第二份 rand 快照与第一份相同（扰动没生效）");
                        if (!randEndDiffer)
                            failsB.Add("换 rand 快照后随机数末态没变（随机流可能被固定）");
                        if (diffAC == null)
                        {
                            // 如实记录：EoC 攻击分支（ai[0]==0）里 rand 只用在 1/5 概率的 dust 上，
                            // dust 被钩子拦掉，所以轨迹本来就与 rand 无关。这不是失败。
                            Bootstrap.Log(Tag + "B: 说明 轨迹对 rand 不敏感——EoC 阶段1（ai[0]==0）只用 rand 决定"
                                + " 1/5 概率的 dust，且 dust 被钩子拦掉；随机性体现在『被读取/被回放』上");
                        }
                    }
                }

                LogVerdict("B", failsB, diffAB == null && runA != null && runB != null
                    ? string.Format("{0} tick pos/vel/ai/rotation 逐比特一致；两遍 rand 末态一致；"
                        + "另一份 rand 快照使末态变化（随机流是活的，按快照回放）", sameTicksAB)
                    : "见上");
                bool passB = failsB.Count == 0;

                // ======================= 检验 C：合理性 =======================
                List<string> failsC = new List<string>();
                Bootstrap.Log(Tag + "--- 检验 C：合理性（代替实战对比）---");

                if (runA == null || runA.Ticks <= 0)
                {
                    failsC.Add("没有可用轨迹");
                    Bootstrap.Log(Tag + "C: 未执行（没有可用轨迹）");
                }
                else
                {
                    // C-1 是否朝玩家靠近
                    float avgDot = runA.DotSamples > 0 ? runA.DotSum / runA.DotSamples : 0f;
                    bool closer = runA.FinalDist < runA.InitialDist - 1f;
                    bool dotOk = runA.DotSamples > 0 && avgDot > 0f;
                    Bootstrap.Log(Tag + string.Format(
                        "C: 靠近玩家 初始距离={0:F1} 格 → 最终={1:F1} 格（Δ={2:F1} 格）；"
                        + "速度·指向玩家 平均点积={3:F2}（样本 {4}）→ {5}",
                        runA.InitialDist / 16f, runA.FinalDist / 16f,
                        (runA.FinalDist - runA.InitialDist) / 16f, avgDot, runA.DotSamples,
                        closer || dotOk ? "朝玩家靠近" : "没有靠近"));
                    if (!closer && !dotOk) failsC.Add(string.Format(
                        "没有朝玩家靠近（距离 {0:F1}→{1:F1} 格，平均点积 {2:F2}）",
                        runA.InitialDist / 16f, runA.FinalDist / 16f, avgDot));

                    // C-2 最大速度
                    bool speedOk = runA.MaxSpeed > 1f && runA.MaxSpeed < 60f;
                    Bootstrap.Log(Tag + string.Format(
                        "C: 最大速度={0:F2} px/tick（第 {1} tick）；参考 EoC 冲刺 8~20，可疑区间 <1 或 >60 → {2}",
                        runA.MaxSpeed, runA.MaxSpeedTick,
                        speedOk ? "合理" : "可疑"));
                    if (!speedOk) failsC.Add(string.Format(
                        "最大速度 {0:F2} px/tick 落在可疑区间（<1 或 >60）", runA.MaxSpeed));

                    // C-3 ai[] 是否变化
                    bool aiChanged = AiChanged(runA);
                    Bootstrap.Log(Tag + string.Format(
                        "C: ai[] 变化 ai[0] {0:F2}→{1:F2} | ai[1] {2:F2}→{3:F2} | ai[2] {4:F2}→{5:F2}"
                        + " | ai[3] {6:F2}→{7:F2} → {8}",
                        runA.AiInitial0, runA.Ai0[runA.Ticks - 1],
                        runA.AiInitial1, runA.Ai1[runA.Ticks - 1],
                        runA.AiInitial2, runA.Ai2[runA.Ticks - 1],
                        runA.AiInitial3, runA.Ai3[runA.Ticks - 1],
                        aiChanged ? "已不再全 0（攻击分支生效）" : "仍然全 0（说明还在离场分支）"));
                    if (!aiChanged) failsC.Add("ai[] 全程等于初始值（仍是离场分支，轨迹无意义）");

                    // C-4 瞬移
                    Bootstrap.Log(Tag + string.Format(
                        "C: 瞬移检查 AI 直接改 position 且单 tick >64px 的次数={0}（速度阈值 8）{1}",
                        runA.TeleportTicks,
                        runA.TeleportTicks == 0 ? "→ 无瞬移"
                        : "→ 最后出现在第 " + runA.LastTeleportTick + " tick"));
                    if (runA.TeleportTicks > 0)
                        failsC.Add("出现 " + runA.TeleportTicks + " 次瞬移（AI 直接挪动 position）");

                    // 轨迹统计（总位移/总 tick）
                    Bootstrap.Log(Tag + string.Format(
                        "C: 轨迹统计 tick={0}/{1} 起点=({2:F1},{3:F1}) 终点=({4:F1},{5:F1})"
                        + " 总位移={6:F1} 格",
                        runA.Ticks, SimTicks, runA.Start.X, runA.Start.Y, runA.End.X, runA.End.Y,
                        (runA.End - runA.Start).Length() / 16f));
                }

                LogVerdict("C", failsC, runA == null ? "见上" : string.Format(
                    "朝玩家靠近、最大速度 {0:F2}、ai[] 有变化、无瞬移", runA.MaxSpeed));
                bool passC = failsC.Count == 0;

                // ======================= 总结 =======================
                List<string> allFails = new List<string>();
                allFails.AddRange(failsA);
                allFails.AddRange(failsB);
                allFails.AddRange(failsC);

                if (allFails.Count == 0)
                {
                    Bootstrap.Log(Tag + string.Format(
                        "结论: PASS（A 夜间 60 tick 真实 AI + B 逐 tick 逐比特一致 + C 合理；"
                        + "世界零副作用；耗时 {0} ms）",
                        (int)(DateTime.UtcNow - t0).TotalMilliseconds));
                }
                else
                {
                    Bootstrap.Log(Tag + string.Format(
                        "结论: FAIL（失败项: {0}；耗时 {1} ms）",
                        Join(allFails, "；"), (int)(DateTime.UtcNow - t0).TotalMilliseconds));
                }

                if (!passA || !passB || !passC)
                {
                    Bootstrap.Log(Tag + string.Format("分项: A={0} B={1} C={2}",
                        passA ? "PASS" : "FAIL", passB ? "PASS" : "FAIL", passC ? "PASS" : "FAIL"));
                }
            }
            catch (Exception e)
            {
                try
                {
                    Simulating = false;
                    Bootstrap.Log(Tag + "实验本身异常（已兜住，游戏继续）: " + e.GetType().Name + ": " + e.Message);
                    Bootstrap.Log(Tag + "结论: FAIL（实验异常，见上一行）");
                }
                catch { }
            }
            finally
            {
                Simulating = false;
                _busy = false;
            }
        }

        // ============================ 一遍模拟 ============================

        /// <summary>
        /// 造影子 + 跑 SimTicks 个 tick 的真实 NPC.AI()，记录全部轨迹。
        /// 调用方负责夜间改写和最终还原；这里只管一遍模拟。
        /// 每遍开头都先把 Main.rand 注入给定快照，保证两遍的起点完全一致。
        /// </summary>
        private static SimRun RunSim(string name, int slot, Player pl, Vector2 startPos,
            uint randInext, int[] randSeed)
        {
            SimRun r = new SimRun();
            r.Name = name;
            r.RandInextStart = randInext;
            r.RandSeedStart = randSeed == null ? null : (int[])randSeed.Clone();

            int hProj = _hitProj, hNpc = _hitNpc, hDust = _hitDust, hGore = _hitGore;
            int hSound = _hitSound, hText = _hitText, hShake = _hitShake;

            NPC shadow = null;
            try
            {
                // 划痕槽位换成全新对象：上一遍 AI 写进去的东西不会带进这一遍
                ResetScratchContents();

                // ① 先注入快照，让 SetDefaults 看到与前一遍完全相同的随机状态
                RestoreRand(randInext, randSeed);

                shadow = new NPC();
                shadow.SetDefaults(ShadowType, default(NPCSpawnParams));
                shadow.active = true;
                shadow.whoAmI = slot;
                shadow.position = startPos;
                shadow.oldPosition = startPos;
                shadow.velocity = Vector2.Zero;
                shadow.target = Main.myPlayer;
                shadow.rotation = 0f;
                shadow.netUpdate = false;
                Main.npc[slot] = shadow;

                r.AiInitial0 = shadow.ai[0];
                r.AiInitial1 = shadow.ai[1];
                r.AiInitial2 = shadow.ai[2];
                r.AiInitial3 = shadow.ai[3];
                r.Start = shadow.position;
                r.InitialDist = Vector2.Distance(shadow.Center, pl.Center);

                // ② SetDefaults 可能消耗了随机数 → 再注入一次，tick 0 的 rand 状态才和上一遍完全一样
                RestoreRand(randInext, randSeed);

                Simulating = true;
                try
                {
                    for (int t = 0; t < SimTicks; t++)
                    {
                        // target 钉回本机玩家（AI 内部确实会 TargetClosest/ClearTarget，这里统计改写次数）
                        if (shadow.target != Main.myPlayer)
                        {
                            shadow.target = Main.myPlayer;
                            r.TargetRewrites++;
                        }

                        Vector2 posBefore = shadow.position;
                        try
                        {
                            shadow.AI();
                        }
                        catch (Exception ex)
                        {
                            r.Error = "第 " + t + " tick 的 AI() 抛异常: "
                                + ex.GetType().Name + ": " + ex.Message;
                            break;
                        }

                        r.Ticks++;
                        r.Pos[t] = posBefore;
                        r.Vel[t] = shadow.velocity;
                        r.Ai0[t] = shadow.ai[0];
                        r.Ai1[t] = shadow.ai[1];
                        r.Ai2[t] = shadow.ai[2];
                        r.Ai3[t] = shadow.ai[3];
                        r.Rot[t] = shadow.rotation;

                        Vector2 v = shadow.velocity;
                        float sp = v.Length();
                        if (sp > r.MaxSpeed)
                        {
                            r.MaxSpeed = sp;
                            r.MaxSpeedTick = t;
                        }
                        if (float.IsNaN(shadow.position.X) || float.IsNaN(shadow.position.Y)
                            || float.IsInfinity(shadow.position.X) || float.IsInfinity(shadow.position.Y)
                            || float.IsNaN(v.X) || float.IsNaN(v.Y))
                            r.NanTicks++;

                        Vector2 center = shadow.Center;
                        float d = Vector2.Distance(center, pl.Center);
                        r.Dist[t] = d;
                        if (d > 1f)
                        {
                            Vector2 toPlayer = pl.Center - center;
                            toPlayer.Normalize();
                            r.DotSum += Vector2.Dot(v, toPlayer);
                            r.DotSamples++;
                        }

                        // 瞬移：AI 自己直接挪了 position（>64px）而速度又不大
                        float aiMove = Vector2.Distance(shadow.position, posBefore);
                        if (aiMove > 64f && sp < 8f)
                        {
                            r.TeleportTicks++;
                            r.LastTeleportTick = t;
                        }

                        if (!shadow.active)
                        {
                            r.WentInactive = true;
                            r.InactiveTick = t;
                            break;
                        }

                        shadow.oldPosition = posBefore;
                        shadow.position = posBefore + v;
                    }
                }
                finally
                {
                    Simulating = false;   // ★ 先落旗，后面的收尾不受任何钩子影响
                }
            }
            catch (Exception ex)
            {
                Simulating = false;
                r.Error = "模拟准备/执行异常: " + ex.GetType().Name + ": " + ex.Message;
            }

            try
            {
                r.End = shadow != null ? shadow.position : startPos;
                r.FinalDist = shadow != null ? Vector2.Distance(shadow.Center, pl.Center) : r.InitialDist;
                uint eInext;
                int[] eSeed;
                if (SnapshotRand(out eInext, out eSeed))
                {
                    r.RandInextEnd = eInext;
                    r.RandSeedEnd = eSeed;
                    r.HaveRandEnd = true;
                }
            }
            catch (Exception ex)
            {
                if (r.Error == null) r.Error = "记录结果异常: " + ex.Message;
            }

            r.HitsProj = _hitProj - hProj;
            r.HitsNpc = _hitNpc - hNpc;
            r.HitsDust = _hitDust - hDust;
            r.HitsGore = _hitGore - hGore;
            r.HitsSound = _hitSound - hSound;
            r.HitsText = _hitText - hText;
            r.HitsShake = _hitShake - hShake;
            return r;
        }

        // ============================ 前置 / 工具 ============================

        private static bool Precheck(out string why)
        {
            why = null;
            try
            {
                if (Main.gameMenu) { why = "还在主菜单（不在世界里）"; return false; }
                if (Main.netMode != 0) { why = "联机模式 netMode=" + Main.netMode + "（只允许单人非联机）"; return false; }
                if (Main.dedServ) { why = "专用服务端（没有本地玩家）"; return false; }
                if (Main.tile == null) { why = "世界还没加载完（Main.tile == null）"; return false; }
                if (Main.player == null || Main.myPlayer < 0 || Main.myPlayer >= Main.player.Length)
                { why = "本地玩家索引无效"; return false; }
                Player pl = Main.player[Main.myPlayer];
                if (pl == null || !pl.active) { why = "本地玩家不在（active=false）"; return false; }
                if (Main.npc == null || Main.npc.Length < 4) { why = "Main.npc 不可用"; return false; }
                if (Main.projectile == null || Main.projectile.Length < 4) { why = "Main.projectile 不可用"; return false; }
                if (Main.dust == null || Main.dust.Length < 4) { why = "Main.dust 不可用"; return false; }
                if (Main.gore == null || Main.gore.Length < 4) { why = "Main.gore 不可用"; return false; }
                if (Main.rand == null) { why = "Main.rand 为 null"; return false; }
                return true;
            }
            catch (Exception e)
            {
                why = "检查前置时异常: " + e.Message;
                return false;
            }
        }

        private static int FindFreeNpcSlot()
        {
            try
            {
                for (int i = 0; i < Main.npc.Length - 1; i++)   // 最后一格留给划痕对象
                {
                    NPC n = Main.npc[i];
                    if (n != null && !n.active) return i;
                }
            }
            catch { }
            return -1;
        }

        private static Vector2 ShadowCenter(Vector2 pos, int width, int height)
        {
            return new Vector2(pos.X + width * 0.5f, pos.Y + height * 0.5f);
        }

        /// <summary>选影子位置：玩家同一行水平偏移 ShadowTiles 格，世界不够宽就钳到边界（日志会写实际距离）。</summary>
        private static Vector2 PickShadowPosition(Player pl, NPC shadow, int ptileX, int ptileY)
        {
            int dir = ptileX < Main.maxTilesX / 2 ? 1 : -1;
            int tx = ptileX + dir * ShadowTiles;
            int margin = 20;
            if (tx < margin) tx = margin;
            if (tx > Main.maxTilesX - margin) tx = Main.maxTilesX - margin;

            int ty = ptileY;
            if (ty < 80) ty = 80;
            if (ty > Main.maxTilesY - 80) ty = Main.maxTilesY - 80;

            // 影子中心放在该格中心，再按实体尺寸反推左上角
            float cx = tx * 16f + 8f;
            float cy = ty * 16f + 8f;
            return new Vector2(cx - shadow.width * 0.5f, cy - shadow.height * 0.5f);
        }

        // ---------------------------- 日志 ----------------------------

        private static void LogTrace(SimRun r)
        {
            if (r == null || r.Ticks <= 0) return;
            try
            {
                for (int t = 0; t < r.Ticks; t++)
                {
                    bool show = (t == 0) || (t == r.Ticks - 1) || (t % TraceEvery == 0);
                    if (!show) continue;
                    Bootstrap.Log(Tag + string.Format(
                        "A: 轨迹 t{0}: pos=({1:F1},{2:F1}) vel=({3:F2},{4:F2}) ai=[{5:F2},{6:F2},{7:F2},{8:F2}] 距玩家={9:F1}格",
                        t, r.Pos[t].X, r.Pos[t].Y, r.Vel[t].X, r.Vel[t].Y,
                        r.Ai0[t], r.Ai1[t], r.Ai2[t], r.Ai3[t], r.Dist[t] / 16f));
                }
            }
            catch (Exception e)
            {
                Bootstrap.Log(Tag + "A: 轨迹输出异常: " + e.Message);
            }
        }

        private static void LogVerdict(string section, List<string> fails, string passNote)
        {
            if (fails.Count == 0)
                Bootstrap.Log(Tag + section + ": PASS（" + passNote + "）");
            else
                Bootstrap.Log(Tag + section + ": FAIL（" + Join(fails, "；") + "）");
        }

        private static string Join(List<string> items, string sep)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < items.Count; i++)
            {
                if (i > 0) sb.Append(sep);
                sb.Append(items[i]);
            }
            return sb.ToString();
        }

        // ---------------------------- 逐比特比较 ----------------------------

        private static int Bits(float f)
        {
            return BitConverter.ToInt32(BitConverter.GetBytes(f), 0);
        }

        private static bool SameBits(float a, float b)
        {
            return Bits(a) == Bits(b);
        }

        private static bool SameVec(Vector2 a, Vector2 b)
        {
            return SameBits(a.X, b.X) && SameBits(a.Y, b.Y);
        }

        private static string FmtVec(Vector2 v)
        {
            return string.Format(CultureInfo.InvariantCulture, "({0:F3},{1:F3})", v.X, v.Y);
        }

        /// <summary>逐 tick 逐比特比较两遍轨迹；返回 null = 完全一致，否则返回第一个分歧点。</summary>
        private static string CompareTrace(SimRun a, SimRun b, out int sameTicks)
        {
            sameTicks = 0;
            if (a == null || b == null) return "有一遍没跑成";
            if (a.Ticks != b.Ticks) return "tick 数不同（" + a.Ticks + " vs " + b.Ticks + "）";
            for (int t = 0; t < a.Ticks; t++)
            {
                if (!SameVec(a.Pos[t], b.Pos[t]))
                    return "第 " + t + " tick pos " + FmtVec(a.Pos[t]) + " vs " + FmtVec(b.Pos[t]);
                if (!SameVec(a.Vel[t], b.Vel[t]))
                    return "第 " + t + " tick vel " + FmtVec(a.Vel[t]) + " vs " + FmtVec(b.Vel[t]);
                if (!SameBits(a.Ai0[t], b.Ai0[t]))
                    return "第 " + t + " tick ai[0] " + a.Ai0[t].ToString("F4", CultureInfo.InvariantCulture)
                        + " vs " + b.Ai0[t].ToString("F4", CultureInfo.InvariantCulture);
                if (!SameBits(a.Ai1[t], b.Ai1[t]))
                    return "第 " + t + " tick ai[1] " + a.Ai1[t].ToString("F4", CultureInfo.InvariantCulture)
                        + " vs " + b.Ai1[t].ToString("F4", CultureInfo.InvariantCulture);
                if (!SameBits(a.Ai2[t], b.Ai2[t]))
                    return "第 " + t + " tick ai[2] " + a.Ai2[t].ToString("F4", CultureInfo.InvariantCulture)
                        + " vs " + b.Ai2[t].ToString("F4", CultureInfo.InvariantCulture);
                if (!SameBits(a.Ai3[t], b.Ai3[t]))
                    return "第 " + t + " tick ai[3] " + a.Ai3[t].ToString("F4", CultureInfo.InvariantCulture)
                        + " vs " + b.Ai3[t].ToString("F4", CultureInfo.InvariantCulture);
                if (!SameBits(a.Rot[t], b.Rot[t]))
                    return "第 " + t + " tick rotation " + a.Rot[t].ToString("F4", CultureInfo.InvariantCulture)
                        + " vs " + b.Rot[t].ToString("F4", CultureInfo.InvariantCulture);
                sameTicks++;
            }
            return null;
        }

        private static bool AiChanged(SimRun r)
        {
            if (r == null || r.Ticks <= 0) return false;
            for (int t = 0; t < r.Ticks; t++)
            {
                if (!SameBits(r.Ai0[t], r.AiInitial0)) return true;
                if (!SameBits(r.Ai1[t], r.AiInitial1)) return true;
                if (!SameBits(r.Ai2[t], r.AiInitial2)) return true;
                if (!SameBits(r.Ai3[t], r.AiInitial3)) return true;
            }
            return false;
        }

        private static bool RandStateChanged(uint i0, int[] s0, uint i1, int[] s1)
        {
            if (i0 != i1) return true;
            return !SeedEqual(s0, s1);
        }

        private static string RandTag(uint inext, int[] seed)
        {
            if (seed == null) return "inext=" + inext + " seed=null";
            return string.Format(CultureInfo.InvariantCulture, "inext={0} seedHash=0x{1}",
                inext, SeedHash(seed).ToString("X16", CultureInfo.InvariantCulture));
        }

        // ---------------------------- 计数 ----------------------------

        private static int CountProjectiles()
        {
            int n = 0;
            Projectile[] a = Main.projectile;
            if (a == null) return 0;
            for (int i = 0; i < a.Length; i++)
            {
                Projectile p = a[i];
                if (p != null && p.active) n++;
            }
            return n;
        }

        private static int CountNpcs()
        {
            int n = 0;
            NPC[] a = Main.npc;
            if (a == null) return 0;
            for (int i = 0; i < a.Length; i++)
            {
                NPC p = a[i];
                if (p != null && p.active) n++;
            }
            return n;
        }

        private static int CountDusts()
        {
            int n = 0;
            Dust[] a = Main.dust;
            if (a == null) return 0;
            for (int i = 0; i < a.Length; i++)
            {
                Dust p = a[i];
                if (p != null && p.active) n++;
            }
            return n;
        }

        private static int CountGores()
        {
            int n = 0;
            Gore[] a = Main.gore;
            if (a == null) return 0;
            for (int i = 0; i < a.Length; i++)
            {
                Gore p = a[i];
                if (p != null && p.active) n++;
            }
            return n;
        }

        // ---------------------------- 快照 / 清理 ----------------------------

        private static bool[] SnapshotActiveNpcs()
        {
            try
            {
                bool[] r = new bool[Main.npc.Length];
                for (int i = 0; i < r.Length; i++) { NPC n = Main.npc[i]; r[i] = n != null && n.active; }
                return r;
            }
            catch { return null; }
        }

        private static bool[] SnapshotActiveProjectiles()
        {
            try
            {
                bool[] r = new bool[Main.projectile.Length];
                for (int i = 0; i < r.Length; i++) { Projectile n = Main.projectile[i]; r[i] = n != null && n.active; }
                return r;
            }
            catch { return null; }
        }

        private static bool[] SnapshotActiveDusts()
        {
            try
            {
                bool[] r = new bool[Main.dust.Length];
                for (int i = 0; i < r.Length; i++) { Dust n = Main.dust[i]; r[i] = n != null && n.active; }
                return r;
            }
            catch { return null; }
        }

        private static bool[] SnapshotActiveGores()
        {
            try
            {
                bool[] r = new bool[Main.gore.Length];
                for (int i = 0; i < r.Length; i++) { Gore n = Main.gore[i]; r[i] = n != null && n.active; }
                return r;
            }
            catch { return null; }
        }

        private static int CleanupNewNpcs(bool[] was)
        {
            int n = 0;
            try
            {
                for (int i = 0; i < Main.npc.Length && i < was.Length; i++)
                {
                    NPC a = Main.npc[i];
                    if (a != null && a.active && !was[i]) { a.active = false; n++; }
                }
            }
            catch { }
            return n;
        }

        private static int CleanupNewProjectiles(bool[] was)
        {
            int n = 0;
            try
            {
                for (int i = 0; i < Main.projectile.Length && i < was.Length; i++)
                {
                    Projectile a = Main.projectile[i];
                    if (a != null && a.active && !was[i]) { a.active = false; n++; }
                }
            }
            catch { }
            return n;
        }

        private static int CleanupNewDusts(bool[] was)
        {
            int n = 0;
            try
            {
                for (int i = 0; i < Main.dust.Length && i < was.Length; i++)
                {
                    Dust a = Main.dust[i];
                    if (a != null && a.active && !was[i]) { a.active = false; n++; }
                }
            }
            catch { }
            return n;
        }

        private static int CleanupNewGores(bool[] was)
        {
            int n = 0;
            try
            {
                for (int i = 0; i < Main.gore.Length && i < was.Length; i++)
                {
                    Gore a = Main.gore[i];
                    if (a != null && a.active && !was[i]) { a.active = false; n++; }
                }
            }
            catch { }
            return n;
        }

        // ---------------------------- tile 哈希 ----------------------------

        private static void RegionBounds(int cx, int cy, int w, int h,
            out int x0, out int y0, out int x1, out int y1)
        {
            x0 = cx - w / 2;
            y0 = cy - h / 2;
            x1 = x0 + w - 1;
            y1 = y0 + h - 1;

            if (x0 < 1) { x1 += 1 - x0; x0 = 1; }
            if (y0 < 1) { y1 += 1 - y0; y0 = 1; }
            if (x1 > Main.maxTilesX - 2) { x0 -= x1 - (Main.maxTilesX - 2); x1 = Main.maxTilesX - 2; }
            if (y1 > Main.maxTilesY - 2) { y0 -= y1 - (Main.maxTilesY - 2); y1 = Main.maxTilesY - 2; }
            if (x0 < 1) x0 = 1;
            if (y0 < 1) y0 = 1;
            if (x1 < x0) x1 = x0;
            if (y1 < y0) y1 = y0;
        }

        private static ulong HashTiles(int x0, int y0, int x1, int y1)
        {
            ulong h = 14695981039346656037UL;   // FNV-1a offset basis
            try
            {
                Tile[,] tiles = Main.tile;
                if (tiles == null) return 0;
                for (int y = y0; y <= y1; y++)
                {
                    for (int x = x0; x <= x1; x++)
                    {
                        Tile t = tiles[x, y];
                        if (t == null) { h = Mix(h, -1); continue; }
                        h = Mix(h, t.active() ? 1 : 0);
                        h = Mix(h, t.type);
                        h = Mix(h, t.wall);
                        h = Mix(h, t.liquid);
                        h = Mix(h, t.sTileHeader);
                        h = Mix(h, t.bTileHeader);
                        h = Mix(h, t.bTileHeader2);
                        h = Mix(h, t.bTileHeader3);
                        h = Mix(h, t.frameX);
                        h = Mix(h, t.frameY);
                    }
                }
            }
            catch { return 0; }
            return h;
        }

        private static ulong Mix(ulong h, int v)
        {
            unchecked
            {
                h ^= (ulong)(uint)v;
                h *= 1099511628211UL;
            }
            return h;
        }

        // ---------------------------- Main.rand 快照 ----------------------------

        private static bool SnapshotRand(out uint inext, out int[] seed)
        {
            inext = 0;
            seed = null;
            try
            {
                if (Main.rand == null) return false;
                if (!_randFieldsChecked)
                {
                    _randFieldsChecked = true;
                    Type t = Main.rand.GetType();
                    _fInext = t.GetField("inext", BindingFlags.Instance | BindingFlags.NonPublic);
                    _fSeed = t.GetField("SeedArray", BindingFlags.Instance | BindingFlags.NonPublic);
                    if (_fInext == null || _fSeed == null)
                        Bootstrap.Log(Tag + "Main.rand: 反射找不到字段 inext/SeedArray（类型 "
                            + t.FullName + "），无法快照");
                }
                if (_fInext == null || _fSeed == null) return false;

                object oi = _fInext.GetValue(Main.rand);
                object os = _fSeed.GetValue(Main.rand);
                if (oi == null || os == null) return false;
                inext = (uint)oi;
                int[] arr = (int[])os;
                seed = (int[])arr.Clone();
                return true;
            }
            catch (Exception e)
            {
                Bootstrap.Log(Tag + "Main.rand: 快照异常 " + e.Message);
                return false;
            }
        }

        private static bool RestoreRand(uint inext, int[] seed)
        {
            try
            {
                if (_fInext == null || _fSeed == null || Main.rand == null || seed == null) return false;
                _fInext.SetValue(Main.rand, inext);
                _fSeed.SetValue(Main.rand, (int[])seed.Clone());
                return true;
            }
            catch (Exception e)
            {
                Bootstrap.Log(Tag + "Main.rand: 还原异常 " + e.Message);
                return false;
            }
        }

        private static bool SeedEqual(int[] a, int[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        private static ulong SeedHash(int[] seed)
        {
            ulong h = 14695981039346656037UL;
            if (seed == null) return 0;
            for (int i = 0; i < seed.Length; i++) h = Mix(h, seed[i]);
            return h;
        }

        private static void DiffInt(List<string> fails, string name, int before, int now)
        {
            if (before == now)
            {
                Bootstrap.Log(Tag + "对比: " + name + " " + before + "→" + now + " 一致 ✓");
            }
            else
            {
                int d = now - before;
                fails.Add(name + " " + before + "→" + now + "（" + (d > 0 ? "+" : "") + d + "）");
                Bootstrap.Log(Tag + "对比: " + name + " " + before + "→" + now + " 不一致 ✗");
            }
        }

        // ============================ 划痕槽位 ============================

        private static bool SetupScratch(out string err)
        {
            err = null;
            try
            {
                int ni = Main.npc.Length - 1;
                _savedScratchNpc = Main.npc[ni];
                Main.npc[ni] = new NPC();
                _scratchNpc = ni;

                int pi = Main.projectile.Length - 1;
                _savedScratchProj = Main.projectile[pi];
                Main.projectile[pi] = new Projectile();
                _scratchProj = pi;

                int di = Main.dust.Length - 1;
                _savedScratchDust = Main.dust[di];
                _scratchDustObj = new Dust();
                Main.dust[di] = _scratchDustObj;
                _scratchDust = di;

                int gi = Main.gore.Length - 1;
                _savedScratchGore = Main.gore[gi];
                _scratchGoreObj = new Gore();
                Main.gore[gi] = _scratchGoreObj;
                _scratchGore = gi;
                return true;
            }
            catch (Exception e)
            {
                err = e.Message;
                return false;
            }
        }

        /// <summary>每一遍模拟前把划痕槽换成全新对象（保留原始槽对象给 RestoreScratch 用）。</summary>
        private static void ResetScratchContents()
        {
            try
            {
                if (_scratchNpc >= 0) Main.npc[_scratchNpc] = new NPC();
                if (_scratchProj >= 0) Main.projectile[_scratchProj] = new Projectile();
                if (_scratchDust >= 0)
                {
                    _scratchDustObj = new Dust();
                    Main.dust[_scratchDust] = _scratchDustObj;
                }
                if (_scratchGore >= 0)
                {
                    _scratchGoreObj = new Gore();
                    Main.gore[_scratchGore] = _scratchGoreObj;
                }
            }
            catch (Exception e)
            {
                Bootstrap.Log(Tag + "划痕槽位重置异常: " + e.Message);
            }
        }

        private static void RestoreScratch()
        {
            try
            {
                if (_scratchNpc >= 0) Main.npc[_scratchNpc] = _savedScratchNpc != null ? _savedScratchNpc : new NPC();
                if (_scratchProj >= 0) Main.projectile[_scratchProj] = _savedScratchProj != null ? _savedScratchProj : new Projectile();
                if (_scratchDust >= 0) Main.dust[_scratchDust] = _savedScratchDust != null ? _savedScratchDust : new Dust();
                if (_scratchGore >= 0) Main.gore[_scratchGore] = _savedScratchGore != null ? _savedScratchGore : new Gore();
            }
            catch (Exception e)
            {
                Bootstrap.Log(Tag + "划痕槽位还原异常: " + e.Message);
            }
            finally
            {
                _scratchNpc = _scratchProj = _scratchDust = _scratchGore = -1;
            }
        }

        // ============================ 抑制钩子（Simulating 时直接 return false） ============================

        // 说明：这些方法**没有** [HarmonyPatch] 属性 —— 只在 Init() 里显式挂载。
        // 参数：int 返回值一律把 __result 指到划痕槽；实体对象返回（Dust/Gore）返回划痕实例；
        //       void / 返回实例的音效重载直接跳过（跳过时引用类型返回 null）。

        private static bool Prefix_BlockProjectile(ref int __result)
        {
            if (!Simulating) return true;
            _hitProj++;
            __result = ScratchIndex(Main.projectile == null ? 0 : Main.projectile.Length, _scratchProj);
            return false;
        }

        private static bool Prefix_BlockNpc(ref int __result)
        {
            if (!Simulating) return true;
            _hitNpc++;
            __result = ScratchIndex(Main.npc == null ? 0 : Main.npc.Length, _scratchNpc);
            return false;
        }

        private static bool Prefix_BlockDustInt(ref int __result)
        {
            if (!Simulating) return true;
            _hitDust++;
            __result = ScratchIndex(Main.dust == null ? 0 : Main.dust.Length, _scratchDust);
            return false;
        }

        private static bool Prefix_BlockDustObject(ref Dust __result)
        {
            if (!Simulating) return true;
            _hitDust++;
            if (_scratchDustObj == null) _scratchDustObj = new Dust();
            __result = _scratchDustObj;
            return false;
        }

        private static bool Prefix_BlockGoreInt(ref int __result)
        {
            if (!Simulating) return true;
            _hitGore++;
            __result = ScratchIndex(Main.gore == null ? 0 : Main.gore.Length, _scratchGore);
            return false;
        }

        private static bool Prefix_BlockGoreObject(ref Gore __result)
        {
            if (!Simulating) return true;
            _hitGore++;
            if (_scratchGoreObj == null) _scratchGoreObj = new Gore();
            __result = _scratchGoreObj;
            return false;
        }

        private static bool Prefix_BlockSound()
        {
            if (!Simulating) return true;
            _hitSound++;
            return false;
        }

        private static bool Prefix_BlockText()
        {
            if (!Simulating) return true;
            _hitText++;
            return false;
        }

        private static bool Prefix_BlockShake()
        {
            if (!Simulating) return true;
            _hitShake++;
            return false;
        }

        // ---------- Tier 0 补齐：PathPrefetch 27 个钩子点里 spike 原来没拦的 18 个（23 个重载） ----------
        //
        // 这些都不是"画蛇添足"：影子 AI 跑起来以后，它们全都会改真实世界或真实玩家状态。
        //   Projectile.Kill      —— 影子把自己/别人的弹幕杀掉（会改 Main.projectile 的真实条目）
        //   NPC.PopAllAttached…  —— 拆掉附属弹幕并结算伤害
        //   Lighting.AddLight ×5 —— 往光照缓冲里加光（视觉副作用，会漏光到真实世界）
        //   CombatText.NewText×2 —— 战斗文字数字（"1234" 飘字）
        //   NetMessage.SendData  —— 网络包
        //   WorldGen.KillTile    —— 真的挖掉方块（最危险的一条）
        //   WorldGen.PlaceTile   —— 真的放上方块
        //   ParticleOrchestrator ×4 —— 粒子特效
        //   ChatHelper ×4        —— 聊天栏/Boss 消息
        //   Player.AddBuff       —— 给真实玩家上 buff（最危险的一条）
        //   Item.NewItem ×2      —— 真的掉道具（#27 的重定向：1.4.6.2 没有 NewItem_Inner）

        private static bool Prefix_BlockKillProjectile()
        {
            if (!Simulating) return true;
            _hitKill++;
            return false;
        }

        private static bool Prefix_BlockPopAttached()
        {
            if (!Simulating) return true;
            _hitKill++;
            return false;
        }

        private static bool Prefix_BlockLight()
        {
            if (!Simulating) return true;
            _hitLight++;
            return false;
        }

        /// <summary>CombatText.NewText 返回 int（飘字下标）→ 指到 0，不建任何对象。</summary>
        private static bool Prefix_BlockCombatText(ref int __result)
        {
            if (!Simulating) return true;
            _hitCombat++;
            __result = 0;
            return false;
        }

        private static bool Prefix_BlockNetMessage()
        {
            if (!Simulating) return true;
            _hitNet++;
            return false;
        }

        private static bool Prefix_BlockWorldEdit()
        {
            if (!Simulating) return true;
            _hitWorld++;
            return false;
        }

        /// <summary>WorldGen.PlaceTile 返回 bool → 返回 false（"没放成"），世界不动。</summary>
        private static bool Prefix_BlockPlaceTile(ref bool __result)
        {
            if (!Simulating) return true;
            _hitWorld++;
            __result = false;
            return false;
        }

        private static bool Prefix_BlockParticle()
        {
            if (!Simulating) return true;
            _hitParticle++;
            return false;
        }

        private static bool Prefix_BlockChat()
        {
            if (!Simulating) return true;
            _hitChat++;
            return false;
        }

        private static bool Prefix_BlockBuff()
        {
            if (!Simulating) return true;
            _hitBuff++;
            return false;
        }

        /// <summary>
        /// Item.NewItem 返回 int（Main.item 的下标）→ 指到划痕 WorldItem 槽（数组最后一格）。
        /// 1.4.6.2 的 Main.item 是 WorldItem[]，编译引用 1.4.5.8 是 Item[]，所以整段走反射。
        /// </summary>
        private static bool Prefix_BlockItemNewItem(ref int __result)
        {
            if (!Simulating) return true;
            _hitItem++;
            __result = ItemScratchIndex();
            return false;
        }

        /// <summary>
        /// 原版 Main.DoUpdate_F9_ToggleLighting 响应 Shift+F9（切光照模式）。
        /// 我们的热键 Ctrl+Shift+F9 会顺带触发它，所以按住 Ctrl 时压住原版分支。
        /// 不加这个钩子的话，每按一次实验热键就会切换一次光照模式（纯视觉）。
        /// </summary>
        private static bool Prefix_F9Gate()
        {
            try
            {
                KeyboardState ks = Main.keyState;
                bool ctrl = ks.IsKeyDown(Keys.LeftControl) || ks.IsKeyDown(Keys.RightControl);
                if (!ctrl) return true;
                bool shift = ks.IsKeyDown(Keys.LeftShift) || ks.IsKeyDown(Keys.RightShift);
                if (!shift) return true;
                if (ks.IsKeyDown(Keys.F9)) return false;
            }
            catch { }
            return true;
        }

        private static int ScratchIndex(int length, int preferred)
        {
            if (preferred >= 0 && length > 0 && preferred < length) return preferred;
            return length > 0 ? length - 1 : 0;
        }

        /// <summary>
        /// Main.item 的划痕下标：优先用 BossPathPredict 准备好的那一格（WorldItem 实例已就位），
        /// 否则退回"数组最后一格"。Main.item 的元素类型在 1.4.5.8/1.4.6.2 之间变过，只能反射。
        /// </summary>
        private static int ItemScratchIndex()
        {
            try
            {
                if (_scratchItemIndex < 0) SetupItemScratch();   // spike 的 F9 路径没有预先准备，这里自愈
                if (_scratchItemIndex >= 0) return _scratchItemIndex;
                if (_fMainItem == null)
                    _fMainItem = typeof(Main).GetField("item", BindingFlags.Public | BindingFlags.Static);
                if (_fMainItem == null) return 0;
                Array arr = _fMainItem.GetValue(null) as Array;
                if (arr != null && arr.Length > 0) return arr.Length - 1;
            }
            catch { }
            return 0;
        }

        // ============================ 挂载 ============================

        private static void InstallPatches()
        {
            _harmony = new Harmony("com.projectionmod.terraria.pathspike");

            PatchGroup(typeof(Projectile), "NewProjectile", "Prefix_BlockProjectile", "Projectile.NewProjectile", true);
            PatchGroup(typeof(NPC), "NewNPC", "Prefix_BlockNpc", "NPC.NewNPC", true);
            PatchGroup(typeof(Dust), "NewDust", "Prefix_BlockDustInt", "Dust.NewDust", true);
            PatchGroup(typeof(Dust), "NewDustDirect", "Prefix_BlockDustObject", "Dust.NewDustDirect", true);
            PatchGroup(typeof(Dust), "NewDustPerfect", "Prefix_BlockDustObject", "Dust.NewDustPerfect", true);
            PatchGroup(typeof(Gore), "NewGore", "Prefix_BlockGoreInt", "Gore.NewGore", true);
            PatchGroup(typeof(Gore), "NewGoreDirect", "Prefix_BlockGoreObject", "Gore.NewGoreDirect", true);
            PatchGroup(typeof(Gore), "NewGorePerfect", "Prefix_BlockGoreObject", "Gore.NewGorePerfect", true);
            PatchGroup(typeof(Terraria.Audio.SoundEngine), "PlaySound", "Prefix_BlockSound", "SoundEngine.PlaySound", true);
            PatchGroup(typeof(Main), "NewText", "Prefix_BlockText", "Main.NewText", true);
            PatchGroup(typeof(Main), "NewTextMultiline", "Prefix_BlockText", "Main.NewTextMultiline", true);

            // 屏幕震动：1.4 的震动全部走 CameraModifierStack.Add(ICameraModifier)；
            // 类型用反射拿，避免编译期依赖（1.4.5.8 引用里也有，但少一个硬引用少一份风险）。
            Type cms = typeof(Main).Assembly.GetType(
                "Terraria.Graphics.CameraModifiers.CameraModifierStack", false);
            PatchGroup(cms, "Add", "Prefix_BlockShake", "CameraModifierStack.Add", false);

            // ================= Tier 0：补齐 27 个钩子点里剩下的 18 个（23 个重载；18 → 41）=================
            // 编号对应 notes/pathprefetch-port-analysis.md 第 6 节的 27 项清单。
            PatchGroup(typeof(Projectile), "Kill", "Prefix_BlockKillProjectile",
                "#2 Projectile.Kill", true);
            PatchGroup(typeof(NPC), "PopAllAttachedProjectilesAndTakeDamageForThem", "Prefix_BlockPopAttached",
                "#4 NPC.PopAllAttachedProjectiles", true);
            PatchGroup(typeof(Lighting), "AddLight", "Prefix_BlockLight",
                "#9/#10 Lighting.AddLight(含 3 个 Vector2 重载)", true);
            PatchGroup(typeof(CombatText), "NewText", "Prefix_BlockCombatText",
                "#11 CombatText.NewText(含 int 重载)", true);
            PatchGroup(typeof(NetMessage), "SendData", "Prefix_BlockNetMessage",
                "#14 NetMessage.SendData", true);
            PatchGroup(typeof(WorldGen), "KillTile", "Prefix_BlockWorldEdit",
                "#15 WorldGen.KillTile", true);
            PatchGroup(typeof(WorldGen), "PlaceTile", "Prefix_BlockPlaceTile",
                "#16 WorldGen.PlaceTile", true);

            // 粒子编排：类型在 1.4.6.2 是 Terraria.GameContent.Drawing.ParticleOrchestrator
            Type po = typeof(Main).Assembly.GetType(
                "Terraria.GameContent.Drawing.ParticleOrchestrator", false);
            PatchGroup(po, "RequestParticleSpawn", "Prefix_BlockParticle",
                "#18 ParticleOrchestrator.RequestParticleSpawn", true);
            PatchGroup(po, "SpawnParticlesDirect", "Prefix_BlockParticle",
                "#19 ParticleOrchestrator.SpawnParticlesDirect", true);
            PatchGroup(po, "BroadcastParticleSpawn", "Prefix_BlockParticle",
                "#20 ParticleOrchestrator.BroadcastParticleSpawn", true);
            PatchGroup(po, "BroadcastOrRequestParticleSpawn", "Prefix_BlockParticle",
                "#21 ParticleOrchestrator.BroadcastOrRequestParticleSpawn", true);

            Type chat = typeof(Main).Assembly.GetType("Terraria.Chat.ChatHelper", false);
            PatchGroup(chat, "DisplayMessage", "Prefix_BlockChat", "#22 ChatHelper.DisplayMessage", true);
            PatchGroup(chat, "BroadcastChatMessageAs", "Prefix_BlockChat",
                "#23 ChatHelper.BroadcastChatMessageAs", true);
            PatchGroup(chat, "SendChatMessageToClientAs", "Prefix_BlockChat",
                "#24 ChatHelper.SendChatMessageToClientAs", true);
            PatchGroup(chat, "DisplayMessageOnClient", "Prefix_BlockChat",
                "#25 ChatHelper.DisplayMessageOnClient", true);

            PatchGroup(typeof(Player), "AddBuff", "Prefix_BlockBuff", "#26 Player.AddBuff", true);
            // #27：1.4.6.2 没有 Item.NewItem_Inner，改拦 Item.NewItem 的两个重载
            PatchGroup(typeof(Item), "NewItem", "Prefix_BlockItemNewItem", "#27 Item.NewItem(重定向)", true);

            // 原版 Shift+F9 光照切换：只在按住 Ctrl 时压住（见 Prefix_F9Gate 注释）
            MethodInfo f9 = typeof(Main).GetMethod("DoUpdate_F9_ToggleLighting",
                BindingFlags.Static | BindingFlags.NonPublic);
            if (f9 == null)
            {
                Bootstrap.Log(Tag + "钩子缺失: Main.DoUpdate_F9_ToggleLighting（1.4.6.2 找不到，"
                    + "Ctrl+Shift+F9 会顺带切换光照模式，属可接受视觉副作用）");
            }
            else
            {
                try
                {
                    _harmony.Patch(f9, prefix: new HarmonyMethod(typeof(PathSpike).GetMethod(
                        "Prefix_F9Gate", BindingFlags.Static | BindingFlags.NonPublic)));
                    _tried++;
                    _patched++;
                    _hookSummary.Append("Main.DoUpdate_F9_ToggleLighting 1/1; ");
                }
                catch (Exception e)
                {
                    Bootstrap.Log(Tag + "钩子挂载失败 Main.DoUpdate_F9_ToggleLighting: " + e.Message);
                }
            }

            // 1.4.6.2 里 Main.PlaySound 已经不存在（官方在 1.4.4 移除，改 SoundEngine.PlaySound）——记录在案
            MethodInfo[] legacy = typeof(Main).GetMethods(BindingFlags.Public | BindingFlags.NonPublic |
                BindingFlags.Static | BindingFlags.Instance);
            int legacyCount = 0;
            for (int i = 0; i < legacy.Length; i++) if (legacy[i].Name == "PlaySound") legacyCount++;
            if (legacyCount == 0)
                Bootstrap.Log(Tag + "钩子说明: Main.PlaySound 在 1.4.6.2 已移除（0 个重载）→ 音效由 "
                    + "SoundEngine.PlaySound 覆盖，无需再拦");
            else
                Bootstrap.Log(Tag + "钩子说明: Main.PlaySound 仍有 " + legacyCount
                    + " 个重载，但本 spike 未拦（1.4.6.2 反编译里 AI 不调用它）");
        }

        private static void PatchGroup(Type type, string methodName, string prefixName, string label, bool logZero)
        {
            if (type == null)
            {
                Bootstrap.Log(Tag + "钩子缺失: " + label + "（类型找不到）");
                _hookSummary.Append(label).Append(" 类型缺失; ");
                return;
            }
            MethodInfo prefix = typeof(PathSpike).GetMethod(prefixName, BindingFlags.Static | BindingFlags.NonPublic);
            if (prefix == null)
            {
                Bootstrap.Log(Tag + "钩子缺失: " + label + "（补丁方法 " + prefixName + " 不存在）");
                _hookSummary.Append(label).Append(" 无前缀; ");
                return;
            }

            MethodInfo[] all = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic |
                BindingFlags.Static | BindingFlags.Instance);
            int found = 0, ok = 0;
            for (int i = 0; i < all.Length; i++)
            {
                MethodInfo m = all[i];
                if (m.Name != methodName || m.IsGenericMethodDefinition) continue;
                found++;
                try
                {
                    _harmony.Patch(m, prefix: new HarmonyMethod(prefix));
                    ok++;
                    Bootstrap.Log(Tag + "  已挂 " + Sig(m));
                }
                catch (Exception e)
                {
                    Bootstrap.Log(Tag + "  挂载失败 " + Sig(m) + " → " + e.Message);
                }
            }
            _tried += found;
            _patched += ok;
            _hookSummary.Append(label).Append(' ').Append(ok).Append('/').Append(found).Append("; ");
            if (found == 0 && logZero)
                Bootstrap.Log(Tag + "钩子缺失: " + label + "（0 个方法，该副作用无法拦截）");
            else if (ok < found)
                Bootstrap.Log(Tag + "钩子部分失败: " + label + " " + ok + "/" + found + "（见上）");
        }

        private static string Sig(MethodInfo m)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(m.DeclaringType == null ? "?" : m.DeclaringType.Name).Append('.').Append(m.Name).Append('(');
            ParameterInfo[] ps = m.GetParameters();
            for (int i = 0; i < ps.Length; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(ps[i].ParameterType.Name);
            }
            sb.Append(')');
            return sb.ToString();
        }
    }
}
