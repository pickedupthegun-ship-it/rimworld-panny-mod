using System;
using HarmonyLib;
using Verse;

namespace PannyTrainer
{
    // RimTalk 的「自定义供应商」地址拼接有缺陷（2026-12-04 排查）：
    //   OpenAIClient.FormatEndpointUrl 会对用户填的 baseUrl 再做一次加工，
    //   实测会把 .../compatible-mode      拼成 .../compatible-mode/chat/completions（缺 /v1 → 404）
    //       把 .../compatible-mode/v1     拼成 .../v1/v1/chat/completions（重复 → 400 url error）
    //   导致千问（Token Plan / DashScope）这类接口怎么填都不通。
    // 做法：直接接管该方法，按 OpenAI 通用约定输出正确地址，不再依赖它原有逻辑。
    public static class RimTalkFix
    {
        public static bool Prefix(object[] __args, ref string __result)
        {
            try
            {
                string url = (__args != null && __args.Length > 0) ? (__args[0] as string) : null;
                if (string.IsNullOrEmpty(url)) return true;

                string t = url.Trim();
                if (t.Length == 0) return true;

                // 末尾斜杠全部去掉（否则会拼出双斜杠 //）
                t = t.TrimEnd('/');

                // 已经是完整路径，原样返回
                if (t.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
                {
                    __result = t;
                    return false;
                }

                // 去掉重复的版本段，例如 /v1/v1
                while (t.EndsWith("/v1/v1", StringComparison.OrdinalIgnoreCase))
                    t = t.Substring(0, t.Length - 3);

                // 判断最后一段是不是版本号（v1 / v4 等）
                int slash = t.LastIndexOf('/');
                string lastSeg = slash >= 0 ? t.Substring(slash + 1) : t;
                bool hasVersion = lastSeg.Length >= 2
                                  && (lastSeg[0] == 'v' || lastSeg[0] == 'V')
                                  && char.IsDigit(lastSeg[1]);

                __result = hasVersion ? (t + "/chat/completions") : (t + "/v1/chat/completions");

                if (!string.Equals(__result, url, StringComparison.Ordinal))
                    Log.Message("[PannyTrainer] RimTalk 请求地址已修正: " + __result);
                return false;
            }
            catch (Exception e)
            {
                Log.Warning("[PannyTrainer] RimTalk 地址修正异常，交回原逻辑: " + e.Message);
                return true;
            }
        }

        public static void Patch()
        {
            try
            {
                Type t = AccessTools.TypeByName("RimTalk.Client.OpenAI.OpenAIClient");
                if (t == null)
                {
                    Log.Message("[PannyTrainer] 未检测到 RimTalk，跳过地址修正。");
                    return;
                }
                var m = AccessTools.Method(t, "FormatEndpointUrl");
                if (m == null)
                {
                    Log.Warning("[PannyTrainer] RimTalk.FormatEndpointUrl 未找到，修正未注册。");
                    return;
                }
                var h = new Harmony("panny.trainer.rimtalk");
                h.Patch(m, prefix: new HarmonyMethod(typeof(RimTalkFix), nameof(Prefix)));
                Log.Message("[PannyTrainer] RimTalk 地址拼接修正已注册。");
            }
            catch (Exception e)
            {
                Log.Warning("[PannyTrainer] RimTalk 修正注册失败: " + e.Message);
            }

            PatchMemoryDiag();
        }

        // 记忆扩展（RimTalk - Expand Memory）单独有一套客户端，出 400 时只报"请求失败"没有细节。
        // 这里挂在它解析错误的方法上，把服务端返回的原文打出来，便于定位。
        static void PatchMemoryDiag()
        {
            PatchMemoryUrl();
            try
            {
                Type t = AccessTools.TypeByName("RimTalk.Memory.AI.Client.OpenAIClient");
                if (t == null)
                {
                    Log.Message("[PannyTrainer] 未检测到 RimTalk 记忆扩展，跳过其诊断钩子。");
                    return;
                }
                var m = AccessTools.Method(t, "ExtractErrorMessage");
                if (m == null)
                {
                    Log.Warning("[PannyTrainer] 记忆扩展 ExtractErrorMessage 未找到。");
                    return;
                }
                var h = new Harmony("panny.trainer.rimtalk.memorydiag");
                h.Patch(m, prefix: new HarmonyMethod(typeof(RimTalkFix), nameof(MemoryErrorPrefix)));
                Log.Message("[PannyTrainer] RimTalk 记忆扩展错误诊断钩子已注册。");
            }
            catch (Exception e)
            {
                Log.Warning("[PannyTrainer] 记忆扩展诊断钩子注册失败: " + e.Message);
            }
        }

        // 记忆扩展的已知缺陷（2026-12-04 从其源码核实）：
        //   OpenAIClient 构造函数里只有 path 为 "/"、"/v1"、"/v1/" 时才补 /v1/chat/completions，
        //   像 DashScope 的 .../compatible-mode/v1 这种带前缀的路径不在判断内，
        //   于是请求被直接发到 .../compatible-mode/v1，服务端返回 400。
        // 这里在构造完成后把 _url 校正为完整路径。
        static void PatchMemoryUrl()
        {
            try
            {
                Type t = AccessTools.TypeByName("RimTalk.Memory.AI.Client.OpenAIClient");
                if (t == null) return;
                var ctor = AccessTools.Method(t, ".ctor");
                if (ctor == null)
                {
                    var ctors = t.GetConstructors();
                    if (ctors.Length > 0) ctor = ctors[0];
                }
                if (ctor == null) { Log.Warning("[PannyTrainer] 记忆扩展构造函数未找到。"); return; }
                var h = new Harmony("panny.trainer.rimtalk.memoryurl");
                h.Patch(ctor, postfix: new HarmonyMethod(typeof(RimTalkFix), nameof(MemoryCtorPostfix)));
                Log.Message("[PannyTrainer] RimTalk 记忆扩展地址校正已注册。");
            }
            catch (Exception e)
            {
                Log.Warning("[PannyTrainer] 记忆扩展地址校正注册失败: " + e.Message);
            }
        }

        public static void MemoryCtorPostfix(object __instance)
        {
            try
            {
                if (__instance == null) return;
                var f = AccessTools.Field(__instance.GetType(), "_url");
                if (f == null) { Log.Warning("[PannyTrainer] 记忆扩展 _url 字段未找到。"); return; }

                var cur = f.GetValue(__instance) as Uri;
                if (cur == null) return;

                string s = cur.AbsoluteUri.TrimEnd('/');
                if (s.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) return;

                int slash = s.LastIndexOf('/');
                string last = slash >= 0 ? s.Substring(slash + 1) : s;
                bool hasVersion = last.Length >= 2
                                  && (last[0] == 'v' || last[0] == 'V')
                                  && char.IsDigit(last[1]);

                string target = hasVersion ? (s + "/chat/completions") : (s + "/v1/chat/completions");
                f.SetValue(__instance, new Uri(target));
                Log.Message("[PannyTrainer] 记忆扩展请求地址已校正: " + target);
            }
            catch (Exception e)
            {
                Log.Warning("[PannyTrainer] 记忆扩展地址校正执行失败: " + e.Message);
            }
        }

        public static void MemoryErrorPrefix(object[] __args)
        {
            try
            {
                if (__args == null || __args.Length == 0) return;
                string body = __args[0] as string;
                if (string.IsNullOrEmpty(body)) return;
                string shown = body.Length > 900 ? body.Substring(0, 900) + "...(截断)" : body;
                Log.Warning("[PannyTrainer][记忆扩展诊断] 服务端返回原文: " + shown);
            }
            catch { }
        }
    }
}
