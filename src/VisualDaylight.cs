using System;
using System.Globalization;
using System.IO;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace PannyTrainer
{
    // 纯视觉白天光照：只改地面光照贴图（VisualGlowAt），不碰游戏逻辑用的 GroundGlowAt / PsychGlowAt。
    // 因此作物生长、太阳能、光照心情加成都按真实时间计算，画面看起来是白天而已。
    public static class VisualDaylight
    {
        public static bool Enabled;

        // 诊断：记录前几次原始颜色值，用于确认颜色语义
        static int _notes;
        public static void NoteOriginal(Color32 c)
        {
            if (_notes >= 5) return;
            _notes++;
            Log.Message("[PannyTrainer][诊断] VisualGlowAt 原始颜色 = (" + c.r + "," + c.g + "," + c.b + ",a=" + c.a + ")");
        }

        static string FilePath =>
            Path.Combine(Application.persistentDataPath, "PannyTrainer_VisualDay.txt");

        public static void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                Enabled = File.ReadAllText(FilePath).Trim() == "1";
            }
            catch (Exception e) { Log.Warning("[PannyTrainer] 读取白天模式设置失败: " + e.Message); }
        }

        public static void Save()
        {
            try
            {
                var dir = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllText(FilePath, Enabled ? "1" : "0");
            }
            catch (Exception e) { Log.Warning("[PannyTrainer] 保存白天模式设置失败: " + e.Message); }
        }

        public static void Toggle()
        {
            Enabled = !Enabled;
            Save();

            // 关闭时必须主动把全屏色调还原。原方法 SkyManagerUpdate 每帧会重设颜色，
            // 但游戏暂停时它不执行 —— 只靠它的话，暂停状态下画面会一直留在白色。
            if (!Enabled)
            {
                try
                {
                    if (MatBases.LightOverlay != null)
                        MatBases.LightOverlay.color = Patch_SkyTint.LastSkyColor;
                }
                catch (Exception e) { Log.Warning("[PannyTrainer] 还原全屏色调失败: " + e.Message); }
            }

            // 关键：光照会被烘焙成贴图缓存，不强制重绘会出现黑块/高亮残留、且无法恢复
            try
            {
                var map = Find.CurrentMap;
                if (map != null && map.mapDrawer != null)
                    map.mapDrawer.RegenerateEverythingNow();
            }
            catch (Exception e)
            {
                Log.Warning("[PannyTrainer] 重绘光照缓存失败: " + e.Message);
            }

            Messages.Message("PannyTrainer：白天光照 " + (Enabled ? "已开启" : "已关闭") + "（只影响画面，不影响游戏时间与玩法）",
                MessageTypeDefOf.TaskCompletion, false);
            Log.Message("[PannyTrainer] 白天光照切换为: " + (Enabled ? "开" : "关"));
        }
    }

    [StaticConstructorOnStartup]
    public static class VisualDaylightBoot
    {
        static VisualDaylightBoot()
        {
            VisualDaylight.Load();
            try
            {
                var h = new Harmony("panny.trainer.visualday");
                int n = 0;
                var byIndex = AccessTools.Method(typeof(GlowGrid), "VisualGlowAt", new[] { typeof(int) });
                var byCell = AccessTools.Method(typeof(GlowGrid), "VisualGlowAt", new[] { typeof(IntVec3) });
                if (byIndex != null)
                {
                    h.Patch(byIndex, postfix: new HarmonyMethod(typeof(Patch_VisualGlow_Index), nameof(Patch_VisualGlow_Index.Postfix)));
                    n++;
                }
                if (byCell != null)
                {
                    h.Patch(byCell, postfix: new HarmonyMethod(typeof(Patch_VisualGlow_Cell), nameof(Patch_VisualGlow_Cell.Postfix)));
                    n++;
                }
                var skyUpd = AccessTools.Method(typeof(SkyManager), "SkyManagerUpdate");
                if (skyUpd != null)
                {
                    h.Patch(skyUpd, postfix: new HarmonyMethod(typeof(Patch_SkyTint), nameof(Patch_SkyTint.Postfix)));
                    n++;
                }
                Log.Message("[PannyTrainer] 白天光照补丁已注册，方法数=" + n + "，当前状态=" + (VisualDaylight.Enabled ? "开" : "关"));
            }
            catch (Exception e)
            {
                Log.Error("[PannyTrainer] 白天光照补丁注册失败: " + e);
            }
        }
    }

    public static class Patch_VisualGlow_Index
    {
        public static void Postfix(ref Color32 __result)
        {
            if (VisualDaylight.Enabled)
            {
                VisualDaylight.NoteOriginal(__result);
                __result = new Color32(255, 255, 255, __result.a);
            }
        }
    }

    public static class Patch_VisualGlow_Cell
    {
        public static void Postfix(ref Color32 __result)
        {
            if (VisualDaylight.Enabled)
            {
                VisualDaylight.NoteOriginal(__result);
                __result = new Color32(255, 255, 255, __result.a);
            }
        }
    }

    // 夜晚还有一层"全屏色调"（MatBases.LightOverlay.color 由天空亮度决定），一起中和掉
    public static class Patch_SkyTint
    {
        // 记录原方法刚写入的真实天空色（在覆盖成白色之前取），关闭时用它还原
        public static Color LastSkyColor = Color.white;

        public static void Postfix()
        {
            if (!VisualDaylight.Enabled) return;
            var m = MatBases.LightOverlay;
            if (m == null) return;
            LastSkyColor = m.color;   // 此刻是 SkyManagerUpdate 刚写入的值
            m.color = Color.white;
        }
    }
}
