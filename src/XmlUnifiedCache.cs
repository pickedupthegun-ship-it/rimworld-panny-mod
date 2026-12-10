using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using HarmonyLib;
using Verse;

namespace PannyTrainer
{
    // B1 统一 XML 缓存（2026-12-08 性能专项）。
    // 原理（IL 逆向实证，见 meas/性能画像与优化方案_2026-12-08.md §四B1）：
    //   LoadAllActiveMods → LoadModXML(List<LoadableXmlAsset>；每文件 XmlDocument.Load)
    //     → CombineIntoUnifiedXML(ImportNode 合并 + node→asset 字典)。
    //   下游 TKeySystem.Parse/ApplyPatches/ErrorCheckPatches 只消费统一文档；
    //   ParseAndProcessXML 只读 asset.name / asset.mod（类型=ModContentPack，IL fieldsig 06 12 8C FC→TD831 实证）。
    //   → 命中时 LoadModXML 直接构造轻量壳 asset（2 参 ctor (string,string) public，IL 实证），
    //     CombineIntoUnifiedXML 直接返回预加载的缓存文档并按 map 重建映射。
    // 设计要点：一切重放准备工作放在 LoadModXML prefix 的单一失败点——
    //   任何异常都发生在替换 __result 之前，失败即原样走全量，绝不会出现
    //   "壳已替换但 Combine 回退全量" 的半吊子状态。
    // 指纹 = ModsConfig.xml 哈希 + 各 mod（PackageId + 全部 .xml 相对路径|长度|UTC mtime）。
    // 开关（12-10 订正）：**默认关闭，需环境变量 PANNY_XMLCACHE=1 才启用**。
    //   原写法是 PANNY_NO_XMLCACHE=1 才关，等于"没设变量=开"，与文档"默认关闭"不符；
    //   只是因为它装在 SCOS/模块初始化（+68s）而侥幸没生效。本文件的落点问题见 B57/B58：
    //   真要启用，须把 Boot() 挪到 Mod 子类构造函数（参考 LoadStageTiming.cs 的 PannyLoadMod）。
    [StaticConstructorOnStartup]
    public static class XmlUnifiedCache
    {
        // StaticConstructorOnStartup 太晚（XML 管线已跑完）→ 模块加载瞬间即打补丁。
        [ModuleInitializer]
        internal static void ModuleInit()
        {
            try { Boot(); } catch { }
        }

        static bool patched;

        static void Boot()
        {
            if (patched) return;
            if (Disabled) { patched = true; Trace("未启用（默认关；需要时设环境变量 PANNY_XMLCACHE=1）"); return; }
            try
            {
                var h = new Harmony("panny.trainer.xmlcache");
                var mLoad = AccessTools.Method(typeof(LoadedModManager), "LoadModXML");
                var mComb = AccessTools.Method(typeof(LoadedModManager), "CombineIntoUnifiedXML");
                if (mLoad == null || mComb == null) { Trace("target method missing"); return; }
                h.Patch(mLoad, prefix: new HarmonyMethod(
                    typeof(XmlUnifiedCache), nameof(LoadModXMLPrefix)));
                h.Patch(mComb,
                    prefix: new HarmonyMethod(typeof(XmlUnifiedCache), nameof(CombinePrefix)),
                    postfix: new HarmonyMethod(typeof(XmlUnifiedCache), nameof(CombinePostfix)));
                patched = true;
                Trace("patched ok");
            }
            catch (Exception e) { Trace("patch fail: " + e.Message); }
        }

