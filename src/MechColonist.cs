using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using LudeonTK;
using RimWorld;
using Verse;
using Verse.AI;

namespace PannyTrainer
{
    // ==================================================================
    // 机械体 → 可操控殖民者（12-12 窗口五，用户任务：沃芬机械单位变成
    // 和普通殖民者一样的成员：可指挥、有技能、能工作、有自己的名字）。
    //
    // 本机 rev1365 IL 实证（详见交接包调研文档）：
    //  1) 沃芬机械 intelligence=ToolUser → RaceProps.Humanlike=true，
    //     Pawn.SetFaction(OfPlayer) 内部会调 PawnComponentsUtility.
    //     AddAndRemoveDynamicComponents → 自动补 workSettings 等殖民者组件
    //     （和原版招募转化同一条路）。
    //  2) 但 SetFaction 只 DeRegisterPawn 不重登记（B3）→ 手动 RegisterPawn。
    //  3) 殖民机械的工作资格被 RaceProperties.mechEnabledWorkTypes 白名单限制
    //     （Pawn.GetDisabledWorkTypes→FillList，IL 019e-0206 实证）；沃芬没配
    //     这个白名单 → 全部工作被禁。→ 转化时给 race 写入全部 WorkTypeDef。
    //  4) 技能判定 SkillRequirement.PawnSatisfies：mechFixedSkillLevel 不满足
    //     minLevel 时回落到真实技能记录；本移植版 Pawn_SkillTracker 给所有
    //     humanlike 小人建全技能 → 不需要异种基因。
    //  5) Mechanoid 决策树自带玩家机械工作分支（ThinkNode_ConditionalPlayer-
    //     ControlledMech → JobGiver_Work），但该属性要求 CompOverseerSubject.
    //     State==Overseen（需要机械师+控制组）→ Harmony 放行已标记的机械。
    //  6) 无机械师看管会 feral（CanGoFeral→MechanitorUtility.IsColonyMech-
    //     RequiringMechanitor）→ 同法放行。
    //  7) Need_MechEnergy 会耗电自毁 → ShouldHaveNeed 对已标记机械返回 false。
    //
    // 标记 = 隐藏健康状态 Panny_MechColonist（Defs/MechColonist.xml），随存档
    // 持久；读档时 GameComponentLoaded 重新给 race 打白名单补丁。
    // ==================================================================

    public static class MechColonistUtil
    {
        public const string MarkDefName = "Panny_MechColonist";

        static HediffDef markDef;
        static readonly HashSet<string> patchedRaces = new HashSet<string>();

        public static HediffDef MarkDef
        {
            get
            {
                if (markDef == null)
                    markDef = DefDatabase<HediffDef>.GetNamedSilentFail(MarkDefName);
                return markDef;
            }
        }

        public static bool IsMarked(Pawn p)
        {
            HediffDef def = MarkDef;
            return def != null && p != null && p.health != null
                && p.health.hediffSet != null && p.health.hediffSet.HasHediff(def);
        }

        public static bool IsMech(Pawn p)
        {
            return p != null && p.RaceProps != null && p.RaceProps.IsMechanoid;
        }

        // 给 race 写入「全部工作类型」白名单；每个 race 只打一次。
        // 注意：本移植版字段类型是 List<WorkTypeDef>（CI 实证 CS0029），不是字符串表。
        public static void EnsureRacePatched(ThingDef raceDef)
        {
            try
            {
                if (raceDef == null || raceDef.race == null) return;
                if (!patchedRaces.Add(raceDef.defName)) return;
                raceDef.race.mechEnabledWorkTypes =
                    new List<WorkTypeDef>(DefDatabase<WorkTypeDef>.AllDefsListForReading);
            }
            catch (Exception e)
            {
                Log.Warning("[PannyMechColonist] race 白名单补丁失败（" +
                    (raceDef == null ? "?" : raceDef.defName) + "）：" + e.Message);
            }
        }

