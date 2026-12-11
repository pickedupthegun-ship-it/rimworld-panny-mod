using System;
using System.IO;
using System.Reflection;
using System.Text;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace PannyTrainer
{
    // 一次性诊断探针：把 RimTalk 实际发给模型的请求负载落盘，用于定位「反问」提示词根因。
    //
    // 原理（本机 1.6/1.7 版 RimTalk.dll 元数据实证）：
    //   RimTalk.Data.ApiLog 的 backing fields 含 <Payload>k__BackingField / <Response>k__BackingField，
    //   即 DebugWindow 里 "--- REQUEST PAYLOAD (JSON) ---" 显示的那份内容。
    //   给它的 set_Payload 装 postfix，从 __instance 反射读全部字段写文件。
    //
    // 遵守本机 HarmonyX 限制（总纲 B68）：只用 __instance，不用 __declaringType/__originalMethod，
    // 不 patch .cctor；手动 harmony.Patch()，不用 [HarmonyPatch]+PatchAll（B13）。
    // 找不到目标就 log+跳过，绝不抛（黄金规则 6）。
    [StaticConstructorOnStartup]
    public static class PromptDump
    {
        const int Limit = 40;
        static readonly object gate = new object();
        static int count;
        static string path;
        static bool armed;

        static PromptDump()
        {
            try
            {
                path = Path.Combine(Application.persistentDataPath, "PannyPromptDump.txt");
                Type t = AccessTools.TypeByName("RimTalk.Data.ApiLog");
                if (t == null)
                {
                    Log.Warning("[PannyPromptDump] 找不到 RimTalk.Data.ApiLog（RimTalk 不在场？），探针未挂载。");
                    return;
                }
                PropertyInfo pi = t.GetProperty("Payload",
                    BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic);
                if (pi == null)
                {
                    Log.Warning("[PannyPromptDump] ApiLog 无 Payload 属性，探针未挂载。");
                    return;
                }
                MethodInfo setter = pi.GetSetMethod(true);
                if (setter == null)
                {
                    Log.Warning("[PannyPromptDump] ApiLog.Payload 没有 setter（只读属性？），探针未挂载。");
                    return;
                }
                var harmony = new Harmony("panny.trainer.promptdump");
                harmony.Patch(setter,
                    postfix: new HarmonyMethod(typeof(PromptDump).GetMethod(
                        "Post", BindingFlags.Static | BindingFlags.NonPublic)));
                armed = true;
                Log.Message("[PannyPromptDump] 已挂 ApiLog.set_Payload，上限 " + Limit + " 条 → " + path);
            }
            catch (Exception e)
            {
                Log.Warning("[PannyPromptDump] 挂载失败（不影响游戏）：" + e.Message);
            }
        }

        // 只用 __instance：本机 HarmonyX 实证可靠的注入参数。
        static void Post(object __instance)
        {
            if (!armed || __instance == null) return;
            lock (gate)
            {
                if (count >= Limit) return;
                try
                {
                    count++;
                    Type t = __instance.GetType();
                    var sb = new StringBuilder();
                    sb.AppendLine();
                    sb.AppendLine("======== #" + count + "  落盘于 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ========");
                    sb.AppendLine("Name=" + Get(t, __instance, "Name")
                        + " | Target=" + Get(t, __instance, "TargetName")
                        + " | ConversationId=" + Get(t, __instance, "ConversationId")
                        + " | Interaction=" + Get(t, __instance, "InteractionType")
                        + " | IsFirstDialogue=" + Get(t, __instance, "IsFirstDialogue")
                        + " | Timestamp=" + Get(t, __instance, "Timestamp")
                        + " | ElapsedMs=" + Get(t, __instance, "ElapsedMs")
                        + " | IsError=" + Get(t, __instance, "IsError")
                        + " | Channel=" + Get(t, __instance, "Channel"));
                    sb.AppendLine("--- REQUEST PAYLOAD (JSON) ---");
                    sb.AppendLine(Get(t, __instance, "Payload") ?? "(null)");
                    sb.AppendLine("--- RESPONSE ---");
                    sb.AppendLine(Get(t, __instance, "Response") ?? "(null)");
                    File.AppendAllText(path, sb.ToString(), Encoding.UTF8);
                    if (count == 1) Log.Message("[PannyPromptDump] 首条已落盘。");
                }
                catch (Exception e)
                {
                    // 探针自己绝不能把游戏搞崩
                    if (count <= 3) Log.Warning("[PannyPromptDump] 写盘失败：" + e.Message);
                }
            }
        }

        static string Get(Type t, object o, string prop)
        {
            try
            {
                PropertyInfo pi = t.GetProperty(prop,
                    BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic);
                if (pi == null) return "(无此属性)";
                object v = pi.GetValue(o, null);
                return v == null ? "(null)" : Convert.ToString(v);
            }
            catch (Exception e) { return "(读失败:" + e.Message + ")"; }
        }
    }
}