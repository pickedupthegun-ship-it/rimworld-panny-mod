using System;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace PannyTrainer
{
    // 居住区绝对安全：划分了居住区的格子里，禁止一切爆炸与起火
    // 覆盖范围（反汇编确认的调用链）：
    //   GenExplosion.DoExplosion      —— 一切爆炸的总闸门（30 个调用者：电池/短路/榴弹/迫击炮/闪电/地雷…）
    //   FireUtility.TryStartFireIn / TryAttachFire —— 一切起火
    //   ShortCircuitUtility.DoShortCircuit / TryShortCircuitInRain —— 短路事件本体（含雨天短路）
    public static class HomeSafety
    {
        public static bool InHome(Map map, IntVec3 c)
        {
            if (map == null || map.areaManager == null) return false;
            var home = map.areaManager.Home;
            return home != null && home[c];
        }

        // 爆炸波及判定：中心或半径内任一格属于居住区，就整次爆炸取消
        public static bool AffectsHome(Map map, IntVec3 center, float radius)
        {
            if (map == null) return false;
            if (InHome(map, center)) return true;
            int r = Mathf.CeilToInt(radius);
            for (int dx = -r; dx <= r; dx++)
                for (int dz = -r; dz <= r; dz++)
                    if (dx * dx + dz * dz <= radius * radius + 0.01f &&
                        InHome(map, center + new IntVec3(dx, 0, dz)))
                        return true;
            return false;
        }

        // 防日志刷屏：同一时刻只记一条
        static int _lastLogTick = -9999;
        public static void Note(string what)
        {
            try
            {
                if (Find.TickManager == null) return;
                if (Find.TickManager.TicksGame - _lastLogTick < 120) return;
                _lastLogTick = Find.TickManager.TicksGame;
            }
            catch { }
            Log.Message("[PannyTrainer] 居住区已拦截：" + what);
        }
    }

    [StaticConstructorOnStartup]
    public static class HomeSafetyBoot
    {
        static System.Reflection.MethodInfo Find(System.Type t, string name)
        {
            foreach (var m in t.GetMethods(
                System.Reflection.BindingFlags.Public |
                System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Static |
                System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.DeclaredOnly))
                if (m.Name == name) return m;
            Log.Warning("[PannyTrainer] 禁爆：未找到方法 " + t.Name + "." + name);
            return null;
        }

        static HomeSafetyBoot()
        {
            try
            {
                var h = new Harmony("panny.trainer.homesafety");
                int n = 0;

                var m1 = Find(typeof(GenExplosion), "DoExplosion");
                if (m1 != null)
                {
                    h.Patch(m1, prefix: new HarmonyMethod(typeof(Patch_NoExplosion), nameof(Patch_NoExplosion.Prefix)));
                    n++;
                }

                var m2 = Find(typeof(FireUtility), "TryStartFireIn");
                if (m2 != null)
                {
                    h.Patch(m2, prefix: new HarmonyMethod(typeof(Patch_NoFire), nameof(Patch_NoFire.Prefix)));
                    n++;
                }

                var m3 = Find(typeof(FireUtility), "TryAttachFire");
                if (m3 != null)
                {
                    h.Patch(m3, prefix: new HarmonyMethod(typeof(Patch_NoFireAttach), nameof(Patch_NoFireAttach.Prefix)));
                    n++;
                }

                var m4 = Find(typeof(ShortCircuitUtility), "DoShortCircuit");
                if (m4 != null)
                {
                    h.Patch(m4, prefix: new HarmonyMethod(typeof(Patch_NoShort), nameof(Patch_NoShort.Prefix)));
                    n++;
                }

                var m5 = Find(typeof(ShortCircuitUtility), "TryShortCircuitInRain");
                if (m5 != null)
                {
                    h.Patch(m5, prefix: new HarmonyMethod(typeof(Patch_NoRainShort), nameof(Patch_NoRainShort.Prefix)));
                    n++;
                }

                Log.Message("[PannyTrainer] 居住区禁爆补丁已注册，方法数=" + n + "/5");
            }
            catch (Exception e)
            {
                Log.Error("[PannyTrainer] 居住区禁爆补丁注册失败: " + e);
            }
        }
    }

    public static class Patch_NoExplosion
    {
        // 返回 false = 跳过原方法 = 爆炸不发生
        public static bool Prefix(IntVec3 center, Map map, float radius)
        {
            if (HomeSafety.AffectsHome(map, center, radius))
            {
                HomeSafety.Note("爆炸（中心 " + center + "，半径 " + radius.ToString("F1") + "）");
                return false;
            }
            return true;
        }
    }

    public static class Patch_NoFire
    {
        public static bool Prefix(IntVec3 c, Map map)
        {
            if (HomeSafety.InHome(map, c))
            {
                HomeSafety.Note("起火（格 " + c + "）");
                return false;
            }
            return true;
        }
    }

    public static class Patch_NoFireAttach
    {
        public static bool Prefix(Thing t)
        {
            if (t != null && HomeSafety.InHome(t.Map, t.Position))
            {
                HomeSafety.Note("附着火焰（" + t.LabelShort + "）");
                return false;
            }
            return true;
        }
    }

    public static class Patch_NoShort
    {
        public static bool Prefix(Thing culprit)
        {
            if (culprit != null && HomeSafety.InHome(culprit.Map, culprit.Position))
            {
                HomeSafety.Note("电线短路（" + culprit.LabelShort + "）");
                return false;
            }
            return true;
        }
    }

    public static class Patch_NoRainShort
    {
        public static bool Prefix(Thing thing)
        {
            if (thing != null && HomeSafety.InHome(thing.Map, thing.Position))
            {
                HomeSafety.Note("雨天短路（" + thing.LabelShort + "）");
                return false;
            }
            return true;
        }
    }
}
