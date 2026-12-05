using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PannyTrainer
{
    // 让 AI 会"点名"：每次请求前，把本殖民地**真实存在的可点名目标**塞进 RimTalk 提示词，
    // 并附三条硬规则。解决的是批次 A 实测出的根因——模型的动词全对，名词全是自己编的。
    //
    // 做法与 ChatOrders 完全一致（官方扩展路径，不另造接口）：
    //   1) ContextHookRegistry.RegisterContextVariable("panny_targets", ...) 注册变量
    //   2) 在 PromptManager.BuildMessages 前，把含 {{ panny_targets }} 的条目加进当前提示词预设
    //
    // 副作用控制：清单只取离说话小人最近的少量目标，单次约 300~500 token。
    [StaticConstructorOnStartup]
    public static class ChatContextBoot
    {
        static ChatContextBoot() { ChatContext.Patch(); }
    }

    public static class ChatContext
    {
        const string VarName = "panny_targets";
        const string EntryName = "Panny Targets";
        const string EntryModId = "panny.trainer.v2";

        const int MaxColonists = 8;
        const int MaxAnimals = 6;
        const int MaxItems = 12;
        const int MaxBuildings = 6;

        static bool patched, variableOk, entryWarned;
        static MethodInfo mRegisterVariable, mHasVariable, mGetActivePreset, mAddPromptEntry;
        static PropertyInfo pPromptManagerInstance, pEntryId, pEntryName, pEntrySourceModId;
        static FieldInfo fEntryContent, fPresetEntries, fPresetDeleted;
        static Type tPromptEntry, tPromptContext, tTalkRequest;
        static PropertyInfo pCtxTalkRequest, pReqRecipient, pReqInitiator;

        public static void Patch()
        {
            try
            {
                tPromptEntry = AccessTools.TypeByName("RimTalk.Prompt.PromptEntry");
                tPromptContext = AccessTools.TypeByName("RimTalk.Prompt.PromptContext");
                tTalkRequest = AccessTools.TypeByName("RimTalk.Data.TalkRequest");
                Type tHook = AccessTools.TypeByName("RimTalk.API.ContextHookRegistry");
                Type tApi = AccessTools.TypeByName("RimTalk.API.RimTalkPromptAPI");
                Type tPm = AccessTools.TypeByName("RimTalk.Prompt.PromptManager");

                if (tHook == null || tPromptEntry == null || tPm == null)
                {
                    Log.Message("[PannyTrainer] 未找到 RimTalk 提示词接口，目标清单注入不启用（不影响其他功能）。");
                    return;
                }

                if (tHook != null) mRegisterVariable = AccessTools.Method(tHook, "RegisterContextVariable");
                if (tHook != null) mHasVariable = AccessTools.Method(tHook, "HasContextVariable");
                if (tApi != null) mAddPromptEntry = AccessTools.Method(tApi, "AddPromptEntry");
                if (tPm != null)
                {
                    pPromptManagerInstance = AccessTools.Property(tPm, "Instance");
                    mGetActivePreset = AccessTools.Method(tPm, "GetActivePreset");
                }
                if (tPromptEntry != null)
                {
                    pEntryId = AccessTools.Property(tPromptEntry, "Id");
                    pEntryName = AccessTools.Property(tPromptEntry, "Name");
                    pEntrySourceModId = AccessTools.Property(tPromptEntry, "SourceModId");
                    fEntryContent = AccessTools.Field(tPromptEntry, "Content");
                }
                if (AccessTools.TypeByName("RimTalk.Prompt.PromptPreset") is Type tPreset)
                {
                    fPresetEntries = AccessTools.Field(tPreset, "Entries");
                    fPresetDeleted = AccessTools.Field(tPreset, "DeletedModEntryIds");
                }
                if (tPromptContext != null) pCtxTalkRequest = AccessTools.Property(tPromptContext, "TalkRequest");
                if (tTalkRequest != null)
                {
                    pReqRecipient = AccessTools.Property(tTalkRequest, "Recipient");
                    pReqInitiator = AccessTools.Property(tTalkRequest, "Initiator");
                }

                Func<object, string> provider = Provide;
                if (mRegisterVariable == null)
                {
                    Log.Warning("[PannyTrainer] RimTalk 的 RegisterContextVariable 不存在，目标清单注入不启用。");
                    return;
                }
                mRegisterVariable.Invoke(null, new object[]
                {
                    VarName, "pannytargets", provider,
                    "Real on-map target names the AI may refer to, plus naming rules (PannyTrainer)", 90
                });
                variableOk = true;
                Log.Message("[PannyTrainer] 目标清单变量已注册：{{ " + VarName + " }}");

                MethodInfo build = AccessTools.Method(tPm, "BuildMessages");
                if (build == null) { Log.Warning("[PannyTrainer] 找不到 PromptManager.BuildMessages，条目不会自动加入。"); return; }
                new Harmony("panny.trainer.chatcontext")
                    .Patch(build, prefix: new HarmonyMethod(typeof(ChatContext), nameof(BuildPrefix)));
                patched = true;
                Log.Message("[PannyTrainer] 提示词注入补丁已挂上（BuildMessages.Prefix）。");
            }
            catch (Exception e)
            {
                Log.Error("[PannyTrainer] 提示词注入初始化失败：" + e);
            }
        }

        static bool BuildPrefix()
        {
            try { EnsureEntry(); }
            catch (Exception e) { Log.Warning("[PannyTrainer] 提示词条目检查失败：" + e.Message); }
            return true;
        }

        static void EnsureEntry()
        {
            if (!variableOk || !patched) return;
            if (mAddPromptEntry == null || pPromptManagerInstance == null || mGetActivePreset == null
                || fPresetEntries == null || pEntryId == null) return;
            try
            {
                if (mHasVariable != null)
                {
                    object has = mHasVariable.Invoke(null, new object[] { VarName });
                    if (has is bool && !(bool)has)
                    {
                        Func<object, string> provider = Provide;
                        mRegisterVariable.Invoke(null, new object[]
                        {
                            VarName, "pannytargets", provider,
                            "Real on-map target names the AI may refer to, plus naming rules (PannyTrainer)", 90
                        });
                    }
                }

                object pm = pPromptManagerInstance.GetValue(null, null);
                if (pm == null) return;
                object preset = mGetActivePreset.Invoke(pm, null);
                if (preset == null) return;
                var entries = fPresetEntries.GetValue(preset) as System.Collections.IEnumerable;
                if (entries == null) return;

                object entry = Activator.CreateInstance(tPromptEntry);
                pEntryName.SetValue(entry, EntryName, null);
                pEntrySourceModId.SetValue(entry, EntryModId, null);
                fEntryContent.SetValue(entry, "{{ " + VarName + " }}");
                string id = pEntryId.GetValue(entry, null) as string;

                foreach (object e in entries)
                {
                    if (e == null) continue;
                    if ((pEntryId.GetValue(e, null) as string) == id) return;   // 已在
                    string nm = pEntryName.GetValue(e, null) as string;
                    string content = fEntryContent.GetValue(e) as string;
                    if (nm == EntryName && content != null && content.IndexOf(VarName, StringComparison.Ordinal) >= 0) return;
                }
                if (fPresetDeleted != null)
                {
                    var deleted = fPresetDeleted.GetValue(preset) as System.Collections.IEnumerable;
                    if (deleted != null && deleted.Cast<object>().Any(d => (d as string) == id)) return;  // 玩家删过就别再加
                }

                object added = mAddPromptEntry.Invoke(null, new object[] { entry });
                if (!(added is bool && (bool)added) && !entryWarned)
                {
                    entryWarned = true;
                    Log.Warning("[PannyTrainer] 无法把「Panny Targets」加入当前提示词预设；目标清单不会生效。");
                }
            }
            catch (Exception e)
            {
                if (!entryWarned) { entryWarned = true; Log.Warning("[PannyTrainer] 添加提示词条目失败：" + e.Message); }
            }
        }

        static string Provide(object ctx)
        {
            try
            {
                Pawn speaker = Speaker(ctx);
                Map map = speaker != null ? speaker.Map : Find.CurrentMap;
                if (map == null) return "";
                StringBuilder sb = new StringBuilder();
                Rules(sb);
                Lists(sb, map, speaker);
                return sb.ToString();
            }
            catch (Exception e)
            {
                Log.Warning("[PannyTrainer] 生成目标清单失败：" + e.Message);
                return "";
            }
        }

        static Pawn Speaker(object ctx)
        {
            try
            {
                if (ctx == null || pCtxTalkRequest == null) return null;
                object req = pCtxTalkRequest.GetValue(ctx, null);
                if (req == null) return null;
                Pawn rec = pReqRecipient != null ? pReqRecipient.GetValue(req, null) as Pawn : null;
                if (rec != null && rec.Spawned) return rec;
                return pReqInitiator != null ? pReqInitiator.GetValue(req, null) as Pawn : null;
            }
            catch { return null; }
        }

        static void Rules(StringBuilder sb)
        {
            sb.AppendLine("【潘妮助手补充规则 · 优先级最高，必须遵守】");
            sb.AppendLine("1. 点名必须照抄下面「可点名目标」里的原文。禁止自造名字——不能写“钢渣”“发狂的动物”“宿舍区”这类描述性词语。");
            sb.AppendLine("2. 清单里没有的目标：一个标签都不要输出，直接用一句话说你找不到，并问对方指的是清单里哪一个。");
            sb.AppendLine("3. 只有明确的命令句（去/搬/打/穿/拿/来/造）才允许输出 <order> 标签。疑问句、寒暄、感叹、假设一律不输出标签。例如“你累不累”“要不要休息一下”只是在聊天，不许下任何命令。");
            sb.AppendLine("4. 对方说“到我这儿/过来/来我身边”时：对方不是地图上的实体，不能 goto 对方。改成先 <order>draft</order>、再 <order>goto: 清单中最近的殖民者名字</order>。");
            sb.AppendLine("5. 一条回复最多 3 个标签，且每个标签只写一个目标。");
            sb.AppendLine("6. 衣物、护甲、外骨骼一律用 wear，禁止用 equip。equip 只用于手里的武器（枪/刀/弓/炮）。例：<order>wear: 动力外骨骼</order>。");
            sb.AppendLine("7. 收到明确的命令就必须真的写出标签；只回一句“好，我这就去”而不写标签，等于什么都没做，这是最严重的错误。");
            sb.AppendLine("8. 挖矿/砍树/搬运这类活儿如果说不清具体目标，就直接只写动词：<order>mine</order>、<order>cut</order>、<order>haul</order>。");
            sb.AppendLine();
            sb.AppendLine("【照抄示范】");
            sb.AppendLine("玩家：“去挖矿” → <order>mine</order>");
            sb.AppendLine("玩家：“把这堆钢渣搬进仓库” → <order>haul: 钢渣块</order>（物品名必须来自清单）");
            sb.AppendLine("玩家：“穿上外骨骼” → <order>wear: 动力外骨骼</order>");
            sb.AppendLine("玩家：“在这儿等我” → <order>draft</order><order>wait</order>");
            sb.AppendLine("玩家：“明天早上告诉我” → <order>promise: 汇报决定 | 明天早上</order>");
        }

        static void Lists(StringBuilder sb, Map map, Pawn speaker)
        {
            IntVec3 c = speaker != null && speaker.Spawned ? speaker.Position : map.Center;
            sb.AppendLine();
            sb.AppendLine("【可点名目标（照抄原文，不要改写）】");

            // 殖民者
            List<Pawn> colonists = map.mapPawns.FreeColonistsSpawned
                .Where(p => p != null && !p.Dead && p.Spawned)
                .OrderBy(p => (p.Position - c).LengthHorizontalSquared)
                .Take(MaxColonists).ToList();
            if (colonists.Count > 0)
                sb.AppendLine("殖民者：" + string.Join("、", colonists.Select(p => p.LabelShort).ToArray()));

            // 野生动物
            List<Pawn> animals = map.mapPawns.AllPawnsSpawned
                .Where(p => p != null && !p.Dead && p.Spawned && p.RaceProps.Animal && p.Faction == null)
                .OrderBy(p => (p.Position - c).LengthHorizontalSquared)
                .Take(MaxAnimals).ToList();
            if (animals.Count > 0)
                sb.AppendLine("野生动物：" + string.Join("、", animals.Select(p => p.LabelShort).Distinct().ToArray()));

            // 可搬运物品（按 label 合并数量）
            try
            {
                Dictionary<string, int> items = new Dictionary<string, int>();
                List<Thing> haul = map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver)
                    .Where(t => t != null && t.Spawned && t.stackCount > 0 && !t.IsForbidden(Faction.OfPlayer))
                    .OrderBy(t => (t.Position - c).LengthHorizontalSquared)
                    .Take(MaxItems * 3).ToList();
                foreach (Thing t in haul)
                {
                    string lb = t.LabelNoCount;
                    if (string.IsNullOrEmpty(lb)) continue;
                    if (!items.ContainsKey(lb)) items[lb] = 0;
                    items[lb] += t.stackCount;
                    if (items.Count >= MaxItems && !items.ContainsKey(lb)) break;
                }
                if (items.Count > 0)
                {
                    sb.AppendLine("可搬运物品：" + string.Join("、",
                        items.Take(MaxItems).Select(kv => kv.Key + "×" + kv.Value).ToArray()));
                }
            }
            catch (Exception e) { Log.Warning("[PannyTrainer] 物品清单失败：" + e.Message); }

            // 附近建筑（可当地标）
            try
            {
                List<string> bd = map.listerBuildings.allBuildingsColonist
                    .Where(b => b != null && b.Spawned)
                    .OrderBy(b => (b.Position - c).LengthHorizontalSquared)
                    .Take(MaxBuildings)
                    .Select(b => b.LabelShort).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
                if (bd.Count > 0) sb.AppendLine("附近建筑：" + string.Join("、", bd.ToArray()));
            }
            catch { }
        }
    }
}
