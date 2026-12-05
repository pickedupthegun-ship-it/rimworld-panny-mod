using System;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PannyTrainer
{
    // 温度保险丝 + 黑科技温度建筑空引用防护。
    // 起因（2026-12-04 排查）：
    //   1) 大型制冷机（DBH FreezerUnit）+ 大气大修接管后，密闭小房间温度可能瞬间冲到上千度
    //      或跌到极端低温。本组件作为最后一道防线，把房间温度夹回可玩范围。
    //   2) 黑科技（HKJ）的 HKJ_Building_ControlTemperature 在被拆成 MinifiedThing 后
    //      仍每 tick 执行 Tick()，Map 为 null 导致 NullReferenceException（日志里刷了 4.6 万条）。
    //      这里加 Prefix：没有有效地图就跳过，避免刷屏卡顿。
    public static class TempGuard
    {
        // 触发阈值：真失控才介入（实测正常热源房可稳定在 121℃ 左右，阈值过低会自己制造
        // "压回→涨回"的反复触发循环）
        public const float MaxTemp = 150f;
        public const float MinTemp = -100f;

        // 真触发时压回到这个范围
        public const float ClampMax = 120f;
        public const float ClampMin = -80f;

        // 单次最多修几个房间，避免大地图一次性卡顿
        const int MaxFixPerPass = 300;

        static int _frames;
        static int _fixedTotal;
        static bool _warned;
        static string _firstDetail;

        public static void TickGuard()
        {
            if (!TrainerSettings.TempGuard) return;

            // 用帧计数而不是 TicksGame 取模：多倍速下 TicksGame 会跳过 30 的整数倍
            if (++_frames % 30 != 0) return;

            try
            {
                int fixedCount = 0;
                foreach (Map map in Find.Maps)
                {
                    if (map == null || map.regionGrid == null) continue;
                    var rooms = map.regionGrid.AllRooms;
                    if (rooms == null) continue;

                    for (int i = 0; i < rooms.Count; i++)
                    {
                        Room room = rooms[i];
                        if (room == null || room.CellCount < 1) continue;

                        // 室外区域温度由天气决定，压回去下一帧就会被重新覆盖，属于无效修正
                        // （实测会导致每 0.5 秒触发一次、累计上千次的空转），必须跳过。
                        bool outdoor;
                        try { outdoor = room.UsesOutdoorTemperature; } catch { outdoor = true; }
                        if (outdoor) continue;

                        float t;
                        try { t = room.Temperature; } catch { continue; }

                        // 只在首次需要记录时才去取一个坐标（Cells 是不可索引集合）
                        string cellStr = "?";
                        if ((t > MaxTemp || t < MinTemp) && _firstDetail == null)
                        {
                            try
                            {
                                foreach (IntVec3 cc in room.Cells) { cellStr = cc.ToString(); break; }
                            }
                            catch { }
                        }

                        if (t > MaxTemp)
                        {
                            try
                            {
                                if (_firstDetail == null)
                                    _firstDetail = "首个房间 " + cellStr + " 温度 " + t.ToString("F1") + "℃ → " + ClampMax;
                                room.Temperature = ClampMax; fixedCount++;
                            }
                            catch { }
                        }
                        else if (t < MinTemp)
                        {
                            try
                            {
                                if (_firstDetail == null)
                                    _firstDetail = "首个房间 " + cellStr + " 温度 " + t.ToString("F1") + "℃ → " + ClampMin;
                                room.Temperature = ClampMin; fixedCount++;
                            }
                            catch { }
                        }

                        if (fixedCount >= MaxFixPerPass) break;
                    }
                    if (fixedCount >= MaxFixPerPass) break;
                }

                if (fixedCount > 0)
                {
                    _fixedTotal += fixedCount;
                    // 用 Message 而非 Warning：Warning 会在游戏里弹黄字，纯属打扰
                    Log.Message("[PannyTrainer] 温度熔断：修正 " + fixedCount + " 个房间（累计 " + _fixedTotal + " 次）"
                                + (_firstDetail == null ? "" : " | " + _firstDetail));
                    _firstDetail = null;
                }
            }
            catch (Exception e)
            {
                if (!_warned)
                {
                    _warned = true;
                    Log.Warning("[PannyTrainer] 温度熔断执行失败（本次游戏内不再重复提示）: " + e.Message);
                }
            }
        }

        // 黑科技温度建筑的 Tick 前置检查：未安装 / 无地图 / 未生成 → 直接跳过
        public static bool HkjTickPrefix(Thing __instance)
        {
            try
            {
                if (__instance == null) return false;
                if (!__instance.Spawned) return false;
                if (__instance.Map == null) return false;
                return true;
            }
            catch { return false; }
        }

        public static void PatchHkj()
        {
            try
            {
                Type t = AccessTools.TypeByName("RimWorld.HKJ_Building_ControlTemperature");
                if (t == null)
                {
                    Log.Message("[PannyTrainer] 未检测到黑科技温度建筑，跳过其空引用防护。");
                    return;
                }
                var m = AccessTools.Method(t, "Tick");
                if (m == null)
                {
                    Log.Warning("[PannyTrainer] 黑科技温度建筑 Tick 未找到，防护未注册。");
                    return;
                }
                var h = new Harmony("panny.trainer.hkj");
                h.Patch(m, prefix: new HarmonyMethod(typeof(TempGuard), nameof(HkjTickPrefix)));
                Log.Message("[PannyTrainer] 黑科技温度建筑空引用防护已注册。");
            }
            catch (Exception e)
            {
                Log.Warning("[PannyTrainer] 黑科技防护注册失败: " + e.Message);
            }
        }
    }

    public class TempGuardComponent : GameComponent
    {
        public TempGuardComponent(Game g) { }

        static bool loggedOn;

        public override void GameComponentTick()
        {
            if (!TrainerSettings.TempGuard) { loggedOn = false; return; }
            if (!loggedOn)
            {
                loggedOn = true;
                Log.Message("[PannyTrainer] 温度熔断已启用（区间 " + TempGuard.MinTemp + " ~ " + TempGuard.MaxTemp + " ℃）");
            }
            TempGuard.TickGuard();
        }

        public override void ExposeData()
        {
            // 无存档状态
        }
    }
}
