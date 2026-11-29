using HarmonyLib;
using RimWorld;
using Verse;

namespace PannyTrainer
{
    // 上帝模式下"拆解"建筑不掉材料；普通模式与战斗损毁行为不变。
    // 目标方法签名（反汇编核对）：
    //   static bool GenLeaving.CanBuildingLeaveResources(Thing destroyedThing, DestroyMode mode)
    // 参数名/类型必须完全对应，否则 Harmony 抛 "Parameter not found" 并使静态构造中断。
    [HarmonyPatch(typeof(GenLeaving), nameof(GenLeaving.CanBuildingLeaveResources))]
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
}
