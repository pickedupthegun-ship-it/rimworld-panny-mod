using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using HarmonyLib;
using Verse;

namespace PannyTrainer
{
    // 加载计时探针（2026-12-08 性能专项，测完整体移除本文件）。
    // 目的：把「进程启动 → 主菜单 → 载入存档」拆成方法级耗时，定位加载瓶颈。
    //
    // 注册时机为什么必须是模块初始化器：
    //   本版的启动顺序是  装程序集(t≈49s) → XML解析/Def交叉引用(t≈121~160s)
    //   → CreateModClasses 跑 StaticConstructorOnStartup(t≈216s)。
    //   若按项目惯例在静态构造里注册，LoadModXML/ParseAndProcessXML/LoadDefs
    //   这些启动期大头早就跑完了，一个都测不到。模块初始化器在本 DLL 被
    //   ModAssemblyHandler 加载的瞬间执行，能覆盖其后全部阶段。
    //   静态构造里保留兜底重试（0Harmony 若当时没就绪，这里补挂）。
    //
    // 输出：persistentDataPath\PannyTrainer_LoadReport.txt（每次触发全量覆盖写）。
    // 红线：所有入口 try/catch，探针自身异常绝不影响游戏；不写游戏任何状态。
    public static class LoadProbeInit
    {
        [ModuleInitializer]
        internal static void Init()
        {
            try { LoadProbe.Register(); }
            catch { }
        }
    }

    [StaticConstructorOnStartup]
    public static class LoadProbe
    {
        class Stat
        {
            public int Count;
            public double TotalMs;
            public double MaxMs;
            public double FirstAtS = -1;
        }

        static readonly Dictionary<string, Stat> Stats = new Dictionary<string, Stat>();
        static readonly object Lock = new object();
        // ParseAndProcessXML 会被 ParallelForEach 多线程并发调用，
        // 进入时刻必须线程本地，否则计时互相覆盖（实测启动日志有 ParallelForEach）。
        [ThreadStatic] static Dictionary<string, double> Enter;
        static readonly double Freq = Stopwatch.Frequency;
        static DateTime ProcStart;
        static bool Ready;
        static bool Tried;

        static LoadProbe()
        {
            // 兜底：模块初始化器没成功（比如 Harmony 当时未就绪）就在这再试一次。
            try { Register(); }
            catch { }
        }

        static double Now() { return Stopwatch.GetTimestamp() / Freq; }

        static double SinceProcess()
        {
            try { return (DateTime.Now - ProcStart).TotalSeconds; }
            catch { return -1; }
        }

        public static void Register()
        {
            lock (Lock)
            {
                if (Ready || Tried) return;
                Tried = true;
                try { ProcStart = Process.GetCurrentProcess().StartTime; }
                catch { ProcStart = DateTime.Now; }
                var h = new Harmony("panny.trainer.loadprobe");

                // 启动链（静态）
                Hook(h, typeof(LoadedModManager), "LoadAllActiveMods");
                Hook(h, typeof(LoadedModManager), "LoadModContent");
                Hook(h, typeof(LoadedModManager), "LoadModXML");
                Hook(h, typeof(LoadedModManager), "CombineIntoUnifiedXML");
                Hook(h, typeof(LoadedModManager), "ApplyPatches");
                Hook(h, typeof(LoadedModManager), "ParseAndProcessXML");
                Hook(h, typeof(LoadedModManager), "CreateModClasses");
                Hook(h, typeof(LoadedModManager), "InitializeMods");
                // mod 内容（实例，按 mod 名细分统计）
                Hook(h, typeof(ModContentPack), "LoadDefs");
                Hook(h, typeof(ModContentPack), "LoadPatches");
                // 存档链 + 主菜单
                Hook(h, typeof(Game), "LoadGame");
                Hook(h, typeof(Game), "InitNewGame");
                Hook(h, typeof(Game), "FinalizeInit");
                Hook(h, typeof(UIRoot), "Init");

                Ready = true;
            }
            Log.Message("[PannyProbe] 加载计时探针已注册。");
        }

