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

        public override void ExposeData() { }
    }
}
