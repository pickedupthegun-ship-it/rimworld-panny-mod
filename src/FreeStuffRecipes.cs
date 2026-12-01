using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace PannyTrainer
{
    // 免材料的"兜底材质"。
    // 衣服/武器这类产品的本体就是材料（一件衣服必须有布料材质），所以不能真的没有材料——
    // 做法是：材料需求清空（不消耗任何物资），但给产品指定一个虚拟材质 Thing，
    // 让游戏能算出"这件衣服是布料的"。虚拟 Thing 不生成在地图上、不消耗、不占库存。
    public static class FreeStuff
    {
        public static readonly Dictionary<RecipeDef, ThingDef> Fallback = new Dictionary<RecipeDef, ThingDef>();
        static readonly Dictionary<ThingDef, Thing> cache = new Dictionary<ThingDef, Thing>();

        // 记录配方的兜底材质（必须在清空 ingredients 之前调用）。
        // 返回值 = 这条配方是否可以安全地清空材料。
        // 反汇编依据（Verse.AI.Toils_Recipe.CalculateDominantIngredient）：
        //   材料列表为空时，若 recipe.productHasIngredientStuff 为真，原方法会直接 return ingredients[0] → 越界异常。
        //   所以"产品材质来自材料"的配方一旦给不出兜底材质，就必须保留材料，不能放行。
        public static bool Record(RecipeDef r)
        {
            if (r == null || r.ingredients == null || r.ingredients.Count == 0) return true;
            // 只有"产品材质来自材料"或"有未完成品"的配方才需要材质兜底；其余配方空列表也安全
            if (!r.productHasIngredientStuff && !r.UsesUnfinishedThing) return true;
            try
            {
                ThingDef d = null;
                var f = r.ingredients[0].filter;
                if (f != null)
                {
                    d = f.BestThingRequest.singleDef;
                    if (d == null && f.AllowedThingDefs != null)
                    {
                        foreach (ThingDef ad in f.AllowedThingDefs)
                        {
                            if (ad != null) { d = ad; break; }
                        }
                    }
                }
                if (d != null) { Fallback[r] = d; return true; }
                if (r.productHasIngredientStuff)
                {
                    Log.Warning("[PannyTrainer] 配方 " + r.defName + " 需要产品材质但找不到兜底，保留材料以免越界");
                    return false;
                }
                return true;   // 仅"未完成品"的配方（如餐食）：空列表不会走到 ingredients[0]
            }
            catch (Exception e)
            {
                Log.Warning("[PannyTrainer] 记录兜底材质失败 " + r.defName + ": " + e.Message);
                return !r.productHasIngredientStuff;
            }
        }

        public static ThingDef FallbackFor(RecipeDef r)
        {
            if (r == null) return null;
            ThingDef d;
            return Fallback.TryGetValue(r, out d) ? d : null;
        }

        // 虚拟材质对象：同一材质复用同一个实例，不 spawn。
        // 契约：返回的对象是只读的，调用方只能读 .def，禁止修改字段、stackCount 或 Destroy()，
        //       否则会污染之后所有复用该实例的配方。
        public static Thing Synth(ThingDef stuff)
        {
            if (stuff == null) return null;
            Thing t;
            if (cache.TryGetValue(stuff, out t) && t != null) return t;
            try
            {
                t = ThingMaker.MakeThing(stuff);
                cache[stuff] = t;
                return t;
            }
            catch (Exception e)
            {
                Log.Warning("[PannyTrainer] 生成虚拟材质失败 " + stuff.defName + ": " + e.Message);
                return null;
            }
        }
    }

    [StaticConstructorOnStartup]
    public static class FreeStuffBoot
    {
        static FreeStuffBoot()
        {
            try
            {
                var h = new Harmony("panny.trainer.freestuff");
                int n = 0;

                var m1 = AccessTools.Method(typeof(Toils_Recipe), "CalculateDominantIngredient");
                if (m1 != null)
                {
                    h.Patch(m1, prefix: new HarmonyMethod(typeof(Patch_Dominant), nameof(Patch_Dominant.Prefix)));
                    n++;
                }
                else Log.Warning("[PannyTrainer] 未找到 Toils_Recipe.CalculateDominantIngredient");

                var m2 = AccessTools.Method(typeof(BillUtility), "MakeIngredientsListInProcessingOrder");
                if (m2 != null)
                {
                    h.Patch(m2, prefix: new HarmonyMethod(typeof(Patch_IngredientOrder), nameof(Patch_IngredientOrder.Prefix)));
                    n++;
                }
                else Log.Warning("[PannyTrainer] 未找到 BillUtility.MakeIngredientsListInProcessingOrder");

                Log.Message("[PannyTrainer] 免材料兜底材质补丁已注册，方法数=" + n + "/2");
            }
            catch (Exception e)
            {
                Log.Error("[PannyTrainer] 免材料兜底补丁注册失败: " + e);
            }
        }
    }

    public static class Patch_Dominant
    {
        // 原逻辑：材料列表为空且产品要用材料时，直接取 ingredients[0] → 索引越界
        public static bool Prefix(Job job, List<Thing> ingredients, ref Thing __result)
        {
            if (ingredients != null && ingredients.Count > 0) return true;
            ThingDef stuff = FreeStuff.FallbackFor(job?.RecipeDef);
            if (stuff == null) return true;
            Thing synth = FreeStuff.Synth(stuff);
            if (synth == null) return true;
            __result = synth;
            return false;
        }
    }

    public static class Patch_IngredientOrder
    {
        // 原签名：static void MakeIngredientsListInProcessingOrder(Bill bill, List<IngredientCount> ingredientsOrdered)
        // 原逻辑：productHasIngredientStuff 时直接取 recipe.ingredients[0] → 材料被清空后会索引越界
        public static bool Prefix(Bill bill, List<IngredientCount> ingredientsOrdered)
        {
            RecipeDef r = bill?.recipe;
            if (r != null && (r.ingredients == null || r.ingredients.Count == 0))
                return false;   // 无材料则无需排序，直接跳过
            return true;
        }
    }
}
