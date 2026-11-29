using System.Collections.Generic;
using RimWorld;
using Verse;

namespace PannyTrainer
{
    // 在全部 Def 加载完毕后执行一次：
    // 1) 清空所有配方的材料需求（含由 costList 运行时生成的枪械/护甲配方）
    // 2) 工时清零（小人到场瞬间完成）
    // 不动 costList，市场价值/卖价保持原样。
    [StaticConstructorOnStartup]
    public static class Boot
    {
        static Boot()
        {
            int cleared = 0, zeroed = 0;
            List<RecipeDef> all = DefDatabase<RecipeDef>.AllDefsListForReading;
            foreach (RecipeDef r in all)
            {
                if (r.ingredients != null && r.ingredients.Count > 0)
                {
                    r.ingredients.Clear();
                    cleared++;
                }
                if (r.workAmount > 0f)
                {
                    r.workAmount = 0f;
                    zeroed++;
                }
            }
            IncidentDef sc = DefDatabase<IncidentDef>.GetNamedSilentFail("ShortCircuit");
            Log.Message("[PannyTrainer] 短路事件自检: " + (sc == null ? "ShortCircuit 已移除 ✓" : "ShortCircuit 仍存在 ✗（XML 补丁未生效）"));
            Log.Message("[PannyTrainer] 完成：免材料配方 " + cleared + " 个，工时清零 " + zeroed + " 个，共 " + all.Count + " 个配方。costList 未改动，市场价保留。");
        }
    }
}
