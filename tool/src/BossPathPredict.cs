// BossPathPredict.cs —— Tier 0：Boss 轨迹预测的第一版可视化（★默认关闭★）
//
// 目标（一条可验收的标准）：
//   站在有 Boss 活动的世界里 → 世界里出现一条从 Boss 当前位置延伸出去的预测折线，
//   约 90 帧（1.5 秒）的未来路径；Boss 死亡/离开后线消失。
//
// 实现要点（全部复用 PathSpike.cs 里的影子沙盒，不另造一份）：
//   · 每约 1/15 秒（不是每帧）找一次最近的活跃 Boss（`NPC.active && npc.boss`）；
//   · 克隆它的状态到影子槽位（位置/速度/ai[]/target/realLife…，见 BossPathMath.KeyCloneFields），
//     跑 90 帧真实 `NPC.AI()`，每帧记 Center；
//   · 全程零副作用：沿用 PathSpike 的抑制钩子（18 → 41 个重载，覆盖 PathPrefetch 的 27 个钩子点）
//     + 划痕槽位 + 模拟前快照 / finally 还原（rand、npc 槽、所有 active NPC 的移动状态、玩家 HP/MP）；
//   · 绘制走 Main.DrawInterface 的 prefix（世界之上、UI 之下），相机矩阵与 Renderer.ComputeCullRect()
//     同源 —— 上一版右/下裁剪 bug 就是坐标系不一致导致的，这里只复用那一个函数，不另算一套；
//   · 任何异常只记日志并清掉轨迹；推演期间的改写一律在 finally 里还原。
//
// 已知限制（如实记录，见 notes/boss-path-predict.md）：
//   · 不做 tile 碰撞：位移模型是 position += velocity（和 spike 一致），穿墙段会“直线穿过去”；
//   · 不支持多部件 Boss（骷髅王手、石巨人拳、世吞体节…）：realLife 指向别人的子件直接跳过；
//   · 不预测弹幕/衍生 NPC：推演期间新建的 projectile/npc/dust/gore 全被抑制，所以“Boss 将要发的弹幕”
//     不会出现在轨迹里；
//   · 不改时间：不像 spike 那样把 Main.dayTime 改成夜晚，预测必须贴着真实世界（白天 EoC 会预测离场）。
//
// 兼容 .NET Framework 4.0（C# 5 语法）。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;

namespace ProjectionMod
{
    public static partial class PathSpike
    {
        // ============================ 配置 / 状态 ============================

        /// <summary>ProjectionMod.json 里的开关键（缺省 / 非法值 = 关闭；默认关，用户自己开）。</summary>
        public const string BossPathConfigKey = "enableBossPathPredict";

        /// <summary>功能是否开启（Init 时读一次配置）。</summary>
        public static bool BossPathEnabled { get; private set; }

        private const string BossTag = "[BossPath] ";

        /// <summary>90 帧轨迹（复用的定长数组；_traceCount 是实际有效点数）。</summary>
        private static readonly Vector2[] _trace = new Vector2[BossPathMath.HorizonFrames];
        private static int _traceCount;
        private static bool _traceHas;

        // 被预测的是谁：下标 + 类型 + realLife（防止槽位被复用后画到别的 Boss 的旧轨迹上）
        private static int _traceNpc = -1;
        private static int _traceType;
        private static int _traceRealLife;

        private static readonly BossPathMath.RefreshThrottle _throttle = new BossPathMath.RefreshThrottle();
        private static readonly Stopwatch _watch = new Stopwatch();

        private static bool _hadBoss;
        private static bool _everPredicted;
        private static bool _warnedMultipart;
        private static bool _warnedMultiplayer;
        private static DateTime _lastErrUtc = DateTime.MinValue;
        private static DateTime _statUtc = DateTime.MinValue;
        private static DateTime _drawErrUtc = DateTime.MinValue;

        // 统计
        private static int _predictions, _failures;
        private static double _msSum, _msMax, _msLast;

        // 所有 active NPC 的移动状态快照（复用的定长数组，避免每 66ms 分配）
        private static NpcStateSnap _npcState;

        // Main.item 的划痕槽（反射：编译引用 1.4.5.8 是 Item[]，运行时 1.4.6.2 是 WorldItem[]）
        private static FieldInfo _fMainItem;
        private static int _scratchItemIndex = -1;
        private static object _savedScratchItem;
        private static object _scratchItemObj;

