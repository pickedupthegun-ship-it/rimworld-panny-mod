using System;
using Verse;
using RimWorld;

namespace PannyTrainer
{
    // 炮塔自动补弹：开启后每 60 tick 把地图上我方弹药类武器的弹匣补满。
    // 一键按钮只补一次，这个开关负责"持续输出"。
    public class AutoRefillComponent : GameComponent
    {
        public AutoRefillComponent(Game g) { }

        static bool logged;

        public override void GameComponentTick()
        {
            try { TestFireOnce(); } catch (Exception) { }
            if (!TrainerSettings.AutoRefillAmmo) { logged = false; return; }

            TickManager tm = Find.TickManager;
            if (tm == null || tm.TicksGame % 60 != 0) return;

            if (!logged)
            {
                logged = true;
                Log.Message("[PannyTrainer] 炮塔自动补弹已生效（每 60 tick 补满一次）");
            }

            try
            {
                AmmoUtil.Fill();
                AmmoUtil.FillTurretFuel();
            }
            catch (Exception e)
            {
                if (logged)
                {
                    logged = false;
                    Log.Warning("[PannyTrainer] 自动补弹异常（已暂停本功能）: " + e.Message);
                }
            }
        }

        // 尝试把一名空闲殖民者放进炮手位（反射探测多种签名）
        static void TryBoardGunner(Pawn vehicle, object compTurrets)
        {
            try
            {
                Pawn crew = null;
                var all = Find.CurrentMap.mapPawns.AllPawnsSpawned;
                for (int i = 0; i < all.Count; i++)
                {
                    Pawn c = all[i];
                    if (c == null || c.Dead || !c.Spawned) continue;
                    if (c.Faction != Faction.OfPlayer) continue;
                    if (!c.IsColonistPlayerControlled) continue;
                    if (c.GetType().Name.Contains("Vehicle")) continue;
                    if (c.ParentHolder is Pawn && c.ParentHolder.GetType().Name.Contains("Vehicle")) continue;
                    if (!c.Downed) { crew = c; break; }
                }
                if (crew == null) { Log.Warning("[PannyTrainer] 自测: 没有空闲殖民者可上车"); return; }

                // 取乘员位：VehiclePawn.handlers 里每个 VehicleRoleHandler 有 roleKey/role
                object role = null;
                var fh = vehicle.GetType().GetField("handlers",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                var en = fh != null ? fh.GetValue(vehicle) as System.Collections.IEnumerable : null;
                if (en != null)
                {
                    foreach (object h in en)
                    {
                        System.Reflection.FieldInfo fk = h.GetType().GetField("roleKey",
                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                        object kv = fk != null ? fk.GetValue(h) : null;
                        string ks = kv != null ? kv.ToString() : "";
                        if (ks.ToLowerInvariant().Contains("gunner")) { role = h; break; }
                        if (role == null) role = h;
                    }
                }
                if (role == null) { Log.Warning("[PannyTrainer] 自测: 没找到 handlers/VehicleRoleHandler"); return; }

                const System.Reflection.BindingFlags F2 =
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                var ms = vehicle.GetType().GetMethods(F2);
                foreach (var m in ms)
                {
                    if (m.Name != "TryAddPawn" && m.Name != "AddRole") continue;
                    var ps = m.GetParameters();
                    object[] args = new object[ps.Length];
                    bool ok = true;
                    for (int i = 0; i < ps.Length; i++)
                    {
                        Type pt = ps[i].ParameterType;
                        if (pt.IsAssignableFrom(crew.GetType()) || pt.Name == "Pawn") args[i] = crew;
                        else if (pt.IsAssignableFrom(role.GetType()) || pt.Name.Contains("VehicleRole")) args[i] = role;
                        else if (pt == typeof(string)) args[i] = "gunner";
                        else ok = false;
                    }
                    if (!ok) continue;
                    try
                    {
                        object rv = m.Invoke(vehicle, args);
                        Log.Message("[PannyTrainer] 自测: 已尝试上车 " + m.Name + "(" + ps.Length + " 参数) → 返回 " + rv);
                        return;
                    }
                    catch (Exception e3)
                    {
                        Log.Message("[PannyTrainer] 自测: " + m.Name + "(" + ps.Length + " 参数) 失败: " + e3.InnerException?.Message);
                    }
                }
                Log.Warning("[PannyTrainer] 自测: 没有可用的上车方法签名");
            }
            catch (Exception e)
            {
                Log.Warning("[PannyTrainer] 自测上车异常: " + e.Message);
            }
        }

        // ---- 临时自测：文件触发，对当前地图第一辆载具的炮塔强制开一炮并记录结果 ----
        // 用法：在 persistentDataPath 放 PannyTrainer_TestFire.txt；执行后自动删除。
        static void TestFireOnce()
        {
            if (Find.CurrentMap == null) return;
            string path = System.IO.Path.Combine(UnityEngine.Application.persistentDataPath, "PannyTrainer_TestFire.txt");
            if (!System.IO.File.Exists(path)) return;

            string mode = "fire";
            try { mode = (System.IO.File.ReadAllText(path) ?? "").Trim().ToLowerInvariant(); } catch (Exception) { }
            try { System.IO.File.Delete(path); } catch (Exception) { }

            const System.Reflection.BindingFlags F =
                System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.Public |
                System.Reflection.BindingFlags.NonPublic;

            System.Collections.Generic.IReadOnlyList<Pawn> all = Find.CurrentMap.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < all.Count; i++)
            {
                Pawn p = all[i];
                if (p == null || !p.Spawned) continue;
                if (!p.GetType().Name.Contains("Vehicle")) continue;

                object comp = null;
                for (int c = 0; c < p.AllComps.Count; c++)
                    if (p.AllComps[c].GetType().Name == "CompVehicleTurrets") { comp = p.AllComps[c]; break; }
                if (comp == null) continue;

                object turrets = comp.GetType().GetProperty("Turrets", F).GetValue(comp, null);
                var en = turrets as System.Collections.IEnumerable;
                if (en == null) continue;
                foreach (object t in en)
                {
                    Type tt = t.GetType();
                    object ready = tt.GetProperty("ReadyToFire", F).GetValue(t, null);
                    object manned = tt.GetProperty("IsManned", F).GetValue(t, null);
                    object ammo = tt.GetProperty("HasAmmo", F).GetValue(t, null);
                    object reload = tt.GetProperty("ReloadTicks", F).GetValue(t, null);
                    Log.Message("[PannyTrainer] 自测开火: 车=" + p.LabelShort + " 炮=" + tt.Name
                        + " Ready=" + ready + " Manned=" + manned + " Ammo=" + ammo + " Reload=" + reload);
                    if (mode.Contains("board"))
                    {
                        if (!(bool)manned) { TryBoardGunner(p, comp); TryBoardGunner(p, comp); }
                        return;
                    }
                    if (!(bool)manned) { Log.Warning("[PannyTrainer] 自测: 当前仍无人操作，先 board 再 fire"); return; }
                    try { tt.GetMethod("RecacheMannedStatus", F).Invoke(t, null); } catch (Exception) { }
                    try
                    {
                        tt.GetMethod("FireTurret", F).Invoke(t, null);
                        Log.Message("[PannyTrainer] 自测开火: FireTurret 调用返回，无异常");
                    }
                    catch (Exception e2)
                    {
                        Exception inner = (e2 is System.Reflection.TargetInvocationException && e2.InnerException != null) ? e2.InnerException : e2;
                        Log.Warning("[PannyTrainer] 自测开火失败: " + inner.GetType().Name + ": " + inner.Message);
                    }
                    return;
                }
            }
            Log.Warning("[PannyTrainer] 自测开火: 当前地图没找到带炮塔的载具");
        }

        public override void ExposeData() { }
    }
}
