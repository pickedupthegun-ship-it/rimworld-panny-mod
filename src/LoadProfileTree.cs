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
    // 启动剖面探针（2026-12-11 接手窗口，纯测量、零行为改动）。
    //
    // 要解决的问题：总纲 §8.0 —— 启动 80.5s 里 29.1s -> 68.9s 这 39.8 秒一直没有方法级数据。
    //
    // 关键发现（本机 Assembly-CSharp.dll IL 实证；脚本 C:\RW_dev\audit_1211\scan_tokens.py /
    // prof_labels.py / params.py / vis.py，全部只读）：
    //   引擎自带 Verse.DeepProfiler（public，Start(string label) / End()），官方已经把启动切成
    //   60+ 段**有名字的块**，就在我们要测的那一段里：
    //     PlayDataLoader.DoPlayLoad           25 段（"Copy all Defs from mod…" / "Resolve
    //                                         cross-references …" / "Rebind DefO…" / "Generate
    //                                         implied Defs…" / "RecipeDef" / "Static res…" /
    //                                         "ThingDef…" / "Register S…" / "Error chec…" /
    //                                         "Load keyboard…" / "Short has…" / "TKeySystem.Bu…"）
    //     LoadedModManager.LoadAllActiveMods  12 段
    //     StaticConstructorOnStartupUtility.CallAll  1 段（= 静态构造那 30 秒的总闸）
    //     DefDatabase`1.ResolveAllReferences / ModContentPack.ReloadContentInt / Game.LoadGame /
    //     Map.FinalizeInit / MapGenerator.GenerateMap / LoadedModManager.ParseAndProcessXML …
    //   引擎自己的输出要 `DeepProfiler.enabled && Prefs.logVerbose` 同时为真；但 Start/End 这两个方法
    //   本身是**无条件被调用**的（IL 实证：方法体第一句就是那两个条件判断）。所以我们**不碰引擎开关、
    //   不碰 Prefs.xml**（logVerbose 会让 ModContentLoader 之类到处刷日志，污染时间基准），
    //   直接给 Start/End 装前后计时，自己攒一棵带标签的耗时树。
    //
    // 再加三层更细的归属（用的成员名全部逐字核验过，见 §3.2 套路 2）：
    //   L2 HarmonyLib.PatchClassProcessor.Patch()  -> "(Harmony.Id :: 补丁类 [DLL])" 花了多久
    //      （字段 instance / containerType 已核验；这是静态构造段里公认的大头）
    //   L3 Verse.LongEventHandler.Update{CurrentEnumerator,CurrentSynchronous,CurrentAsynchronous}Event
    //      -> 按静态字段 currentEvent 的 eventText 归因每个长事件
    //   L4 Verse.ModContentPack.LoadDefs()     -> 按 PackageIdPlayerFacing 归因每个 mod 的 XML 读入
    //
    // 纪律：
    //   落点 = Mod 子类构造函数（B57/B58：本机实测 +14~15s，SCOS 要 +68s 才跑，装晚了就什么都测不到）；
    //   找不到目标只 log+跳过，绝不抛；prefix/postfix 只读时间戳，不改参数/返回值/异常；
    //   任何异常自己吃掉；默认值即所需行为（B45/B60）：默认开，唯一关闭方式 = 环境变量 PANNY_NOPROFILE=1，
    //   并在 Player.log 打一行「已注册 N/M」自证。
    public class PannyProfileMod : Mod
    {
        public PannyProfileMod(ModContentPack content) : base(content)
        {
            try { LoadProfileTree.Boot(); }
            catch (Exception e)
            {
                try { Log.Message("[PannyProfile] Boot 异常（已忽略）: " + e.Message); } catch { }
            }
        }
    }

    public static class LoadProfileTree
    {
        class Node
        {
            public string Label;
            public double StartS;
            public long T0;
            public List<Node> Kids;
            public double DurS;
        }

        class Stat
        {
            public int N;
            public double TotalS;
            public double MaxS;
            public double FirstAtS = -1;
        }

        const int MaxDepth = 48;         // 超过就丢弃（保持配对不乱）
        const double EmitMinS = 0.05;    // 树里只留 >= 50ms 的节点
        const int MaxTreeLines = 9000;
        const double FlushGapS = 5.0;
        const int MaxKeys = 6000;        // 聚合表封顶，防失控

        static readonly object Lock = new object();
        static readonly double Freq = Stopwatch.Frequency;
        static readonly Dictionary<string, Stat> Blocks = new Dictionary<string, Stat>(StringComparer.Ordinal);
        static readonly Dictionary<string, Stat> HarmonyPatches = new Dictionary<string, Stat>(StringComparer.Ordinal);
        static readonly Dictionary<string, Stat> LongEvents = new Dictionary<string, Stat>(StringComparer.Ordinal);
        static readonly Dictionary<string, Stat> ModPacks = new Dictionary<string, Stat>(StringComparer.Ordinal);
        [ThreadStatic] static Stack<Node> S;   // 每个线程一棵栈：Start/End 会在不同线程上配对

        static long BootStamp;
        static double BootOffsetS;
        static bool booted, headerWritten;
        static int treeLines, rootsDone, droppedDepth;
        static double lastFlushS = -99;

        static FieldInfo fPcpInstance, fPcpContainer, fLeCurrent, fQleEventText;
        static PropertyInfo pHarmonyId, pPkgId;
        static bool pcpResolved;

        static string F2(double v) { return v.ToString("F2", CultureInfo.InvariantCulture); }
        static string F3(double v) { return v.ToString("F3", CultureInfo.InvariantCulture); }

        // 相对进程起点的秒数（与 LoadStageTiming 同一把尺子，但用 Stopwatch 取毫秒精度）
        static double NowS() { return (Stopwatch.GetTimestamp() - BootStamp) / Freq + BootOffsetS; }

        static string LogDir()
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "AppData", "LocalLow", "Ludeon Studios", "RimWorld by Ludeon Studios", "Logs");
            try { Directory.CreateDirectory(dir); } catch { }
            return dir;
        }

        static void Append(string text)
        {
            try
            {
                lock (Lock)
                {
                    string f = Path.Combine(LogDir(), "PannyProfile.txt");
                    if (!headerWritten)
                    {
                        File.AppendAllText(f, "\r\n==== 新场次 " +
                            DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ====\r\n", Encoding.UTF8);
                        headerWritten = true;
                    }
                    File.AppendAllText(f, text + "\r\n", Encoding.UTF8);
                }
            }
            catch { }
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

        static void DumpTree(Node n, int depth, StringBuilder sb)
        {
            if (n == null || n.Kids == null || treeLines > MaxTreeLines) return;
            for (int i = 0; i < n.Kids.Count; i++)
            {
                Node k = n.Kids[i];
                if (k.DurS >= EmitMinS)
                {
                    treeLines++;
                    sb.Append("    ");
                    for (int j = 1; j < Math.Min(depth, 14); j++) sb.Append("  ");
                    sb.Append('+').Append(F2(k.StartS)).Append("s  ").Append(F2(k.DurS)).Append("s  ")
                      .Append(k.Label).Append('\n');
                }
                DumpTree(k, depth + 1, sb);
            }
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

        static void WriteSummary()
        {
            try
            {
                StringBuilder sb = new StringBuilder(32768);
                sb.Append("启动剖面摘要（PannyProfile）  生成于 ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append('\n');
                sb.Append("根块完成 ").Append(rootsDone).Append(" 个，树行 ").Append(treeLines)
                  .Append(" 条，深度丢弃 ").Append(droppedDepth).Append(" 个\n");
                int dup = 0, tot = 0;
                lock (Lock)
                {
                    foreach (KeyValuePair<string, Stat> kv in ModPacks)
                    {
                        if (kv.Value.N >= 2) dup++;
                        tot++;
                    }
                }
                sb.Append("LoadDefs 计过的 mod 数 = ").Append(tot)
                  .Append("，其中被装载两次及以上的 = ").Append(dup).Append(" 个\n");
                Table(sb, "A. 引擎自带 DeepProfiler 标签块 Top50（按累计耗时）", Blocks, 50);
                Table(sb, "B. LongEventHandler 长事件 Top30（按累计耗时）", LongEvents, 30);
                Table(sb, "C. Harmony 补丁类 Top50（Harmony.Id :: 补丁类）", HarmonyPatches, 50);
                Table(sb, "D. ModContentPack.LoadDefs 每 mod XML 读入 Top50", ModPacks, 50);
                File.WriteAllText(Path.Combine(LogDir(), "PannyProfileSummary.txt"), sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        // ---------------- L1：引擎自带标签块 ----------------
        public static void ProfBefore(string label)
        {
            try
            {
                Stack<Node> st = S ?? (S = new Stack<Node>());
                Node n = new Node();
                n.StartS = NowS();
                n.T0 = Stopwatch.GetTimestamp();
                if (st.Count >= MaxDepth) { n.Label = "(深度超限丢弃)"; lock (Lock) droppedDepth++; }
                else n.Label = label ?? "(空标签)";
                st.Push(n);
            }
            catch { }
        }

        public static void ProfAfter()
        {
            try
            {
                Stack<Node> st = S;
                if (st == null || st.Count == 0) return;   // 我们装晚了：装补丁前已 Start 的块
                Node n = st.Pop();
                n.DurS = (Stopwatch.GetTimestamp() - n.T0) / Freq;
                if (st.Count > 0)
                {
                    Node p = st.Peek();
                    if (p.Kids == null) p.Kids = new List<Node>(4);
                    p.Kids.Add(n);
                }
                if (st.Count != 0) return;
                lock (Lock)
                {
                    if (n.Label != "(深度超限丢弃)") Add(Blocks, n.Label, n.DurS, n.StartS);
                    rootsDone++;
                }
                StringBuilder sb = new StringBuilder(4096);
                sb.Append("[").Append("T").Append(System.Threading.Thread.CurrentThread.ManagedThreadId)
                  .Append("] 根块 \"").Append(n.Label).Append("\"  用时 ").Append(F3(n.DurS))
                  .Append("s  起于 +").Append(F2(n.StartS)).Append("s\n");
                DumpTree(n, 1, sb);
                Append(sb.ToString().TrimEnd('\n'));
                double at = n.StartS;
                if (at - lastFlushS > FlushGapS) { lastFlushS = at; WriteSummary(); }
            }
            catch { }
        }

        // ---------------- L2：Harmony 补丁类 ----------------
        public static void HBefore(out long __state) { __state = Stopwatch.GetTimestamp(); }

        public static void HAfter(object __instance, long __state)
        {
            try
            {
                double dur = (Stopwatch.GetTimestamp() - __state) / Freq;
                double at = NowS();
                string key = "(未知补丁类)";
                if (__instance != null)
                {
                    if (!pcpResolved)
                    {
                        pcpResolved = true;
                        Type t = __instance.GetType();
                        fPcpInstance = t.GetField("instance", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                        fPcpContainer = t.GetField("containerType", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                        try { pHarmonyId = typeof(Harmony).GetProperty("Id"); } catch { }
                    }
                    string id = "?";
                    try
                    {
                        object h = fPcpInstance == null ? null : fPcpInstance.GetValue(__instance);
                        if (h != null && pHarmonyId != null) id = Convert.ToString(pHarmonyId.GetValue(h, null));
                    }
                    catch { }
                    Type ct = null;
                    try { if (fPcpContainer != null) ct = fPcpContainer.GetValue(__instance) as Type; } catch { }
                    string cname = ct != null ? ct.FullName : "?";
                    string asmn = string.Empty;
                    try
                    {
                        if (ct != null && ct.Assembly != null && !string.IsNullOrEmpty(ct.Assembly.Location))
                            asmn = Path.GetFileName(ct.Assembly.Location);
                    }
                    catch { }
                    key = id + " :: " + cname + (asmn.Length > 0 ? " [" + asmn + "]" : "");
                }
                lock (Lock) Add(HarmonyPatches, key, dur, at);
            }
            catch { }
        }

        // ---------------- L3：长事件 ----------------
        public static void EBefore(out long __state) { __state = Stopwatch.GetTimestamp(); }

        public static void EAfter(long __state)
        {
            try
            {
                double dur = (Stopwatch.GetTimestamp() - __state) / Freq;
                if (dur < 0.01) return;              // 每帧都调，忽略噪声
                double at = NowS();
                if (fLeCurrent == null)
                    fLeCurrent = typeof(LongEventHandler).GetField("currentEvent",
                        BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                string name = "(无当前事件)";
                try
                {
                    object ev = fLeCurrent == null ? null : fLeCurrent.GetValue(null);
                    if (ev != null)
                    {
                        if (fQleEventText == null)
                            fQleEventText = ev.GetType().GetField("eventText",
                                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                        object v = fQleEventText == null ? null : fQleEventText.GetValue(ev);
                        if (v != null && Convert.ToString(v).Length > 0) name = Convert.ToString(v);
                    }
                }
                catch { }
                lock (Lock) Add(LongEvents, name, dur, at);
            }
            catch { }
        }

        // ---------------- L4：每 mod 的 XML 读入 ----------------
        // 目标 = ModContentPack.LoadDefs：它在 LoadedModManager.LoadModXML(#19) 里被逐 pack 调用，
        // 晚于我们的落点 CreateModClasses(#16)，所以测得到（ReloadContentInt 在 #9，装不上，别指望）。
        // 附带效果：runningMods 里同一目录被建了两份 ModContentPack 的那些 mod，这里的 n 会等于 2
        // —— 等于顺手给「ModsConfig 大小写重复条目 → mod 二次装载」一条运行时实证。
        public static void MBefore(out long __state) { __state = Stopwatch.GetTimestamp(); }

        public static void MAfter(ModContentPack __instance, long __state)
        {
            try
            {
                double dur = (Stopwatch.GetTimestamp() - __state) / Freq;
                if (dur < 0.02) return;
                double at = NowS();
                string key = "?";
                try
                {
                    if (pPkgId == null) pPkgId = typeof(ModContentPack).GetProperty("PackageIdPlayerFacing");
                    object v = pPkgId == null || __instance == null ? null : pPkgId.GetValue(__instance, null);
                    if (v != null) key = Convert.ToString(v);
                }
                catch { }
                lock (Lock) Add(ModPacks, key, dur, at);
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

                if (Environment.GetEnvironmentVariable("PANNY_NOPROFILE") == "1")
                {
                    Log.Message("[PannyProfile] 按环境变量 PANNY_NOPROFILE=1 关闭，未装任何补丁");
                    return;
                }

                Harmony h = new Harmony("panny.trainer.profiletree");
                int ok = 0, total = 0;
                List<string> missing = new List<string>();

                total += 2;
                MethodInfo ds = FindMethod(typeof(DeepProfiler), "Start",
                    BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                MethodInfo de = FindMethod(typeof(DeepProfiler), "End",
                    BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                if (ds == null) missing.Add("DeepProfiler.Start");
                else if (de == null) missing.Add("DeepProfiler.End");
                else
                {
                    try
                    {
                        h.Patch(ds, prefix: new HarmonyMethod(typeof(LoadProfileTree), "ProfBefore"));
                        h.Patch(de, postfix: new HarmonyMethod(typeof(LoadProfileTree), "ProfAfter"));
                        ok += 2;
                    }
                    catch (Exception e) { missing.Add("DeepProfiler 一对(" + e.Message + ")"); }
                }

                total++;
                MethodInfo pc = FindMethod(typeof(PatchClassProcessor), "Patch",
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (pc == null) missing.Add("PatchClassProcessor.Patch");
                else try
                {
                    h.Patch(pc,
                        prefix: new HarmonyMethod(typeof(LoadProfileTree), "HBefore"),
                        postfix: new HarmonyMethod(typeof(LoadProfileTree), "HAfter"));
                    ok++;
                }
                catch (Exception e) { missing.Add("PatchClassProcessor.Patch(" + e.Message + ")"); }

                string[] evs = new string[] { "UpdateCurrentEnumeratorEvent", "UpdateCurrentSynchronousEvent",
                                              "UpdateCurrentAsynchronousEvent" };
                for (int i = 0; i < evs.Length; i++)
                {
                    total++;
                    MethodInfo m = FindMethod(typeof(LongEventHandler), evs[i],
                        BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                    if (m == null) { missing.Add("LongEventHandler." + evs[i]); continue; }
                    try
                    {
                        h.Patch(m,
                            prefix: new HarmonyMethod(typeof(LoadProfileTree), "EBefore"),
                            postfix: new HarmonyMethod(typeof(LoadProfileTree), "EAfter"));
                        ok++;
                    }
                    catch (Exception e) { missing.Add("LongEventHandler." + evs[i] + "(" + e.Message + ")"); }
                }

                total++;
                MethodInfo rc = FindMethod(typeof(ModContentPack), "LoadDefs",
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (rc == null) missing.Add("ModContentPack.LoadDefs");
                else try
                {
                    h.Patch(rc,
                        prefix: new HarmonyMethod(typeof(LoadProfileTree), "MBefore"),
                        postfix: new HarmonyMethod(typeof(LoadProfileTree), "MAfter"));
                    ok++;
                }
                catch (Exception e) { missing.Add("ModContentPack.LoadDefs(" + e.Message + ")"); }

                Log.Message("[PannyProfile] 启动剖面探针已注册 " + ok + "/" + total + " @+" +
                    F2(NowS()) + "s" + (missing.Count > 0 ? "，缺失: " + string.Join(", ", missing.ToArray()) : ""));
                try
                {
                    AppDomain.CurrentDomain.ProcessExit += delegate { try { WriteSummary(); } catch { } };
                }
                catch { }
                try { WriteSummary(); } catch { }
            }
        }
    }
}
