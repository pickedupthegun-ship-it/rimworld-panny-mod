using System;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using Verse;

namespace PannyTrainer
{
    // 修鼠族（NewRatkin）基因缩放缓存的并发崩溃。
    //
    // 现象（2026-12-08 20:25 存档列表地图预览）：
    //   65 秒内 1,806 条 "Job xxxxx chunk faulted with exception:
    //   System.InvalidOperationException: Operations that change non-concurrent
    //   collections must have exclusive access"
    //
    // 完整堆栈定位到：
    //   Dictionary.set_Item
    //     at NewRatkin.GeneDrawScaleCache.Recalculate(Pawn, ref float)
    //     at NewRatkin.GeneDrawScaleCache.Get(Pawn)
    //     at NewRatkin.PawnRenderNodeWorker_DrawScale.CanDrawNow(...)
    //     at Verse.PawnRenderTree.ParallelPreDraw(...)
    //     at Gilzoide.ManagedJobs.ManagedJobParallelFor.Execute(int)
    //     at Waylith.Jobs.WaylithJobRuntime.ParallelForJobRunner.RunChunk()
    //
    // 即：鼠族用普通 Dictionary 做每 pawn 的绘制缩放缓存，却被原版并行渲染 job
    // 从多个线程同时读写。这里给 Get / Recalculate 套一把锁把访问串行化——
    // 两个方法都只是字典查表，锁开销远小于崩溃重试；Monitor 同线程可重入，
    // 所以 Get 内部调用 Recalculate 不会死锁。
    [StaticConstructorOnStartup]
    public static class RatkinGeneCacheLock
    {
        static readonly object Gate = new object();

        static RatkinGeneCacheLock()
        {
            try { Install(); }
            catch (Exception e) { Log.Warning("[PannyTrainer] 鼠族缓存加锁失败：" + e.Message); }
        }

        static void Install()
        {
            var h = new Harmony("panny.trainer.ratkincache");
            int n = 0;
            bool typeFound = false;

            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                string an;
                try { an = asm.GetName().Name; }
                catch { continue; }
                if (an == null || an.IndexOf("NewRatkin", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                Type t = null;
                try { t = asm.GetType("NewRatkin.GeneDrawScaleCache", false); }
                catch { }
                if (t == null) continue;
                typeFound = true;

                MethodInfo[] ms;
                try
                {
                    ms = t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic |
                                      BindingFlags.Static | BindingFlags.Instance |
                                      BindingFlags.DeclaredOnly);
                }
                catch { continue; }

                foreach (var m in ms)
                {
                    if (m.Name != "Get" && m.Name != "Recalculate") continue;
                    try
                    {
                        h.Patch(m,
                            prefix: new HarmonyMethod(typeof(RatkinGeneCacheLock), nameof(Enter)),
                            finalizer: new HarmonyMethod(typeof(RatkinGeneCacheLock), nameof(Exit)));
                        n++;
                    }
                    catch (Exception e)
                    {
                        Log.Warning("[PannyTrainer] 鼠族 " + m.Name + " 加锁失败：" + e.Message);
                    }
                }
            }

            if (!typeFound)
                Log.Warning("[PannyTrainer] 未找到 NewRatkin.GeneDrawScaleCache，鼠族缓存未加锁");
            else
                Log.Message("[PannyTrainer] 鼠族基因缩放缓存已加锁（" + n + " 个方法）");
        }

        static void Enter()
        {
            Monitor.Enter(Gate);
        }

        static Exception Exit(Exception __exception)
        {
            Monitor.Exit(Gate);
            return __exception;
        }
    }
}