        // 读档后重建 race 补丁（def 修改不随存档持久）。
        public static int ReapplyRacePatches()
        {
            patchedRaces.Clear();
            int n = 0;
            foreach (Map m in Find.Maps)
                foreach (Pawn p in m.mapPawns.AllPawnsSpawned)
                    if (IsMarked(p))
                    {
                        EnsureRacePatched(p.def);
                        try { p.Notify_DisabledWorkTypesChanged(); } catch { }
                        n++;
                    }
            return n;
        }

        public static bool Convert(Pawn p, out string reason)
        {
            reason = null;
            if (p == null || p.Dead) { reason = "目标无效"; return false; }
            if (!IsMech(p)) { reason = "不是机械体"; return false; }
            try
            {
                bool spawned = p.Spawned;
                Map map = p.Map ?? Find.CurrentMap;

                if (p.Faction != Faction.OfPlayer)
                {
                    try { if (p.jobs != null) p.jobs.EndCurrentJob(JobCondition.InterruptForced, false); } catch { }
                    p.SetFaction(Faction.OfPlayer, null);
                    if (spawned && map != null) map.mapPawns.RegisterPawn(p);   // B3
                }

                EnsureRacePatched(p.def);
                // race 白名单变了 → 清掉该小人的"禁用工作类型"缓存，否则 SetPriority 会被旧缓存拒绝
                try { p.Notify_DisabledWorkTypesChanged(); } catch { }

                HediffDef def = MarkDef;
                if (def == null)
                    Log.Warning("[PannyMechColonist] 找不到 HediffDef " + MarkDefName +
                        "（Defs/MechColonist.xml 未部署？）");
                else if (p.health != null && !p.health.hediffSet.HasHediff(def))
                    p.health.AddHediff(def);

                if (p.workSettings == null) p.workSettings = new Pawn_WorkSettings(p);
                p.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
                // 实测：EnableAndInitialize 会按 race.mechWorkTypePriorities 模板填优先级
                // （沃芬民用机只给了 2 项）→ 这里一律强制拉到 3，确保"什么活都能干"。
                foreach (WorkTypeDef w in DefDatabase<WorkTypeDef>.AllDefsListForReading)
                    p.workSettings.SetPriority(w, 3);

                // 诊断：把仍被禁用（SetPriority 被拒）的工作类型记进日志，便于定位剩余限制来源。
                try
                {
                    var stillOff = new List<string>();
                    foreach (WorkTypeDef w in DefDatabase<WorkTypeDef>.AllDefsListForReading)
                        if (p.workSettings.GetPriority(w) == 0) stillOff.Add(w.defName);
                    if (stillOff.Count > 0)
                        Log.Warning("[PannyMechColonist] " + p.LabelShort + " 仍有 " + stillOff.Count +
                            " 项工作被禁用：" + string.Join(", ", stillOff.ToArray()));
                }
                catch { }

                if (p.skills == null) p.skills = new Pawn_SkillTracker(p);
                p.skills.DirtyAptitudes();

                TryGiveHumanName(p);

                try { if (p.jobs != null) p.jobs.CheckForJobOverride(); } catch { }
                Find.ColonistBar.MarkColonistsDirty();
                return true;
            }
            catch (Exception e)
            {
                reason = e.Message;
                return false;
            }
        }

        static void TryGiveHumanName(Pawn p)
        {
            try
            {
                Name n = PawnBioAndNameGenerator.GeneratePawnName(p, NameStyle.Full, null, false, null);
                if (n != null) p.Name = n;
            }
            catch { /* 保留机械原名，不影响转化 */ }
        }
    }

    public static class MechColonistPatches
    {
        // 已标记 → 直接算玩家控制（进 Mechanoid 树的工作分支）。
        static bool PlayerControlledPrefix(Pawn __instance, ref bool __result)
        {
            if (MechColonistUtil.IsMarked(__instance)) { __result = true; return false; }
            return true;
        }

        // 已标记 → 不需要机械师（不野化；CompOverseerSubject.CanGoFeral 走这里）。
        static bool RequiringMechanitorPrefix(Pawn __0, ref bool __result)
        {
            if (MechColonistUtil.IsMarked(__0)) { __result = false; return false; }
            return true;
        }

