using System;
using System.Globalization;
using System.IO;
using UnityEngine;
using Verse;

namespace PannyTrainer
{
    // 统一设置存储（键值对）。以后新增开关只需往 Save/Load 里加一行。
    // 与白天光照的旧文件分开，避免破坏已有配置。
    public static class TrainerSettings
    {
        public static bool InfinitePower;
        public static bool AutoRefillAmmo;
        // 温度熔断默认开启：没有旧配置时也能立刻生效
        public static bool TempGuard = true;
        // 大气大修热源熔断（空调外机 27000℃ / 热压风失控）默认开启
        public static bool AoTempGuard = true;
        // 跳过 RimUnity 进图前渲染管线预热（实测 25.7s，代价是着色器改为按需编译）
        public static bool SkipRimUnityWarmup = false;
        // 缩短大气大修进图 spin-up 时长（5 小时 → 1 小时，实测 model hours 段 6.1s）
        public static bool AoTrimSpinup = false;

        static string FilePath =>
            Path.Combine(Application.persistentDataPath, "PannyTrainer_Settings.txt");

        public static void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();
                    if (key == "InfinitePower") InfinitePower = val == "1";
                    if (key == "AutoRefillAmmo") AutoRefillAmmo = val == "1";
                    if (key == "TempGuard") TempGuard = val == "1";
                    if (key == "AoTempGuard") AoTempGuard = val == "1";
                    if (key == "SkipRimUnityWarmup") SkipRimUnityWarmup = val == "1";
                    if (key == "AoTrimSpinup") AoTrimSpinup = val == "1";
                }
                Log.Message("[PannyTrainer] 设置已读取：无限电力=" + (InfinitePower ? "开" : "关"));
            }
            catch (Exception e)
            {
                Log.Warning("[PannyTrainer] 读取设置失败: " + e.Message);
            }
        }

        public static void Save()
        {
            try
            {
                string dir = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.WriteAllLines(FilePath, new[]
                {
                    "InfinitePower=" + (InfinitePower ? "1" : "0"),
                    "AutoRefillAmmo=" + (AutoRefillAmmo ? "1" : "0"),
                    "TempGuard=" + (TempGuard ? "1" : "0"),
                    "AoTempGuard=" + (AoTempGuard ? "1" : "0"),
                    "SkipRimUnityWarmup=" + (SkipRimUnityWarmup ? "1" : "0"),
                    "AoTrimSpinup=" + (AoTrimSpinup ? "1" : "0")
                });
            }
            catch (Exception e)
            {
                Log.Warning("[PannyTrainer] 保存设置失败: " + e.Message);
            }
        }
    }
}
