// PathSpike.cs —— 「影子 AI 沙盒」技术验证 spike（独立实验，**默认关闭**）
//
// 目的（不属于投影 mod 的功能，可随时整文件移除）：
//   克隆一个 Boss（NPC 4 克苏鲁之眼）→ 放进一个空 Main.npc 槽位 → 跑 60 个 tick 的
//   **真实 NPC.AI()** → 让世界状态零副作用。
//   参照 tModLoader 的 PathPrefetch（27 个 On_* 钩子 + Main.rand 快照）。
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
//      用反射快照/还原；还原后再读一次做校验。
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
    public static class PathSpike
    {
        // ============================ 常量 / 状态 ============================

        /// <summary>ProjectionMod.json 里的开关键（缺省 / 非法值 = 关闭）。</summary>
        public const string ConfigKey = "enablePathSpike";

        /// <summary>影子模拟的 tick 数。</summary>
        private const int SimTicks = 60;

        /// <summary>日志里打印前多少个位置。</summary>
        private const int TraceTicks = 10;

        /// <summary>影子 NPC 类型：4 = 克苏鲁之眼（Eye of Cthulhu，aiStyle 4）。</summary>
        private const int ShadowType = 4;

        private const string Tag = "[PathSpike] ";

        /// <summary>模拟中标志 —— 所有抑制钩子第一行都看它；模拟结束立即置 false，绝不留手。</summary>
        public static volatile bool Simulating;

        /// <summary>配置是否开启（Init 时读一次）。</summary>
        public static bool Enabled { get; private set; }

        private static bool _installed;
        private static bool _done;          // 实验只跑一次
        private static bool _busy;          // 防重入
        private static bool _prevF9;
        private static Harmony _harmony;
        private static int _tried, _patched;
        private static readonly StringBuilder _hookSummary = new StringBuilder();

        // 每个族的拦截计数（模拟开始时清零，结束时打进日志；证明钩子真的被 AI 调用到了）
        private static int _hitProj, _hitNpc, _hitDust, _hitGore, _hitSound, _hitText, _hitShake;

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

        // ============================ 初始化（按配置注册） ============================

        /// <summary>
        /// 只在配置 enablePathSpike == true 时调用：挂抑制钩子。由 GameHooks 的懒加载在
        /// 游戏真正跑起来后的第一帧调用（和 DrawInterface/PlaceThing 钩子同一时机）。
        /// 默认关闭时这里什么都不挂，游戏行为与现在完全一致。
        /// </summary>
        public static void Init()
        {
            if (_installed) return;
            _installed = true;
            try
            {
                Enabled = ReadConfig();
                if (!Enabled)
                {
                    Bootstrap.Log(Tag + "未启用：ProjectionMod.json 里 " + ConfigKey +
                        " 不是 true（默认关闭，未挂任何钩子；改成 true 并重启游戏后生效）");
                    return;
                }

                InstallPatches();
                Bootstrap.Log(Tag + "已启用：钩子 " + _patched + "/" + _tried +
                    " 个重载挂载成功");
                Bootstrap.Log(Tag + "钩子清单: " + _hookSummary);
                Bootstrap.Log(Tag + "热键 Ctrl+Shift+F9 触发一次实验（只跑一次；原版 Shift+F9 的"
                    + "光照切换会在按住 Ctrl 时被压住，避免冲突）");
            }
            catch (Exception e)
            {
                Enabled = false;
                Bootstrap.Log(Tag + "初始化失败（已自动停用，不影响游戏）: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private static bool ReadConfig()
        {
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ProjectionMod.json");
                if (!File.Exists(path))
                {
                    Bootstrap.Log(Tag + "找不到 " + path + " → 关闭");
                    return false;
                }
                bool v;
                if (MultiplayerConfig.TryFindBool(File.ReadAllText(path), ConfigKey, out v)) return v;
                return false;
            }
            catch (Exception e)
            {
                Bootstrap.Log(Tag + "读配置失败 → 关闭: " + e.Message);
                return false;
            }
        }

        // ============================ 热键（Ctrl+Shift+F9，一次） ============================

        /// <summary>每帧由 Hotkeys.Tick 调用（在 Main.gameMenu 之后）。</summary>
        public static void HotkeyTick()
        {
            if (!Enabled || _done) return;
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
                Bootstrap.Log(Tag + "===== 影子 AI 沙盒实验开始（一次性 spike）=====");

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
                    "前置: 世界中=是 单人=是(netMode={0}, dedServ={1}) 玩家#{2} 位置格=({3},{4}) HP={5}/{6} 时间={7}",
                    Main.netMode, Main.dedServ, Main.myPlayer, ptileX, ptileY,
                    pl.statLife, pl.statLifeMax, Main.dayTime ? "白天(EoC 会走离场分支)" : "夜晚"));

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

                // ---------------- 2) Main.rand 快照 ----------------
                uint randInext;
                int[] randSeed;
                bool randSnapOk = SnapshotRand(out randInext, out randSeed);
                if (randSnapOk)
                    Bootstrap.Log(Tag + string.Format("Main.rand: 快照成功 inext={0} seedHash=0x{1}",
                        randInext, SeedHash(randSeed).ToString("X16", CultureInfo.InvariantCulture)));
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
                NPC shadow = null;
                int ticksRun = 0;
                string simError = null;
                int nanTicks = 0;
                Vector2 traceStart = Vector2.Zero, traceEnd = Vector2.Zero;
                float maxSpeed = 0f;

                bool randRestored = false;
                bool slotsRestored = false;
                int cleanedNpc = 0, cleanedProj = 0, cleanedDust = 0, cleanedGore = 0;
                int shadowRegionX0 = 0, shadowRegionY0 = 0, shadowRegionX1 = -1, shadowRegionY1 = -1;
                ulong baseHashShadow = 0;
                bool haveShadowHash = false;

                _hitProj = _hitNpc = _hitDust = _hitGore = _hitSound = _hitText = _hitShake = 0;

                try
                {
                    // ---------------- 5) 造影子 ----------------
                    shadow = new NPC();
                    shadow.SetDefaults(ShadowType, default(NPCSpawnParams));

                    Vector2 pos = PickShadowPosition(pl, shadow, ptileX, ptileY);
                    shadow.active = true;
                    shadow.whoAmI = slot;
                    shadow.position = pos;
                    shadow.oldPosition = pos;
                    shadow.velocity = Vector2.Zero;
                    shadow.target = -1;
                    shadow.netUpdate = false;
                    Main.npc[slot] = shadow;

                    float distTiles = Vector2.Distance(shadow.Center, pl.Center) / 16f;
                    Bootstrap.Log(Tag + string.Format(
                        "影子: NPC#{0}(克苏鲁之眼) 槽位={1} 格坐标=({2},{3}) 距玩家={4:F1} 格"
                        + " (目标≥3000；世界 {5}x{6}，越界会被钳制) aiStyle={7} life={8}/{9}",
                        ShadowType, slot, (int)(shadow.Center.X / 16f), (int)(shadow.Center.Y / 16f),
                        distTiles, Main.maxTilesX, Main.maxTilesY, shadow.aiStyle, shadow.life, shadow.lifeMax));

                    // 影子周围小区域哈希（基线；AI 只读世界，正常不会变）
                    int stx = (int)(shadow.Center.X / 16f), sty = (int)(shadow.Center.Y / 16f);
                    RegionBounds(stx, sty, 48, 48, out shadowRegionX0, out shadowRegionY0,
                        out shadowRegionX1, out shadowRegionY1);
                    baseHashShadow = HashTiles(shadowRegionX0, shadowRegionY0, shadowRegionX1, shadowRegionY1);
                    haveShadowHash = true;
                    Bootstrap.Log(Tag + string.Format(
                        "影子周围 {0}x{1} 格 ({2},{3})-({4},{5}) tile哈希=0x{6}",
                        shadowRegionX1 - shadowRegionX0 + 1, shadowRegionY1 - shadowRegionY0 + 1,
                        shadowRegionX0, shadowRegionY0, shadowRegionX1, shadowRegionY1,
                        baseHashShadow.ToString("X16", CultureInfo.InvariantCulture)));

                    // ---------------- 6) 跑 60 tick ----------------
                    Bootstrap.Log(Tag + "模拟开始: 60 tick，每 tick 调 真实 NPC.AI()，"
                        + "随后按原版 noTileCollide 分支做 position += velocity（让轨迹可读，不做 tile 碰撞）");
                    traceStart = shadow.position;
                    maxSpeed = 0f;

                    Simulating = true;
                    try
                    {
                        for (int t = 0; t < SimTicks; t++)
                        {
                            try
                            {
                                shadow.AI();
                            }
                            catch (Exception ex)
                            {
                                simError = "第 " + t + " tick 的 AI() 抛异常: "
                                    + ex.GetType().Name + ": " + ex.Message;
                                break;
                            }
                            ticksRun++;

                            if (!shadow.active)
                            {
                                Bootstrap.Log(Tag + "影子被 AI 置为 inactive（走了离场/死亡分支），第 "
                                    + t + " tick 提前结束模拟");
                                break;
                            }

                            if (float.IsNaN(shadow.position.X) || float.IsNaN(shadow.position.Y) ||
                                float.IsInfinity(shadow.position.X) || float.IsInfinity(shadow.position.Y))
                                nanTicks++;

                            float sp = shadow.velocity.Length();
                            if (sp > maxSpeed) maxSpeed = sp;

                            if (t < TraceTicks)
                            {
                                Bootstrap.Log(Tag + string.Format(
                                    "轨迹 t{0}: pos=({1:F1},{2:F1}) vel=({3:F2},{4:F2}) ai=[{5:F2},{6:F2},{7:F2},{8:F2}]",
                                    t, shadow.position.X, shadow.position.Y,
                                    shadow.velocity.X, shadow.velocity.Y,
                                    shadow.ai[0], shadow.ai[1], shadow.ai[2], shadow.ai[3]));
                            }

                            shadow.oldPosition = shadow.position;
                            shadow.position += shadow.velocity;
                        }
                    }
                    finally
                    {
                        Simulating = false;   // ★ 先落旗，下面的还原逻辑不受任何钩子影响
                    }
                    traceEnd = shadow.position;
                }
                catch (Exception ex)
                {
                    simError = "模拟阶段异常: " + ex.GetType().Name + ": " + ex.Message;
                }
                finally
                {
                    Simulating = false;

                    // ---------------- 7) 还原 ----------------
                    randRestored = RestoreRand(randInext, randSeed);
                    Bootstrap.Log(Tag + "还原: Main.rand=" + (randRestored ? "已还原" : "还原失败"));
                    if (randRestored && randSnapOk)
                    {
                        uint nowInext;
                        int[] nowSeed;
                        bool ok = SnapshotRand(out nowInext, out nowSeed);
                        bool same = ok && nowInext == randInext && SeedEqual(nowSeed, randSeed);
                        Bootstrap.Log(Tag + "还原: Main.rand 状态校验=" + (same ? "一致" : "不一致"));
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

                // ---------------- 8) 对比 ----------------
                int nowProj = CountProjectiles();
                int nowNpc = CountNpcs();
                int nowDust = CountDusts();
                int nowGore = CountGores();
                int nowHp = pl.statLife;

                ulong nowHashPlayer = HashTiles(px0, py0, px1, py1);
                ulong nowHashShadow = haveShadowHash
                    ? HashTiles(shadowRegionX0, shadowRegionY0, shadowRegionX1, shadowRegionY1) : 0;

                List<string> fails = new List<string>();

                DiffInt(fails, "projectile 活动数", baseProj, nowProj);
                DiffInt(fails, "npc 活动数", baseNpc, nowNpc);
                DiffInt(fails, "dust 活动数", baseDust, nowDust);
                DiffInt(fails, "gore 活动数", baseGore, nowGore);

                if (baseHashPlayer != nowHashPlayer)
                {
                    fails.Add("玩家周围 tile 哈希 0x" + baseHashPlayer.ToString("X16", CultureInfo.InvariantCulture)
                        + "→0x" + nowHashPlayer.ToString("X16", CultureInfo.InvariantCulture));
                    Bootstrap.Log(Tag + "对比: 玩家周围 tile 哈希 不一致 ✗");
                }
                else Bootstrap.Log(Tag + "对比: 玩家周围 tile 哈希 一致 ✓");

                if (haveShadowHash)
                {
                    if (baseHashShadow != nowHashShadow)
                    {
                        fails.Add("影子周围 tile 哈希 0x" + baseHashShadow.ToString("X16", CultureInfo.InvariantCulture)
                            + "→0x" + nowHashShadow.ToString("X16", CultureInfo.InvariantCulture));
                        Bootstrap.Log(Tag + "对比: 影子周围 tile 哈希 不一致 ✗");
                    }
                    else Bootstrap.Log(Tag + "对比: 影子周围 tile 哈希 一致 ✓（0x"
                        + nowHashShadow.ToString("X16", CultureInfo.InvariantCulture) + "）");
                }

                if (!randSnapOk) fails.Add("Main.rand 快照失败，无法还原/校验");
                else if (!randRestored) fails.Add("Main.rand 状态未还原");

                if (nowHp != baseHp)
                {
                    fails.Add("玩家 HP " + baseHp + "→" + nowHp + "（已还原）");
                    try { pl.statLife = baseHp; } catch { }
                    Bootstrap.Log(Tag + "对比: 玩家 HP 变化 " + baseHp + "→" + nowHp + "（已写回原值）✗");
                }
                else Bootstrap.Log(Tag + "对比: 玩家 HP 未变 ✓");

                if (simError != null) fails.Add("模拟异常: " + simError);
                if (nanTicks > 0) fails.Add("轨迹出现 NaN/Inf " + nanTicks + " 次");

                Bootstrap.Log(Tag + string.Format(
                    "对比汇总: projectile {0}→{1} | npc {2}→{3} | dust {4}→{5} | gore {6}→{7} | HP {8}→{9} | rand {10}",
                    baseProj, nowProj, baseNpc, nowNpc, baseDust, nowDust, baseGore, nowGore,
                    baseHp, nowHp, randSnapOk ? (randRestored ? "已还原" : "未还原") : "快照失败"));

                Bootstrap.Log(Tag + string.Format(
                    "轨迹统计: tick={0}/{1} 起点=({2:F1},{3:F1}) 终点=({4:F1},{5:F1}) 总位移={6:F1} 格 最大速度={7:F2}",
                    ticksRun, SimTicks, traceStart.X, traceStart.Y, traceEnd.X, traceEnd.Y,
                    (traceEnd - traceStart).Length() / 16f, maxSpeed));
                Bootstrap.Log(Tag + string.Format(
                    "拦截计数: NewProjectile={0} NewNPC={1} Dust={2} Gore={3} 音效={4} 文本={5} 震动={6}",
                    _hitProj, _hitNpc, _hitDust, _hitGore, _hitSound, _hitText, _hitShake));

                if (simError != null) Bootstrap.Log(Tag + "模拟异常: " + simError);

                if (fails.Count == 0)
                {
                    Bootstrap.Log(Tag + string.Format(
                        "结论: PASS（{0} tick 真实 AI，世界零副作用；耗时 {1} ms）",
                        ticksRun, (int)(DateTime.UtcNow - t0).TotalMilliseconds));
                }
                else
                {
                    string s = "";
                    for (int i = 0; i < fails.Count; i++)
                    {
                        if (i > 0) s += "；";
                        s += fails[i];
                    }
                    Bootstrap.Log(Tag + string.Format(
                        "结论: FAIL（失败项: {0}；耗时 {1} ms）", s, (int)(DateTime.UtcNow - t0).TotalMilliseconds));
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

        /// <summary>选影子位置：优先离玩家 3000 格，世界不够宽就钳到边界（日志会写实际距离）。</summary>
        private static Vector2 PickShadowPosition(Player pl, NPC shadow, int ptileX, int ptileY)
        {
            int dir = ptileX < Main.maxTilesX / 2 ? 1 : -1;
            int tx = ptileX + dir * 3000;
            if (tx < 80) tx = 80;
            if (tx > Main.maxTilesX - 80) tx = Main.maxTilesX - 80;
            int ty = ptileY;
            if (ty < 80) ty = 80;
            if (ty > Main.maxTilesY - 80) ty = Main.maxTilesY - 80;

            // 影子中心放在该格中心，再按实体尺寸反推左上角
            float cx = tx * 16f + 8f;
            float cy = ty * 16f + 8f;
            return new Vector2(cx - shadow.width * 0.5f, cy - shadow.height * 0.5f);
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
                if (_fInext == null || _fSeed == null || Main.rand == null) return false;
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
