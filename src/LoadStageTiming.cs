using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using HarmonyLib;
using Verse;

namespace PannyTrainer
{
    // 加载管线计时（2026-12-10 接手轮，纯测量，零行为改动）。
    //
    // 为什么要新写一个类：上一轮的 LoadProbe 把钩子装在 [StaticConstructorOnStartup] /
    // 模块初始化上，实测那已经是 +68s（今天 18:19 场：程序集在 CLR 里 @+5.9s、
    // Loading Progress 初始化 @+7.2s、补丁失败风暴 @+28s、XML Extensions 汇总 @+47.9s、
    // PannyTrainer 首行 @+68.3s）—— 整个 XML/补丁段早就跑完了，所以
    // PannyTrainer_LoadReport.txt 里只有 FinalizeInit/LoadGame，一条 LoadModXML 都没有。
    //
    // 正确落点 = Mod 子类的构造函数：IL 实证 LoadAllActiveMods 的调用序号是
    //   InitializeMods(#5) → LoadModContent(#9，内含 ModContentPack.ReloadContentInt →
    //   ReloadAll 三处，程序集进 CLR) → CreateModClasses(#16) → LoadModXML(#19) →
    //   CombineIntoUnifiedXML(#23) → ErrorCheckPatches(#30) → ApplyPatches(#33) →
    //   ParseAndProcessXML(#36) → ClearCachedPatches(#39)。
    // 也就是说：构造函数跑完，后面八个方法一个都还没执行过。
    //
    // 纪律：找不到目标方法只 log+跳过；postfix 只写时间戳，不改参数/返回值/异常；
    // 任何异常都在自己内部吃掉，绝不影响加载。输出两份：Player.log（锚点用）+
    // Logs\PannyStages.txt（汇总用）。
    public class PannyLoadMod : Mod
    {
        public PannyLoadMod(ModContentPack content) : base(content)
        {
            try { LoadStageTiming.Boot(); }
            catch (Exception e)
            {
                try { Log.Message("[PannyStages] Boot 异常（已忽略）: " + e.Message); } catch { }
            }
        }
    }

    public static class LoadStageTiming
    {
        // 要计时的管线方法（都在 Verse.LoadedModManager 上）
        static readonly string[] Targets = new string[]
        {
            "InitializeMods", "LoadModContent", "CreateModClasses",
            "LoadModXML", "CombineIntoUnifiedXML",
            "ErrorCheckPatches", "ApplyPatches",
            "ParseAndProcessXML", "ClearCachedPatches",
        };

        // 缓存命中时理论上可以整段跳过的（DefLoadCache 就是这么做的）
        static readonly HashSet<string> Skippable = new HashSet<string>(StringComparer.Ordinal)
        {
            "LoadModXML", "ErrorCheckPatches", "ApplyPatches", "ClearCachedPatches",
        };

        static readonly object Lock = new object();
        static readonly Dictionary<string, long> Started = new Dictionary<string, long>(StringComparer.Ordinal);
        static readonly Dictionary<string, StageStat> Stats = new Dictionary<string, StageStat>(StringComparer.Ordinal);
        static readonly double Freq = Stopwatch.Frequency;
        static DateTime ProcStart = DateTime.MinValue;
        static bool booted;
        static bool headerWritten;

        class StageStat
        {
            public int N;
            public double TotalS;
            public double MaxS;
            public double FirstAtS = -1;
        }

        static double NowS() { return Stopwatch.GetTimestamp() / Freq; }

        static double SinceProcess()
        {
            try { return (DateTime.Now - ProcStart).TotalSeconds; }
            catch { return -1; }
        }

