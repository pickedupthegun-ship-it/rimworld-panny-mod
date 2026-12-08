using System;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace PannyTrainer
{
    // 跳过 RimUnity 的「首次进图前渲染管线预热」。
    //
    // 实测（2026-12-08/09 读档会话）：RimUnity 自报
    //   "首次进图前管线预热完成：2604 个请求，23727~25678 ms"，
    // 占读档阶段一半以上时间，是最大单项。
    // 其官方文档明确这是设计取舍（每帧 ≤16 项、约 8ms 预算，换取进图后无编译卡顿），
    // 并写明「预热失败会报告并保留按需加载」——跳过是安全路径，
    // 代价是管线创建推迟到首次实际使用，进图后可能有偶发卡顿。
    //
    // 入口由运行时诊断导出确认（PannyTrainer_Diag.txt）：
    //   RimUnity.Rendering.LoadingWarmup.QueueMapWarmup()  静态无参
    // 注意：它不是 LongEventHandler 的独立长事件，而是塞在 LoadingAssets 里的子步骤，
    // 所以早期挂在 QueueLongEvent 上的方案抓不到（已废弃）。
    //
    // 关闭方式：PannyTrainer_Settings.txt 里 SkipRimUnityWarmup=0
    [StaticConstructorOnStartup]
    public static class SkipRimUnityWarmup
    {
        const string TypeName = "RimUnity.Rendering.LoadingWarmup";
        const string MethodName = "QueueMapWarmup";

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

            MethodInfo target = null;
            string hitAsm = null;

            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                string an;
                try { an = asm.GetName().Name; }
                catch { continue; }
                if (an == null || an != "RimUnity") continue;

                Type t = null;
                try { t = asm.GetType(TypeName, false); }
                catch { }
                if (t == null) continue;

                try
                {
                    target = t.GetMethod(MethodName,
                        BindingFlags.Public | BindingFlags.NonPublic |
                        BindingFlags.Static | BindingFlags.Instance |
                        BindingFlags.DeclaredOnly);
                }
                catch { }
                if (target != null) { hitAsm = an; break; }
            }

            if (target == null)
            {
                Log.Warning("[PannyTrainer] 未找到 " + TypeName + "." + MethodName
                    + "，RimUnity 预热不会被跳过");
                return;
            }

            var h = new Harmony("panny.trainer.skipwarmup");
            h.Patch(target, prefix: new HarmonyMethod(
                typeof(SkipRimUnityWarmup), nameof(Pre)));
            Log.Message("[PannyTrainer] RimUnity 进图预热跳过已安装："
                + hitAsm + "." + TypeName + "." + MethodName);
        }

        static bool Pre()
        {
            Log.Message("[PannyTrainer] 已跳过 RimUnity 进图预热，着色器改为按需编译");
            return false;
        }
    }
}
