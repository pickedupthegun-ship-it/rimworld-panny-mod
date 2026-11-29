using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PannyTrainer
{
    // 载具加油：通过反射调用 Vehicle Framework 的 CompFueledTravel，
    // 不硬引用 Vehicles.dll —— 载具 mod 被禁用时本 mod 依然能正常启动。
    public static class RefuelUtil
    {
        private static Type compType;
        private static bool typeSearched;

        private static Type CompType
        {
            get
            {
                if (!typeSearched)
                {
                    typeSearched = true;
                    compType = AccessTools.TypeByName("Vehicles.CompFueledTravel");
                }
                return compType;
            }
        }

        public static bool Available => CompType != null;

        private static object Get(object comp, string prop)
        {
            try { return AccessTools.Property(CompType, prop)?.GetValue(comp); }
            catch { return null; }
        }

        // 返回 (我方载具总数, 需要加油的数量)
        public static void Count(out int total, out int need)
        {
            total = 0; need = 0;
            if (!Available) return;
            foreach (Pawn p in AllOurVehicles())
            {
                total++;
                object comp = FindComp(p);
                if (comp == null) continue;
                try
                {
                    float toFull = Convert.ToSingle(Get(comp, "FuelCountToFull") ?? 0f);
                    if (toFull > 0.01f) need++;
                }
                catch { }
            }
        }

        public static int FillAll()
        {
            int filled = 0;
            if (!Available) return 0;
            var refuel = AccessTools.Method(CompType, "Refuel", new[] { typeof(float) });
            if (refuel == null) return 0;
            foreach (Pawn p in AllOurVehicles())
            {
                object comp = FindComp(p);
                if (comp == null) continue;
                try
                {
                    float toFull = Convert.ToSingle(Get(comp, "FuelCountToFull") ?? 0f);
                    if (toFull <= 0.01f) continue;
                    refuel.Invoke(comp, new object[] { toFull });
                    filled++;
                }
                catch (Exception e)
                {
                    Log.Warning("[PannyTrainer] 载具加油失败(" + (p.LabelShort ?? "?") + "): " + e.Message);
                }
            }
            return filled;
        }

        private static IEnumerable<Pawn> AllOurVehicles()
        {
            var list = new List<Pawn>();
            try
            {
                foreach (Map m in Find.Maps)
                    foreach (Pawn p in m.mapPawns.AllPawnsSpawned)
                        if (p != null && !p.Dead && p.Faction == Faction.OfPlayer
                            && p.GetType().FullName != null && p.GetType().FullName.StartsWith("Vehicles.")
                            && FindComp(p) != null)
                            list.Add(p);
            }
            catch { }
            return list;
        }

        private static object FindComp(Pawn p)
        {
            if (!Available || p.AllComps == null) return null;
            foreach (ThingComp c in p.AllComps)
                if (CompType.IsInstanceOfType(c)) return c;
            return null;
        }

        // 诊断用：把当前状态写进日志
        public static string DiagnosticLine()
        {
            var sb = new StringBuilder("[PannyTrainer][诊断] ");
            sb.Append("上帝模式=").Append(DebugSettings.godMode ? "开" : "关");
            sb.Append(" | ShortCircuit=").Append(DefDatabase<IncidentDef>.GetNamedSilentFail("ShortCircuit") == null ? "已移除" : "仍存在");
            sb.Append(" | 免材料配方=").Append(DefDatabase<RecipeDef>.AllDefsListForReading.Count(r => r.ingredients == null || r.ingredients.Count == 0));
            int total, need; Count(out total, out need);
            sb.Append(" | 我方载具=").Append(total).Append("(缺油 ").Append(need).Append(")");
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
                        if (t is Corpse c && c.InnerPawn != null && HealUtil.IsOursDead(c.InnerPawn)) dead++;
                sb.Append(" | 当前地图 殖民者=").Append(col).Append(" 囚犯=").Append(pri).Append(" 动物=").Append(ani);
                sb.Append(" | 待复活=").Append(dead);
            }
            return sb.ToString();
        }
    }
}
