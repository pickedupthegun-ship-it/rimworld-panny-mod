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
    // SCOS 分解探针（2026-12-11 窗口二，纯测量、零行为改动）。
    //
    // 要解决的问题：调研_启动剖面39.8秒 §3.2 —— SCOS 静态构造 CallAll 共 21.03s，
    // 其中只能点名 Harmony 补丁类 2.59s + VehicleHarmony 2.72s ≈ 5.3s，剩约 16 秒
    // 是各 mod 自己的静态构造函数体，没有归因。这是全项目唯一还能被砍的 10 秒级杠杆
    // （XML 段上限 4.2s 已证伪 B64，Def 交叉引用 <0.6s 已证伪）。
    //
    // 手法（README 给下一窗口建议 2 的既定方案）：
    //   钩 A：System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(RuntimeTypeHandle)
    //         —— StaticConstructorOnStartupUtility.CallAll 的循环体就是它（IL 实证）。
    //         prefix/postfix 只打 Stopwatch，按 handle 反查 Type.FullName + 程序集文件名聚合。
    //         全局限定：它对一切泛型/运行时静态构造生效，量大（数千~数万），但每条只做两次
    //         GetTimestamp + 字典查——LoadProfileTree 同量级 79,200 根块实测零行为改动，安全。
    //   钩 B：RimUnity.Rendering.LoadingWarmup.CompileBeforeMenu（5.29s 着色器预编译，
    //         总纲 §10.7 已确认存在且非 QueueMapWarmup；本机 metadata 实证该类此方法存在、
    //         且无 <CompileBeforeMenu>d__ 状态机 → 非迭代器，可直接挂）。
    //         程序集可能缺席或改名：找不到只 log+跳过，绝不抛。
    //
    // 聚合归属：静态构造的执行顺序即触发它的代码所在调用栈。给每个线程维护调用栈，
    // 遇到嵌套 RunClassConstructor 时归到最外层触发者，另出一张「按触发链 Top」表——
    // 这样即使某 mod 的 cctor 里又拉别人的 cctor，也能看清是谁先动的手。
    //
    // 纪律（B57/B58/B45/B60）：
    //   落点 = Mod 子类构造函数（别装 SCOS，装了 SCOS 就测不到 SCOS）；
    //   PannyProfileMod / PannyLoadMod 所在包 = PannyTrainer_v2（activeMods 索引 149），
    //   其构造函数在 CreateModClasses 段按序执行，早于全部 SCOS —— 本类装在其后，
    //   不与前两个探针抢时序；
    //   默认开，唯一关闭方式 = 环境变量 PANNY_NOSCOS=1，Player.log 打「已注册 N/M」自证；
    //   prefix/postfix 只读时间戳，不改参数/返回值/异常，异常全部内部吃掉。
    //   输出：Logs\PannyScos.txt（Top 榜 + 触发链）+ 一行自证。
    public class PannyScosMod : Mod
    {
        public PannyScosMod(ModContentPack content) : base(content)
        {
            try { LoadScosTree.Boot(); }
            catch (Exception e)
            {
                try { Log.Message("[PannyScos] Boot 异常（已忽略）: " + e.Message); } catch { }
            }
        }
    }

    public static class LoadScosTree
    {
        class Stat
        {
            public int N;
            public double TotalS;
            public double MaxS;
            public double FirstAtS = -1;
        }

        const int MaxKeys = 8000;        // 聚合表封顶，防失控
        const double FlushGapS = 5.0;

        static readonly object Lock = new object();
        static readonly double Freq = Stopwatch.Frequency;
        static readonly Dictionary<string, Stat> Types = new Dictionary<string, Stat>(StringComparer.Ordinal);
        static readonly Dictionary<string, Stat> Assemblies = new Dictionary<string, Stat>(StringComparer.Ordinal);
        static readonly Dictionary<string, Stat> Roots = new Dictionary<string, Stat>(StringComparer.Ordinal);
        static readonly Dictionary<RuntimeTypeHandle, string> NameCache = new Dictionary<RuntimeTypeHandle, string>();
        [ThreadStatic] static Stack<int> Depth;   // 本线程嵌套深度：空 = 最外层触发者
        // 已知局限：cctor 抛异常时 postfix 不执行，Depth 会多留一层，
        // 只影响 Roots（触发链）表的后续准确性；Types/Assemblies 两表不受影响。

        static long BootStamp;
        static double BootOffsetS;
        static bool booted;
        static double lastFlushS = -99;
        static long calls, selfOverheadTicks;

        static string F2(double v) { return v.ToString("F2", CultureInfo.InvariantCulture); }
        static string F3(double v) { return v.ToString("F3", CultureInfo.InvariantCulture); }

        static double NowS() { return (Stopwatch.GetTimestamp() - BootStamp) / Freq + BootOffsetS; }

        static string LogDir()
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "AppData", "LocalLow", "Ludeon Studios", "RimWorld by Ludeon Studios", "Logs");
            try { Directory.CreateDirectory(dir); } catch { }
            return dir;
        }

        // 调用方必须已持有 Lock
        static void Add(Dictionary<string, Stat> map, string key, double dur, double at)
        {
            if (key == null) return;
            Stat st;
            if (!map.TryGetValue(key, out st))
            {
                if (map.Count >= MaxKeys) return;
                st = new Stat();
                map[key] = st;
            }
            st.N++;
            st.TotalS += dur;
            if (dur > st.MaxS) st.MaxS = dur;
            if (st.FirstAtS < 0) st.FirstAtS = at;
        }

        static List<KeyValuePair<string, Stat>> Top(Dictionary<string, Stat> map, int n)
        {
            List<KeyValuePair<string, Stat>> l = new List<KeyValuePair<string, Stat>>(map);
            l.Sort(delegate(KeyValuePair<string, Stat> a, KeyValuePair<string, Stat> b)
            { return b.Value.TotalS.CompareTo(a.Value.TotalS); });
            if (l.Count > n) l = l.GetRange(0, n);
            return l;
        }

        static void Table(StringBuilder sb, string title, Dictionary<string, Stat> map, int n)
        {
            sb.Append("\n== ").Append(title).Append(" ==\n");
            List<KeyValuePair<string, Stat>> l;
            lock (Lock) l = Top(map, n);
            for (int i = 0; i < l.Count; i++)
            {
                Stat v = l[i].Value;
                sb.Append("  n=").Append(v.N).Append("  累计 ").Append(F3(v.TotalS)).Append("s")
                  .Append("  单次最长 ").Append(F3(v.MaxS)).Append("s")
                  .Append("  首现 @").Append(F2(v.FirstAtS)).Append("s   ")
                  .Append(l[i].Key).Append('\n');
            }
            if (l.Count == 0) sb.Append("  (还没有数据)\n");
        }

        static void WriteReport()
        {
            try
            {
                StringBuilder sb = new StringBuilder(65536);
                sb.Append("SCOS 分解摘要（PannyScos）  生成于 ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append('\n');
                long c; double ov;
                lock (Lock) { c = calls; ov = selfOverheadTicks; }
                sb.Append("RunClassConstructor 计数 = ").Append(c)
                  .Append("，探针自身累计开销 ").Append(F3(ov / Freq)).Append("s\n");
                Table(sb, "A. 按类型 Top80（累计含其内层触发的其它 cctor）", Types, 80);
                Table(sb, "B. 按程序集文件 Top60", Assemblies, 60);
                Table(sb, "C. 按最外层触发链 Top60（该调用发生在谁的补丁/初始化里）", Roots, 60);
                lock (Lock)
                    File.WriteAllText(Path.Combine(LogDir(), "PannyScos.txt"), sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        // handle -> "Type.FullName [assembly.dll]"，带缓存（cctor 期间 Type 反射可能受限，全部 try 住）
        static string Describe(RuntimeTypeHandle h)
        {
            lock (Lock)
            {
                string cached;
                if (NameCache.TryGetValue(h, out cached)) return cached;
            }
            string name;
            try
            {
                Type t = Type.GetTypeFromHandle(h);
                if (t == null) name = "(null)";
                else
                {
                    string fn = "?";
                    try { fn = t.FullName ?? t.Name; } catch { }
                    string asm = "";
                    try { if (t.Assembly != null) asm = Path.GetFileName(t.Assembly.Location); } catch { }
                    name = fn + (asm.Length > 0 ? " [" + asm + "]" : "");
                }
            }
            catch { name = "(describe失败)"; }
            lock (Lock) { if (NameCache.Count < MaxKeys) NameCache[h] = name; }
            return name;
        }

        // ---------------- 钩 A：RunClassConstructor ----------------
        public static void CBefore(RuntimeTypeHandle type, out long __state)
        {
            long t0 = Stopwatch.GetTimestamp();
            __state = t0;
            try
            {
                Stack<int> st = Depth ?? (Depth = new Stack<int>());
                st.Push(0);
            }
            catch { }
            // 热路径（数千~数万条）：不拿全局锁，用 Interlocked 记自检开销
            try
            {
                System.Threading.Interlocked.Increment(ref calls);
                System.Threading.Interlocked.Add(ref selfOverheadTicks, Stopwatch.GetTimestamp() - t0);
            }
            catch { }
        }

        public static void CAfter(RuntimeTypeHandle type, long __state)
        {
            try
            {
                long t1 = Stopwatch.GetTimestamp();
                double dur = (t1 - __state) / Freq;
                double at = (t1 - BootStamp) / Freq + BootOffsetS;
                Stack<int> st = Depth;
                bool outer = false;
                if (st != null && st.Count > 0)
                {
                    st.Pop();
                    outer = st.Count == 0;   // 最外层：这条是 CallAll/补丁类直接触发的
                }
                string key = Describe(type);
                string asm = "";
                int b = key.LastIndexOf('[');
                if (b >= 0 && key.EndsWith("]")) asm = key.Substring(b + 1, key.Length - b - 2);
                lock (Lock)
                {
                    Add(Types, key, dur, at);
                    if (asm.Length > 0) Add(Assemblies, asm, dur, at);
                    if (outer) Add(Roots, key, dur, at);
                }
                if (at - lastFlushS > FlushGapS)
                {
                    lastFlushS = at;
                    WriteReport();
                }
            }
            catch { }
        }

        // ---------------- 装配 ----------------
        static MethodInfo FindMethod(Type t, string name, BindingFlags flags)
        {
            try
            {
                if (t == null) return null;
                MethodInfo[] all = t.GetMethods(flags);
                for (int i = 0; i < all.Length; i++)
                    if (string.Equals(all[i].Name, name, StringComparison.Ordinal)) return all[i];
            }
            catch { }
            return null;
        }

        public static void Boot()
        {
            lock (Lock)
            {
                if (booted) return;
                booted = true;
                BootStamp = Stopwatch.GetTimestamp();
                try { BootOffsetS = (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalSeconds; }
                catch { BootOffsetS = 0; }

                if (Environment.GetEnvironmentVariable("PANNY_NOSCOS") == "1")
                {
                    Log.Message("[PannyScos] 按环境变量 PANNY_NOSCOS=1 关闭，未装任何补丁");
                    return;
                }

                Harmony h = new Harmony("panny.trainer.scostree");
                int ok = 0, total = 0;
                List<string> missing = new List<string>();

                // 钩 A：RuntimeHelpers.RunClassConstructor（SCOS 的循环体）
                total++;
                MethodInfo rcc = FindMethod(typeof(RuntimeHelpers), "RunClassConstructor",
                    BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                if (rcc == null) missing.Add("RuntimeHelpers.RunClassConstructor");
                else try
                {
                    h.Patch(rcc,
                        prefix: new HarmonyMethod(typeof(LoadScosTree), "CBefore"),
                        postfix: new HarmonyMethod(typeof(LoadScosTree), "CAfter"));
                    ok++;
                }
                catch (Exception e) { missing.Add("RunClassConstructor(" + e.Message + ")"); }

                // 钩 B：RimUnity LoadingWarmup.CompileBeforeMenu（缺席则跳过）
                total++;
                Type lu = null;
                try
                {
                    Assembly[] asms = AppDomain.CurrentDomain.GetAssemblies();
                    for (int i = 0; i < asms.Length && lu == null; i++)
                        try { lu = asms[i].GetType("RimUnity.Rendering.LoadingWarmup", false); } catch { }
                }
                catch { }
                if (lu == null) missing.Add("RimUnity.LoadingWarmup(缺席)");
                else
                {
                    MethodInfo cbm = FindMethod(lu, "CompileBeforeMenu",
                        BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
                    if (cbm == null) missing.Add("LoadingWarmup.CompileBeforeMenu");
                    else try
                    {
                        h.Patch(cbm,
                            prefix: new HarmonyMethod(typeof(LoadScosTree), "WBefore"),
                            postfix: new HarmonyMethod(typeof(LoadScosTree), "WAfter"));
                        ok++;
                    }
                    catch (Exception e) { missing.Add("CompileBeforeMenu(" + e.Message + ")"); }
                }

                Log.Message("[PannyScos] SCOS 分解探针已注册 " + ok + "/" + total + " @+" +
                    F2(NowS()) + "s" + (missing.Count > 0 ? "，缺失: " + string.Join(", ", missing.ToArray()) : ""));
                try
                {
                    AppDomain.CurrentDomain.ProcessExit += delegate { try { WriteReport(); } catch { } };
                }
                catch { }
            }
        }

        // 钩 B 专用：CompileBeforeMenu 无 type handle 参数，state 用 long，
        // 记到 Types["RimUnity:CompileBeforeMenu"]（与 cctor 同表不同 key）。
        public static void WBefore(out long __state) { __state = Stopwatch.GetTimestamp(); }

        public static void WAfter(long __state)
        {
            try
            {
                long t1 = Stopwatch.GetTimestamp();
                double dur = (t1 - __state) / Freq;
                double at = (t1 - BootStamp) / Freq + BootOffsetS;
                lock (Lock) Add(Types, "RimUnity:CompileBeforeMenu", dur, at);
            }
            catch { }
        }
    }
}