        // 已标记 → 不挂机械能量需求（不耗电、不自毁）。原参数名 nd（IL 实证）。
        // 注意：本移植版 Pawn_NeedsTracker.pawn 是 private（CI 实证 CS1061）→ 反射取。
        static FieldInfo trackerPawnField;
        static Pawn TrackerPawn(Pawn_NeedsTracker t)
        {
            try
            {
                if (trackerPawnField == null)
                    trackerPawnField = AccessTools.Field(typeof(Pawn_NeedsTracker), "pawn");
                return trackerPawnField == null ? null : trackerPawnField.GetValue(t) as Pawn;
            }
            catch { return null; }
        }

        static bool ShouldHaveNeedPrefix(Pawn_NeedsTracker __instance, NeedDef __0, ref bool __result)
        {
            if (__0 != null && __0.defName == "MechEnergy"
                && MechColonistUtil.IsMarked(TrackerPawn(__instance)))
            { __result = false; return false; }
            return true;
        }
    }

    [StaticConstructorOnStartup]
    public static class MechColonistBoot
    {
        static MechColonistBoot()
        {
            try
            {
                var harmony = new Harmony("panny.trainer.mechcolonist");
                int ok = 0;

                Type pawnT = AccessTools.TypeByName("Verse.Pawn");
                MethodInfo controlled = pawnT == null ? null
                    : AccessTools.PropertyGetter(pawnT, "IsColonyMechPlayerControlled");
                if (controlled != null)
                {
                    harmony.Patch(controlled, prefix: new HarmonyMethod(
                        typeof(MechColonistPatches).GetMethod("PlayerControlledPrefix",
                            BindingFlags.Static | BindingFlags.NonPublic)));
                    ok++;
                }

                Type utilT = AccessTools.TypeByName("MechanitorUtility");
                MethodInfo requiring = utilT == null ? null
                    : AccessTools.Method(utilT, "IsColonyMechRequiringMechanitor");
                if (requiring != null)
                {
                    harmony.Patch(requiring, prefix: new HarmonyMethod(
                        typeof(MechColonistPatches).GetMethod("RequiringMechanitorPrefix",
                            BindingFlags.Static | BindingFlags.NonPublic)));
                    ok++;
                }

                Type trackerT = AccessTools.TypeByName("RimWorld.Pawn_NeedsTracker");
                Type needDefT = AccessTools.TypeByName("RimWorld.NeedDef");
                MethodInfo shouldHave = (trackerT == null || needDefT == null) ? null
                    : AccessTools.Method(trackerT, "ShouldHaveNeed", new[] { needDefT });
                if (shouldHave != null)
                {
                    harmony.Patch(shouldHave, prefix: new HarmonyMethod(
                        typeof(MechColonistPatches).GetMethod("ShouldHaveNeedPrefix",
                            BindingFlags.Static | BindingFlags.NonPublic)));
                    ok++;
                }

                Log.Message("[PannyMechColonist] 机械转殖民者补丁已注册 " + ok + "/3");
            }
            catch (Exception e)
            {
                Log.Warning("[PannyMechColonist] 注册失败（不影响游戏）：" + e.Message);
            }
        }
    }

    // 读档/新开局后重建 race 白名单补丁（def 修改不随存档持久）。由 HealBoot.AddComponent 挂载。
    // 注意：本移植版 GameComponent 的钩子叫 LoadedGame / StartedNewGame，
    // 没有 vanilla 的 GameComponentLoaded（CI 实证 CS0115）；且 LoadedGame 时机偏早，
    // 统一推迟到第一个 GameComponentTick 执行。
    //
    // 另挂一个文件驱动的自检探针（与 ChatProbe 同款模式，旗标不存在时零开销）：
    //   旗标  %LocalLow%\...\PannyTrainer_MechTest.txt   （存在即触发一次）
    //   结果  %LocalLow%\...\PannyTrainer_MechTestResult.txt
    // 动作：在当前地图生成一台沃芬无人机 → 转化 → 30 秒后把派系/标记/工作配置/
    //       技能数/当前任务写进结果文件并删除旗标。
    public class MechColonistComponent : GameComponent
    {
        bool reapplyPending;
        int phase;                       // 0=空闲 1=等复查
        DateTime recheckAt;
        DateTime lastScan;
        Pawn testPawn;
        string testReport;
        string testJobAtStart;

