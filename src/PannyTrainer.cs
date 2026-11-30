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
            int cleared = 0, zeroed = 0, skipped = 0;
            List<RecipeDef> all = DefDatabase<RecipeDef>.AllDefsListForReading;
            foreach (RecipeDef r in all)
            {
                // 只对"普通生产配方"免材料。以下配方必须保留材料，否则空引用 / 索引越界
                // （全部经反汇编核实，不是猜测）：
                //  - UsesUnfinishedThing     衣服/武器，材料是产品本体材质；MakeUnfinishedThingIfNeeded 取 dominant.def
                //  - productHasIngredientStuff 产品材质来自材料；FinishRecipeAndStartStoringProduct + 材料排序直接取 ingredients[0]
                //  - IsSurgery                手术第一个材料是药物；Bill_Medical.PawnAllowedToStartAnew 取 ingredients[0]
                //  - 专用 worker              施用药物等；Recipe_AdministerIngestible.* 取 ingredients[0]
                //  - 产品 MadeFromStuff       任意"用材料做"的产品
                if (NeedsMaterial(r))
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
            Log.Message("[PannyTrainer] 完成：免材料配方 " + cleared + " 个，保留材料 " + skipped + " 个，工时清零 " + zeroed + " 个，共 " + all.Count + " 个配方。costList 未改动，市场价保留。");
        }

        // 判断该配方是否必须保留材料需求
        static bool NeedsMaterial(RecipeDef r)
        {
            if (r.UsesUnfinishedThing) return true;
            if (r.productHasIngredientStuff) return true;
            if (r.IsSurgery) return true;
            if (r.workerClass != null && r.workerClass != typeof(RecipeWorker)) return true;

            // 产品本身是"用材料做"的东西（MadeFromStuff）
            if (r.products != null)
            {
                for (int i = 0; i < r.products.Count; i++)
                {
                    ThingDef td = r.products[i].thingDef;
                    if (td != null && td.MadeFromStuff) return true;
                }
            }
            return false;
        }
    }
}
