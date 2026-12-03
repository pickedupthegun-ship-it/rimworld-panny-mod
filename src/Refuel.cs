using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PannyTrainer
{
    // 通用加油：不写死任何载具 mod 的类型。
    // 做法：遍历我方所有 Thing（含载具 Pawn 与建筑类载具），
    // 找出"组件类名里带 Fuel"的组件，再按 属性可写 / Refuel(float) / 私有字段 的顺序尝试填充。
    // 组件细节会写进诊断日志，便于定位未知实现。
    public static class FuelUtil
    {
        private static readonly string[] CapNames = { "FuelCapacity", "Capacity", "fuelCapacity" };
        private static readonly string[] CurNames = { "Fuel", "FuelLevel", "fuel", "currentFuel" };

        public static bool Available => true;

        private static IEnumerable<Thing> PlayerThings()
        {
            var seen = new HashSet<Thing>();
            foreach (Map m in Find.Maps)
            {
                foreach (Pawn p in m.mapPawns.AllPawnsSpawned)
                    if (p != null && !p.Dead && p.Faction == Faction.OfPlayer && seen.Add(p)) yield return p;
                foreach (Thing t in m.listerThings.AllThings)
                    if (t != null && !t.Destroyed && t.Faction == Faction.OfPlayer && !(t is Pawn) && seen.Add(t)) yield return t;
            }
        }

        private static IEnumerable<ThingComp> FuelComps(Thing t)
        {
            ThingWithComps twc = t as ThingWithComps;
            if (twc == null || twc.AllComps == null) yield break;
            foreach (ThingComp c in twc.AllComps)
            {
                if (c == null) continue;
                string n = c.GetType().Name.ToLowerInvariant();
                if (n.Contains("fuel") || n.Contains("refuel")) yield return c;
            }
        }

        private static object FindMemberValue(object obj, string[] names)
        {
            Type t = obj.GetType();
            foreach (string nm in names)
            {
                PropertyInfo pi = t.GetProperty(nm, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (pi != null && pi.CanRead && pi.GetIndexParameters().Length == 0)
                {
                    try { return pi.GetValue(obj); } catch { }
                }
                FieldInfo fi = t.GetField(nm, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (fi != null)
                {
                    try { return fi.GetValue(obj); } catch { }
                }
            }
            // 尝试从 Props 读容量
            PropertyInfo props = t.GetProperty("Props");
            if (props != null)
            {
                object pr = null;
                try { pr = props.GetValue(obj); } catch { }
                if (pr != null)
                {
                    Type pt = pr.GetType();
                    foreach (string nm in names)
                    {
                        PropertyInfo ppi = pt.GetProperty(nm, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                        if (ppi != null) { try { return ppi.GetValue(pr); } catch { } }
                        FieldInfo pfi = pt.GetField(nm, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                        if (pfi != null) { try { return pfi.GetValue(pr); } catch { } }
                    }
                }
            }
            return null;
        }

        private static bool TryLevels(ThingComp c, out float cur, out float max)
        {
            cur = max = 0f;
            object cu = FindMemberValue(c, CurNames);
            object ca = FindMemberValue(c, CapNames);
            if (cu == null || ca == null) return false;
            try { cur = Convert.ToSingle(cu); max = Convert.ToSingle(ca); }
            catch { return false; }
            return max > 0.01f;
        }

        private static bool TryFill(ThingComp c, float remaining, out string how)
        {
            how = null;
            Type t = c.GetType();
            // 1) 可写的 Fuel 属性
            foreach (string nm in CurNames)
            {
                PropertyInfo pi = t.GetProperty(nm, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (pi != null && pi.CanWrite && pi.GetIndexParameters().Length == 0)
                {
                    try
                    {
                        object ca = FindMemberValue(c, CapNames);
                        if (ca == null) continue;
                        pi.SetValue(c, Convert.ChangeType(ca, pi.PropertyType));
                        how = "set:" + nm;
                        return true;
                    }
                    catch { }
                }
            }
            // 2) Refuel(float)
            foreach (MethodInfo mi in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                if (mi.Name != "Refuel") continue;
                ParameterInfo[] ps = mi.GetParameters();
                if (ps.Length == 1 && ps[0].ParameterType == typeof(float))
                {
                    try { mi.Invoke(c, new object[] { remaining }); how = "Refuel(float)"; return true; }
                    catch { }
                }
            }
            // 3) 私有字段直写
            foreach (string nm in CurNames)
            {
                FieldInfo fi = t.GetField(nm, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (fi == null) continue;
                try
                {
                    object ca = FindMemberValue(c, CapNames);
                    if (ca == null) continue;
                    fi.SetValue(c, Convert.ChangeType(ca, fi.FieldType));
                    how = "field:" + nm;
                    return true;
                }
                catch { }
            }
            return false;
        }

        // 原版 CompRefuelable 默认是火炬/炉灶/发射台这类燃烧设施，不算载具油箱。
        // 但穿梭机/运输机（例如沃芬重型运输机 Wolfein_Shuttle）也用 CompRefuelable 存化学燃料，
        // 必须放行——否则"一键补充燃料"会把整架飞机漏掉。
        // 判定：CompRefuelable 且不具备发射能力、也不是 Pawn 载具 → 才算燃烧设施。
        public static bool IsBurningFacility(ThingComp c, Thing t)
        {
            if (c.GetType().Name != "CompRefuelable") return false;
            if (t is Pawn) return false;                  // 载具 Pawn 一律算油箱
            ThingWithComps twc = t as ThingWithComps;
            if (twc != null && twc.AllComps != null)
            {
                foreach (ThingComp x in twc.AllComps)
                {
                    if (x == null) continue;
                    string xn = x.GetType().Name;
                    // 带发射组件的 = 穿梭机/运输机，不是燃烧设施
                    if (xn.Contains("Launchable") || xn.Contains("TransportShip") || xn.Contains("Aerocraft"))
                        return false;
                }
            }
            return true;
        }

        public static void Count(out int total, out int need)
        {
            total = 0; need = 0;
            foreach (Thing t in PlayerThings())
            {
                foreach (ThingComp c in FuelComps(t))
                {
                    if (IsBurningFacility(c, t)) continue;
                    float cur, max;
                    if (!TryLevels(c, out cur, out max)) continue;
                    total++;
                    if (cur < max - 0.01f) need++;
                }
            }
        }

        // 全部燃料组件清单（含燃烧设施），用于诊断
        public static string ListAll()
        {
            var sb = new StringBuilder("[PannyTrainer][诊断-燃料清单] ");
            int burn = 0, veh = 0;
            var names = new List<string>();
            foreach (Thing t in PlayerThings())
            {
                foreach (ThingComp c in FuelComps(t))
                {
                    float cur, max;
                    bool ok = TryLevels(c, out cur, out max);
                    if (IsBurningFacility(c, t)) burn++;
                    else { veh++; names.Add((t.LabelShort ?? "?") + "/" + c.GetType().Name + (ok ? (" " + cur + "/" + max) : "")); }
                }
            }
            sb.Append("载具类=").Append(veh).Append(" 燃烧设施类=").Append(burn);
            sb.Append(" | 载具明细: ").Append(names.Count == 0 ? "无" : string.Join("; ", names.ToArray()));
            return sb.ToString();
        }

        public static int FillAll()
        {
            int filled = 0;
            foreach (Thing t in PlayerThings())
            {
                foreach (ThingComp c in FuelComps(t))
                {
                    if (IsBurningFacility(c, t)) continue;
                    float cur, max;
                    if (!TryLevels(c, out cur, out max)) continue;
                    if (cur >= max - 0.01f) continue;
                    string how;
                    if (TryFill(c, max - cur, out how))
                    {
                        filled++;
                        Log.Message("[PannyTrainer] 加油成功 " + (t.LabelShort ?? "?") + " / " + c.GetType().Name + " (" + how + ")");
                    }
                    else
                    {
                        Log.Warning("[PannyTrainer] 加油失败 " + (t.LabelShort ?? "?") + " / " + c.GetType().Name + "（未找到可写入口）");
                    }
                }
            }
            return filled;
        }

        // 诊断：把选中目标的组件细节写进日志
        public static string DumpSelected()
        {
            var sb = new StringBuilder("[PannyTrainer][诊断-选中] ");
            Thing sel = Find.Selector?.SingleSelectedThing;
            if (sel == null) return sb.Append("未选中任何目标").ToString();
            sb.Append(sel.LabelShort).Append(" (").Append(sel.GetType().FullName).Append(")");
            ThingWithComps selComps = sel as ThingWithComps;
            if (selComps != null && selComps.AllComps != null)
            {
                foreach (ThingComp c in selComps.AllComps)
                {
                    Type ct = c.GetType();
                    string cn = ct.Name;
                    if (!cn.ToLowerInvariant().Contains("fuel") && !cn.ToLowerInvariant().Contains("refuel")) continue;
                    sb.Append(" || ").Append(cn).Append(": ");
                    var parts = new List<string>();
                    foreach (PropertyInfo pi in ct.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                    {
                        if (!pi.Name.ToLowerInvariant().Contains("fuel") || pi.GetIndexParameters().Length > 0) continue;
                        try { parts.Add(pi.Name + "=" + pi.GetValue(c)); } catch { }
                    }
                    foreach (FieldInfo fi in ct.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                    {
                        if (!fi.Name.ToLowerInvariant().Contains("fuel")) continue;
                        try { parts.Add(fi.Name + "=" + fi.GetValue(c)); } catch { }
                    }
                    sb.Append(string.Join(", ", parts.ToArray()));
                }
            }
            return sb.ToString();
        }

        public static string DiagnosticLine()
        {
            var sb = new StringBuilder("[PannyTrainer][诊断] ");
            sb.Append("上帝模式=").Append(DebugSettings.godMode ? "开" : "关");
            sb.Append(" | ShortCircuit=").Append(DefDatabase<IncidentDef>.GetNamedSilentFail("ShortCircuit") == null ? "已移除" : "仍存在");
            int total, need; Count(out total, out need);
            sb.Append(" | 我方燃料组件=").Append(total).Append("(未满 ").Append(need).Append(")");
            Map m = Find.CurrentMap;
            if (m != null)
            {
                int col = 0, pri = 0, ani = 0, dead = 0;
                foreach (Pawn p in m.mapPawns.AllPawnsSpawned)
                {
                    if (p.IsColonistPlayerControlled) col++;
                    else if (p.IsPrisonerOfColony || p.IsSlaveOfColony) pri++;
                    else if (p.RaceProps != null && p.RaceProps.Animal && p.Faction == Faction.OfPlayer) ani++;
                }
                foreach (Map mm in Find.Maps)
                    foreach (Thing t in mm.listerThings.AllThings)
                        if (t is Corpse c && c.InnerPawn != null && HealUtil.BelongsToPlayer(c.InnerPawn)) dead++;
                sb.Append(" | 当前地图 殖民者=").Append(col).Append(" 囚犯=").Append(pri).Append(" 动物=").Append(ani);
                sb.Append(" | 待复活=").Append(dead);
            }
            return sb.ToString();
        }
    }
}
