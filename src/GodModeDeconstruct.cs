using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PannyTrainer
{
    // 上帝模式下拆建筑不掉材料；普通模式行为不变。
    // CanBuildingLeaveResources 是原版"这个建筑要不要掉资源"的统一判定闸门，
    // 返回 false 时游戏按"无资源返还"处理（等价于原版字段 resourcesFractionWhenDeconstructed=0 的行为）。
    [HarmonyPatch(typeof(GenLeaving), nameof(GenLeaving.CanBuildingLeaveResources))]
    public static class Patch_GodModeNoDeconstructLeavings
    {
        private static bool loggedOnce;

        public static void Postfix(Building b, ref bool __result)
        {
            if (!__result || b == null) return;
            if (Current.ProgramState != ProgramState.Playing || !DebugSettings.godMode) return;
            __result = false;
            if (!loggedOnce)
            {
                loggedOnce = true;
                Log.Message("[PannyTrainer] 上帝模式拆解免掉落补丁已生效。");
            }
        }
    }
}
