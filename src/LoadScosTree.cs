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
    // SCOS 分解探针 v4（2026-12-11 窗口二，纯测量、零行为改动）。
    //
    // 要解决的问题：调研_启动剖面39.8秒 §3.2 —— SCOS 静态构造合计约 21~24s，
    // 其中只能点名 Harmony 补丁类 2.59s + VehicleHarmony 2.72s ≈ 5.3s，剩约 16 秒
    // 是各 mod 自己的静态构造函数体，没有归因。全项目唯一还能被砍的 10 秒级杠杆。
    //
    // 三轮迭代教训（都来自 12-11 实机）：
    //   v1（02:39 场）：钩 RuntimeHelpers.RunClassConstructor，「已注册 2/2」、
    //     prefix 计数 982 生效 —— 但 Types 表零条：postfix 声明了
    //     RuntimeTypeHandle（byval 结构）参数，本运行时 HarmonyX 绑定该参数时
    //     抛异常被我们的 catch 吞掉 → 每条计时静默丢失。
    //     （对照：同场 RimUnity 钩 WBefore/WAfter 只带 out long __state，成功记录 0.761s。）
    //   v2（02:57 场）：改 patch 每个 [SCOS] 类型的 .cctor —— 全部 1377 个报
    //     「No parameter at requested index __declaringType」：此 HarmonyX 不解析该注入名。
    //   v3：改 Delegate 绑实例闭包绕开注入参数 —— patch 本身成功但 cctor 变成
    //     InvalidProgramException（CLR 校验拒绝 HarmonyX 生成的 cctor 替身 IL）。
    //     结论：**本运行时不能 patch .cctor，也不能依赖 __declaringType/__originalMethod**。
    //
    // v4 手法（回 v1 骨架，修唯一缺陷）：
    //   钩 A：RuntimeHelpers.RunClassConstructor(RuntimeTypeHandle) —— v1 实证 prefix 可用。
    //     CBefore 里就地 Describe 出 "FullName [assembly.dll]"，以起点时间戳 t0 为键
    //     存 StartMap；CAfter 只声明 out 配对的 long __state（v1 同签名机制，RimUnity
    //     钩已实证该形态可靠），不再碰结构体参数。
    //   嵌套归属：线程内深度栈（v1 逻辑保留，全部方法参数只有 __state）。
    //   钩 B：RimUnity.Rendering.LoadingWarmup.CompileBeforeMenu（v1 实测 0.761s，保留）。
    //
    // 已知局限（可接受）：
    //   - 补丁装好（+16s）之前已执行的 cctor 测不到（LP 的 SCOS 在 +52s，主战场都在之后）；
    //   - cctor 抛异常时 postfix 不执行，StartMap 该条残留（量小，字典封顶自保）；
    //   - RunClassConstructor 对已跑过的类型再调用 = 空操作，会计入 n 但 dur≈0，不影响 Top。
    //
    // 纪律（B57/B58/B45/B60）：落点 = Mod 子类构造函数；默认开，唯一关闭方式 =
    //   环境变量 PANNY_NOSCOS=1；Player.log 打「已注册 N/M」自证；prefix/postfix 只读
    //   时间戳，不改参数/返回值/异常，异常全部内部吃掉。输出 Logs\PannyScos.txt。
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

        const int MaxKeys = 8000;        // 聚合表/映射表封顶，防失控
        const double FlushGapS = 5.0;

        static readonly object Lock = new object();
        static readonly double Freq = Stopwatch.Frequency;
        static readonly Dictionary<string, Stat> Types = new Dictionary<string, Stat>(StringComparer.Ordinal);
        static readonly Dictionary<string, Stat> Assemblies = new Dictionary<string, Stat>(StringComparer.Ordinal);
        static readonly Dictionary<string, Stat> Roots = new Dictionary<string, Stat>(StringComparer.Ordinal);
        static readonly Dictionary<RuntimeTypeHandle, string> NameCache = new Dictionary<RuntimeTypeHandle, string>();
        static readonly Dictionary<long, string> StartMap = new Dictionary<long, string>();
        [ThreadStatic] static Stack<int> Depth;   // 嵌套深度：pop 后空 = 最外层触发者
        // 已知小坑：cctor 抛异常时 postfix 不跑，Depth 多留一层，只影响 Roots 表后续准确性；
        // Types/Assemblies 不受影响。

        static long BootStamp;
        static double BootOffsetS;
        static bool booted;
        static double lastFlushS = -99;
        static long calls;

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
            double sum = 0;
            for (int i = 0; i < l.Count; i++)
            {
                Stat v = l[i].Value;
                sum += v.TotalS;
                sb.Append("  n=").Append(v.N).Append("  累计 ").Append(F3(v.TotalS)).Append("s")
                  .Append("  单次最长 ").Append(F3(v.MaxS)).Append("s")
                  .Append("  首现 @").Append(F2(v.FirstAtS)).Append("s   ")
                  .Append(l[i].Key).Append('\n');
            }
            sb.Append("  -- 小计 ").Append(F3(sum)).Append("s（前 ").Append(l.Count).Append(" 条）\n");
            if (l.Count == 0) sb.Append("  (还没有数据)\n");
        }

        static void WriteReport()
        {
            try
            {
                StringBuilder sb = new StringBuilder(65536);
                sb.Append("SCOS 分解摘要 v4（PannyScos）  生成于 ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append('\n');
                long c;
                lock (Lock) { c = calls; }
                sb.Append("RunClassConstructor prefix 命中 = ").Append(c).Append('\n');
                Table(sb, "A. 按类型 Top120（含其内层触发的其它 cctor）", Types, 120);
                Table(sb, "B. 按程序集文件 Top60", Assemblies, 60);
                Table(sb, "C. 按最外层触发者 Top60", Roots, 60);
                lock (Lock)
                    File.WriteAllText(Path.Combine(LogDir(), "PannyScos.txt"), sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        // handle -> "Type.FullName [assembly.dll]"，带缓存（cctor 期间反射可能受限，全部 try 住）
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
        // prefix 带结构体参数（v1 实证可用）；postfix 只带 __state（v1 缺陷已修）。
        public static void CBefore(RuntimeTypeHandle type, out long __state)
        {
            long t0 = 0;
            try
            {
                t0 = Stopwatch.GetTimestamp();
                __state = t0;
                string key = Describe(type);
                lock (Lock)
                {
                    calls++;
                    if (StartMap.Count < MaxKeys) StartMap[t0] = key;
                }
                Stack<int> st = Depth ?? (Depth = new Stack<int>());
                st.Push(0);
            }
            catch { __state = t0; }
        }

        public static void CAfter(long __state)
        {
            try
            {
                long t1 = Stopwatch.GetTimestamp();
                string key;
                lock (Lock)
                {
                    if (!StartMap.TryGetValue(__state, out key)) return;
                    StartMap.Remove(__state);
                }
                double dur = (t1 - __state) / Freq;
                double at = (t1 - BootStamp) / Freq + BootOffsetS;
                Stack<int> st = Depth;
                bool outer = false;
                if (st != null && st.Count > 0)
                {
                    st.Pop();
                    outer = st.Count == 0;
                }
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

        // ---------------- 钩 B：RimUnity CompileBeforeMenu（v1 已验证可靠） ----------------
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

                // 钩 A：RuntimeHelpers.RunClassConstructor（LP CallAllAndRest 循环体直调，
                // 02:39 场堆栈实证：RuntimeHelpers.RunClassConstructor(RuntimeTypeHandle)[0x23]
                //   ← StaticConstructorOnStartupUtilityReplacement+<CallAllAndRest>d__2.MoveNext）
                total++;
                MethodInfo rcc = FindMethod(typeof(RuntimeHelpers), "RunClassConstructor",
                    BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                if (rcc == null) missing.Add("RunClassConstructor(找不到)");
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
                    MethodInfo cbm = null;
                    try
                    {
                        MethodInfo[] ms = lu.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                        for (int i = 0; i < ms.Length; i++)
                            if (string.Equals(ms[i].Name, "CompileBeforeMenu", StringComparison.Ordinal)) { cbm = ms[i]; break; }
                    }
                    catch { }
                    if (cbm == null) missing.Add("CompileBeforeMenu(找不到)");
                    else try
                    {
                        h.Patch(cbm,
                            prefix: new HarmonyMethod(typeof(LoadScosTree), "WBefore"),
                            postfix: new HarmonyMethod(typeof(LoadScosTree), "WAfter"));
                        ok++;
                    }
                    catch (Exception e) { missing.Add("CompileBeforeMenu(" + e.Message + ")"); }
                }

                Log.Message("[PannyScos] SCOS 分解探针 v4 已注册 " + ok + "/" + total + " @+" +
                    F2(NowS()) + "s" + (missing.Count > 0 ? "，缺失: " + string.Join(", ", missing.ToArray()) : ""));
                try
                {
                    AppDomain.CurrentDomain.ProcessExit += delegate { try { WriteReport(); } catch { } };
                }
                catch { }
                try { WriteReport(); } catch { }
            }
        }
    }
}