        /// <summary>影子克隆用的字段缓存（反射只建一次）。</summary>
        private static FieldInfo[] _cloneFields;

        // ============================ 初始化 ============================

        /// <summary>
        /// 由 <see cref="Init"/> 在 <c>enableBossPathPredict == true</c> 时调用一次。
        /// 只做自检和日志，钩子由 Init → InstallPatches 统一挂（两个功能共用）。
        /// </summary>
        public static void BossPathInit()
        {
            try
            {
                BossPathEnabled = true;
                _throttle.Reset();
                int ok, total;
                string missing;
                VerifyCloneFields(out ok, out total, out missing);
                Bootstrap.Log(BossTag + "已启用: " + BossPathConfigKey + "=true | 预测 " +
                    BossPathMath.HorizonFrames + " 帧 / " + BossPathMath.RefreshHz + " Hz 刷新（每 " +
                    BossPathMath.RefreshIntervalTicks + " 帧一次）/ 单次预算 " +
                    BossPathMath.BudgetMs.ToString("F1", CultureInfo.InvariantCulture) + "ms");
                Bootstrap.Log(BossTag + "影子克隆字段自检: " + ok + "/" + total +
                    (missing == null ? " 全部存在" : (" 缺失: " + missing)));
                Bootstrap.Log(BossTag + "绘制: Main.DrawInterface prefix（世界之上、UI 之下），相机矩阵复用 " +
                    "Main.GameViewMatrix.TransformationMatrix + Renderer.ComputeCullRect()（与投影裁剪同源）");
                Bootstrap.Log(BossTag + "推演期间不改 Main.dayTime/Main.time（预测要贴着真实世界）");
            }
            catch (Exception e)
            {
                BossPathEnabled = false;
                Bootstrap.Log(BossTag + "初始化失败（已停用，不影响游戏）: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private static void VerifyCloneFields(out int ok, out int total, out string missing)
        {
            ok = 0;
            missing = null;
            total = BossPathMath.KeyCloneFields.Length;
            StringBuilder mb = new StringBuilder();
            for (int i = 0; i < BossPathMath.KeyCloneFields.Length; i++)
            {
                string name = BossPathMath.KeyCloneFields[i];
                FieldInfo f = typeof(NPC).GetField(name, BindingFlags.Public | BindingFlags.Instance);
                if (f == null) { mb.Append(name).Append(' '); continue; }
                ok++;
            }
            if (mb.Length > 0) missing = mb.ToString().Trim();
        }

        // ============================ 每帧：15 Hz 找 Boss + 推演 ============================

        /// <summary>
        /// 每帧由 Core.Tick 调用。Boss 不存在时每帧只花一次 bool 判断 + 一次计数比较
        /// （15 Hz 才真的去 Main.npc 里找 Boss），符合“Boss 不存在时零开销”。
        /// </summary>
        public static void BossPathTick()
        {
            if (!BossPathEnabled) return;
            if (!_throttle.Tick()) return;

            try
            {
                if (Main.gameMenu || Main.tile == null || Main.npc == null || Main.player == null)
                {
                    ClearTrace();
                    return;
                }

                // Tier 0 只在单人验证过（沙盒的零副作用结论也来自单人）；联机时宁可不预测
                if (Main.netMode != 0)
                {
                    if (!_warnedMultiplayer)
                    {
                        _warnedMultiplayer = true;
                        Bootstrap.Log(BossTag + "联机模式（netMode=" + Main.netMode + "）→ 不做预测"
                            + "（Tier 0 只在单人验证过；沙盒的零副作用结论也来自单人）");
                    }
                    ClearTrace();
                    return;
                }

                Player pl = LocalPlayerOrNull();
                if (pl == null || !pl.active) { ClearTrace(); return; }

                int idx = FindNearestBoss(pl);
                if (idx < 0)
                {
                    if (_hadBoss)
                    {
                        _hadBoss = false;
                        Bootstrap.Log(BossTag + "没有活跃 Boss（或已离开/死亡）→ 轨迹清除、不画");
                    }
                    ClearTrace();
                    return;
                }

                if (!_hadBoss)
                {
                    _hadBoss = true;
                    NPC nb = Main.npc[idx];
                    Bootstrap.Log(BossTag + string.Format(CultureInfo.InvariantCulture,
                        "发现最近活跃 Boss: Main.npc[{0}] type={1} netID={2} aiStyle={3} life={4}/{5} realLife={6}",
                        idx, nb.type, nb.netID, nb.aiStyle, nb.life, nb.lifeMax, nb.realLife));
                }

                Predict(idx);
            }
            catch (Exception e)
            {
                ClearTrace();
                LogErrorLimited("定时预测外层异常", e);
            }
        }

        private static Player LocalPlayerOrNull()
        {
            try
            {
                int i = Main.myPlayer;
                if (i < 0 || i >= Main.player.Length) return null;
                return Main.player[i];
            }
            catch { return null; }
        }

        /// <summary>最近的活跃 Boss（跳过已死/友好/多部件子件）。返回 Main.npc 下标，-1 = 没有。</summary>
        private static int FindNearestBoss(Player pl)
        {
            NPC[] a = Main.npc;
            if (a == null) return -1;
            int best = -1;
            float bestD = float.MaxValue;
            Vector2 pc = pl.Center;
            for (int i = 0; i < a.Length; i++)
            {
                NPC n = a[i];
                if (n == null || !n.active || !n.boss) continue;
                if (n.type <= 0) continue;
                if (n.friendly || n.townNPC) continue;
                if (n.realLife >= 0 && n.realLife != n.whoAmI)
                {
                    // 多部件 Boss 的子件：只预测“主件”，子件跳过（见文档“已知限制”）
                    if (!_warnedMultipart)
                    {
                        _warnedMultipart = true;
                        Bootstrap.Log(BossTag + "检测到多部件 Boss 的子件（realLife 指向别的 NPC，例如骷髅王的手 /"
                            + " 石巨人的拳 / 世吞的体节）：本版只预测主件，子件跳过");
                    }
                    continue;
                }
                float d = Vector2.DistanceSquared(n.Center, pc);
                if (d < bestD) { bestD = d; best = i; }
            }
            return best;
        }

        // ============================ 一次推演 ============================

        private static void Predict(int bossIndex)
        {
            NPC src = Main.npc[bossIndex];
            if (src == null || !src.active || !src.boss) { ClearTrace(); return; }

            int slot = FindFreeNpcSlot();
            if (slot < 0) { ClearTrace(); return; }

            Player pl = LocalPlayerOrNull();
            int pinTarget = NearestPlayerIndex(src.Center);

            // 计时覆盖“整次预测”（快照 + 准备 + 90 帧推演 + 还原），因为预算是帧时间预算
            _watch.Reset();
            _watch.Start();

            // ---- 兜底快照（都在 finally 里还原）----
            bool[] npcWas = SnapshotActiveNpcs();
            bool[] projWas = SnapshotActiveProjectiles();
            bool[] dustWas = SnapshotActiveDusts();
            bool[] goreWas = SnapshotActiveGores();
            SnapshotNpcState();
            int hpBefore = pl != null ? pl.statLife : 0;
            int mpBefore = pl != null ? pl.statMana : 0;
            uint randInext; int[] randSeed;
            bool randOk = SnapshotRand(out randInext, out randSeed);

            string scratchErr;
            if (!SetupScratch(out scratchErr))
            {
                RestoreScratch();
                _watch.Stop();
                LogErrorLimited("划痕槽位准备失败", new Exception(scratchErr));
                ClearTrace();
                return;
            }
            SetupItemScratch();   // 失败也不致命（Item.NewItem 的返回值会落到槽尾）

            NPC savedSlotNpc = null;
            try { savedSlotNpc = Main.npc[slot]; } catch { }

            int count = 0;
            string err = null;
            int frames = BossPathMath.HorizonFrames;
            bool wasSimulating = Simulating;

            try
            {
                Simulating = true;

                NPC shadow = CloneBoss(src, slot);
                Main.npc[slot] = shadow;

                for (int t = 0; t < frames; t++)
                {
                    if (!shadow.active) break;

                    // 目标钉住（AI 内部会 TargetClosest/ClearTarget；钉住才和真实战斗条件一致）
                    if (shadow.target != pinTarget) shadow.target = pinTarget;

                    shadow.AI();

                    // 位移模型：AI 只负责写 velocity（偶尔直接写 position，也照单接住）
                    shadow.oldPosition = shadow.position;
                    shadow.position = shadow.position + shadow.velocity;

                    _trace[t] = shadow.Center;
                    count++;

                    if (float.IsNaN(shadow.position.X) || float.IsNaN(shadow.position.Y)
                        || float.IsInfinity(shadow.position.X) || float.IsInfinity(shadow.position.Y))
                    {
                        err = "第 " + t + " 帧坐标变成 NaN/Infinity";
                        break;
                    }
                }
            }
            catch (Exception e)
            {
                err = "推演异常: " + e.GetType().Name + ": " + e.Message;
            }
            finally
            {
                // ★ 先落旗：后面所有收尾都与钩子无关
                Simulating = wasSimulating;
                _watch.Stop();

                try { Main.npc[slot] = savedSlotNpc != null ? savedSlotNpc : new NPC(); }
                catch (Exception e) { Bootstrap.Log(BossTag + "还原 npc 槽位失败: " + e.Message); }
                try { RestoreScratch(); } catch (Exception e) { Bootstrap.Log(BossTag + "还原划痕槽失败: " + e.Message); }
                try { RestoreItemScratch(); } catch (Exception e) { Bootstrap.Log(BossTag + "还原 item 槽失败: " + e.Message); }
                try { if (npcWas != null) CleanupNewNpcs(npcWas); } catch { }
                try { if (projWas != null) CleanupNewProjectiles(projWas); } catch { }
                try { if (dustWas != null) CleanupNewDusts(dustWas); } catch { }
                try { if (goreWas != null) CleanupNewGores(goreWas); } catch { }
                try { RestoreNpcState(); } catch { }
                try
                {
                    if (pl != null)
                    {
                        pl.statLife = hpBefore;
                        pl.statMana = mpBefore;
                    }
                }
                catch { }
                try { if (randOk) RestoreRand(randInext, randSeed); } catch { }
            }

            double ms = _watch.Elapsed.TotalMilliseconds;
            _predictions++;
            _msSum += ms;
            _msLast = ms;
            if (ms > _msMax) _msMax = ms;

            if (err != null)
            {
                _failures++;
                LogErrorLimited("推演失败（本帧不画线）", new Exception(err));
                ClearTrace();
                return;
            }

            BossPathMath.ContinuityResult cr =
                BossPathMath.CheckContinuity(_trace, count, BossPathMath.MaxStepPx);
            if (!cr.Ok)
            {
                _failures++;
                LogErrorLimited("轨迹不连续（本帧不画线）", new Exception(
                    "帧数=" + count + " 原因=" + cr.Reason));
                ClearTrace();
                return;
            }

            _traceCount = count;
            _traceNpc = bossIndex;
            _traceType = src.type;
            _traceRealLife = src.realLife;
            _traceHas = true;

            if (!_everPredicted)
            {
                _everPredicted = true;
                int t0x = (int)(src.Center.X / 16f), t0y = (int)(src.Center.Y / 16f);
                Bootstrap.Log(BossTag + string.Format(CultureInfo.InvariantCulture,
                    "首次预测成功: Boss type={0} 位置格=({1},{2}) 帧数={3}/{4} 耗时={5:F2}ms "
                    + "最大单帧位移={6:F1}px 拦截计数 弹幕={7} npc={8} dust={9} gore={10} 音效={11} "
                    + "光照={12} 战斗文字={13} 网络={14} 世界编辑={15} 掉落={16} 粒子={17} 聊天={18} buff={19}",
                    src.type, t0x, t0y, count, frames, ms, cr.MaxStep,
                    _hitProj, _hitNpc, _hitDust, _hitGore, _hitSound,
                    _hitLight, _hitCombat, _hitNet, _hitWorld, _hitItem, _hitParticle, _hitChat, _hitBuff));
            }

            if (ms > BossPathMath.BudgetMs)
            {
                LogErrorLimited("超出单次推演预算", new Exception(string.Format(
                    CultureInfo.InvariantCulture, "耗时 {0:F2}ms > 预算 {1:F1}ms（Boss type={2}，帧数 {3}）",
                    ms, BossPathMath.BudgetMs, src.type, count)));
            }

            LogStats();
        }

        /// <summary>每 30 秒一行统计（不刷屏）：刷新次数 / 失败次数 / 耗时。</summary>
        private static void LogStats()
        {
            DateTime now = DateTime.UtcNow;
            if ((now - _statUtc).TotalSeconds < 30) return;
            _statUtc = now;
            Bootstrap.Log(BossTag + string.Format(CultureInfo.InvariantCulture,
                "预测统计: 已刷新 {0} 次 / 失败 {1} 次 | 单次耗时 最近 {2:F2}ms 平均 {3:F2}ms 最大 {4:F2}ms "
                + "（预算 {5:F1}ms）| 当前轨迹 {6} 帧",
                _predictions, _failures, _msLast, _predictions > 0 ? _msSum / _predictions : 0, _msMax,
                BossPathMath.BudgetMs, _traceHas ? _traceCount : 0));
        }

        private static int NearestPlayerIndex(Vector2 worldPos)
        {
            int best = Main.myPlayer;
            try
            {
                Player[] a = Main.player;
                if (a == null) return best;
                float bestD = float.MaxValue;
                for (int i = 0; i < a.Length; i++)
                {
                    Player p = a[i];
                    if (p == null || !p.active || p.dead) continue;
                    float d = Vector2.DistanceSquared(p.Center, worldPos);
                    if (d < bestD) { bestD = d; best = i; }
                }
            }
            catch { }
            return best;
        }

        private static void ClearTrace()
        {
            _traceHas = false;
            _traceCount = 0;
            _traceNpc = -1;
            _traceType = 0;
            _traceRealLife = 0;
        }

        private static void LogErrorLimited(string what, Exception e)
        {
            DateTime now = DateTime.UtcNow;
            if ((now - _lastErrUtc).TotalSeconds < 10) return;
            _lastErrUtc = now;
            Bootstrap.Log(BossTag + what + ": " + e.GetType().Name + ": " + e.Message);
        }

        // ============================ 影子克隆 ============================

        /// <summary>
        /// 克隆：先 <c>SetDefaults(type)</c> 拿到一份合法完整实例，再把源 Boss 的
        /// 全部值类型字段 + 数组字段（深拷贝）抄过来，最后把“必须钉死”的几项改掉。
        ///
        /// 为什么用反射抄“全部值类型字段”而不是逐条赋值：
        ///   Boss 的 AI 会读一堆不显眼的字段（spriteDirection/oldVelocity/timeLeft/alpha/color/wet…），
        ///   逐条写必然漏；字段清单只用于自检和文档（BossPathMath.KeyCloneFields）。
        ///   数组一律 <c>Clone()</c> —— 共享引用会让影子 AI 写坏真实 Boss 的 buff/ai 数组。
        /// </summary>
        private static NPC CloneBoss(NPC src, int slot)
        {
            NPC s = new NPC();
            s.SetDefaults(src.type, default(NPCSpawnParams));

            FieldInfo[] fs = CloneFieldCache();
            for (int i = 0; i < fs.Length; i++)
            {
                FieldInfo f = fs[i];
                try
                {
                    object v = f.GetValue(src);
                    if (v == null) { f.SetValue(s, null); continue; }
                    if (f.FieldType.IsArray) f.SetValue(s, ((Array)v).Clone());
                    else f.SetValue(s, v);
                }
                catch { /* 单个字段抄失败不影响整条推演（字段自检已记录清单） */ }
            }

            // 钉死的几项：槽位/激活/网络/目标/实时血线
            s.whoAmI = slot;
            s.active = true;
            s.netUpdate = false;
            s.oldPosition = src.position;
            s.oldVelocity = src.velocity;
            s.oldDirection = src.direction;
            // realLife：主 Boss 指向自己（影子自己），不要指向真实 Boss 的下标
            s.realLife = (src.realLife < 0 || src.realLife == src.whoAmI) ? slot : src.realLife;
            return s;
        }

        private static FieldInfo[] CloneFieldCache()
        {
            if (_cloneFields != null) return _cloneFields;
            List<FieldInfo> list = new List<FieldInfo>();
            FieldInfo[] all = typeof(NPC).GetFields(BindingFlags.Public | BindingFlags.Instance);
            for (int i = 0; i < all.Length; i++)
            {
                FieldInfo f = all[i];
                string n = f.Name;
                if (n == "whoAmI" || n == "active" || n == "netUpdate") continue;   // 下面单独钉
                if (f.FieldType.IsArray)
                {
                    if (f.FieldType.GetElementType().IsValueType) list.Add(f);
                    continue;
                }
                if (f.FieldType.IsValueType) list.Add(f);   // 含 Vector2/Rectangle/Color/枚举
            }
            _cloneFields = list.ToArray();
            Bootstrap.Log(BossTag + "影子克隆字段表: " + _cloneFields.Length + " 个字段（值类型 + 值类型数组，数组深拷贝）");
            return _cloneFields;
        }

        // ============================ Main.item 划痕槽（反射） ============================

        /// <summary>
        /// 1.4.6.2 的 Main.item 是 <c>WorldItem[]</c>（编译引用 1.4.5.8 是 <c>Item[]</c>），
        /// 所以整段用反射：把最后一格换成新的空 WorldItem，Item.NewItem 的返回值指过去，
        /// 推演结束后原样还回去。WorldItem.inner 为 null 时补一个 Item，避免 AI 里的
        /// <c>Main.item[i].xxx</c> 直接 NRE。
        /// </summary>
        private static void SetupItemScratch()
        {
            try
            {
                if (_fMainItem == null)
                    _fMainItem = typeof(Main).GetField("item", BindingFlags.Public | BindingFlags.Static);
                if (_fMainItem == null) return;

                Array arr = _fMainItem.GetValue(null) as Array;
                if (arr == null || arr.Length < 2) return;

                int idx = arr.Length - 1;
                _scratchItemIndex = idx;
                _savedScratchItem = arr.GetValue(idx);

                Type et = arr.GetType().GetElementType();
                object fresh = Activator.CreateInstance(et);
                EnsureItemInner(fresh, et);
                _scratchItemObj = fresh;
                arr.SetValue(fresh, idx);
            }
            catch (Exception e)
            {
                _scratchItemIndex = -1;
                Bootstrap.Log(BossTag + "item 划痕槽准备失败（Item.NewItem 仍被拦截，只是返回值可能落到槽尾）: "
                    + e.Message);
            }
        }

        private static void RestoreItemScratch()
        {
            try
            {
                if (_scratchItemIndex < 0 || _fMainItem == null) return;
                Array arr = _fMainItem.GetValue(null) as Array;
                if (arr == null || _scratchItemIndex >= arr.Length) return;
                arr.SetValue(_savedScratchItem, _scratchItemIndex);
            }
            finally
            {
                _scratchItemIndex = -1;
                _savedScratchItem = null;
                _scratchItemObj = null;
            }
        }

        /// <summary>WorldItem.inner 为空时补一个 Item（1.4.5.8 里没这个类型，全靠反射）。</summary>
        private static void EnsureItemInner(object worldItem, Type worldItemType)
        {
            try
            {
                if (worldItem == null) return;
                PropertyInfo p = worldItemType.GetProperty("inner",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (p != null)
                {
                    if (p.GetValue(worldItem, null) == null && p.CanWrite)
                        p.SetValue(worldItem, new Terraria.Item(), null);
                    return;
                }
                FieldInfo f = worldItemType.GetField("inner",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (f == null)
                    f = worldItemType.GetField("<inner>k__BackingField",
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (f != null && f.GetValue(worldItem) == null)
                    f.SetValue(worldItem, new Terraria.Item());
            }
            catch { }
        }

        // ============================ 所有 active NPC 的移动状态快照 ============================

        /// <summary>
        /// 兜底防护：影子的 <c>ai[]</c> 里可能存着“别人的下标”（多部件/衍生），
        /// 推演时 AI 有可能顺着它去写真实 NPC 的位置/速度/血线。所以推演前把
        /// 所有 active NPC 的可变状态拍一遍，finally 里无条件写回 —— 比“指望 AI 不写”可靠。
        /// 成本：~200 个 NPC × 十几个数 的拷贝，15 Hz 下可忽略。
        /// </summary>
        private sealed class NpcStateSnap
        {
            public int Length;
            public bool[] Active;
            public Vector2[] Pos, Vel, OldPos, OldVel;
            public float[] Rot, Ai0, Ai1, Ai2, Ai3, Local0, Local1, Local2, Local3;
            public int[] SpriteDir, Dir, Life, RealLife, Target, TimeLeft;

            public NpcStateSnap(int len)
            {
                Length = len;
                Active = new bool[len];
                Pos = new Vector2[len]; Vel = new Vector2[len];
                OldPos = new Vector2[len]; OldVel = new Vector2[len];
                Rot = new float[len];
                Ai0 = new float[len]; Ai1 = new float[len]; Ai2 = new float[len]; Ai3 = new float[len];
                Local0 = new float[len]; Local1 = new float[len];
                Local2 = new float[len]; Local3 = new float[len];
                SpriteDir = new int[len]; Dir = new int[len];
                Life = new int[len]; RealLife = new int[len];
                Target = new int[len]; TimeLeft = new int[len];
            }

            public void Take(NPC[] npcs)
            {
                int n = npcs.Length < Length ? npcs.Length : Length;
                for (int i = 0; i < n; i++)
                {
                    NPC e = npcs[i];
                    Active[i] = e != null && e.active;
                    if (e == null) continue;
                    Pos[i] = e.position; Vel[i] = e.velocity;
                    OldPos[i] = e.oldPosition; OldVel[i] = e.oldVelocity;
                    Rot[i] = e.rotation;
                    if (e.ai != null)
                    {
                        if (e.ai.Length > 0) Ai0[i] = e.ai[0];
                        if (e.ai.Length > 1) Ai1[i] = e.ai[1];
                        if (e.ai.Length > 2) Ai2[i] = e.ai[2];
                        if (e.ai.Length > 3) Ai3[i] = e.ai[3];
                    }
                    if (e.localAI != null)
                    {
                        if (e.localAI.Length > 0) Local0[i] = e.localAI[0];
                        if (e.localAI.Length > 1) Local1[i] = e.localAI[1];
                        if (e.localAI.Length > 2) Local2[i] = e.localAI[2];
                        if (e.localAI.Length > 3) Local3[i] = e.localAI[3];
                    }
                    SpriteDir[i] = e.spriteDirection; Dir[i] = e.direction;
                    Life[i] = e.life; RealLife[i] = e.realLife;
                    Target[i] = e.target; TimeLeft[i] = e.timeLeft;
                }
                for (int i = n; i < Length; i++) Active[i] = false;
            }

            public void Restore(NPC[] npcs)
            {
                int n = npcs.Length < Length ? npcs.Length : Length;
                for (int i = 0; i < n; i++)
                {
                    NPC e = npcs[i];
                    if (e == null) continue;
                    if (!Active[i])
                    {
                        // 推演期间“新冒出来”的（理论上已被拦截，这里是双保险）
                        if (e.active) e.active = false;
                        continue;
                    }
                    e.position = Pos[i]; e.velocity = Vel[i];
                    e.oldPosition = OldPos[i]; e.oldVelocity = OldVel[i];
                    e.rotation = Rot[i];
                    if (e.ai != null)
                    {
                        if (e.ai.Length > 0) e.ai[0] = Ai0[i];
                        if (e.ai.Length > 1) e.ai[1] = Ai1[i];
                        if (e.ai.Length > 2) e.ai[2] = Ai2[i];
                        if (e.ai.Length > 3) e.ai[3] = Ai3[i];
                    }
                    if (e.localAI != null)
                    {
                        if (e.localAI.Length > 0) e.localAI[0] = Local0[i];
                        if (e.localAI.Length > 1) e.localAI[1] = Local1[i];
                        if (e.localAI.Length > 2) e.localAI[2] = Local2[i];
                        if (e.localAI.Length > 3) e.localAI[3] = Local3[i];
                    }
                    e.spriteDirection = SpriteDir[i]; e.direction = Dir[i];
                    e.life = Life[i]; e.realLife = RealLife[i];
                    e.target = Target[i]; e.timeLeft = TimeLeft[i];
                }
            }
        }

        private static void SnapshotNpcState()
        {
            try
            {
                NPC[] a = Main.npc;
                if (a == null) return;
                if (_npcState == null || _npcState.Length != a.Length) _npcState = new NpcStateSnap(a.Length);
                _npcState.Take(a);
            }
            catch (Exception e)
            {
                Bootstrap.Log(BossTag + "NPC 状态快照失败（安全检查降级）: " + e.Message);
            }
        }

        private static void RestoreNpcState()
        {
            try
            {
                if (_npcState == null || Main.npc == null) return;
                _npcState.Restore(Main.npc);
            }
            catch (Exception e)
            {
                Bootstrap.Log(BossTag + "NPC 状态还原失败: " + e.Message);
            }
        }

        // ============================ 绘制（世界空间折线） ============================

        /// <summary>
        /// 由 GameHooks 的 DrawInterface prefix 调用（在 Renderer.Draw() 之后）。
        /// 相机：<c>sb.Begin(..., Main.GameViewMatrix.TransformationMatrix)</c>，落笔坐标
        /// <c>world - Main.screenPosition</c> —— 与 Renderer 完全同一套；可见范围判定直接复用
        /// Renderer.ComputeCullRect()，不再自己推一遍矩阵（上次右/下裁剪 bug 的根因）。
        /// </summary>
        public static void BossPathDraw()
        {
            if (!BossPathEnabled || !_traceHas || _traceCount < 2) return;
            if (Main.gameMenu || Main.tile == null) return;

            try
            {
                NPC boss = TraceBoss();
                if (boss == null) { ClearTrace(); return; }

                SpriteBatch sb = Main.spriteBatch;
                if (sb == null || sb.GraphicsDevice == null) return;

                Texture2D px = Renderer.BossPathPixel(sb);
                if (px == null) return;

                int vx0, vy0, vx1, vy1;
                Renderer.BossPathCullRect(out vx0, out vy0, out vx1, out vy1);

                Vector2 anchor = boss.Center;
                if (!TraceVisible(anchor, vx0, vy0, vx1, vy1)) return;

                sb.Begin(SpriteSortMode.Deferred, BlendState.Additive, SamplerState.PointClamp,
                    DepthStencilState.None, RasterizerState.CullNone, null,
                    Main.GameViewMatrix.TransformationMatrix);
                try
                {
                    Vector2 prev = anchor;
                    for (int i = 0; i < _traceCount; i++)
                    {
                        Vector2 cur = _trace[i];
                        DrawSegment(sb, px, prev, cur,
                            BossPathMath.SegmentColor(i, _traceCount),
                            BossPathMath.SegmentWidth(i, _traceCount));
                        prev = cur;
                    }
                    DrawAnchorDot(sb, px, anchor);
                }
                finally
                {
                    sb.End();
                }
            }
            catch (Exception e)
            {
                DateTime now = DateTime.UtcNow;
                if ((now - _drawErrUtc).TotalSeconds >= 30)
                {
                    _drawErrUtc = now;
                    Bootstrap.Log(BossTag + "绘制异常（不影响游戏）: " + e.GetType().Name + ": " + e.Message);
                }
            }
        }

        /// <summary>当前轨迹对应的 Boss 还在不在（下标可能被复用，所以连类型和 realLife 一起核对）。</summary>
        private static NPC TraceBoss()
        {
            try
            {
                if (_traceNpc < 0 || _traceNpc >= Main.npc.Length) return null;
                NPC n = Main.npc[_traceNpc];
                if (n == null || !n.active || !n.boss) return null;
                if (n.type != _traceType) return null;
                if (n.realLife != _traceRealLife) return null;
                return n;
            }
            catch { return null; }
        }

        /// <summary>轨迹包围盒与可见图格矩形是否相交（同一个 cull rect，屏幕外就不画）。</summary>
        private static bool TraceVisible(Vector2 anchor, int vx0, int vy0, int vx1, int vy1)
        {
            float minX = anchor.X, maxX = anchor.X, minY = anchor.Y, maxY = anchor.Y;
            for (int i = 0; i < _traceCount; i++)
            {
                Vector2 p = _trace[i];
                if (p.X < minX) minX = p.X;
                if (p.X > maxX) maxX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.Y > maxY) maxY = p.Y;
            }
            float px0 = vx0 * 16f, py0 = vy0 * 16f, px1 = vx1 * 16f, py1 = vy1 * 16f;
            if (maxX < px0 || minX > px1) return false;
            if (maxY < py0 || minY > py1) return false;
            return true;
        }

        /// <summary>一段线：1px 贴图拉伸 + 旋转（等价于 Utils.DrawLine 的批处理，但线宽可调）。</summary>
        private static void DrawSegment(SpriteBatch sb, Texture2D px, Vector2 a, Vector2 b, Color c, float width)
        {
            Vector2 da = a - Main.screenPosition;
            Vector2 db = b - Main.screenPosition;
            Vector2 d = db - da;
            float len = d.Length();
            if (len < 0.05f) return;
            float rot = (float)Math.Atan2(d.Y, d.X);
            if (width < 0.5f) width = 0.5f;
            sb.Draw(px, da, null, c, rot, new Vector2(0f, 0.5f),
                new Vector2(len, width), SpriteEffects.None, 0f);
        }

        /// <summary>Boss 当前位置的小圆点（锚点）：三层同心方块做加色发光。</summary>
        private static void DrawAnchorDot(SpriteBatch sb, Texture2D px, Vector2 world)
        {
            Vector2 s = world - Main.screenPosition;
            int x = (int)s.X, y = (int)s.Y;
            sb.Draw(px, new Rectangle(x - 7, y - 7, 14, 14), new Color(255, 70, 70) * 0.30f);
            sb.Draw(px, new Rectangle(x - 4, y - 4, 8, 8), new Color(255, 130, 110) * 0.65f);
            sb.Draw(px, new Rectangle(x - 2, y - 2, 4, 4), new Color(255, 245, 230));
        }
    }
}
