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
    // 加载计时探针 v2（2026-12-08 性能专项，测完整体移除本文件）。
    // v1 教训：静态构造注册太晚（CreateModClasses 阶段，XML/资产解析早已完成）。
    // v2 改 ModuleInitializer：本 DLL 被 ModAssemblyHandler 加载的瞬间即注册。
    // 自观测：每一步（含异常）直接写 Logs\PannyProbe_trace.txt（不依赖游戏日志），
    // 报告：Logs\PannyTrainer_LoadReport.txt。测完移除。
    public static class LoadProbeInit
    {
        [ModuleInitializer]
        internal static void Init()
        {
            LoadProbe.Trace("ModuleInitializer entered");
            try { LoadProbe.Register(); }
            catch (Exception e) { LoadProbe.Trace("Init failed: " + e); }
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
        static readonly double Freq = Stopwatch.Frequency;
        static DateTime ProcStart;
        static bool Ready;
        static string LogDir;

        static LoadProbe()
        {
            try { Register(); }
            catch (Exception e) { Trace("cctor failed: " + e.Message); }
        }

        // 无条件写 trace（模块初始化早期 File/DateTime 都可用）
        public static void Trace(string msg)
        {
            try
            {
                string line = DateTime.Now.ToString("HH:mm:ss.fff") + "  " + msg;
                File.AppendAllText(TracePath(), line + Environment.NewLine);
            }
            catch { }
        }

        static string TracePath()
        {
            if (LogDir == null)
            {
                LogDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Ludeon Studios", "RimWorld by Ludeon Studios", "Logs");
            }
            return Path.Combine(LogDir, "PannyProbe_trace.txt");
        }

        static string ReportPath()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Ludeon Studios", "RimWorld by Ludeon Studios", "PannyTrainer_LoadReport.txt");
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
                if (Ready) return;
                try { ProcStart = Process.GetCurrentProcess().StartTime; }
                catch { ProcStart = DateTime.Now; }
                var h = new Harmony("panny.trainer.loadprobe");

                Hook(h, typeof(LoadedModManager), "LoadAllActiveMods");
                Hook(h, typeof(LoadedModManager), "LoadModContent");
                Hook(h, typeof(LoadedModManager), "LoadModXML");
                Hook(h, typeof(LoadedModManager), "CombineIntoUnifiedXML");
                Hook(h, typeof(LoadedModManager), "ApplyPatches");
                Hook(h, typeof(LoadedModManager), "ParseAndProcessXML");
                Hook(h, typeof(LoadedModManager), "CreateModClasses");
                Hook(h, typeof(LoadedModManager), "InitializeMods");
                Hook(h, typeof(ModContentPack), "LoadDefs");
                Hook(h, typeof(ModContentPack), "LoadPatches");
                Hook(h, typeof(ModAssemblyHandler), "ReloadAll");
                Hook(h, typeof(Game), "LoadGame");
                Hook(h, typeof(Game), "InitNewGame");
                Hook(h, typeof(Game), "FinalizeInit");
                Hook(h, typeof(UIRoot), "Init");

                Ready = true;
                Trace("Register ok, patches applied");
            }
            Log.Message("[PannyProbe] v2 已注册。");
        }

        static void Hook(Harmony h, Type owner, string method)
        {
            var m = AccessTools.Method(owner, method);
            if (m == null) { Trace("method not found: " + owner.Name + "." + method); return; }
            try
            {
                h.Patch(m,
                    prefix: new HarmonyMethod(typeof(LoadProbe), nameof(Pre)),
                    postfix: new HarmonyMethod(typeof(LoadProbe), nameof(Post)));
            }
            catch (Exception e)
            {
                Trace("patch fail " + owner.Name + "." + method + ": " + e.Message);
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

        // 嵌套计时：每个执行线程维护自己的 key→t0 栈（ParseAndProcessXML 是并发的）
        [ThreadStatic] static Dictionary<string, Stack<double>> Stacks;

        static void Pre(MethodBase __originalMethod, object __instance)
        {
            if (!Ready) return;
            try
            {
                string k = KeyOf(__originalMethod, __instance);
                if (Stacks == null) Stacks = new Dictionary<string, Stack<double>>();
                Stack<double> st;
                if (!Stacks.TryGetValue(k, out st)) { st = new Stack<double>(); Stacks[k] = st; }
                st.Push(Now());
                lock (Lock)
                {
                    Stat s = GetLocked(k);
                    if (s.FirstAtS < 0) s.FirstAtS = SinceProcess();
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
                string k;
                bool flush = false;
                string flushName = null;
                if (Stacks == null) Stacks = new Dictionary<string, Stack<double>>();
                k = KeyOf(__originalMethod, __instance);
                Stack<double> st0;
                if (!Stacks.TryGetValue(k, out st0) || st0.Count == 0)
                    return;
                dur = (Now() - st0.Pop()) * 1000.0;
                lock (Lock)
                {
                    Stat st = GetLocked(k);
                    st.Count++;
                    st.TotalMs += dur;
                    if (dur > st.MaxMs) st.MaxMs = dur;
                    string mn = __originalMethod.Name;
                    if (mn == "FinalizeInit" || mn == "Init" || mn == "LoadAllActiveMods" || mn == "LoadGame")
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
                sb.AppendLine("PannyTrainer 加载计时报告 v2  " + DateTime.Now.ToString("s"));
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
                File.WriteAllText(ReportPath(), sb.ToString(), Encoding.UTF8);
                Trace("Dump: " + reason);
            }
            catch (Exception e)
            {
                Trace("Dump fail: " + e.Message);
            }
        }
    }
}
