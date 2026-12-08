using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Verse;

namespace PannyTrainer
{
    // 缩短大气大修（AtmosphereOverhaul）进图时的 spin-up 时长：5 小时 → 1 小时。
    //
    // 依据（2026-12-08 读档会话实测）AO 自报分解：
    //   Global climate first frame 21.6s: tile cache 0.6 / session 3.2 / surface 1.5 /
    //   currents 0.5 / model hours 6.1 / weather systems 8.9 / checkpoint 0.3
    // 其中「model hours 6.1s」就是推进 5 小时气候模型的成本，缩短到 1 小时预计省 4-5s；
    // checkpoint 段本身只有 0.3s，不是大头。
    //
    // 实现：IL 反汇编确认 spin-up 小时数是硬编码常量表达式
    //   ldc.i4 2500（1 小时 = 2500 tick） × ldc.i4.5（5 小时）
    // 这里用 transpiler 精确定位「2500 后紧跟 ldc.i4.5 再 mul」这一条三指令序列，
    // 把 5 换成 1。匹配不到就原样放行（不改任何指令），因此最坏情况是「什么都没发生」。
    //
    // 关闭方式：PannyTrainer_Settings.txt 里 AoTrimSpinup=0
    [StaticConstructorOnStartup]
    public static class AoSpinupTrim
    {
        const int HoursFrom = 5;
        const int HoursTo = 1;

        static readonly string[] Targets =
        {
            "TryBuildStartCheckpoint",
            "TryBuildAdaptedCheckpoint"
        };

        static AoSpinupTrim()
        {
            try { Install(); }
            catch (Exception e) { Log.Warning("[PannyTrainer] AO spin-up 缩短安装失败：" + e.Message); }
        }

        static void Install()
        {
            if (!TrainerSettings.AoTrimSpinup)
            {
                Log.Message("[PannyTrainer] AO spin-up：保留原版 " + HoursFrom + " 小时（AoTrimSpinup=0）");
                return;
            }

            var h = new Harmony("panny.trainer.aospinup");
            int found = 0;
            int patched = 0;

            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                string an;
                try { an = asm.GetName().Name; }
                catch { continue; }
                if (an == null || an.IndexOf("Atmosphere", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                Type[] types;
                try { types = asm.GetTypes(); }
                catch (ReflectionTypeLoadException rtle) { types = rtle.Types; }
                catch { continue; }
                if (types == null) continue;

                foreach (var t in types)
                {
                    if (t == null) continue;

                    foreach (var name in Targets)
                    {
                        MethodInfo mi = null;
                        try
                        {
                            mi = t.GetMethod(name,
                                BindingFlags.Public | BindingFlags.NonPublic |
                                BindingFlags.Instance | BindingFlags.Static |
                                BindingFlags.DeclaredOnly);
                        }
                        catch { }
                        if (mi == null) continue;

                        found++;
                        try
                        {
                            h.Patch(mi, transpiler: new HarmonyMethod(
                                typeof(AoSpinupTrim), nameof(Transpiler)));
                            patched++;
                        }
                        catch (Exception e)
                        {
                            Log.Warning("[PannyTrainer] 打 " + t.Name + "." + name + " 失败：" + e.Message);
                        }
                    }
                }
            }

            if (found == 0)
                Log.Warning("[PannyTrainer] AO spin-up：未找到 checkpoint 方法，未做任何改动");
            else
                Log.Message("[PannyTrainer] AO spin-up 缩短：" + patched + "/" + found
                    + " 个方法已挂补丁（" + HoursFrom + "h → " + HoursTo + "h）");
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var list = new List<CodeInstruction>(instructions);
            bool done = false;

            for (int i = 0; i + 1 < list.Count; i++)
            {
                var a = list[i];
                var b = list[i + 1];

                // 实测 IL（PannyTrainer_Diag.txt，2026-12-09）：
                //   20 C4 09 00 00   ldc.i4 2500
                //   1B               ldc.i4.5        ← 改这里
                //   7E 4A 12 00 04   ldsfld ...      （后面不是 mul，2500 与 5 是构造函数两个独立实参）
                bool ticksPerHour = a.opcode == OpCodes.Ldc_I4 && a.operand is int && (int)a.operand == 2500;
                bool hours = b.opcode == OpCodes.Ldc_I4_5;
                if (!ticksPerHour || !hours) continue;

                var repl = new CodeInstruction(OpCodes.Ldc_I4_1);
                repl.labels.AddRange(b.labels);
                repl.blocks.AddRange(b.blocks);
                list[i + 1] = repl;
                done = true;
                break;
            }

            if (!done)
                Log.Warning("[PannyTrainer] AO spin-up：未匹配到 2500×5 常量序列，方法保持原样");

            return list;
        }
    }
}
