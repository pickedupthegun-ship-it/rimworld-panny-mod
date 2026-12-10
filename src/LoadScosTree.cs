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
    // SCOS 分解探针 v2（2026-12-11 窗口二，纯测量、零行为改动）。
    //
    // 要解决的问题：调研_启动剖面39.8秒 §3.2 —— SCOS 静态构造合计约 21~24s，
    // 其中只能点名 Harmony 补丁类 2.59s + VehicleHarmony 2.72s ≈ 5.3s，剩约 16 秒
    // 是各 mod 自己的静态构造函数体，没有归因。全项目唯一还能被砍的 10 秒级杠杆。
    //
    // v1 教训（02:39 场实测）：钩 mscorlib 的 RuntimeHelpers.RunClassConstructor 无效——
    // 它是 QCall/internalcall，Harmony patch 成功（报 2/2）但 postfix 实际从不执行
    // （计数 982 全是别的调用路径）。RimUnity:CompileBeforeMenu 那条倒是测到了：0.761s
    // （02:41 场，比 02:05 场的 5.287s 短，待更多场次确认）。
    //
    // v2 手法（不依赖任何不可 patch 的方法）：
    //   1) 复刻 CallAll 的枚举：Verse.MainPage.AllAssemblies 里取
    //      [StaticConstructorOnStartup] 标注的类型（ReflectionTypeLoadException 回滚到
    //      可加载子集，行为与引擎一致）；
    //   2) 对每个类型的 .cctor（GetDeclaredMethods 找 Constructor-.cctor，静态、无参）
    //      装 prefix/postfix —— 这是 mod 自己程序集里的普通 IL 方法，LoadProfileTree
    //      证明此类 patch 完全可靠（本场 7/7 全中）；
    //   3) 聚合 key = Type.FullName [assembly.dll]；cctor 里若又触发别人（泛型实例化等），
    //      那部分时间计入本条 TotalS —— 与 v1「含内层」口径一致；
    //   4) RimUnity.Rendering.LoadingWarmup.CompileBeforeMenu 总时长钩保留（v1 已验证有效）。
    //
    // 注意：CallAll 只调**还没跑过**的 cctor。我们在 CreateModClasses 落点（+16s）装探针，
    // 早于 CallAll（+52s），全部 SCOS cctor 都还没执行 → 都能挂上。个别 mod 在
    // Mod 构造函数阶段就触发自己 cctor 的，挂不上时已在运行、跳过即可（会记 SKIP-RUN）。
    //
    // 纪律（B57/B58/B45/B60）：
    //   落点 = Mod 子类构造函数；默认开，唯一关闭方式 = 环境变量 PANNY_NOSCOS=1，
    //   Player.log 打「已注册 N/M」自证；prefix/postfix 只读时间戳，不改参数/返回值/异常，
    //   异常全部内部吃掉。输出 Logs\PannyScos.txt。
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

        const int MaxKeys = 8000;

        static readonly object Lock = new object();
        static readonly double Freq = Stopwatch.Frequency;
        static readonly Dictionary<string, Stat> Types = new Dictionary<string, Stat>(StringComparer.Ordinal);
        static readonly Dictionary<string, Stat> Assemblies = new Dictionary<string, Stat>(StringComparer.Ordinal);

        static long BootStamp;
        static double BootOffsetS;
        static bool booted;
        static double lastFlushS = -99;
        static long cctorCalls;

        static string Short(string m)
        {
            if (m == null) return "?";
            return m.Length > 80 ? m.Substring(0, 80) : m;
        }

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
                sb.Append("SCOS 分解摘要 v2（PannyScos）  生成于 ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append('\n');
                int tp, asm;
                lock (Lock) { tp = Types.Count; asm = Assemblies.Count; }
                sb.Append("已计 cctor 类型数 = ").Append(tp).Append("，程序集数 = ").Append(asm).Append('\n');
                Table(sb, "A. 按类型 Top120（cctor 累计，含其内层触发的其它初始化）", Types, 120);
                Table(sb, "B. 按程序集文件 Top60", Assemblies, 60);
                lock (Lock)
                    File.WriteAllText(Path.Combine(LogDir(), "PannyScos.txt"), sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        static string KeyOf(Type t)
        {
            string fn = "?";
            try { fn = t.FullName ?? t.Name; } catch { }
            string asm = "";
            try { if (t.Assembly != null) asm = Path.GetFileName(t.Assembly.Location); } catch { }
            return fn + (asm.Length > 0 ? " [" + asm + "]" : " [" + t.Assembly.GetName().Name + "]");
        }

        // ---------------- 计时钩 ----------------
        // 不用 __originalMethod 注入（对 cctor 不保险），用本线程栈配对：
        // CallAll 顺序执行 + 嵌套触发 LIFO，栈序与执行序天然一致。
        [ThreadStatic] static Stack<long> Stamps;
        [ThreadStatic] static Stack<string> Keys;

        public static void Before(Type __declaringType)
        {
            try
            {
                Stack<long> st = Stamps ?? (Stamps = new Stack<long>());
                Stack<string> ks = Keys ?? (Keys = new Stack<string>());
                st.Push(Stopwatch.GetTimestamp());
                ks.Push(__declaringType == null ? "?" : KeyOf(__declaringType));
                System.Threading.Interlocked.Increment(ref cctorCalls);
            }
            catch { }
        }

        // 用 finalizer 而非 postfix：cctor 抛异常时 finalizer 依然执行（不声明 __exception
        // 参数 = 不吞异常，零行为改动），保证栈配对不错位。
        public static void After()
        {
            try
            {
                Stack<long> st = Stamps;
                Stack<string> ks = Keys;
                if (st == null || st.Count == 0 || ks == null || ks.Count == 0) return;
                long t0 = st.Pop();
                string key = ks.Pop();
                long t1 = Stopwatch.GetTimestamp();
                double dur = (t1 - t0) / Freq;
                double at = (t1 - BootStamp) / Freq + BootOffsetS;
                string asm = "";
                int b = key.LastIndexOf('[');
                if (b >= 0 && key.EndsWith("]")) asm = key.Substring(b + 1, key.Length - b - 2);
                lock (Lock)
                {
                    Add(Types, key, dur, at);
                    if (asm.Length > 0) Add(Assemblies, asm, dur, at);
                }
                if (at - lastFlushS > 5.0)
                {
                    lastFlushS = at;
                    WriteReport();
                }
            }
            catch { }
        }

        // RimUnity 专用（无 this 参数需求，独立 key）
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
        static List<Type> CollectScosTypes()
        {
            List<Type> outList = new List<Type>();
            try
            {
                Assembly[] asms = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < asms.Length; i++)
                {
                    Type[] ts = null;
                    try { ts = asms[i].GetTypes(); }
                    catch (ReflectionTypeLoadException rtle)
                    {
                        ts = rtle.Types;   // 与引擎同处理：取可加载子集
                    }
                    catch { }
                    if (ts == null) continue;
                    for (int j = 0; j < ts.Length; j++)
                    {
                        try
                        {
                            Type t = ts[j];
                            if (t == null || !t.IsClass) continue;
                            object[] attrs = t.GetCustomAttributes(typeof(StaticConstructorOnStartup), false);
                            if (attrs != null && attrs.Length > 0) outList.Add(t);
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return outList;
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
                int ok = 0, total = 0, skipped = 0;
                List<string> errs = new List<string>();

                List<Type> scos = CollectScosTypes();
                for (int i = 0; i < scos.Count; i++)
                {
                    Type t = scos[i];
                    total++;
                    try
                    {
                        // .NET Core 系运行时（本场堆栈实证 System.Private.CoreLib）：
                        // Type.TypeInitializer 直接给出 .cctor 的 ConstructorInfo。
                        ConstructorInfo cctor = null;
                        try { cctor = t.TypeInitializer; } catch { }
                        if (cctor == null) { skipped++; continue; }   // 无显式静态构造 = 0 秒，无需挂
                        try
                        {
                            h.Patch(cctor,
                                prefix: new HarmonyMethod(typeof(LoadScosTree), "Before"),
                                finalizer: new HarmonyMethod(typeof(LoadScosTree), "After"));
                            ok++;
                        }
                        catch (Exception e2)
                        {
                            if (errs.Count < 5) errs.Add(t.Name + "(" + Short(e2.Message) + ")");
                            skipped++;
                        }
                    }
                    catch (Exception e)
                    {
                        if (errs.Count < 5) errs.Add("(collect)" + Short(e.Message));
                        skipped++;
                    }
                }

                // RimUnity LoadingWarmup.CompileBeforeMenu（缺席则跳过）
                int ruTotal = 0, ruOk = 0;
                Type lu = null;
                try
                {
                    Assembly[] asms = AppDomain.CurrentDomain.GetAssemblies();
                    for (int i = 0; i < asms.Length && lu == null; i++)
                        try { lu = asms[i].GetType("RimUnity.Rendering.LoadingWarmup", false); } catch { }
                }
                catch { }
                if (lu != null)
                {
                    ruTotal = 1;
                    try
                    {
                        MethodInfo cbm = null;
                        MethodInfo[] ms = lu.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                        for (int i = 0; i < ms.Length; i++)
                            if (string.Equals(ms[i].Name, "CompileBeforeMenu", StringComparison.Ordinal)) { cbm = ms[i]; break; }
                        if (cbm != null)
                        {
                            h.Patch(cbm,
                                prefix: new HarmonyMethod(typeof(LoadScosTree), "WBefore"),
                                postfix: new HarmonyMethod(typeof(LoadScosTree), "WAfter"));
                            ruOk = 1;
                        }
                    }
                    catch { }
                }

                Log.Message("[PannyScos] SCOS 分解探针 v2：cctor 已装 " + ok + "/" + total +
                    "（跳过 " + skipped + "），RimUnity " + ruOk + "/" + ruTotal + " @+" + F2(NowS()) + "s" +
                    (errs.Count > 0 ? "，例: " + string.Join(" | ", errs.ToArray()) : ""));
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