        static string OutPath()
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "AppData", "LocalLow", "Ludeon Studios", "RimWorld by Ludeon Studios", "Logs");
            try { Directory.CreateDirectory(dir); } catch { }
            return Path.Combine(dir, "PannyStages.txt");
        }

        static void Emit(string msg)
        {
            try { Log.Message("[PannyStages] " + msg); } catch { }
            try
            {
                lock (Lock)
                {
                    if (!headerWritten)
                    {
                        File.AppendAllText(OutPath(),
                            "\r\n==== 新场次 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ====\r\n",
                            Encoding.UTF8);
                        headerWritten = true;
                    }
                    File.AppendAllText(OutPath(),
                        DateTime.Now.ToString("HH:mm:ss.fff") + "  " + msg + "\r\n", Encoding.UTF8);
                }
            }
            catch { }
        }

        public static void Boot()
        {
            lock (Lock)
            {
                if (booted) return;
                booted = true;
                try { ProcStart = Process.GetCurrentProcess().StartTime; }
                catch { ProcStart = DateTime.Now; }

                var h = new Harmony("panny.trainer.stagetiming");
                int ok = 0;
                var missing = new List<string>();
                foreach (string name in Targets)
                {
                    MethodInfo m = Find(name);
                    if (m == null) { missing.Add(name); continue; }
                    try
                    {
                        h.Patch(m,
                            prefix: new HarmonyMethod(typeof(LoadStageTiming), nameof(Before)),
                            postfix: new HarmonyMethod(typeof(LoadStageTiming), nameof(After)));
                        ok++;
                    }
                    catch (Exception e) { missing.Add(name + "(" + e.Message + ")"); }
                }
                Emit("已注册 " + ok + "/" + Targets.Length + " @+" +
                     SinceProcess().ToString("F2", CultureInfo.InvariantCulture) + "s" +
                     (missing.Count > 0 ? "，缺失: " + string.Join(", ", missing.ToArray()) : ""));
            }
        }

        // 只找 Verse.LoadedModManager 上的静态方法；重载取第一个有方法体的
        static MethodInfo Find(string name)
        {
            try
            {
                MethodInfo[] all = typeof(LoadedModManager).GetMethods(
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly);
                MethodInfo best = null;
                foreach (MethodInfo mi in all)
                {
                    if (!string.Equals(mi.Name, name, StringComparison.Ordinal)) continue;
                    if (best == null) { best = mi; continue; }
                    try { if (best.GetMethodBody() == null && mi.GetMethodBody() != null) best = mi; }
                    catch { }
                }
                return best;
            }
            catch { return null; }
        }

        public static void Before(MethodBase __originalMethod)
        {
            try
            {
                lock (Lock)
                {
                    if (__originalMethod != null) Started[__originalMethod.Name] = Stopwatch.GetTimestamp();
                }
            }
            catch { }
        }

        public static void After(MethodBase __originalMethod)
        {
            try
            {
                string name;
                lock (Lock)
                {
                    if (__originalMethod == null || !Started.TryGetValue(__originalMethod.Name, out long t0)) return;
                    Started.Remove(__originalMethod.Name);
                    name = __originalMethod.Name;
                    double dur = (Stopwatch.GetTimestamp() - t0) / Freq;
                    StageStat st;
                    if (!Stats.TryGetValue(name, out st)) { st = new StageStat(); Stats[name] = st; }
                    st.N++;
                    st.TotalS += dur;
                    if (dur > st.MaxS) st.MaxS = dur;
                    if (st.FirstAtS < 0) st.FirstAtS = SinceProcess();
                    Emit(name + " 完成 用时 " + dur.ToString("F3", CultureInfo.InvariantCulture) +
                         "s @+" + st.FirstAtS.ToString("F2", CultureInfo.InvariantCulture) + "s");
                    if (string.Equals(name, "ParseAndProcessXML", StringComparison.Ordinal) ||
                        string.Equals(name, "ClearCachedPatches", StringComparison.Ordinal)) DumpSummary();
                }
            }
            catch { }
        }

        static void DumpSummary()
        {
            double skip = 0;
            var sb = new StringBuilder();
            sb.Append("阶段汇总: ");
            foreach (KeyValuePair<string, StageStat> kv in Stats)
            {
                sb.Append(kv.Key).Append('=').Append(kv.Value.TotalS.ToString("F2", CultureInfo.InvariantCulture)).Append('s');
                if (kv.Value.N > 1) sb.Append("(n=").Append(kv.Value.N).Append(')');
                sb.Append("  ");
                if (Skippable.Contains(kv.Key)) skip += kv.Value.TotalS;
            }
            sb.Append("| 可缓存跳过段合计=").Append(skip.ToString("F2", CultureInfo.InvariantCulture)).Append("s");
            Emit(sb.ToString());
        }
    }
}