        // 本移植版 GameComponent 只有无参构造（CI 实证 CS1729），与 HealComponent 同款写法。
        public MechColonistComponent(Game g) { }

        static string BaseDir { get { return UnityEngine.Application.persistentDataPath; } }
        static string ReapplyFlagPath { get { return System.IO.Path.Combine(BaseDir, "PannyTrainer_MechTest.txt"); } }
        static string TestResultPath { get { return System.IO.Path.Combine(BaseDir, "PannyTrainer_MechTestResult.txt"); } }

        public override void LoadedGame()
        {
            reapplyPending = true;
        }

        public override void StartedNewGame()
        {
            reapplyPending = true;
        }

        // 注意：本移植版合成键盘/鼠标输入全部无效（B52 实锤），暂停时 GameComponentTick
        // 不跑 —— 所以整个探针挂在 GameComponentOnGUI（每帧都调，与暂停无关），
        // 并用游戏内代码 CurTimeSpeed 解除暂停（内部赋值必定生效）。
        public override void GameComponentOnGUI()
        {
            try
            {
                if (reapplyPending)
                {
                    reapplyPending = false;
                    int n = MechColonistUtil.ReapplyRacePatches();
                    if (n > 0)
                        Log.Message("[PannyMechColonist] 重建 race 工作白名单，涉及 " + n + " 台已转化机械。");
                }

                DateTime now = DateTime.Now;
                if ((now - lastScan).TotalSeconds < 2.0) return;
                lastScan = now;

                if (phase == 0)
                {
                    if (System.IO.File.Exists(ReapplyFlagPath)) StartTest();
                    return;
                }
                if (phase == 1 && now >= recheckAt) FinishTest();
            }
            catch (Exception e)
            {
                Log.Error("[PannyMechColonist] 自检探针异常（已停止，不影响游戏）：" + e);
                phase = 0;
                try { if (System.IO.File.Exists(ReapplyFlagPath)) System.IO.File.Delete(ReapplyFlagPath); } catch { }
            }
        }

        void StartTest()
        {
            phase = 1;
            testReport = null;
            testPawn = null;
            Map map = Find.CurrentMap;
            if (map == null)
            {
                WriteTest("无当前地图，测试中止。");
                EndTest();
                return;
            }
            PawnKindDef kind = null;
            foreach (PawnKindDef k in DefDatabase<PawnKindDef>.AllDefsListForReading)
            {
                if (k.race == null || k.race.race == null || !k.race.race.IsMechanoid) continue;
                if (k.defName.StartsWith("Wolfein_Mechanoid")) { kind = k; break; }
                if (kind == null) kind = k;   // 兜底：任意机械 kind
            }
            if (kind == null)
            {
                WriteTest("找不到任何机械 PawnKindDef，测试中止。");
                EndTest();
                return;
            }
            string r;
            // 走真实路径：按 PawnKind 的默认派系（沃芬敌对）生成，再转化。
            Pawn p = DebugActionsMechColonist.SpawnAndConvert(kind, out r, false);
            if (p == null)
            {
                WriteTest("生成+转化失败：" + r);
                EndTest();
                return;
            }
            testPawn = p;
            testJobAtStart = JobLabel(p);
            testReport = "kind=" + kind.defName + "（默认派系生成）转化回执=" + (r ?? "OK") + "\n";
            try
            {
                if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
            }
            catch (Exception e) { testReport += "解除暂停失败：" + e.Message + "\n"; }
            recheckAt = DateTime.Now.AddSeconds(30);
            Log.Message("[PannyMechColonist] 自检：已生成并转化 " + kind.defName + "，30 秒后复查行为。");
        }

