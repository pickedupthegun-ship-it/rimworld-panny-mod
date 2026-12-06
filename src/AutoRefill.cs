using System;
using Verse;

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

        // ---- 临时自测：文件触发，对当前地图第一辆载具的炮塔强制开一炮并记录结果 ----
        // 用法：在 persistentDataPath 放 PannyTrainer_TestFire.txt；执行后自动删除。
        static void TestFireOnce()
        {
            if (Find.CurrentMap == null) return;
            string path = System.IO.Path.Combine(UnityEngine.Application.persistentDataPath, "PannyTrainer_TestFire.txt");
            if (!System.IO.File.Exists(path)) return;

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
