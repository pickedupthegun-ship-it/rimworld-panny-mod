using System.Collections.Generic;
using RimWorld;
using Verse;

namespace PannyTrainer
{
    // 在全部 Def 加载完毕后执行一次：
    // 1) 清空配方材料需求（衣服/武器也免料，用虚拟材质兜底，见 FreeStuffRecipes.cs）
    // 2) 工时清零（小人到场瞬间完成）
    // 不动 costList，市场价值/卖价保持原样。
    [StaticConstructorOnStartup]
    public static class Boot
    {
        static Boot()
        {
            int cleared = 0, zeroed = 0, skipped = 0;
            List<RecipeDef> all = DefDatabase<RecipeDef>.AllDefsListForReading;
            foreach (RecipeDef r in all)
            {
                // 先用原材料表记下"兜底材质"，再清空材料；否则衣服/武器会因为
                // 取不到材质而索引越界（反汇编核实：Toils_Recipe.CalculateDominantIngredient 里 ingredients[0]）
                FreeStuff.Record(r);

                // 仅以下配方保留材料（这些不是"制作"，材料是药物/药品本体，且代码里直接取 ingredients[0]）：
                //  - IsSurgery            手术：第一个材料是药；Bill_Medical.PawnAllowedToStartAnew 取 ingredients[0]
                //  - 专用 worker          施用药物等；Recipe_AdministerIngestible.* 取 ingredients[0]
                if (r.IsSurgery || (r.workerClass != null && r.workerClass != typeof(RecipeWorker)))
                {
                    skipped++;
                }
                else if (r.ingredients != null && r.ingredients.Count > 0)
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
            Log.Message("[PannyTrainer] 完成：免材料配方 " + cleared + " 个，保留材料 " + skipped + " 个，工时清零 " + zeroed
                        + " 个，兜底材质 " + FreeStuff.Fallback.Count + " 个，共 " + all.Count + " 个配方。costList 未改动，市场价保留。");
        }
    }
}
