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
    // 加载计时探针 v3（2026-12-08 性能专项，测完整体移除本文件）。
    // v2 教训：SpecialFolder.LocalApplicationData 指 AppData\Local，而游戏数据在
    //   AppData\LocalLow；目录不存在且 AppendAllText 不建目录 → trace/report 没落盘。
    // v3：路径改 LocalLow 并自建目录；注册 SetCurrentEventText 记加载标签时间线；
    //   任意被 hook 方法结束都节流（≥2s）重写报告，中途被杀也有部分数据。
    // 注册走 ModuleInitializer（DLL 被加载瞬间），覆盖其后全部启动阶段。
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
        static readonly List<string> PhaseLog = new List<string>();
        static readonly object Lock = new object();
        static readonly double Freq = Stopwatch.Frequency;
        static DateTime ProcStart;
        static bool Ready;
        static double LastDump = -999;

        static LoadProbe()
        {
            try { Register(); }
            catch { }
        }

        static string BaseDir()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "AppData", "LocalLow", "Ludeon Studios", "RimWorld by Ludeon Studios");
        }

        static void Trace(string msg)
        {
            try
            {
                string dir = Path.Combine(BaseDir(), "Logs");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "PannyProbe_trace.txt"),
                    DateTime.Now.ToString("HH:mm:ss.fff") + "  " + msg + Environment.NewLine);
            }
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
                Hook(h, typeof(LongEventHandler), "SetCurrentEventText");
                // 该方法的额外前缀：抓加载事件标签（PhaseLog 时间线）
                try
                {
                    var scet = AccessTools.Method(typeof(LongEventHandler), "SetCurrentEventText");
                    if (scet != null)
                        h.Patch(scet, prefix: new HarmonyMethod(typeof(LoadProbe), nameof(PreText)));
                }
                catch (Exception e) { Trace("PreText patch fail: " + e.Message); }

                Ready = true;
                Trace("Register ok @+" + SinceProcess().ToString("F1"));
            }
            Log.Message("[PannyProbe] v3 已注册。");
        }

        // 同名多重载全挂（QueueLongEvent 3 个、SetCurrentEventText 1 个）
        static void Hook(Harmony h, Type owner, string method)
        {
            MethodInfo[] ms;
            try
            {
                ms = owner.GetMethods(BindingFlags.Public | BindingFlags.NonPublic
                        | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            }
            catch { return; }
            int n = 0;
            foreach (var m in ms)
            {
                if (m.Name != method) continue;
                try
                {
                    h.Patch(m,
                        prefix: new HarmonyMethod(typeof(LoadProbe), nameof(Pre)),
                        postfix: new HarmonyMethod(typeof(LoadProbe), nameof(Post)));
                    n++;
                }
                catch (Exception e)
                {
                    Trace("patch fail " + owner.Name + "." + method + ": " + e.Message);
                }
            }
            if (n == 0) Trace("no overload found: " + owner.Name + "." + method);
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

        [ThreadStatic] static Dictionary<string, Stack<double>> Stacks;

        // newText：仅 SetCurrentEventText 的专用第二前缀（其余 hook 用 Pre/Post）
        static void PreText(string newText)
        {
            if (!Ready) return;
            try
            {
                if (string.IsNullOrEmpty(newText)) return;
                lock (Lock)
                {
                    PhaseLog.Add("+" + SinceProcess().ToString("F1") + "s  " + newText);
                    if (PhaseLog.Count > 500) PhaseLog.RemoveAt(0);
                }
                TryDump("phase");
            }
            catch { }
        }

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
                }
                TryDump(k);
            }
            catch { }
        }

        static void TryDump(string reason)
        {
            double el = SinceProcess();
            if (el - LastDump < 2.0) return;
            LastDump = el;
            Dump(reason);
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
                sb.AppendLine("PannyTrainer 加载计时报告 v3  " + DateTime.Now.ToString("s"));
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
                lock (Lock)
                {
                    sb.AppendLine("-- phase log (" + PhaseLog.Count + ") --");
                    foreach (var p in PhaseLog) sb.AppendLine(p);
                }
                File.WriteAllText(Path.Combine(BaseDir(), "PannyTrainer_LoadReport.txt"),
                    sb.ToString(), Encoding.UTF8);
            }
            catch (Exception e)
            {
                Trace("Dump fail: " + e.Message);
            }
        }
    }
}
