using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace PannyTrainer
{
    // 跳过 RimUnity 的「首次进图前渲染管线预热」。
    //
    // 实测（2026-12-08 19:32 读档会话）：RimUnity 自报
    //   "首次进图前管线预热完成：2604 个请求，25678 ms"，
    // 占整个读档 90s 的 28%，是进档阶段最大单项。
    // 其官方文档明确这是设计取舍（每帧 ≤16 项、约 8ms 预算，换取进图后无编译卡顿），
    // 并写明「预热失败会报告并保留按需加载」——所以跳过是安全路径，只是把
    // 管线创建推迟到首次实际使用，代价是进图后可能出现偶发卡顿。
    //
    // 拦截点选在框架层 LongEventHandler.QueueLongEvent（键名 RimUnity.Warmup），
    // 不改 RimUnity 内部方法，避免踩到它的私有状态。
    // 关闭方式：PannyTrainer_Settings.txt 里 SkipRimUnityWarmup=0
    [StaticConstructorOnStartup]
    public static class SkipRimUnityWarmup
    {
        const string WarmupKey = "RimUnity.Warmup";

        static readonly HashSet<string> SeenKeys = new HashSet<string>();
        static int skipped;

        static SkipRimUnityWarmup()
        {
            try { Install(); }
            catch (Exception e) { Log.Warning("[PannyTrainer] 预热跳过安装失败：" + e.Message); }
        }

        static void Install()
        {
            if (!TrainerSettings.SkipRimUnityWarmup)
            {
                Log.Message("[PannyTrainer] RimUnity 进图预热：保留（SkipRimUnityWarmup=0）");
                return;
            }

            var h = new Harmony("panny.trainer.skipwarmup");
            int n = 0;
            MethodInfo[] ms;
            try
            {
                ms = typeof(LongEventHandler).GetMethods(
                    BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
            }
            catch (Exception e)
            {
                Log.Warning("[PannyTrainer] 取 LongEventHandler 方法失败：" + e.Message);
                return;
            }

            foreach (var m in ms)
            {
                if (m.Name != "QueueLongEvent") continue;
                try
                {
                    h.Patch(m, prefix: new HarmonyMethod(
                        typeof(SkipRimUnityWarmup), nameof(Pre)));
                    n++;
                }
                catch (Exception e)
                {
                    Log.Warning("[PannyTrainer] 挂 " + m.Name + " 失败：" + e.Message);
                }
            }

            if (n == 0)
                Log.Warning("[PannyTrainer] 未找到 QueueLongEvent 重载，RimUnity 预热不会被跳过");
            else
                Log.Message("[PannyTrainer] RimUnity 进图预热跳过已安装（" + n + " 个重载）");
        }

        // 只认字符串参数里的长事件键，避免误伤其它重载
        static bool Pre(MethodBase __originalMethod, object[] __args)
        {
            try
            {
                if (__args == null) return true;

                string hit = null;
                for (int i = 0; i < __args.Length; i++)
                {
                    string s = __args[i] as string;
                    if (s == null || s.Length == 0) continue;

                    if (s.StartsWith(WarmupKey, StringComparison.Ordinal))
                    {
                        hit = s;
                        break;
                    }

                    // 诊断：记录前 40 个不同的长事件键，便于确认真实键名
                    if (SeenKeys.Count < 40 && s.IndexOf('.') > 0 && s.Length < 60 && SeenKeys.Add(s))
                        Log.Message("[PannyTrainer] 长事件键：" + s);
                }

                if (hit != null)
                {
                    skipped++;
                    if (skipped <= 3)
                        Log.Message("[PannyTrainer] 已跳过 RimUnity 进图预热（" + hit
                            + "），着色器改为按需编译");
                    return false;
                }
            }
            catch { }
            return true;
        }
    }
}
