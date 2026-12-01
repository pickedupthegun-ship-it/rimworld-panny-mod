using System;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PannyTrainer
{
    // 上帝模式下"拆解"建筑不掉材料；普通模式与战斗损毁行为不变。
    // 目标方法签名（反汇编核对）：
    //   static bool GenLeaving.CanBuildingLeaveResources(Thing destroyedThing, DestroyMode mode)
    // 参数名/类型必须完全对应，否则 Harmony 抛 "Parameter not found"。
    // 注意：本类不使用 [HarmonyPatch] 特性，改由 GodModeBoot 手动注册 ——
    // 项目内统一手动注册，混用特性 + PatchAll 会重复注册（交接包 §6 B2）。
    public static class Patch_GodModeNoDeconstructLeavings
    {
        private static bool loggedOnce;

        public static void Postfix(Thing destroyedThing, DestroyMode mode, ref bool __result)
        {
            if (!__result) return;
            if (Current.ProgramState != ProgramState.Playing) return;
            if (!DebugSettings.godMode) return;
            if (mode != DestroyMode.Deconstruct) return;
            if (!(destroyedThing is Building)) return;

            __result = false;
            if (!loggedOnce)
            {
                loggedOnce = true;
                Log.Message("[PannyTrainer] 上帝模式拆解免掉落补丁已生效。");
            }
        }
    }

    [StaticConstructorOnStartup]
    public static class GodModeBoot
    {
        static GodModeBoot()
        {
            try
            {
                var h = new Harmony("panny.trainer.godmode");
                var m = AccessTools.Method(typeof(GenLeaving), "CanBuildingLeaveResources");
                if (m == null)
                {
                    Log.Warning("[PannyTrainer] 未找到 GenLeaving.CanBuildingLeaveResources，拆解免掉落不可用");
                    return;
                }
                h.Patch(m, postfix: new HarmonyMethod(typeof(Patch_GodModeNoDeconstructLeavings),
                                                     nameof(Patch_GodModeNoDeconstructLeavings.Postfix)));
                Log.Message("[PannyTrainer] 上帝模式拆解免掉落补丁已注册，方法数=1/1");
            }
            catch (Exception e)
            {
                Log.Error("[PannyTrainer] 上帝模式拆解补丁注册失败: " + e);
            }
        }
    }
}