        void FinishTest()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(testReport);
            Pawn p = testPawn;
            if (p == null || p.Dead || p.Map == null)
            {
                sb.Append("复查时目标已失效（死亡/消失）。\n");
            }
            else
            {
                sb.Append("派系=").Append(p.Faction == Faction.OfPlayer ? "OfPlayer ✓" : (p.Faction == null ? "null" : p.Faction.Name + " ✗")).Append('\n');
                sb.Append("殖民标记=").Append(MechColonistUtil.IsMarked(p) ? "有 ✓" : "无 ✗").Append('\n');
                sb.Append("名字=").Append(p.Name != null ? p.Name.ToString() : "(无名)").Append('\n');
                sb.Append("workSettings=").Append(p.workSettings != null ? "存在 ✓" : "无 ✗");
                if (p.workSettings != null)
                {
                    int act = 0;
                    foreach (WorkTypeDef w in DefDatabase<WorkTypeDef>.AllDefsListForReading)
                        if (p.workSettings.GetPriority(w) > 0) act++;
                    sb.Append("（启用工作类型 ").Append(act).Append(" 个）");
                }
                sb.Append('\n');
                int skillCount = -1;
                try
                {
                    if (p.skills != null)
                    {
                        FieldInfo sf = AccessTools.Field(p.skills.GetType(), "skills");
                        var lst = sf != null ? sf.GetValue(p.skills) as System.Collections.ICollection : null;
                        skillCount = lst != null ? lst.Count : -1;
                    }
                }
                catch { }
                sb.Append("技能记录=").Append(skillCount >= 0 ? skillCount + " 个" :
                    (p.skills != null ? "有（数量未知）" : "无 ✗")).Append('\n');
                string job = JobLabel(p);
                sb.Append("转化瞬间任务=").Append(testJobAtStart ?? "?").Append('\n');
                sb.Append("30 秒后任务=").Append(job).Append('\n');
                try
                {
                    sb.Append("在自由殖民者列表=").Append(p.Map.mapPawns.FreeColonists.Contains(p) ? "是 ✓" : "否 ✗").Append('\n');
                }
                catch { }
                sb.Append("玩家控制判定=").Append(p.IsPlayerControlled ? "是 ✓" : "否 ✗").Append('\n');
                try
                {
                    sb.Append("殖民机械玩家控制=").Append(p.IsColonyMechPlayerControlled ? "是 ✓" : "否 ✗")
                      .Append("  殖民机械=").Append(p.IsColonyMech ? "是" : "否").Append('\n');
                }
                catch { }
                try
                {
                    var comp = p.GetComp<CompOverseerSubject>();
                    sb.Append("监管组件=").Append(comp == null ? "无" : "有，状态 " + comp.State).Append('\n');
                }
                catch { }
                sb.Append("心智状态=").Append(p.MentalStateDef != null ? p.MentalStateDef.defName + " ✗" : "无 ✓").Append('\n');
            }
            WriteTest(sb.ToString());
            Log.Message("[PannyMechColonist] 自检完成，结果见 PannyTrainer_MechTestResult.txt");
            EndTest();
        }

        void EndTest()
        {
            phase = 0;
            testPawn = null;
            try { if (System.IO.File.Exists(ReapplyFlagPath)) System.IO.File.Delete(ReapplyFlagPath); } catch { }
        }

        static void WriteTest(string text)
        {
            try { System.IO.File.WriteAllText(TestResultPath, text, System.Text.Encoding.UTF8); }
            catch (Exception e) { Log.Warning("[PannyMechColonist] 写结果失败：" + e.Message); }
        }

