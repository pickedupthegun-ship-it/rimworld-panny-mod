using System;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEngine;
using Verse;

namespace PannyTrainer
{
    // 一次性诊断导出（2026-12-09 性能专项，定位 RimUnity 预热入口 / AO checkpoint IL）。
    // 只读反射 + 写一个文本文件，不改任何游戏行为；定案后删除本文件。
    [StaticConstructorOnStartup]
    public static class PerfDiagDump
    {
        static PerfDiagDump()
        {
            try { Dump(); }
            catch (Exception e) { Log.Warning("[PannyTrainer] 诊断导出失败：" + e.Message); }
        }

        static bool HasMethod(Type t, string name)
        {
            try
            {
                return t.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic |
                                        BindingFlags.Static | BindingFlags.Instance |
                                        BindingFlags.DeclaredOnly) != null;
            }
            catch { return false; }
        }

        static void Dump()
        {
            var sb = new StringBuilder();
            sb.AppendLine("# PannyTrainer 诊断导出 " + DateTime.Now.ToString("s"));

            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                string an;
                try { an = asm.GetName().Name; }
                catch { continue; }
                if (an == null) continue;

                bool isRimUnity = an.IndexOf("RimUnity", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isAo = an.IndexOf("Atmosphere", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!isRimUnity && !isAo) continue;

                Type[] types;
                try { types = asm.GetTypes(); }
                catch (ReflectionTypeLoadException rtle) { types = rtle.Types; }
                catch { continue; }
                if (types == null) continue;

                sb.AppendLine();
                sb.AppendLine("## 程序集 " + an);

                foreach (var t in types)
                {
                    if (t == null) continue;

                    bool interesting = isAo
                        ? (t.Name.IndexOf("Checkpoint", StringComparison.OrdinalIgnoreCase) >= 0
                           || HasMethod(t, "TryBuildStartCheckpoint")
                           || HasMethod(t, "TryBuildAdaptedCheckpoint"))
                        : (t.Name.IndexOf("Warm", StringComparison.OrdinalIgnoreCase) >= 0
                           || t.Name.IndexOf("Loading", StringComparison.OrdinalIgnoreCase) >= 0);

                    if (!interesting) continue;

                    sb.AppendLine("### " + t.FullName + "   base=" + (t.BaseType != null ? t.BaseType.Name : "-"));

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
                        sb.Append("  - " + (m.IsStatic ? "static " : "") + m.ReturnType.Name
                                  + " " + m.Name + "(");
                        var ps = m.GetParameters();
                        for (int i = 0; i < ps.Length; i++)
                        {
                            if (i > 0) sb.Append(", ");
                            sb.Append(ps[i].ParameterType.Name + " " + ps[i].Name);
                        }
                        sb.AppendLine(")");
                    }

                    if (!isAo) continue;

                    foreach (var name in new[] { "TryBuildStartCheckpoint", "TryBuildAdaptedCheckpoint" })
                    {
                        MethodInfo mi = null;
                        try
                        {
                            mi = t.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic |
                                                   BindingFlags.Static | BindingFlags.Instance |
                                                   BindingFlags.DeclaredOnly);
                        }
                        catch { }
                        if (mi == null) continue;

                        MethodBody body = null;
                        try { body = mi.GetMethodBody(); }
                        catch { }
                        if (body == null) continue;

                        byte[] il;
                        try { il = body.GetILAsByteArray(); }
                        catch { continue; }
                        if (il == null) continue;

                        sb.AppendLine("  [IL] " + name + "  len=" + il.Length
                                      + "  locals=" + body.LocalVariables.Count);
                        for (int i = 0; i < il.Length; i += 32)
                        {
                            sb.Append("    " + i.ToString("X4") + ": ");
                            int end = Math.Min(i + 32, il.Length);
                            for (int j = i; j < end; j++) sb.Append(il[j].ToString("X2") + " ");
                            sb.AppendLine();
                        }
                    }
                }
            }

            string path = Path.Combine(Application.persistentDataPath, "PannyTrainer_Diag.txt");
            File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
            Log.Message("[PannyTrainer] 诊断已导出：" + path + "（" + sb.Length + " 字符）");
        }
    }
}