        static string CacheDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "AppData", "LocalLow", "Ludeon Studios", "RimWorld by Ludeon Studios",
                    "PannyXmlCache");
            }
        }
        static string FpPath  { get { return Path.Combine(CacheDir, "fingerprint.txt"); } }
        static string DocPath { get { return Path.Combine(CacheDir, "unified.xml.gz"); } }
        static string MapPath { get { return Path.Combine(CacheDir, "map.tsv"); } }

        static bool Disabled
        {
            // 默认关闭：只有显式 PANNY_XMLCACHE=1 才启用（黄金规则 6：默认值即真实行为）
            get { try { return Environment.GetEnvironmentVariable("PANNY_XMLCACHE") != "1"; } catch { return true; } }
        }

        // 本进程状态
        static bool tried;                    // LoadModXML prefix 已尝试过一次（首遍管线）
        static bool active;                   // 重放已就绪，Combine prefix 将消费
        static XmlDocument pendingDoc;        // 预加载的统一文档
        static List<string[]> pendingMap;     // name/pkgId/first/count 行
        static readonly FieldInfo LxaModField = AccessTools.Field(typeof(LoadableXmlAsset), "mod");

        static XmlUnifiedCache()
        {
            try { Boot(); } catch { }
        }

        // ---------- LoadModXML prefix：唯一的失败点 ----------
        static bool LoadModXMLPrefix(bool hotReload, ref List<LoadableXmlAsset> __result)
        {
            if (Disabled || hotReload || tried) return true;   // 热重载第二遍强制全量
            tried = true;
            try
            {
                if (!File.Exists(FpPath) || !File.Exists(DocPath) || !File.Exists(MapPath)) return true;
                var want = File.ReadAllText(FpPath).Trim();
                if (want != ComputeFingerprint()) { Trace("fp mismatch → full"); return true; }

                // 1) 预加载统一文档（失败→return true，未产生任何副作用）
                var doc = new XmlDocument { PreserveWhitespace = false };
                using (var fs = File.OpenRead(DocPath))
                using (var gz = new GZipStream(fs, CompressionMode.Decompress))
                using (var sr = new StreamReader(gz, Encoding.UTF8))
                    doc.LoadXml(sr.ReadToEnd());

                // 2) 读 map 并逐行解析为壳 asset；任何一步失败都 return true
                var map = new List<string[]>();
                var assets = new List<LoadableXmlAsset>();
                foreach (var line in File.ReadAllLines(MapPath, Encoding.UTF8))
                {
                    var p = line.Split('\t');
                    if (p.Length < 4) return true;
                    var mod = FindMod(p[1]);
                    if (mod == null) { Trace("mod gone: " + p[1]); return true; }
                    var a = new LoadableXmlAsset(p[0], "<mod/>");
                    LxaModField.SetValue(a, mod);
                    assets.Add(a);
                    map.Add(p);
                }
                if (assets.Count == 0) return true;

                pendingDoc = doc; pendingMap = map;
                __result = assets;
                active = true;
                Trace("replay ready: " + assets.Count + " shells");
                return false;
            }
            catch (Exception e) { Trace("prefix fail: " + e.Message); return true; }
        }

        static ModContentPack FindMod(string pkgId)
        {
            foreach (var m in LoadedModManager.RunningMods)
                if (m.PackageId == pkgId) return m;
            return null;
        }

        // ---------- CombineIntoUnifiedXML ----------
        static bool CombinePrefix(List<LoadableXmlAsset> xmls,
                                  Dictionary<XmlNode, LoadableXmlAsset> assetlookup,
                                  ref XmlDocument __result)
        {
            if (!active || pendingDoc == null) return true;
            var root = pendingDoc.DocumentElement;
            var kids = root.ChildNodes;
            for (int i = 0; i < pendingMap.Count && i < xmls.Count; i++)
            {
                int first = int.Parse(pendingMap[i][2], CultureInfo.InvariantCulture);
                int count = int.Parse(pendingMap[i][3], CultureInfo.InvariantCulture);
                for (int k = first; k < first + count && k < kids.Count; k++)
                    assetlookup[kids[k]] = xmls[i];
            }
            __result = pendingDoc;
            Trace("combine replay: " + kids.Count + " nodes");
            pendingDoc = null; pendingMap = null;   // 释放引用（映射表仍持有节点）
            return false;
        }

        // 全量跑完后采集（仅首遍、且非重放）
        static void CombinePostfix(List<LoadableXmlAsset> xmls, XmlDocument __result)
        {
            if (Disabled || active || __result == null) return;
            try
            {
                Directory.CreateDirectory(CacheDir);
                var sbMap = new StringBuilder();
                int first = 0;
                foreach (var a in xmls)
                {
                    var de = a.xmlDoc?.DocumentElement;
                    int cnt = de != null ? de.ChildNodes.Count : 0;
                    sbMap.Append((a.name ?? "").Replace('\t', ' ')).Append('\t')
                       .Append(a.mod?.PackageId ?? "?").Append('\t')
                       .Append(first).Append('\t').Append(cnt).Append('\n');
                    first += cnt;
                }
                File.WriteAllText(MapPath, sbMap.ToString(), Encoding.UTF8);
                var tmp = DocPath + ".tmp";
                using (var fs = File.Create(tmp))
                using (var gz = new GZipStream(fs, CompressionLevel.Fastest))
                using (var sw = new StreamWriter(gz, Encoding.UTF8))
                using (var xw = XmlWriter.Create(sw, new XmlWriterSettings { CloseOutput = false }))
                    __result.WriteTo(xw);
                File.Move(tmp, DocPath, true);
                File.WriteAllText(FpPath, ComputeFingerprint());
                Trace("collect done: " + xmls.Count + " assets / " + first + " nodes");
            }
            catch (Exception e)
            {
                Trace("collect fail: " + e.Message);
                try { if (File.Exists(FpPath)) File.Delete(FpPath); } catch { }
            }
        }

        // ---------- fingerprint ----------
        static string ComputeFingerprint()
        {
            using (var sha = SHA256.Create())
            {
                var mc = GenFilePaths.ModsConfigFilePath;
                var sb = new StringBuilder();
                sb.Append(File.Exists(mc)
                    ? Convert.ToBase64String(sha.ComputeHash(File.ReadAllBytes(mc)))
                    : "NOMC");
                foreach (var mod in LoadedModManager.RunningMods)
                {
                    sb.Append('|').Append(mod.PackageId);
                    string root;
                    try { root = Path.GetFullPath(mod.RootDir); } catch { sb.Append("|ERR"); continue; }
                    var files = Directory.GetFiles(root, "*.xml", SearchOption.AllDirectories);
                    Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                    var inner = new StringBuilder();
                    foreach (var f in files)
                    {
                        long len = 0, mt = 0;
                        try { var fi = new FileInfo(f); len = fi.Length; mt = fi.LastWriteTimeUtc.Ticks; } catch { }
                        inner.Append(f.Substring(root.Length)).Append(';').Append(len).Append(';').Append(mt).Append(';');
                    }
                    sb.Append(':').Append(Convert.ToBase64String(
                        sha.ComputeHash(Encoding.UTF8.GetBytes(inner.ToString()))));
                }
                return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString())));
            }
        }

        static void Trace(string m)
        {
            try
            {
                Directory.CreateDirectory(CacheDir);
                File.AppendAllText(Path.Combine(CacheDir, "trace.txt"),
                    DateTime.Now.ToString("HH:mm:ss.fff") + "  " + m + "\n");
            }
            catch { }
        }
    }
}