        static string JobLabel(Pawn p)
        {
            try
            {
                if (p == null || p.CurJob == null) return "(无当前工作)";
                string s = p.CurJob.def.defName;
                try
                {
                    if (p.jobs != null)
                    {
                        FieldInfo cd = AccessTools.Field(p.jobs.GetType(), "curDriver");
                        object drv = cd != null ? cd.GetValue(p.jobs) : null;
                        if (drv != null) s += " / " + drv.GetType().Name;
                    }
                }
                catch { }
                return s;
            }
            catch { return "(读取失败)"; }
        }
    }

    // 调试菜单入口（游戏反射扫描 [DebugAction] 自动生成菜单项；标签直接用中文）。
    public static class DebugActionsMechColonist
    {
        [DebugAction("Pawns", "全图机械体转殖民者")]
        public static void ConvertAllMechs()
        {
            Map map = Find.CurrentMap;
            if (map == null) { Log.Warning("[PannyMechColonist] 无当前地图"); return; }
            var tmp = new List<Pawn>();
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
                if (MechColonistUtil.IsMech(p) && !MechColonistUtil.IsMarked(p)) tmp.Add(p);
            int n = 0, f = 0;
            foreach (Pawn p in tmp)
            {
                string r;
                if (MechColonistUtil.Convert(p, out r)) n++; else f++;
            }
            Log.Message("[PannyMechColonist] 全图转化：成功 " + n + " 台，失败 " + f + "。");
            Messages.Message("潘妮：已把 " + n + " 台机械体转化为可操控殖民者（失败 " + f + "）。",
                MessageTypeDefOf.TaskCompletion, false);
        }

        [DebugAction("Pawns", "选中机械体转殖民者")]
        public static void ConvertSelected()
        {
            var sel = Find.Selector.SelectedObjects;
            var tmp = new List<object>(sel.Count);
            for (int i = 0; i < sel.Count; i++) tmp.Add(sel[i]);
            int n = 0, f = 0;
            foreach (object o in tmp)
            {
                Pawn p = o as Pawn;
                if (p == null || !MechColonistUtil.IsMech(p)) continue;
                string r;
                if (MechColonistUtil.Convert(p, out r)) n++; else f++;
            }
            Log.Message("[PannyMechColonist] 选中转化：成功 " + n + " 台，失败 " + f + "。");
        }

        // 返回 IEnumerable<DebugActionNode> 的 [DebugAction] 会自动变成子菜单
        // （GenerateCacheForMethod 的 childGetter 分支，IL 实证）。
        [DebugAction("Pawns", "生成机械殖民者...")]
        public static IEnumerable<DebugActionNode> SpawnMechColonistMenu()
        {
            foreach (PawnKindDef k in DefDatabase<PawnKindDef>.AllDefsListForReading)
            {
                if (k.race == null || k.race.race == null || !k.race.race.IsMechanoid) continue;
                PawnKindDef kind = k;
                string label = null;
                try { label = kind.LabelCap; } catch { }
                if (string.IsNullOrEmpty(label)) label = kind.defName;
                yield return new DebugActionNode(label, DebugActionType.Action, delegate
                {
                    SpawnOne(kind);
                }, null);
            }
        }

        static void SpawnOne(PawnKindDef kind)
        {
            string r;
            Pawn p = SpawnAndConvert(kind, out r);
            if (p != null)
                Log.Message("[PannyMechColonist] 已生成并转化机械殖民者：" +
                    (p.Name != null ? p.Name.ToString() : p.Label) + "（" + kind.defName + "）");
            else
                Log.Warning("[PannyMechColonist] 生成/转化失败：" + r);
        }

        // 生成一台机械并立即转化。成功返回 pawn，失败返回 null + 原因。
        // forcePlayerFaction=false 时走「敌对派系生成 → 转化」这条真实路径（SetFaction+RegisterPawn），
        // 这正是用户实际遇到的场景（调试菜单生成的是沃芬敌对派系机械）。
        public static Pawn SpawnAndConvert(PawnKindDef kind, out string reason, bool forcePlayerFaction = true)
        {
            reason = null;
            try
            {
                Pawn p = forcePlayerFaction
                    ? PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, Faction.OfPlayer))
                    : PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind));
                Map map = Find.CurrentMap;
                if (map == null) { reason = "无当前地图"; return null; }
                // TryPlaceThing(Near) 自带可走格与就近回退（本移植版没有 TryFindNewVisitorCell）
                if (!GenPlace.TryPlaceThing(p, UI.MouseCell(), map, ThingPlaceMode.Near))
                    GenPlace.TryPlaceThing(p, map.Center, map, ThingPlaceMode.Near);
                string r;
                if (!MechColonistUtil.Convert(p, out r)) { reason = r; return null; }
                return p;
            }
            catch (Exception e)
            {
                reason = e.Message;
                return null;
            }
        }
    }
}