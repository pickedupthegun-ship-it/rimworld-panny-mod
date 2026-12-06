using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace PannyTrainer
{
    // 菜单期探针：GameComponent 只有进了存档才会 tick，主菜单阶段没人轮询文件。
    // 所以单独挂一个 Root_Entry.Update 的 Postfix，专门负责「在主菜单里用文件读档」，
    // 这样整条链路（读档 → 命令 → 快照）都不需要鼠标。
    public static class ProbeMenu
    {
        static int _frames;
        static bool _busy;

        static string BaseDir => Application.persistentDataPath;
        static string LoadPath => Path.Combine(BaseDir, "PannyTrainer_Load.txt");
        static string ResultPath => Path.Combine(BaseDir, "PannyTrainer_LoadResult.txt");

        public static void OnEntryUpdate()
        {
            try
            {
                if (_busy) return;
                if (++_frames % 30 != 0) return;

                string req = LoadPath;
                if (!File.Exists(req)) return;

                string want;
                try { want = (File.ReadAllText(req) ?? "").Trim(); }
                catch { return; }

                File.Delete(req);

                if (want.Length == 0)
                {
                    Write("请求文件是空的，未执行");
                    return;
                }

                string path = want;
                if (!path.EndsWith(".rws", StringComparison.OrdinalIgnoreCase))
                    path = path + ".rws";
                if (!Path.IsPathRooted(path))
                    path = Path.Combine(GenFilePaths.SaveDataFolderPath, "Saves", path);

                if (!File.Exists(path))
                {
                    Write("找不到存档：" + path);
                    Log.Warning("[Probe] 读档请求失败，找不到：" + path);
                    return;
                }

                // 实测：本版 LoadGameFromSaveFileNow 自己会在末尾补 ".rws"，
                // 所以传进去的路径必须去掉扩展名，否则会去找 xxx.rws.rws（12-06 踩坑）。
                string passPath = path;
                if (passPath.EndsWith(".rws", StringComparison.OrdinalIgnoreCase))
                    passPath = passPath.Substring(0, passPath.Length - 4);

                Type t = AccessTools.TypeByName("Verse.SavedGameLoaderNow");
                if (t == null)
                {
                    Write("找不到 SavedGameLoaderNow");
                    return;
                }

                // 先把该类型的全部静态方法签名写出来（本移植版方法签名与标准版不同，靠这个对齐）
                var sig = new StringBuilder();
                MethodInfo[] ms = t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                for (int i = 0; i < ms.Length; i++)
                {
                    sig.Append(ms[i].Name).Append("(");
                    ParameterInfo[] ps0 = ms[i].GetParameters();
                    for (int k = 0; k < ps0.Length; k++)
                    {
                        if (k > 0) sig.Append(", ");
                        sig.Append(ps0[k].ParameterType.Name);
                    }
                    sig.Append(")  ");
                }

                MethodInfo m = null;
                object arg = null;

                // ① 精确名 LoadGameFromSaveFile（它排长事件，主菜单可用）
                for (int i = 0; i < ms.Length; i++)
                {
                    if (ms[i].Name != "LoadGameFromSaveFile") continue;
                    ParameterInfo[] ps = ms[i].GetParameters();
                    if (ps.Length != 1 || ps[0].ParameterType != typeof(string)) continue;
                    m = ms[i]; arg = passPath; break;
                }

                // ② 名字含 LoadGameFromSaveFile 且只有 1 个参数：按参数类型自动适配字符串/FileInfo/其它
                if (m == null)
                {
                    for (int i = 0; i < ms.Length; i++)
                    {
                        if (ms[i].Name.IndexOf("LoadGameFromSaveFile", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        ParameterInfo[] ps = ms[i].GetParameters();
                        if (ps.Length != 1) continue;
                        Type pt = ps[0].ParameterType;
                        if (pt == typeof(string)) { m = ms[i]; arg = passPath; break; }
                        if (pt == typeof(FileInfo)) { m = ms[i]; arg = new FileInfo(passPath); break; }
                        try
                        {
                            ConstructorInfo ci = pt.GetConstructor(new[] { typeof(string) });
                            if (ci != null) { m = ms[i]; arg = ci.Invoke(new object[] { passPath }); break; }
                        }
                        catch { }
                    }
                }

                // ② 退路：GameDataSaveLoader.LoadGame(string)
                if (m == null)
                {
                    Type gd = AccessTools.TypeByName("Verse.GameDataSaveLoader");
                    if (gd != null)
                    {
                        MethodInfo[] gm = gd.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                        for (int i = 0; i < gm.Length; i++)
                        {
                            if (gm[i].Name != "LoadGame") continue;
                            ParameterInfo[] ps = gm[i].GetParameters();
                            if (ps.Length == 1 && ps[0].ParameterType == typeof(string)) { m = gm[i]; arg = passPath; break; }
                        }
                    }
                }

                if (m == null)
                {
                    Write("找不到可用的读档方法。SavedGameLoaderNow 的静态方法：" + sig);
                    return;
                }

                _busy = true;
                Write("开始读档：" + path + "  用 " + m.DeclaringType.Name + "." + m.Name + Environment.NewLine + "（本版读档类全部静态方法：" + sig + "）");
                Log.Message("[Probe] 文件驱动读档：" + path + " → " + m.DeclaringType.Name + "." + m.Name);

                // 关键：Game.LoadGame → Game.set_CurrentMap → Find.MapUI → (UIRoot_Play)Find.UIRoot。
                // 主菜单还是 UIRoot_Entry，所以必须在调用读档【之前】就切到 UIRoot_Play（12-06 踩坑）。
                EnsurePlayRoot();

                Suppressing = true;
                try { m.Invoke(null, new[] { arg }); }
                finally { Suppressing = false; }
                EnsurePlayRoot();
                Write("读档调用完成：" + path + Environment.NewLine + "程序状态：" + Current.ProgramState);
            }
            catch (Exception e)
            {
                _busy = false;
                Write("读档异常：" + (e.InnerException ?? e).Message);
                Log.Warning("[Probe] 文件驱动读档异常：" + e);
            }
        }

        static void Write(string s)
        {
            try { File.WriteAllText(ResultPath, s, new UTF8Encoding(false)); }
            catch { }
        }

        // 主菜单阶段 Find.UIRoot 是 UIRoot_Entry，而 Messages.Message 内部会强转 UIRoot_Play，
        // 一点就会抛 InvalidCastException（这就是 12-06 一直读档失败的真正原因）。
        // 读档期间把这些提示消息全部吞掉，读完再恢复。
        public static bool Suppressing;
        public static bool MessagePrefix() { return !Suppressing; }

        static void EnsurePlayRoot()
        {
            try
            {
                if (Current.ProgramState == ProgramState.Playing && Find.UIRoot != null
                    && Find.UIRoot.GetType().Name == "UIRoot_Play") return;

                Type up = AccessTools.TypeByName("RimWorld.UIRoot_Play");
                if (up == null) { Log.Warning("[Probe] 找不到 UIRoot_Play 类型"); return; }
                object root = Activator.CreateInstance(up);
                MethodInfo init = up.GetMethod("Init", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (init != null) init.Invoke(root, null);

                // Find.UIRoot 在不同移植版里可能是字段也可能是属性，两种都写一遍
                FieldInfo f = AccessTools.Field(typeof(Find), "UIRoot");
                if (f != null) f.SetValue(null, root);
                PropertyInfo p = AccessTools.Property(typeof(Find), "UIRoot");
                if (p != null && p.CanWrite) p.SetValue(null, root);

                Current.ProgramState = ProgramState.Playing;
                Log.Message("[Probe] 已切到 UIRoot_Play，Find.UIRoot 现在 = "
                            + (Find.UIRoot == null ? "null" : Find.UIRoot.GetType().Name)
                            + "，程序状态 " + Current.ProgramState);
            }
            catch (Exception e)
            {
                Log.Warning("[Probe] 切 UIRoot_Play 失败：" + (e.InnerException ?? e).Message);
            }
        }
    }

    // 文件驱动总控探针（2026-12-06 新增）
    //
    // 目的：把"只能靠鼠标点界面"变成"读写两个文本文件就能全权掌控游戏"。
    //   写入  PannyTrainer_Cmd.txt   → 每行一条命令，探针按顺序执行，结果写 PannyTrainer_CmdResult.txt
    //   写入  PannyTrainer_AutoState.txt（内容随意，存在即生效）→ 每 5 秒刷新一次 PannyTrainer_State.txt
    //   任意时刻写命令 state     → 立刻生成一次完整状态快照
    //
    // 设计原则（沿用本项目踩坑经验）：
    //   1) 探针自己绝不能把游戏搞崩：所有命令单条 try/catch，出错只写结果文件 + Log.Warning。
    //   2) 不硬引用任何第三方程序集：载具/CE 一律反射，缺 mod 也不会抛。
    //   3) 只读优先：state/vehicle 只是读，不改游戏状态；写操作（refill/heal/...）全部复用已有功能函数。
    //   4) 不自动存档：本文件里没有任何 Save 调用。
    public class ProbeComponent : GameComponent
    {
        public ProbeComponent(Game g)
        {
            try { Log.Message("[Probe] 总控探针已挂载，命令文件：" + CmdPath); }
            catch { }
        }

        const int CmdCheckEvery = 20;     // 每 20 tick 查一次命令文件
        const int AutoStateEvery = 300;   // 自动快照间隔（5 秒）

        static string BaseDir => Application.persistentDataPath;
        static string CmdPath => Path.Combine(BaseDir, "PannyTrainer_Cmd.txt");
        static string CmdResultPath => Path.Combine(BaseDir, "PannyTrainer_CmdResult.txt");
        static string StatePath => Path.Combine(BaseDir, "PannyTrainer_State.txt");
        static string AutoStatePath => Path.Combine(BaseDir, "PannyTrainer_AutoState.txt");

        static readonly StringBuilder Buf = new StringBuilder(64 * 1024);
        static readonly List<string> History = new List<string>();
        static int _lastAutoState;
        static bool _announced;

        public override void GameComponentTick()
        {
            try
            {
                if (Find.TickManager == null) return;
                int now = Find.TickManager.TicksGame;

                if (now % CmdCheckEvery == 0 && File.Exists(CmdPath)) RunCommands(now);

                if (File.Exists(AutoStatePath) && now - _lastAutoState >= AutoStateEvery)
                {
                    _lastAutoState = now;
                    TryWrite(StatePath, BuildState());
                }
            }
            catch (Exception e)
            {
                Log.Warning("[Probe] 探针主循环异常（已忽略，不影响游戏）: " + e.Message);
            }
        }

        // ---------------- 命令通道 ----------------

        static void RunCommands(int now)
        {
            string[] raw;
            try { raw = File.ReadAllLines(CmdPath); }
            catch (Exception e)
            {
                Log.Warning("[Probe] 读命令文件失败: " + e.Message);
                return;
            }

            // 先删文件：避免命令被执行两次（写文件的一方可能很快就覆写）
            TryDelete(CmdPath);

            var lines = new StringBuilder();
            lines.AppendLine("=== PannyTrainer 探针 · 命令结果 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ===");

            if (!_announced)
            {
                _announced = true;
                Log.Message("[Probe] 命令通道已激活：" + CmdPath);
            }

            for (int i = 0; i < raw.Length; i++)
            {
                string s = (raw[i] ?? "").Trim();
                if (s.Length == 0 || s.StartsWith("#")) continue;
                string tag = "[" + (i + 1) + "] " + s;
                string r;
                try { r = Exec(s, now); }
                catch (Exception e) { r = "异常：" + (e.InnerException ?? e).Message; }
                lines.AppendLine(tag + " → " + r);
                History.Add(DateTime.Now.ToString("HH:mm:ss") + " " + s + " → " + r);
                Log.Message("[Probe] " + tag + " → " + r);
            }

            while (History.Count > 100) History.RemoveAt(0);
            TryWrite(CmdResultPath, lines.ToString());
        }

        static string Exec(string line, int now)
        {
            string[] parts = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string verb = parts[0].ToLowerInvariant();

            switch (verb)
            {
                case "help":
                    return "命令：help | state | vehicle | refill | refuel | heal | revive | equipfix | open | close | " +
                           "speed <1-4> | pause | play | sel <名字> | spawn <defName> <数量> | cam <x> <z> | log";

                case "state":
                    TryWrite(StatePath, BuildState());
                    return "已写入 " + StatePath;

                case "vehicle":
                    TryWrite(Path.Combine(BaseDir, "PannyTrainer_Vehicle.txt"), BuildVehicleReport());
                    return "已写入 PannyTrainer_Vehicle.txt";

                case "refill":
                {
                    int a = AmmoUtil.Fill();
                    int b = AmmoUtil.FillTurretFuel();
                    return "补弹：弹匣/载具 " + a + "，燃料炮塔 " + b;
                }

                case "refuel":
                    return "载具加油：已补 " + FuelUtil.FillAll() + " 台";

                case "heal":
                {
                    List<Pawn> list = HealUtil.ColonistsAllMaps();
                    int n = HealUtil.Heal(list);
                    return "治疗：处理 " + n + " 人";
                }

                case "revive":
                {
                    List<Pawn> dead = HealUtil.DeadOurs();
                    int n = HealUtil.Revive(dead);
                    return "复活：" + n + " 人（扫描 " + dead.Count + " 具）";
                }

                case "equipfix":
                {
                    int n = 0;
                    Map m = Find.CurrentMap;
                    if (m != null)
                    {
                        IReadOnlyList<Pawn> all = m.mapPawns.AllPawnsSpawned;
                        for (int i = 0; i < all.Count; i++)
                        {
                            Pawn p = all[i];
                            if (p == null || p.Dead) continue;
                            n += StripBadEquipment(p);
                        }
                    }
                    return "修复装备异常：取出 " + n + " 件";
                }

                case "open":
                    if (Find.WindowStack == null) return "窗口栈不可用";
                    Find.WindowStack.Add(new Dialog_Trainer());
                    return "已打开功能窗口";

                case "close":
                {
                    int n = 0;
                    if (Find.WindowStack != null)
                    {
                        System.Collections.Generic.IList<Window> list = Find.WindowStack.Windows;
                        for (int i = 0; i < list.Count; i++)
                            if (list[i] is Dialog_Trainer) { list[i].Close(true); n++; }
                    }
                    return "已关闭 " + n + " 个功能窗口";
                }

                case "speed":
                {
                    int v = parts.Length > 1 ? SafeInt(parts[1], 1) : 1;
                    if (v < 1) v = 1;
                    if (v > 4) v = 4;
                    Find.TickManager.CurTimeSpeed = (TimeSpeed)v;
                    return "游戏速度 = " + v;
                }

                case "pause":
                    Find.TickManager.Pause();
                    return "已暂停";

                case "play":
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                    return "已继续";

                case "sel":
                {
                    if (parts.Length < 2) return "用法：sel <名字>";
                    Pawn p = FindPawn(parts[1]);
                    if (p == null) return "找不到 " + parts[1];
                    Find.Selector.ClearSelection();
                    Find.Selector.Select(p, false);
                    return "已选中 " + p.LabelShort;
                }

                case "spawn":
                {
                    if (parts.Length < 2) return "用法：spawn <defName> <数量>";
                    ThingDef def = DefDatabase<ThingDef>.GetNamed(parts[1], false);
                    if (def == null) return "没有这个 defName：" + parts[1];
                    int count = parts.Length > 2 ? SafeInt(parts[2], 1) : 1;
                    if (count < 1) count = 1;
                    if (count > 500) count = 500;
                    Map m = Find.CurrentMap;
                    if (m == null) return "没有当前地图";
                    IntVec3 cell = m.Center;
                    int made = 0;
                    for (int i = 0; i < count; i++)
                    {
                        Thing t = ThingMaker.MakeThing(def, null);
                        if (t == null) break;
                        if (t.def.stackLimit > 1) t.stackCount = Math.Min(count, t.def.stackLimit);
                        GenSpawn.Spawn(t, cell, m);
                        made += t.stackCount;
                        if (t.def.stackLimit > 1) break;
                    }
                    return "已生成 " + made + " 个 " + def.label;
                }

                case "cam":
                {
                    if (parts.Length < 3) return "用法：cam <x> <z>";
                    IntVec3 c = new IntVec3(SafeInt(parts[1], 0), 0, SafeInt(parts[2], 0));
                    Find.CameraDriver.JumpToCurrentMapLoc(c);
                    return "镜头已跳到 " + c.x + "," + c.z;
                }

                case "log":
                {
                    var sb = new StringBuilder();
                    for (int i = 0; i < History.Count; i++) sb.AppendLine(History[i]);
                    return "最近命令：" + Environment.NewLine + sb;
                }

                case "goto":
                {
                    // goto <名字> : 让镜头跟到某个小人（只移动镜头，不碰 AI）
                    if (parts.Length < 2) return "用法：goto <名字>";
                    Pawn p = FindPawn(parts[1]);
                    if (p == null || !p.Spawned) return "找不到/不在图上：" + parts[1];
                    Find.CameraDriver.JumpToCurrentMapLoc(p.Position);
                    return "镜头已跳到 " + p.LabelShort + " (" + p.Position.x + "," + p.Position.z + ")";
                }

                default:
                    return "未知命令：" + verb + "（写 help 看列表）";
            }
        }

        // ---------------- 状态快照 ----------------

        static string BuildState()
        {
            Buf.Length = 0;
            Game game = Current.Game;
            Map map = Find.CurrentMap;

            Append("=== PannyTrainer 状态快照 ===");
            Append("时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            if (game == null || map == null)
            {
                Append("尚未进入地图（game/map 为空）");
                return Buf.ToString();
            }

            Append("游戏版本：" + VersionControl.CurrentVersionString + " (rev" + VersionControl.CurrentBuild + ")");
            Append("存档：进行中（GameInfo 无 fileName 字段，见坑 B2）");
            Append("地图：" + map.Parent.LabelCap + "  尺寸 " + map.Size.x + "x" + map.Size.z);
            Append("Ticks：" + Find.TickManager.TicksGame + "  天数：" + GenDate.DaysPassed);
            Append("速度：" + Find.TickManager.CurTimeSpeed + "  暂停：" + Find.TickManager.Paused);
            try { Append("室外温度：" + map.mapTemperature.OutdoorTemp.ToString("F1") + " ℃"); } catch { }

            Append("");
            Append("--- 我方单位 ---");
            DumpPawns(map, Faction.OfPlayer, 200);

            Append("");
            Append("--- 中立/敌对单位（仅计数与要点） ---");
            DumpOthers(map);

            Append("");
            Append("--- 载具（含炮塔/乘员槽反射明细） ---");
            DumpVehicles(map);

            Append("");
            Append("--- 探针命令历史 ---");
            for (int i = Math.Max(0, History.Count - 10); i < History.Count; i++)
                Append("  " + History[i]);

            return Buf.ToString();
        }

        static string BuildVehicleReport()
        {
            Buf.Length = 0;
            Append("=== 载具专项报告 " + DateTime.Now.ToString("HH:mm:ss") + " ===");
            Map map = Find.CurrentMap;
            if (map == null) { Append("没有当前地图"); return Buf.ToString(); }
            DumpVehicles(map);
            return Buf.ToString();
        }

        static void DumpPawns(Map map, Faction faction, int limit)
        {
            int shown = 0;
            IReadOnlyList<Pawn> all = map.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < all.Count && shown < limit; i++)
            {
                Pawn p = all[i];
                if (p == null || p.Dead || p.Faction != faction) continue;
                shown++;
                Append("  " + DescribePawn(p));
            }
            Append("  合计：" + shown);
        }

        static void DumpOthers(Map map)
        {
            int hostiles = 0, animals = 0, others = 0;
            IReadOnlyList<Pawn> all = map.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < all.Count; i++)
            {
                Pawn p = all[i];
                if (p == null || p.Dead) continue;
                if (p.Faction == Faction.OfPlayer) continue;
                if (p.RaceProps != null && p.RaceProps.Animal) { animals++; continue; }
                // 本移植版没有 Faction.HostileTo(f)：直接用关系枚举判断（坑 B2）
                bool hostile = false;
                try
                {
                    if (p.Faction != null)
                        hostile = p.Faction.RelationKindWith(Faction.OfPlayer) == FactionRelationKind.Hostile;
                }
                catch { }
                if (hostile) { hostiles++; continue; }
                others++;
            }
            Append("  敌对：" + hostiles + "  动物：" + animals + "  其他：" + others);
        }

        static string DescribePawn(Pawn p)
        {
            var sb = new StringBuilder();
            sb.Append(SafeLabel(p));
            sb.Append(" | ").Append(p.def != null ? p.def.defName : "?");
            sb.Append(" | HP=").Append(SafeHealth(p));
            if (p.Downed) sb.Append(" | 倒地");
            if (p.InMentalState) sb.Append(" | 精神异常");
            sb.Append(" | 位置=").Append(p.Position.x).Append(",").Append(p.Position.z);
            if (p.CurJobDef != null) sb.Append(" | 工作=").Append(p.CurJobDef.defName);
            if (p.equipment != null && p.equipment.Primary != null)
                sb.Append(" | 武器=").Append(SafeLabel(p.equipment.Primary));
            int bad = CountBadEquipment(p);
            if (bad > 0) sb.Append(" | ★武器栏异常物品=").Append(bad);
            return sb.ToString();
        }

        static void DumpVehicles(Map map)
        {
            int n = 0;
            IReadOnlyList<Pawn> all = map.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < all.Count; i++)
            {
                Pawn p = all[i];
                if (p == null || p.Dead || !p.Spawned) continue;
                if (p.GetType().Name.IndexOf("Vehicle", StringComparison.OrdinalIgnoreCase) < 0) continue;
                n++;
                DumpOneVehicle(p);
            }
            if (n == 0) Append("  （地图上没有载具类 Pawn）");
            else Append("  载具合计：" + n);
        }

        static void DumpOneVehicle(Pawn v)
        {
            Append("◆ " + SafeLabel(v) + " | " + v.def.defName + " | 派系=" + FactionName(v)
                   + " | 位置=" + v.Position.x + "," + v.Position.z + " | HP=" + SafeHealth(v));

            List<ThingComp> comps = v.AllComps;
            if (comps == null) { Append("   （没有组件）"); return; }

            for (int c = 0; c < comps.Count; c++)
            {
                ThingComp comp = comps[c];
                if (comp == null) continue;
                string cn = comp.GetType().Name;

                // 只详列和"能不能开火/有没有人"相关的组件，避免刷屏
                bool detail = cn.Contains("Turret") || cn.Contains("Seat") || cn.Contains("Role")
                              || cn.Contains("Fuel") || cn.Contains("Ammo") || cn.Contains("Mann");
                Append("   [组件] " + cn);
                if (!detail) continue;

                if (cn == "CompVehicleTurrets") DumpTurrets(comp);

                DumpFields(comp, "     ", 12);
            }
        }

        static void DumpTurrets(ThingComp comp)
        {
            try
            {
                PropertyInfo prop = comp.GetType().GetProperty("Turrets",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (prop == null) { Append("     （找不到 Turrets 属性）"); return; }
                object raw = prop.GetValue(comp, null);
                IEnumerable list = raw as IEnumerable;
                if (list == null) { Append("     （Turrets 为空）"); return; }

                int idx = 0;
                foreach (object turret in list)
                {
                    idx++;
                    if (turret == null) continue;
                    Append("     ▸ 炮塔" + idx + "：" + turret.GetType().Name);
                    DumpFields(turret, "        ", 16);

                    // 炮塔定义里的关键字段（容量/充能/弹种）
                    FieldInfo fDef = turret.GetType().GetField("def",
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (fDef != null)
                    {
                        object tdef = fDef.GetValue(turret);
                        if (tdef != null)
                        {
                            Def asDef = tdef as Def;
                            Append("        [def] " + (asDef != null ? asDef.defName : Format(tdef)));
                            string[] keys = { "magazineCapacity", "chargePerAmmoCount", "genericAmmo", "label" };
                            for (int k = 0; k < keys.Length; k++)
                            {
                                FieldInfo fk = tdef.GetType().GetField(keys[k],
                                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                                if (fk == null) continue;
                                Append("           " + keys[k] + " = " + Format(fk.GetValue(tdef)));
                            }
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Append("     （读 Turrets 失败：" + (e.InnerException ?? e).Message + "）");
            }
        }

        // 通用反射字段转储：任何对象的全部实例字段名=值（截断，集合只报数量）
        static void DumpFields(object obj, string indent, int maxFields)
        {
            if (obj == null) return;
            Type t = obj.GetType();
            FieldInfo[] fs = t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            int shown = 0;
            for (int i = 0; i < fs.Length && shown < maxFields; i++)
            {
                FieldInfo f = fs[i];
                if (f.Name.StartsWith("<")) continue; // 编译器生成的 backing field 不重复列出
                string val;
                try { val = Format(f.GetValue(obj)); }
                catch (Exception e) { val = "<读取失败:" + e.Message + ">"; }
                Append(indent + f.Name + " = " + val);
                shown++;
            }
        }

        static string Format(object v)
        {
            if (v == null) return "null";
            if (v is string) return (string)v;
            Pawn p = v as Pawn;
            if (p != null) return SafeLabel(p);
            Thing th = v as Thing;
            if (th != null) return SafeLabel(th);
            Def d = v as Def;
            if (d != null) return d.defName;
            IEnumerable en = v as IEnumerable;
            if (en != null)
            {
                int n = 0;
                foreach (object o in en) { n++; if (n > 50) break; }
                return "<" + v.GetType().Name + " 共" + n + "项>";
            }
            string s = v.ToString();
            if (s != null && s.Length > 60) s = s.Substring(0, 60) + "…";
            return s;
        }

        // ---------------- 小工具 ----------------

        static void Append(string s) { Buf.AppendLine(s); }

        static string SafeLabel(Thing t)
        {
            if (t == null) return "?";
            try { string s = t.LabelShort; return string.IsNullOrEmpty(s) ? t.def.defName : s; }
            catch { return t.def != null ? t.def.defName : "?"; }
        }

        static string SafeHealth(Pawn p)
        {
            try { return (p.health.summaryHealth.SummaryHealthPercent * 100f).ToString("F0") + "%"; }
            catch { return "?"; }
        }

        static string FactionName(Pawn p)
        {
            try { return p.Faction == null ? "无派系" : p.Faction.Name; }
            catch { return "?"; }
        }

        static int SafeInt(string s, int fallback)
        {
            int v;
            return int.TryParse(s, out v) ? v : fallback;
        }

        static Pawn FindPawn(string name)
        {
            Map map = Find.CurrentMap;
            if (map == null) return null;
            IReadOnlyList<Pawn> all = map.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < all.Count; i++)
            {
                Pawn p = all[i];
                if (p == null || p.Dead) continue;
                string l = SafeLabel(p);
                if (l == name) return p;
            }
            for (int i = 0; i < all.Count; i++)
            {
                Pawn p = all[i];
                if (p == null || p.Dead) continue;
                string l = SafeLabel(p);
                if (!string.IsNullOrEmpty(l) && (l.StartsWith(name) || name.StartsWith(l))) return p;
            }
            return null;
        }

        // 复用 PawnManager 里已验证的"武器栏混入衣物"清理逻辑（私有方法，反射调用）
        static MethodInfo _strip;
        static int StripBadEquipment(Pawn p)
        {
            try
            {
                if (_strip == null)
                    _strip = typeof(PawnManager).GetMethod("StripBadEquipment",
                        BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                if (_strip == null) return 0;
                object r = _strip.Invoke(null, new object[] { p });
                return r == null ? 0 : Convert.ToInt32(r);
            }
            catch { return 0; }
        }

        // 只读检查：武器栏里混进了带 CompApparel 的东西（即坑 B18 的卡死前兆）
        static int CountBadEquipment(Pawn p)
        {
            try
            {
                if (p.equipment == null) return 0;
                IEnumerable list = p.equipment.AllEquipmentListForReading;
                if (list == null) return 0;
                int bad = 0;
                foreach (object o in list)
                {
                    ThingWithComps twc = o as ThingWithComps;
                    if (twc == null || twc.AllComps == null) continue;
                    for (int i = 0; i < twc.AllComps.Count; i++)
                    {
                        ThingComp c = twc.AllComps[i];
                        if (c != null && c.GetType().Name == "CompApparel") { bad++; break; }
                    }
                }
                return bad;
            }
            catch { return 0; }
        }

        static void TryWrite(string path, string content)
        {
            try { File.WriteAllText(path, content, new UTF8Encoding(false)); }
            catch (Exception e) { Log.Warning("[Probe] 写文件失败：" + path + " / " + e.Message); }
        }

        static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception e) { Log.Warning("[Probe] 删文件失败：" + path + " / " + e.Message); }
        }

        public override void ExposeData() { }
    }
}