        static void Hook(Harmony h, Type owner, string method)
        {
            var m = AccessTools.Method(owner, method);
            if (m == null)
            {
                Log.Warning("[PannyProbe] 未找到方法: " + owner.Name + "." + method);
                return;
            }
            try
            {
                h.Patch(m,
                    prefix: new HarmonyMethod(typeof(LoadProbe), nameof(Pre)),
                    postfix: new HarmonyMethod(typeof(LoadProbe), nameof(Post)));
            }
            catch (Exception e)
            {
                Log.Warning("[PannyProbe] 挂补丁失败 " + owner.Name + "." + method + ": " + e.Message);
            }
        }

        static string KeyOf(MethodBase m, object instance)
        {
            string k = m.DeclaringType != null ? m.DeclaringType.Name + "." + m.Name : m.Name;
            var pack = instance as ModContentPack;
            if (pack != null)
            {
                string n = null;
                try { n = pack.Name; } catch { }
                if (!string.IsNullOrEmpty(n)) k += ":" + n;
            }
            return k;
        }

        static void Pre(MethodBase __originalMethod, object __instance)
        {
            if (!Ready) return;
            try
            {
                lock (Lock)
                {
                    string k = KeyOf(__originalMethod, __instance);
                    if (Enter == null) Enter = new Dictionary<string, double>();
                    Enter[k] = Now();
                    Stat st = GetLocked(k);
                    if (st.FirstAtS < 0) st.FirstAtS = SinceProcess();
                }
            }
            catch { }
        }

        static void Post(MethodBase __originalMethod, object __instance)
        {
            if (!Ready) return;
            try
            {
                double dur;
                bool flush = false;
                string flushName = null;
                lock (Lock)
                {
                    string k = KeyOf(__originalMethod, __instance);
                    double t0;
                    if (Enter == null || !Enter.TryGetValue(k, out t0)) return;
                    dur = (Now() - t0) * 1000.0;
                    Stat st = GetLocked(k);
                    st.Count++;
                    st.TotalMs += dur;
                    if (dur > st.MaxMs) st.MaxMs = dur;
                    string mn = __originalMethod.Name;
                    if (mn == "FinalizeInit" || mn == "Init" || mn == "LoadAllActiveMods")
                    {
                        flush = true;
                        flushName = mn;
                    }
                }
                if (flush) Dump(flushName);
            }
            catch { }
        }

        static Stat GetLocked(string key)
        {
            Stat st;
            if (!Stats.TryGetValue(key, out st))
            {
                st = new Stat();
                Stats[key] = st;
            }
            return st;
        }

        public static void Dump(string reason)
        {
            if (!Ready) return;
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("PannyTrainer 加载计时报告  " + DateTime.Now.ToString("s"));
                sb.AppendLine("触发: " + reason
                    + "   进程已运行 " + SinceProcess().ToString("F1", CultureInfo.InvariantCulture) + " s");
                List<string> keys;
                lock (Lock) { keys = new List<string>(Stats.Keys); }
                keys.Sort();
                foreach (var k in keys)
                {
                    Stat st;
                    lock (Lock) { st = Stats[k]; }
                    sb.AppendLine(k
                        + " | n=" + st.Count
                        + " | total=" + st.TotalMs.ToString("F0", CultureInfo.InvariantCulture) + "ms"
                        + " | max=" + st.MaxMs.ToString("F1", CultureInfo.InvariantCulture) + "ms"
                        + " | first@" + st.FirstAtS.ToString("F1", CultureInfo.InvariantCulture) + "s");
                }
                string path = Path.Combine(UnityEngine.Application.persistentDataPath, "PannyTrainer_LoadReport.txt");
                File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
            }
            catch (Exception e)
            {
                Log.Warning("[PannyProbe] 报告写出失败: " + e.Message);
            }
        }
    }
}
