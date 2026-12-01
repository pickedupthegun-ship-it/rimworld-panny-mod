using System;
using RimWorld;
using Verse;

namespace PannyTrainer
{
    // 无限电力：定期把我方所有电池充满。
    // 走 PowerNetManager.AllNetsListForReading，只遍历"电网"，不遍历地图上的物体 ——
    // 后者在成熟存档里是几万条，每 30 tick 扫一遍会明显掉帧。
    // 说明：本功能要求基地至少有一块电池（电池是储能单位，没有电池就无处"充满"）。
    public class InfinitePowerComponent : GameComponent
    {
        public InfinitePowerComponent(Game g) { }

        static bool loggedOn;

        public override void GameComponentTick()
        {
            if (!TrainerSettings.InfinitePower) { loggedOn = false; return; }

            TickManager tm = Find.TickManager;
            if (tm == null || tm.TicksGame % 30 != 0) return;

            if (!loggedOn)
            {
                loggedOn = true;
                Log.Message("[PannyTrainer] 无限电力已生效（每 30 tick 充满全部电池）");
            }

            try
            {
                foreach (Map m in Find.Maps)
                {
                    PowerNetManager pnm = m.powerNetManager;
                    if (pnm == null) continue;
                    var nets = pnm.AllNetsListForReading;
                    if (nets == null) continue;

                    for (int i = 0; i < nets.Count; i++)
                    {
                        PowerNet net = nets[i];
                        if (net == null || net.batteryComps == null) continue;
                        for (int j = 0; j < net.batteryComps.Count; j++)
                        {
                            CompPowerBattery bat = net.batteryComps[j];
                            if (bat != null) bat.SetStoredEnergyPct(1f);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                // 只报一次，避免每 30 tick 刷屏
                if (loggedOn)
                {
                    loggedOn = false;
                    Log.Warning("[PannyTrainer] 无限电力执行失败（已停用本帧）: " + e.Message);
                }
            }
        }

        public override void ExposeData()
        {
            // 无存档状态：开关注记在 PannyTrainer_Settings.txt，不污染存档
        }
    }
}
