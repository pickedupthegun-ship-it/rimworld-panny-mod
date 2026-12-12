using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using LudeonTK;
using RimWorld;
using Verse;
using Verse.AI;

namespace PannyTrainer
{
    // ==================================================================
    // 机械体 → 可操控殖民者（12-12 窗口五、六）。
    // 用户任务：调试菜单「生成角色」里的沃芬机械单位（无人机/军用机械体/抵抗军
    // 机械体…）生成后是敌对派系、不可操控；要求变成和普通殖民者一模一样：
    // 可指挥、有技能、能工作、有自己的名字。
    //
    // ── 本机 rev1365 IL 实证（决定方案的关键四点） ──
    // 1) 沃芬机械的 race.intelligence = ToolUser(1)，而
    //    RaceProperties.Humanlike = (intelligence >= 2)。整条「算不算殖民者」的链
    //    都卡在这里：
    //      Pawn.IsColonist → Faction.IsPlayer && RaceProps.Humanlike
    //      MapPawns.FreeHumanlikesSpawnedOfFaction → 过滤 RaceProps.Humanlike
    //      MapPawns.get_FreeColonistsSpawned → 就是上面那个列表
    //    所以只改阵营不改 intelligence 的话，小人**进不了自由殖民者列表**
    //    （进不了工作页、殖民者栏）。实测确有此现象。
    // 2) 但直接改 def.race.intelligence 是全局的——会把敌对沃芬机械也变成人形
    //    （生成时会带背景故事/特质、带情绪与社交需求）。故改为**逐个小人**覆盖：
    //    Harmony prefix 挂 Pawn.get_RaceProps，只对「已转化」的小人返回一份
    //    intelligence=Humanlike 的 RaceProperties 克隆（120 字段浅拷贝，每个 race
    //    只克隆一次）。未转化的同族机械完全不受影响。
    // 3) 殖民机械的工作资格另有白名单 RaceProperties.mechEnabledWorkTypes
    //    （Pawn.GetDisabledWorkTypes→FillList，IL 实证）——克隆里直接填全部
    //    WorkTypeDef。Pawn_WorkSettings.EnableAndInitialize 会按
    //    mechWorkTypePriorities 模板只给少数几项（实测沃芬民用机只给 2 项），
    //    所以转化后还要逐项 SetPriority(w, 3)。
    // 4) Mechanoid 决策树自带玩家机械工作分支（ThinkNode_ConditionalPlayer-
    //    ControlledMech → JobGiver_Work），但该条件依赖
    //    Pawn.IsColonyMechPlayerControlled，它又要求 CompOverseerSubject.State
    //    ==Overseen（需机械师+带宽）。同理 MechanitorUtility.
    //    IsColonyMechRequiringMechanitor 会让无主机械野化。两者都对已转化小人放行。
    // 5) Need_MechEnergy 会耗电并在耗尽时自毁 → ShouldHaveNeed 对已转化小人
    //    屏蔽 MechEnergy 需求（Pawn_NeedsTracker.pawn 是 private，反射取）。
    //
    // 标记 = 隐藏健康状态 Panny_MechColonist（Defs/MechColonist.xml），随存档持久。
    // 读档后 race 克隆表是内存态，由 MechColonistComponent 在首个 tick 重建。
    // ==================================================================

    public static class MechColonistUtil
    {
        public const string MarkDefName = "Panny_MechColonist";

        static HediffDef markDef;
        static readonly List<FieldInfo> raceFields = new List<FieldInfo>();

        // 每个 race 一份「人形克隆」；键是 ThingDef，未转化过的 race 不在表里（热路径零成本）。
        static readonly Dictionary<ThingDef, RaceProperties> cloneByDef =
            new Dictionary<ThingDef, RaceProperties>();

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
            if (def == null || p == null || p.health == null || p.health.hediffSet == null) return false;
            return p.health.hediffSet.HasHediff(def);
        }

        static void InitRaceFields()
        {
            if (raceFields.Count > 0) return;
            foreach (FieldInfo f in typeof(RaceProperties).GetFields(
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                raceFields.Add(f);
        }

        /// 取（必要时创建）该 race 的人形克隆。
        public static RaceProperties CloneFor(ThingDef def)
        {
            if (def == null || def.race == null) return null;
            RaceProperties clone;
            if (cloneByDef.TryGetValue(def, out clone)) return clone;
            try
            {
                InitRaceFields();
                clone = new RaceProperties();
                foreach (FieldInfo f in raceFields)
                {
                    try { f.SetValue(clone, f.GetValue(def.race)); }
                    catch { }
                }
                clone.intelligence = Intelligence.Humanlike;      // 关键：>=2 才算 Humanlike
                clone.mechEnabledWorkTypes =
                    new List<WorkTypeDef>(DefDatabase<WorkTypeDef>.AllDefsListForReading);

                // 思考树按「是否战斗型」分流（12-12 用户实测 bug 修复）：
                // - 战斗型机械（存在 combatPower>0 的 PawnKind 用它当 race，如沃芬军用/
                //   狙击/盾卫）：保留原 Mechanoid 树。它的自动作战 JobGiver_AIFightEnemies
                //   挂在 Mechanoid 树的玩家机械分支下，换成 Humanlike 树会把作战 AI 杀掉
                //   （用户报「转换后无法作战」正是这个）。干活靠 WorkMode 放行补丁走通。
                // - 非战斗型（民用/无人机）：换 Humanlike 树，和普通殖民者完全一致。
                bool combat = false;
                try
                {
                    foreach (PawnKindDef k in DefDatabase<PawnKindDef>.AllDefsListForReading)
                        if (k.race == def && k.combatPower > 0f) { combat = true; break; }
                }
                catch { }
                if (!combat)
                {
                    try
                    {
                        ThinkTreeDef main = DefDatabase<ThinkTreeDef>.GetNamedSilentFail("Humanlike");
                        ThinkTreeDef cons = DefDatabase<ThinkTreeDef>.GetNamedSilentFail("HumanlikeConstant");
                        if (main != null) clone.thinkTreeMain = main;
                        if (cons != null) clone.thinkTreeConstant = cons;
                    }
                    catch (Exception e)
                    {
                        Log.Warning("[PannyMechColonist] 切换思考树失败：" + e.Message);
                    }
                }
                cloneByDef[def] = clone;
                Log.Message("[PannyMechColonist] 已为人形克隆准备 race：" + def.defName);
            }
            catch (Exception e)
            {
                Log.Warning("[PannyMechColonist] 克隆 race 失败（" + def.defName + "）：" + e.Message);
                return null;
            }
            return clone;
        }

        /// 热路径用：不做标记检查，只看这个 race 是否已经有克隆。
        public static bool TryGetClone(ThingDef def, out RaceProperties rp)
        {
            if (def == null) { rp = null; return false; }
            return cloneByDef.TryGetValue(def, out rp);
        }

        public static bool HasClone(ThingDef def)
        {
            return def != null && cloneByDef.ContainsKey(def);
        }

        public static string CloneKeySummary()
        {
            if (cloneByDef.Count == 0) return "(空)";
            var ks = new List<string>();
            foreach (ThingDef d in cloneByDef.Keys) ks.Add(d.defName);
            return string.Join(",", ks.ToArray());
        }

        /// 读档/刷新：为所有已转化小人重建 race 克隆（克隆表是内存态，不随存档走）。
        public static int ReapplyForLoadedPawns()
        {
            int n = 0;
            try
            {
                foreach (Map m in Find.Maps)
                    foreach (Pawn p in m.mapPawns.AllPawnsSpawned)
                        if (IsMarked(p)) { EnsureRacePatched(p.def); StripMechOnlyNeeds(p); n++; }
            }
            catch (Exception e)
            {
                Log.Warning("[PannyMechColonist] 重建 race 克隆失败：" + e.Message);
            }
            return n;
        }

        // 有些 mod 不走 Pawn_NeedsTracker.ShouldHaveNeed，而是直接往需求表里塞
        // （涅瓦莲就是给「机械单位」塞能量/冷却液需求）。这里直接摘掉那几个。
        static FieldInfo needsListField;
        public static void StripMechOnlyNeeds(Pawn p)
        {
            try
            {
                if (p == null || p.needs == null) return;
                if (needsListField == null)
                    needsListField = AccessTools.Field(typeof(Pawn_NeedsTracker), "needs");
                if (needsListField == null) return;
                var list = needsListField.GetValue(p.needs) as List<Need>;
                if (list == null) return;
                int removed = list.RemoveAll(delegate (Need n)
                { return n != null && MechColonistPatches.IsMechOnlyNeed(n.def); });
                if (removed > 0)
                    Log.Message("[PannyMechColonist] " + p.LabelShort + " 已摘除 " + removed + " 项机械专用需求。");
            }
            catch { }
        }

        // ── race 级：把 mechEnabledWorkTypes 填成全部工作类型 ──
        // 这是「殖艮机械能不能干活」的白名单（Pawn.GetDisabledWorkTypes→FillList）。
        // 注意是 race 共享对象：敌对沃芬机械也会一并放开，但它们没有统御者、
        // ThinkNode_ConditionalWorkMode 返回 false，实际不会跑去干活。
        static readonly HashSet<string> patchedRaces = new HashSet<string>();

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
                Log.Warning("[PannyMechColonist] race 工作白名单失败（" +
                    (raceDef == null ? "?" : raceDef.defName) + "）：" + e.Message);
            }
        }

        public static bool IsMech(Pawn p)
        {
            return p != null && p.RaceProps != null && p.RaceProps.IsMechanoid;
        }

        // 允许转化的种族白名单：默认只放行沃芬机械。
        // 事故（12-12 23:35）：用户点「全图机械体转殖民者」时，把别家 mod 的
        // KT_Drone_Ghost（13 台）、Milian_Mechanoid_KnightII 等一起转成人形，
        // 这些 race 没有正常人类背景/特质，思想系统每帧 NRE → 游戏 1 帧。
        // 想支持别的种族必须先单独测过再加进这里。
        public static bool IsConvertAllowedRace(Pawn p)
        {
            if (p == null || p.def == null) return false;
            string dn = p.def.defName;
            return dn.StartsWith("Wolfein_Mechanoid", StringComparison.Ordinal);
        }

        // ── 替换式转化：机械体 → 真正的沃芬人形殖民者 ──
        // 为什么不改 RaceProperties（B117）：机械 body + intelligence=Humanlike 会让
        // PawnRenderer 每帧 NRE（Exception drawing ...），打断 UIRoot_Play 绘制链，
        // 表现是「所有人失去操控、界面消失」。要真正拿到殖民者身份（殖民者栏头像、
        // 工作页、工作/战斗模式切换），只能换成一个 humanlike race 的实体。
        public const string ColonistKindDefName = "Panny_WolfeinColonist";

        // ── 机械师统御（保留机械外观 + 拿到原版机械控制 UI 的唯一正解）──
        // 原版机械的「征召 / 工作模式 / 战斗模式」全部挂在机械师的控制组上：
        //   CompOverseerSubject.get_Overseer → relations 里的 Overseer 直系关系
        //   Pawn_MechanitorTracker.AssignPawnControlGroup / GetControlGroup
        // 所以只要给玩家一名机械师，并把机械编进控制组，就能在**不改外观**的前提下
        // 完整操控它们（B118）。
        public static Pawn EnsurePlayerMechanitor()
        {
            try
            {
                // 1) 已有机械师优先
                foreach (Map m in Find.Maps)
                    foreach (Pawn p in m.mapPawns.FreeColonistsSpawned)
                    {
                        if (p == null || p.Dead || p.mechanitor == null) continue;
                        return p;
                    }
                // 2) 没有 → 挑一名成年人类殖民者改造成机械师
                foreach (Map m in Find.Maps)
                    foreach (Pawn p in m.mapPawns.FreeColonistsSpawned)
                    {
                        if (p == null || p.Dead || !p.RaceProps.Humanlike) continue;
                        try
                        {
                            if (p.mechanitor == null) p.mechanitor = new Pawn_MechanitorTracker(p);
                        }
                        catch (Exception e)
                        {
                            Log.Warning("[PannyMechColonist] 创建机械师追踪器失败：" + e.Message);
                            continue;
                        }
                        // 补上机核（让原版 UI/带宽/说明文本行为一致）
                        try
                        {
                            HediffDef link = DefDatabase<HediffDef>.GetNamedSilentFail("MechlinkImplant");
                            if (link != null && !p.health.hediffSet.HasHediff(link))
                                p.health.AddHediff(link);
                        }
                        catch { }
                        Log.Message("[PannyMechColonist] 已把 " + p.LabelShort + " 设为机械师（统御者）。");
                        return p;
                    }
            }
            catch (Exception e)
            {
                Log.Warning("[PannyMechColonist] 选定机械师失败：" + e.Message);
            }
            return null;
        }

        // 把机械编入机械师控制组（0 号组）。返回成功数量。
        public static int AssignMechsToMechanitor(Pawn mec, IList<Pawn> mechs)
        {
            if (mec == null || mec.mechanitor == null || mechs == null) return 0;
            int n = 0;
            foreach (Pawn mech in mechs)
            {
                try
                {
                    if (mech == null || mech.Dead) continue;
                    // Overseer 是 relations 里的一条直系关系（IL 实证 get_Overseer）
                    try
                    {
                        if (!mech.relations.DirectRelationExists(PawnRelationDefOf.Overseer, mec))
                            mech.relations.AddDirectRelation(PawnRelationDefOf.Overseer, mec);
                    }
                    catch { }
                    // 第二参是 MechWorkModeDef（不是组号）：直接给它「工作模式」，
                    // 玩家之后还能在 UI 里切战斗/护卫/充电
                    try { mec.mechanitor.AssignPawnControlGroup(mech, MechWorkModeDefOf.Work); n++; }
                    catch (Exception e)
                    {
                        Log.Warning("[PannyMechColonist] 编组失败 " + mech.LabelShort + "：" + e.Message);
                    }
                }
                catch { }
            }
            return n;
        }

        public static Pawn ReplaceWithColonist(Pawn mech, out string reason)
        {
            reason = null;
            try
            {
                if (mech == null || mech.Dead || !mech.Spawned) { reason = "目标无效/未落地"; return null; }
                Map map = mech.Map;
                IntVec3 cell = mech.Position;
                Faction fac = Faction.OfPlayer;
                PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamedSilentFail(ColonistKindDefName);
                if (kind == null || kind.race == null)
                {
                    reason = "缺少 PawnKindDef " + ColonistKindDefName +
                        "（mod/Defs/MechColonist.xml 未部署，或 Wolfein_Race 未加载）";
                    return null;
                }
                string oldLabel = mech.LabelShort;

                // 先生成新殖民者，成功后再销毁机械（避免中途失败把单位弄丢）
                Pawn np = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, fac));
                if (np == null) { reason = "PawnGenerator 返回 null"; return null; }

                // 继承名字，便于玩家认出「原来那台」
                try { if (mech.Name != null) np.Name = mech.Name; } catch { }
                // 继承年龄感/性别不改，技能按新生成

                if (!GenPlace.TryPlaceThing(np, cell, map, ThingPlaceMode.Near))
                {
                    if (!GenPlace.TryPlaceThing(np, map.Center, map, ThingPlaceMode.Near))
                    {
                        np.Destroy(DestroyMode.Vanish);
                        reason = "新殖民者无法落地";
                        return null;
                    }
                }

                // 让新殖民者立刻进殖民地名单
                try { if (np.Faction != fac) np.SetFaction(fac, null); } catch { }
                try { if (!map.mapPawns.AllPawnsSpawned.Contains(np)) map.mapPawns.RegisterPawn(np); } catch { }

                // 销毁原机械
                try { mech.Destroy(DestroyMode.Vanish); }
                catch { try { mech.Kill(null); } catch { } }

                try { Find.ColonistBar.MarkColonistsDirty(); } catch { }
                Log.Message("[PannyMechColonist] 替换成功：" + oldLabel + " → " +
                    (np.Name != null ? np.Name.ToString() : np.LabelShort) + "（" + kind.defName + "）");
                return np;
            }
            catch (Exception e)
            {
                reason = e.GetType().Name + ": " + e.Message;
                return null;
            }
        }

        /// 把一个机械体转成殖民者。全部步骤都在 try/catch 里，失败返回原因，绝不抛。
        public static bool Convert(Pawn p, out string reason)
        {
            reason = null;
            if (p == null || p.Dead) { reason = "目标无效"; return false; }
            if (p.health == null || p.health.hediffSet == null) { reason = "无健康组件"; return false; }
            try
            {
                HediffDef def = MarkDef;
                if (def == null)
                {
                    reason = "缺少 HediffDef " + MarkDefName + "（Defs/MechColonist.xml 未部署？）";
                    return false;
                }

                bool wasSpawned = p.Spawned;
                Map map = p.Map ?? Find.CurrentMap;

                // ── 1. 先转阵营（此刻它还是「机械」身份：RaceProps 未克隆、未打标记，
                //    所以 PawnComponentsUtility.AddAndRemoveDynamicComponents 不会给它建
                //    衣物/发型/意识形态等人类专属组件）。
                //    ⚠ 顺序不能反：若先打标记再 SetFaction，游戏会按 Humanlike 建出
                //    apparel/style/ideo，而机械身体渲染不了这些 → 每帧
                //    「Exception drawing Wolfein_...」把 UIRoot_Play 的绘制链打断，
                //    表现就是「所有殖民者的操控界面都没了」（12-13 00:08 事故）。
                if (p.Faction != Faction.OfPlayer)
                {
                    try { if (p.jobs != null) p.jobs.EndCurrentJob(JobCondition.InterruptForced, false); } catch { }
                    p.SetFaction(Faction.OfPlayer, null);
                    // B3：SetFaction 内部只 DeRegisterPawn，某些路径不会重新登记 → 兜一次
                    if (wasSpawned && map != null && !map.mapPawns.AllPawnsSpawned.Contains(p))
                        map.mapPawns.RegisterPawn(p);
                }

                // ── 2. 打标记 + 建立人形克隆（此后 IsColonist/工作白名单/思考树才生效）
                if (!p.health.hediffSet.HasHediff(def)) p.health.AddHediff(def);
                // 不做 Humanlike 人形化！机械身体 + Humanlike 会让 PawnRenderer 走
                // 头部/衣物绘制而每帧 NRE（"Exception drawing Wolfein_..."），
                // 直接打断 UIRoot_Play 绘制链 → 全体殖民者操控界面消失（12-13 00:08 事故）。
                // 改为 race 级工作白名单（机械仍走 Mechanoid 思考树）。
                EnsureRacePatched(p.def);
                try { p.Notify_DisabledWorkTypesChanged(); } catch { }
                // 人形组件若已被建出来（旧版转化过的半成品），清掉会引发别的问题，
                // 这里只记一笔便于排查。
                try
                {
                    if (p.apparel != null || p.style != null)
                        Log.Warning("[PannyMechColonist] " + p.LabelShort +
                            " 已带有人类组件（apparel=" + (p.apparel != null) +
                            ", style=" + (p.style != null) + "），渲染可能异常。");
                }
                catch { }

                // ── 3. 工作设置：先确保存在，再把全部工作类型拉到优先级 3
                if (p.workSettings == null) p.workSettings = new Pawn_WorkSettings(p);
                try { p.workSettings.EnableAndInitializeIfNotAlreadyInitialized(); } catch { }
                var stillOff = new List<string>();
                foreach (WorkTypeDef w in DefDatabase<WorkTypeDef>.AllDefsListForReading)
                {
                    try
                    {
                        if (p.WorkTypeIsDisabled(w)) { stillOff.Add(w.defName); continue; }
                        p.workSettings.SetPriority(w, 3);
                    }
                    catch (Exception e) { stillOff.Add(w.defName + "(异常:" + e.GetType().Name + ")"); }
                }

                // ── 4. 技能：**绝对不要给机械建 Pawn_SkillTracker** ⚠
                //    机械的战力走 race.mechFixedSkillLevel，本来没有技能表；
                //    一旦建出来，Pawn.TickInterval → SkillsTickInterval → SkillRecord.Interval
                //    就会被各种 mod 的补丁（VEF 基因、Ariandel、SRA 等）访问
                //    pawn.genes / pawn.story，而机械没有这些组件 → 每 200 tick 一条
                //    「Exception ticking Wolfein_Mechanoid_*: NullReferenceException
                //     at RimWorld.SkillRecord.Interval」。
                //    实测确认后移除（12-13 01:06 日志里 2000 条）。
                if (p.skills != null)
                {
                    try
                    {
                        var sf = AccessTools.Field(typeof(Pawn), "skills");
                        if (sf != null && !sf.IsInitOnly) sf.SetValue(p, null);
                    }
                    catch { }
                }

                // ── 5. 需求：intelligence 变了，让它按新人形身份重算需求表
                try { if (p.needs != null) p.needs.AddOrRemoveNeedsAsAppropriate(); } catch { }
                // 再把各 mod 按「机械单位」身份塞进来的供电/冷却/情绪需求摘掉
                StripMechOnlyNeeds(p);
                // 情绪需求可能已被 NeedsTracker 提前建好，这里再强制清一次
                try
                {
                    if (p.needs != null && p.needs.mood != null)
                    {
                        var nf = AccessTools.Field(typeof(Pawn_NeedsTracker), "needs");
                        var lst = nf == null ? null : nf.GetValue(p.needs) as List<Need>;
                        if (lst != null) lst.RemoveAll(delegate (Need n) { return n is Need_Mood; });
                    }
                }
                catch { }

                // ── 6. 名字
                TryGiveHumanName(p);

                // ── 7. 收尾
                // 转化后如果它正卡在 Wait_Wander 里（长达 40~50 秒不重新决策），
                // 一定要先打断，否则玩家会以为它「不干活」。
                try { if (p.jobs != null) p.jobs.EndCurrentJob(JobCondition.InterruptForced, false); } catch { }
                try { if (p.jobs != null) p.jobs.CheckForJobOverride(); } catch { }
                try { Find.ColonistBar.MarkColonistsDirty(); } catch { }

                if (stillOff.Count > 0)
                    Log.Warning("[PannyMechColonist] " + p.LabelShort + " 仍有 " + stillOff.Count +
                        " 项工作不可用：" + string.Join(", ", stillOff.ToArray()));
                return true;
            }
            catch (Exception e)
            {
                reason = e.GetType().Name + ": " + e.Message;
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
        // 已转化小人 → 用带 Humanlike 的 RaceProperties 克隆（不污染同 race 的其它机械）。
        static bool RacePropsPrefix(Pawn __instance, ref RaceProperties __result)
        {
            if (__instance == null) return true;
            RaceProperties rp;
            if (!MechColonistUtil.TryGetClone(__instance.def, out rp)) return true;   // 绝大多数小人走这里，O(1)
            if (!MechColonistUtil.IsMarked(__instance)) return true;
            __result = rp;
            return false;
        }

        // 已转化 → 直接算玩家控制（进 Mechanoid 树的 JobGiver_Work 分支）。
        static bool PlayerControlledPrefix(Pawn __instance, ref bool __result)
        {
            if (MechColonistUtil.IsMarked(__instance)) { __result = true; return false; }
            return true;
        }

        // 已转化 → 不需要机械师（不野化；CompOverseerSubject.CanGoFeral 走这里）。
        static bool RequiringMechanitorPrefix(Pawn __0, ref bool __result)
        {
            if (MechColonistUtil.IsMarked(__0)) { __result = false; return false; }
            return true;
        }

        // 已转化 → 不挂机械能量需求（不耗电、不自毁）。Pawn_NeedsTracker.pawn 是 private。
        // 已转化 → 不挂这些「机械单位专用」需求。
        // 实测对照：普通人类殖民者身上也有 Nivarian_IcyCore / NiraEnergy / NiraCoolant
        // （涅瓦莲的补丁给所有人形都塞），所以那三项**不能**屏蔽，否则反而不「一模一样」。
        // 只有原版 MechEnergy 是真正的机械专属（耗尽会停机/自毁，殖民者没有补给途径）。
        static readonly string[] MechOnlyNeeds =
        {
            "MechEnergy",              // 原版机械能量（耗尽会自毁）
            "Mood",                    // 情绪：会拉起思想/意识形态/警报整条链路（见 B114 事故）
        };

        public static bool IsMechOnlyNeed(NeedDef nd)
        {
            if (nd == null) return false;
            string dn = nd.defName;
            for (int i = 0; i < MechOnlyNeeds.Length; i++)
                if (MechOnlyNeeds[i] == dn) return true;
            return false;
        }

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
            if (IsMechOnlyNeed(__0) && MechColonistUtil.IsMarked(TrackerPawn(__instance)))
            { __result = false; return false; }
            return true;
        }

        // 已转化 → 按「工作模式」放行。
        // 这是「不干活」的真正原因（IL 实证 ThinkNode_ConditionalWorkMode.Satisfied）：
        //   if (!pawn.RaceProps.IsMechanoid) ...;
        //   if (pawn.Faction != Faction.OfPlayer) return false;
        //   overseer = MechanitorUtility.GetOverseer(pawn);
        //   if (overseer == null) return false;          ← 转化后的机械没有机械师，卡在这里
        //   return overseer.mechanitor.GetControlGroup(pawn).WorkMode == this.workMode;
        // Mechanoid 思考树里 JobGiver_Work 正挂在这个节点下面，所以之前
        // 工作优先级 26 项、思考树也有工作节点，却一直只在 Wait_Wander。
        // 只对 Work 模式放行，其它模式（Escort/Recharge/SelfShutdown）保持原判定。
        static FieldInfo workModeField;
        static bool WorkModePrefix(ThinkNode_ConditionalWorkMode __instance, Pawn __0, ref bool __result)
        {
            if (!MechColonistUtil.IsMarked(__0)) return true;
            try
            {
                if (workModeField == null)
                    workModeField = AccessTools.Field(typeof(ThinkNode_ConditionalWorkMode), "workMode");
                var wm = workModeField == null ? null : workModeField.GetValue(__instance) as MechWorkModeDef;
                __result = wm != null && wm.defName == "Work";
            }
            catch { __result = false; }
            return false;
        }

        // 诊断：JobGiver_Work.TryIssueJobPackage 调用次数与真正派出活的数量
        // （只统计已转化小人）。调用 0 次 → 思考树没走到；调用有但派出 0 → 无可派的活。
        internal static int WorkGiverCalls;
        internal static int WorkGiverJobsIssued;
        static void JobGiverWorkCountPrefix(Pawn __0)
        {
            try { if (MechColonistUtil.IsMarked(__0)) WorkGiverCalls++; }
            catch { }
        }

        static void JobGiverWorkCountPostfix(Pawn __0, ref ThinkResult __result)
        {
            try
            {
                if (!MechColonistUtil.IsMarked(__0)) return;
                if (__result.Job != null) WorkGiverJobsIssued++;
            }
            catch { }
        }

        // 已转化 → 不做随机情绪崩溃。
        // 转化后 intelligence=Humanlike 会带上 Mood 需求；机械没有像样的环境与社交，
        // 情绪很容易掉到崩溃线以下，实测 8 秒游戏时间内就进了「骂人狂欢」
        // （MentalStateDef=InsultingSpree，当前任务 Insult / JobDriver_Insult），
        // 一个只会骂人不会干活的殖民者显然不是用户要的。只拦「情绪导致的随机崩溃」，
        // 不影响其它机制（如征召、指令、精神叶等）。
        static FieldInfo breakerPawnField;
        static Pawn BreakerPawn(MentalBreaker b)
        {
            try
            {
                if (breakerPawnField == null)
                    breakerPawnField = AccessTools.Field(typeof(MentalBreaker), "pawn");
                return breakerPawnField == null ? null : breakerPawnField.GetValue(b) as Pawn;
            }
            catch { return null; }
        }

        static bool NoRandomBreaksPrefix(MentalBreaker __instance, ref bool __result)
        {
            if (MechColonistUtil.IsMarked(BreakerPawn(__instance))) { __result = false; return false; }
            return true;
        }

        static bool NoMoodBreakPrefix(MentalBreaker __instance)
        {
            return !MechColonistUtil.IsMarked(BreakerPawn(__instance));
        }

        // 最底层闸门：已转化小人一律不许进入精神崩溃状态。
        // MentalBreaker 那两处只管「情绪随机崩溃」，实测仍会从别的路径进
        // InsultingSpree，所以直接在 MentalStateHandler.TryStartMentalState 上拦。
        static FieldInfo handlerPawnField;
        static Pawn HandlerPawn(MentalStateHandler h)
        {
            try
            {
                if (handlerPawnField == null)
                    handlerPawnField = AccessTools.Field(typeof(MentalStateHandler), "pawn");
                return handlerPawnField == null ? null : handlerPawnField.GetValue(h) as Pawn;
            }
            catch { return null; }
        }

        static bool NoMentalStatePrefix(MentalStateHandler __instance)
        {
            return !MechColonistUtil.IsMarked(HandlerPawn(__instance));
        }

        // 已转化 → 一律不产生「思想」（情绪/意识形态/服装/环境等全部 situational thoughts）。
        // 事故背景（12-12 23:35，用户存档）：批量转化把别家 mod 的无人机也变成了人形，
        // Alert_Thought.GetReport() → ThoughtUtility.CanGetThought 对这些没有正常
        // 背景/特质的机械每帧抛 NullReferenceException，警报系统每帧重算 →
        // 游戏被刷到 1 帧、日志 10 分钟涨到 876 MB。这是最外层的闸：
        // 已转化机械直接判「拿不到任何思想」，从源头断掉整条情绪/思想/警报链路。
        static bool CanGetThoughtPrefix(Pawn __0, ref bool __result)
        {
            if (MechColonistUtil.IsMarked(__0)) { __result = false; return false; }
            return true;
        }

        // 玩家方机械师：无视带宽上限，保证「编进来的机械一定可控」。
        // 带宽只是平衡性限制，对训练器意义不大；不放开会出现「编不进控制组」的怪象。
        static bool CanOverseePrefix(Pawn_MechanitorTracker __instance, ref bool __result)
        {
            try
            {
                Pawn p = __instance == null ? null : __instance.Pawn;
                if (p != null && p.Faction == Faction.OfPlayer) { __result = true; return false; }
            }
            catch { }
            return true;
        }

        static void TotalBandwidthPostfix(Pawn_MechanitorTracker __instance, ref int __result)
        {
            try
            {
                Pawn p = __instance == null ? null : __instance.Pawn;
                if (p != null && p.Faction == Faction.OfPlayer && __result < 50) __result = 50;
            }
            catch { }
        }

        // 已转化 → 允许征召。IL 实证 CanDraftMech 在「无统御者」时返回 false
        // （004d brfalse → 009a），而转化机械没有机械师 → 不可征召 → 用户无法
        // 指挥它作战。放行后本移植版原生的机械征召链路（PawnColumnWorker_DraftMech、
        // FloatMenuOptionProvider_DraftedAttack/DraftedMove）全部可用。
        static bool CanDraftMechPrefix(Pawn __0, ref AcceptanceReport __result)
        {
            if (MechColonistUtil.IsMarked(__0)) { __result = true; return false; }
            return true;
        }
    }

    [StaticConstructorOnStartup]
    public static class MechColonistBoot
    {
        // 本移植版有些类型的命名空间与 vanilla 不同（例如 MentalBreaker 在 Verse.AI
        // 而不是 RimWorld），写死一个名字很容易静默失配 → 这里按多个候选依次找。
        static Type FindType(params string[] names)
        {
            for (int i = 0; i < names.Length; i++)
            {
                try
                {
                    Type t = AccessTools.TypeByName(names[i]);
                    if (t != null) return t;
                }
                catch { }
            }
            return null;
        }

        static DateTime lastLoadTry;
        static void MainMenuLoadPostfix()
        {
            try
            {
                string flag = Path.Combine(UnityEngine.Application.persistentDataPath,
                    "PannyTrainer_LoadSave.txt");
                if (!File.Exists(flag)) return;
                if ((DateTime.Now - lastLoadTry).TotalSeconds < 10) return;
                lastLoadTry = DateTime.Now;
                string name = (File.ReadAllText(flag) ?? "").Trim();
                if (name.Length == 0) { File.Delete(flag); return; }

                // 只在「不在局内」时触发：Root_Play 组件是 Play 场景的标志物。
                // 不能用 Current.Game 判——上次失败读档会留半截 Game 对象，
                // GameDataSaveLoader 自己会 Dispose 重建，正是我们要的清理。
                if (Verse.Current.Root_Play != null) return;
                File.Delete(flag);
                Log.Message("[PannyMechColonist] 主菜单读档：" + name);
                // 官方入口（菜单「载入/继续」按钮同款，public static）。
                // 它内部做对了三件事：
                //   1) QueueLongEvent(PreLoadAct, sceneName:"Play", "LoadingLongEvent",
                //      doAsync:true, inMainThread:true, …)：带场景名的重载触发 Waylith
                //      场景切换 → Root_Play 实例化 → UIRoot_Entry 换成 UIRoot_Play；
                //   2) PreLoadAct：ClearAllMapsAndWorld + Current.Game=new Game() +
                //      Game.InitData.gameToLoad=存档名；
                //   3) 之后 Root_Play.Start 消费 gameToLoad 走 SavedGameLoaderNow。
                // 自己拼 QueueLongEvent(LoadGameFromSaveFileNow) 缺第 1 步，
                // Game.LoadGame 的 set_CurrentMap→Find.MapUI 强转必抛
                // InvalidCastException（23:03 实测主线程也炸）。
                GameDataSaveLoader.LoadGame(name);

            }
            catch (Exception e)
            {
                Log.Warning("[PannyMechColonist] 主菜单读档失败：" + e);
            }
        }

        static MechColonistBoot()
        {
            try
            {
                var harmony = new Harmony("panny.trainer.mechcolonist");
                int ok = 0;
                int total = 11;

                Type pawnT = FindType("Verse.Pawn");

                MethodInfo controlled = pawnT == null ? null
                    : AccessTools.PropertyGetter(pawnT, "IsColonyMechPlayerControlled");
                if (controlled != null)
                {
                    harmony.Patch(controlled, prefix: new HarmonyMethod(
                        AccessTools.Method(typeof(MechColonistPatches), "PlayerControlledPrefix")));
                    ok++;
                }

                Type utilT = FindType("MechanitorUtility", "RimWorld.MechanitorUtility");
                MethodInfo requiring = utilT == null ? null
                    : AccessTools.Method(utilT, "IsColonyMechRequiringMechanitor");
                if (requiring != null)
                {
                    harmony.Patch(requiring, prefix: new HarmonyMethod(
                        AccessTools.Method(typeof(MechColonistPatches), "RequiringMechanitorPrefix")));
                    ok++;
                }

                Type trackerT = FindType("RimWorld.Pawn_NeedsTracker");
                Type needDefT = FindType("RimWorld.NeedDef");
                MethodInfo shouldHave = (trackerT == null || needDefT == null) ? null
                    : AccessTools.Method(trackerT, "ShouldHaveNeed", new[] { needDefT });
                if (shouldHave != null)
                {
                    harmony.Patch(shouldHave, prefix: new HarmonyMethod(
                        AccessTools.Method(typeof(MechColonistPatches), "ShouldHaveNeedPrefix")));
                    ok++;
                }

                Type wmT = FindType("Verse.AI.ThinkNode_ConditionalWorkMode", "RimWorld.ThinkNode_ConditionalWorkMode");
                Type pawnT2 = FindType("Verse.Pawn");
                MethodInfo satisfied = (wmT == null || pawnT2 == null) ? null
                    : AccessTools.Method(wmT, "Satisfied", new[] { pawnT2 });
                if (satisfied != null)
                {
                    harmony.Patch(satisfied, prefix: new HarmonyMethod(
                        AccessTools.Method(typeof(MechColonistPatches), "WorkModePrefix")));
                    ok++;
                }

                Type jgwT = FindType("RimWorld.JobGiver_Work");
                MethodInfo jgwTry = jgwT == null ? null
                    : AccessTools.Method(jgwT, "TryIssueJobPackage");
                if (jgwTry != null)
                {
                    harmony.Patch(jgwTry, prefix: new HarmonyMethod(
                        AccessTools.Method(typeof(MechColonistPatches), "JobGiverWorkCountPrefix")),
                        postfix: new HarmonyMethod(
                        AccessTools.Method(typeof(MechColonistPatches), "JobGiverWorkCountPostfix")));
                }

                Type mbT = FindType("Verse.AI.MentalBreaker", "RimWorld.MentalBreaker");
                MethodInfo canBreak = mbT == null ? null
                    : AccessTools.PropertyGetter(mbT, "CanDoRandomMentalBreaks");
                if (canBreak != null)
                {
                    harmony.Patch(canBreak, prefix: new HarmonyMethod(
                        AccessTools.Method(typeof(MechColonistPatches), "NoRandomBreaksPrefix")));
                    ok++;
                }
                MethodInfo moodBreak = mbT == null ? null
                    : AccessTools.Method(mbT, "TryDoRandomMoodCausedMentalBreak", Type.EmptyTypes);
                if (moodBreak != null)
                {
                    harmony.Patch(moodBreak, prefix: new HarmonyMethod(
                        AccessTools.Method(typeof(MechColonistPatches), "NoMoodBreakPrefix")));
                    ok++;
                }

                Type mshT = FindType("Verse.AI.MentalStateHandler", "RimWorld.MentalStateHandler");
                MethodInfo tryStart = mshT == null ? null
                    : AccessTools.Method(mshT, "TryStartMentalState");
                if (tryStart != null)
                {
                    harmony.Patch(tryStart, prefix: new HarmonyMethod(
                        AccessTools.Method(typeof(MechColonistPatches), "NoMentalStatePrefix")));
                    ok++;
                }

                Type muT = FindType("MechanitorUtility", "RimWorld.MechanitorUtility");
                MethodInfo canDraft = muT == null ? null
                    : AccessTools.Method(muT, "CanDraftMech");
                if (canDraft != null)
                {
                    harmony.Patch(canDraft, prefix: new HarmonyMethod(
                        AccessTools.Method(typeof(MechColonistPatches), "CanDraftMechPrefix")));
                    ok++;
                }

                Type tuT = FindType("RimWorld.ThoughtUtility");
                MethodInfo cgt = tuT == null ? null : AccessTools.Method(tuT, "CanGetThought");
                if (cgt != null)
                {
                    harmony.Patch(cgt, prefix: new HarmonyMethod(
                        AccessTools.Method(typeof(MechColonistPatches), "CanGetThoughtPrefix")));
                    ok++;
                }

                Type mtT = FindType("RimWorld.Pawn_MechanitorTracker");
                MethodInfo canOver = mtT == null ? null
                    : AccessTools.Method(mtT, "CanOverseeSubject");
                if (canOver != null)
                {
                    harmony.Patch(canOver, prefix: new HarmonyMethod(
                        AccessTools.Method(typeof(MechColonistPatches), "CanOverseePrefix")));
                    ok++;
                }
                MethodInfo tb = mtT == null ? null
                    : AccessTools.PropertyGetter(mtT, "TotalBandwidth");
                if (tb != null)
                {
                    harmony.Patch(tb, postfix: new HarmonyMethod(
                        AccessTools.Method(typeof(MechColonistPatches), "TotalBandwidthPostfix")));
                    ok++;
                }

                Log.Message("[PannyMechColonist] 机械转殖民者补丁已注册 " + ok + "/" + total);

                // 主菜单自动读档（本移植版合成键鼠无效，点不了「继续游戏」按钮）：
                // 往 persistentDataPath 写 PannyTrainer_LoadSave.txt（内容=存档文件名，
                // 不带 .rws 后缀）→ Root_Entry.Update 里同步加载。
                Type entryT = FindType("Verse.Root_Entry");
                MethodInfo entryUpd = entryT == null ? null
                    : AccessTools.Method(entryT, "Update");
                if (entryUpd != null)
                {
                    harmony.Patch(entryUpd, postfix: new HarmonyMethod(
                        AccessTools.Method(typeof(MechColonistBoot), "MainMenuLoadPostfix")));
                    Log.Message("[PannyMechColonist] 主菜单读档旗标已启用。");
                }
            }
            catch (Exception e)
            {
                Log.Warning("[PannyMechColonist] 注册失败（不影响游戏）：" + e.Message);
            }
        }
    }

    // 读档后重建 race 克隆 + 文件驱动的自检探针（旗标不存在时零开销）。
    public class MechColonistComponent : GameComponent
    {
        bool reapplyPending;
        DateTime reapplyUntil;
        DateTime lastReapply;
        DateTime auditAt;
        int phase;                       // 0=空闲 1=等复查
        DateTime recheckAt;
        DateTime hardDeadline;
        DateTime lastScan;
        int ticksAtStart;
        Pawn testPawn;
        string testReport;
        string testJobAtStart;
        static readonly List<string> closedWindows = new List<string>();
        // 自检独占：临时把其它殖民者的「施工」优先级清零，保证那堵墙只能由它来拆；
        // 复查结束时按原值恢复。
        readonly List<Pawn> mutedPawns = new List<Pawn>();
        readonly List<int> mutedPrios = new List<int>();
        string sawWorkJob;                 // 期间观察到的工作类任务（有就是硬证据）
        string testWorkOrder;      // 为验证「真能干活」而下达的采集指令说明
        string sawCombatJob;               // 期间观察到的攻击类任务（战斗能力证据）
        Pawn testEnemy;

        // 本移植版 GameComponent 只有无参构造（CI 实证 CS1729）。
        // 构造即置 reapplyPending：不管组件是 FinalizeInit postfix 新加的、还是从存档
        // 反序列化回来的，首个 OnGUI 一定重建克隆——并且**0 台也打日志**，
        // 让「没跑」和「跑了没找到」可区分（用户存档读档后无任何重建日志 = 静默失败）。
        public MechColonistComponent(Game g) { reapplyPending = true; }

        static string BaseDir { get { return UnityEngine.Application.persistentDataPath; } }
        static string FlagPath { get { return Path.Combine(BaseDir, "PannyTrainer_MechTest.txt"); } }
        static string ResultPath { get { return Path.Combine(BaseDir, "PannyTrainer_MechTestResult.txt"); } }
        static string AuditFlagPath { get { return Path.Combine(BaseDir, "PannyTrainer_MechAudit.txt"); } }
        static string AuditResultPath { get { return Path.Combine(BaseDir, "PannyTrainer_MechAuditResult.txt"); } }
        static string ConvertFlagPath { get { return Path.Combine(BaseDir, "PannyTrainer_MechConvert.txt"); } }
        static string SaveFlagPath { get { return Path.Combine(BaseDir, "PannyTrainer_MechSave.txt"); } }

        public override void LoadedGame() { reapplyPending = true; }
        public override void StartedNewGame() { reapplyPending = true; }

        // 探针挂 OnGUI：每帧都调、与暂停无关。本移植版合成键鼠输入无效（B52 实锤），
        // 暂停时 GameComponentTick 不跑，所以不能用 tick。
        public override void GameComponentOnGUI()
        {
            try
            {
                DateTime now = DateTime.Now;
                if ((now - lastScan).TotalSeconds < 2.0) return;
                lastScan = now;

                // 时序坑（12-12 22:47 实锤）：FinalizeInit 刚结束时跑一次重建，那一刻
                // mapPawns 可能还没注册完小人（审计连 6 台机械都看不到）→「已转化 0 台」
                // 是假结果 → 克隆没建 → 读档后无法操控。改为进局后 120 秒内每 10 秒
                // 幂等重跑重建，并输出 地图/小人/机械/已转化 四级计数便于定位。
                if (reapplyPending)
                {
                    reapplyPending = false;
                    reapplyUntil = now.AddSeconds(120);
                    lastReapply = DateTime.MinValue;
                }
                if (reapplyUntil > now && (now - lastReapply).TotalSeconds >= 10.0)
                {
                    lastReapply = now;
                    int n = MechColonistUtil.ReapplyForLoadedPawns();
                    int mapN = 0, mechN = 0, pawnN = 0;
                    try
                    {
                        mapN = Find.Maps.Count;
                        foreach (Map m in Find.Maps)
                            foreach (Pawn q in m.mapPawns.AllPawnsSpawned)
                            {
                                pawnN++;
                                if (q.def != null && q.def.race != null && q.def.race.IsMechanoid) mechN++;
                            }
                    }
                    catch { }
                    Log.Message("[PannyMechColonist] 重建轮询：地图 " + mapN + "、小人 " + pawnN +
                        "、机械 " + mechN + "、已转化 " + n + "，克隆表=" +
                        MechColonistUtil.CloneKeySummary());
                }

                // 转化旗标：对全图机械跑一次转化（用户实验存档：3 台未转化的）
                if (File.Exists(ConvertFlagPath))
                {
                    try { File.Delete(ConvertFlagPath); } catch { }
                    Log.Message("[PannyMechColonist] 收到转化旗标，执行全图转化……");
                    DebugActionsMechColonist.ConvertAllMechs();
                }
                // 审计旗标：延迟 12 秒到游戏稳定再跑
                if (File.Exists(AuditFlagPath))
                {
                    try { File.Delete(AuditFlagPath); } catch { }
                    auditAt = DateTime.Now.AddSeconds(12);
                }
                if (auditAt != DateTime.MinValue && DateTime.Now >= auditAt)
                {
                    auditAt = DateTime.MinValue;
                    RunAudit();
                }
                // 存盘旗标：另存为独立测试档（绝不动玩家存档），验证标记跨读档持久性
                if (File.Exists(SaveFlagPath))
                {
                    try { File.Delete(SaveFlagPath); } catch { }
                    try
                    {
                        GameDataSaveLoader.SaveGame("潘妮测试存档");
                        Log.Message("[PannyMechColonist] 已另存测试档：潘妮测试存档");
                    }
                    catch (Exception e) { Log.Warning("[PannyMechColonist] 测试存盘失败：" + e); }
                }

                if (phase == 0)
                {
                    if (File.Exists(FlagPath)) StartTest();
                    return;
                }
                if (phase == 1)
                {
                    // quicktest 进图后 Debug log 窗口会自动弹出（本整合包有成百上千条
                    // Config error），它是「强制暂停窗口」：实测即便把 CurTimeSpeed 设成
                    // Normal，Paused 依旧为 true、TicksGame 一格不动，之前所有「不干活」
                    // 的结论都是这个假象造成的。这里把它关掉并解除暂停。
                    try
                    {
                        if (Find.WindowStack != null && Find.WindowStack.WindowsForcePause)
                        {
                            // 关掉所有「强制暂停」窗口。quicktest 进图后 Debug log /
                            // 各种错误弹窗会把 TickManager 按死，TicksGame 一格不动。
                            var wins = new List<Window>();
                            for (int i = 0; i < Find.WindowStack.Windows.Count; i++)
                                wins.Add(Find.WindowStack.Windows[i]);
                            foreach (Window w in wins)
                            {
                                try
                                {
                                    if (w == null || !w.forcePause) continue;
                                    closedWindows.Add(w.GetType().Name);
                                    w.Close(false);
                                }
                                catch { }
                            }
                        }
                    }
                    catch { }
                    try
                    {
                        TickManager tm = Find.TickManager;
                        if (tm != null && tm.Paused) tm.TogglePaused();
                    }
                    catch { }
                    if (now >= recheckAt && TicksElapsed() >= 1500) FinishTest();
                    else if (now >= hardDeadline) FinishTest();
                    else SampleWorkJob();
                }
            }
            catch (Exception e)
            {
                Log.Error("[PannyMechColonist] 自检探针异常（已停止，不影响游戏）：" + e);
                phase = 0;
                try { if (File.Exists(FlagPath)) File.Delete(FlagPath); } catch { }
            }
        }

        void StartTest()
        {
            phase = 1;
            testReport = null;
            testPawn = null;
            MechColonistPatches.WorkGiverCalls = 0;
            MechColonistPatches.WorkGiverJobsIssued = 0;
            Map map = Find.CurrentMap;
            if (map == null) { WriteTest("无当前地图，测试中止。"); EndTest(); return; }

            PawnKindDef kind = null;
            foreach (PawnKindDef k in DefDatabase<PawnKindDef>.AllDefsListForReading)
            {
                if (k.race == null || k.race.race == null || !k.race.race.IsMechanoid) continue;
                // 用户实测场景是「基础型军用机械体」——优先复现它（战斗型）
                if (k.defName == "Wolfein_Mechanoid_MilitaryA") { kind = k; break; }
                if (kind == null && k.defName.StartsWith("Wolfein_Mechanoid")) kind = k;
            }
            if (kind == null) { WriteTest("找不到机械 PawnKindDef。"); EndTest(); return; }

            string r;
            // 走真实路径：按 PawnKind 默认派系（沃芬敌对）生成，再转化
            Pawn p = DebugActionsMechColonist.SpawnAndConvert(kind, out r, false);
            if (p == null) { WriteTest("生成+转化失败：" + r); EndTest(); return; }

            testPawn = p;
            testJobAtStart = JobLabel(p);
            testReport = "kind=" + kind.defName + "（默认派系生成）转化回执=" + (r ?? "OK") + "\n";
            try { Find.TickManager.CurTimeSpeed = TimeSpeed.Normal; }
            catch (Exception e) { testReport += "解除暂停失败：" + e.Message + "\n"; }
            try { ticksAtStart = Find.TickManager.TicksGame; } catch { ticksAtStart = -1; }

            // 真实工作验证：在地图上找一棵植物并标记「砍伐」，看这台机械殖民者会不会
            // 自己领活去干。这是「能工作」最硬的证据（比只看工作优先级可靠）。
            testWorkOrder = TryOrderWork(p);
            testReport += testWorkOrder + "\n";
            testReport += TryBuildDebugMenu() + "\n";
            sawWorkJob = null;
            sawCombatJob = null;
            MuteOthers();
            SpawnTestEnemy(p);

            recheckAt = DateTime.Now.AddSeconds(90);
            hardDeadline = DateTime.Now.AddSeconds(400);
            Log.Message("[PannyMechColonist] 自检：已生成并转化 " + kind.defName +
                "，等 1500 游戏 tick（最多 400 秒）后复查。");
        }

        // quicktest 里各种弹窗会把游戏按在暂停态，墙钟 90 秒可能只推进 8 秒游戏时间，
        // 所以复查条件用「游戏内 tick 数」而不是墙钟。
        int TicksElapsed()
        {
            try { return Find.TickManager.TicksGame - ticksAtStart; }
            catch { return 0; }
        }

        // 每 2 秒采样一次：只要期间出现过工作类任务，就是「能干活」的硬证据。
        void SampleWorkJob()
        {
            try
            {
                Pawn p = testPawn;
                if (p == null || p.CurJob == null || p.CurJob.def == null) return;
                string j = p.CurJob.def.defName;
                if (j == "CutPlant" || j == "Harvest" || j == "Haul" || j == "Mine"
                    || j.StartsWith("Clean") || j.StartsWith("DoBill") || j == "Sow"
                    || j == "Repair" || j == "Deconstruct" || j.StartsWith("Construct"))
                    sawWorkJob = j;
                if (j.IndexOf("Attack", StringComparison.Ordinal) >= 0
                    || j == "Berserk" || j.StartsWith("HuntPlayer"))
                    sawCombatJob = j;
            }
            catch { }
        }

        // 独占：把其它殖民者的施工优先级临时清零，免得他们抢着把墙拆了、掩盖结果
        void MuteOthers()
        {
            try
            {
                MuteRestore();
                WorkTypeDef cons = WorkTypeDefOf.Construction;
                if (cons == null || testPawn == null || testPawn.Map == null) return;
                foreach (Pawn q in testPawn.Map.mapPawns.FreeColonistsSpawned)
                {
                    if (q == testPawn || q.workSettings == null) continue;
                    try
                    {
                        mutedPawns.Add(q);
                        mutedPrios.Add(q.workSettings.GetPriority(cons));
                        q.workSettings.SetPriority(cons, 0);
                    }
                    catch { }
                }
            }
            catch { }
        }

        void MuteRestore()
        {
            try
            {
                WorkTypeDef cons = WorkTypeDefOf.Construction;
                for (int i = 0; i < mutedPawns.Count; i++)
                {
                    try
                    {
                        if (mutedPawns[i] != null && mutedPawns[i].workSettings != null && cons != null)
                            mutedPawns[i].workSettings.SetPriority(cons, mutedPrios[i]);
                    }
                    catch { }
                }
            }
            catch { }
            mutedPawns.Clear();
            mutedPrios.Clear();
        }

        // 真实构造一次「调试操作菜单 → 动作」页，验证整张菜单能不能建起来。
        // 之前返回 IEnumerable<DebugActionNode> 的 [DebugAction] 会让
        // Dialog_Debug 构造时抛异常 → 整页登记失败 → 玩家点按钮毫无反应，
        // 这里就是那道回归测试。
        // 战斗验证：在小人东边 8~12 格放一台敌对沃芬武装无人机，
        // 若它进入攻击类任务（含 Attack 的 JobDef / JobDriver_Attack*）即证明作战 AI 存活。
        void SpawnTestEnemy(Pawn p)
        {
            try
            {
                if (p.Map == null) return;
                PawnKindDef enemyKind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Wolfein_Mechanoid_DroneArmed");
                if (enemyKind == null) return;
                Pawn e = PawnGenerator.GeneratePawn(new PawnGenerationRequest(enemyKind));
                IntVec3 ec;
                CellFinder.TryFindRandomCellNear(p.Position + new IntVec3(6, 0, 0), p.Map, 2,
                    delegate (IntVec3 x) { return x.InBounds(p.Map) && x.Standable(p.Map) && x.GetEdifice(p.Map) == null; },
                    out ec);
                if (!ec.InBounds(p.Map)) return;
                GenSpawn.Spawn(e, ec, p.Map);
                testEnemy = e;
            }
            catch (Exception ex)
            {
                testReport += "敌方测试单位生成失败：" + ex.Message + "\n";
            }
        }

        static string TryBuildDebugMenu()
        {
            try
            {
                var w = new Dialog_Debug(DebugTabMenuDefOf.Actions);
                try { w.Close(false); } catch { }
                return "调试菜单（动作页）构建=成功 ✓";
            }
            catch (Exception e)
            {
                return "调试菜单（动作页）构建=失败 ✗ " + e.GetType().Name + ": " + e.Message;
            }
        }

        static string TryOrderWork(Pawn p)
        {
            try
            {
                Map map = p.Map;
                if (map == null) return "工作验证：无地图";

                // 在小人身边直接造一堵木墙并标「拆除」：保证可达、保证有效，
                // 不依赖地图上恰好有可采掘物（quicktest 小图上的岩石常常不可达）。
                ThingDef wallDef = ThingDef.Named("Wall");
                if (wallDef != null && wallDef.MadeFromStuff)
                {
                    IntVec3 c;
                    if (CellFinder.TryFindRandomCellNear(p.Position, map, 4,
                        delegate (IntVec3 x)
                        {
                            return x.InBounds(map) && x != p.Position
                                && x.GetEdifice(map) == null && x.Standable(map);
                        }, out c))
                    {
                        Thing w = ThingMaker.MakeThing(wallDef, ThingDefOf.WoodLog);
                        GenSpawn.Spawn(w, c, map);
                        map.designationManager.AddDesignation(new Designation(w, DesignationDefOf.Deconstruct));
                        // 关键：小人转化后往往正卡在一个 40~50 秒的 Wait_Wander job 里，
                        // 期间根本不会重新决策（实测 45 秒内 JobGiver_Work 只被调用 2 次）。
                        // 这里直接打断当前 job，逼它立刻重新思考。
                        try { if (p.jobs != null) p.jobs.EndCurrentJob(JobCondition.InterruptForced, false); } catch { }
                        return "工作验证：已在身边造木墙并标拆除（" + c + "），并打断当前 job 促其重新决策";
                    }
                    return "工作验证：身边找不到空地造墙";
                }

                // 退路：地图上现成的可采掘物
                int scanned = 0;
                foreach (Thing t in map.listerThings.AllThings)
                {
                    if (++scanned > 8000) break;
                    if (t is Mineable && t.Spawned && !t.Destroyed)
                    {
                        map.designationManager.AddDesignation(new Designation(t, DesignationDefOf.Mine));
                        return "工作验证：已把 " + t.def.label + " 标为开采";
                    }
                }
                return "工作验证：没有可用的工作目标";
            }
            catch (Exception e)
            {
                return "工作验证：下达指令失败 " + e.GetType().Name + ": " + e.Message;
            }
        }

        // 结构检查：某棵思考树里到底有没有「工作」节点（JobGiver_Work）。
        // 没有的话，再怎么设工作优先级也不会去干活。
        // 注意本移植版：thinkTreeMain 挂在 RaceProperties 上（不是 ThingDef），
        // ThinkNode_Subtree.treeDef 是 private 字段。
        static FieldInfo subtreeDefField;
        static bool TreeHasWorkNode(ThinkNode node, int depth)
        {
            if (node == null || depth > 16) return false;
            string n = node.GetType().Name;
            if (n.IndexOf("JobGiver", StringComparison.Ordinal) >= 0
                && n.IndexOf("Work", StringComparison.Ordinal) >= 0) return true;
            var sub = node as ThinkNode_Subtree;
            if (sub != null)
            {
                try
                {
                    if (subtreeDefField == null)
                        subtreeDefField = AccessTools.Field(typeof(ThinkNode_Subtree), "treeDef");
                    var td = subtreeDefField == null ? null : subtreeDefField.GetValue(sub) as ThinkTreeDef;
                    if (td != null && TreeHasWorkNode(td.thinkRoot, depth + 1)) return true;
                }
                catch { }
            }
            var kids = node.subNodes;
            if (kids != null)
                for (int i = 0; i < kids.Count; i++)
                    if (TreeHasWorkNode(kids[i], depth + 1)) return true;
            return false;
        }

        static string TreeReport(string treeDefName)
        {
            try
            {
                ThinkTreeDef td = DefDatabase<ThinkTreeDef>.GetNamedSilentFail(treeDefName);
                if (td == null) return treeDefName + "=(不存在)";
                return treeDefName + (TreeHasWorkNode(td.thinkRoot, 0) ? "(有工作节点)" : "(无工作节点)");
            }
            catch { return treeDefName + "=(读取失败)"; }
        }

        void FinishTest()
        {
            var sb = new StringBuilder();
            sb.Append(testReport);
            Pawn p = testPawn;
            if (p == null || p.Dead || p.Map == null)
            {
                sb.Append("复查时目标已失效。\n");
            }
            else
            {
                sb.Append("派系=").Append(p.Faction == Faction.OfPlayer ? "OfPlayer ✓"
                    : (p.Faction == null ? "null" : p.Faction.Name + " ✗")).Append('\n');
                try
                {
                    int now2 = Find.TickManager.TicksGame;
                    int fpCount = -1;
                    try { fpCount = Find.WindowStack.Windows.Count; } catch { }
                    sb.Append("测试期间游戏推进 tick=").Append(now2 - ticksAtStart)
                      .Append("  当前速度=").Append(Find.TickManager.CurTimeSpeed)
                      .Append("  暂停=").Append(Find.TickManager.Paused ? "是" : "否")
                      .Append("  强制暂停=").Append(Find.TickManager.ForcePaused ? "是" : "否")
                      .Append("  窗口数=").Append(fpCount).Append('\n');
                    if (closedWindows.Count > 0)
                        sb.Append("已关闭强制暂停窗口=").Append(string.Join(", ", closedWindows.ToArray())).Append('\n');
                }
                catch { }
                sb.Append("殖民标记=").Append(MechColonistUtil.IsMarked(p) ? "有 ✓" : "无 ✗").Append('\n');
                sb.Append("名字=").Append(p.Name != null ? p.Name.ToString() : "(无名)").Append('\n');
                try
                {
                    sb.Append("RaceProps.intelligence=").Append(p.RaceProps.intelligence)
                      .Append(p.RaceProps.Humanlike ? "（Humanlike ✓）" : "（非 Humanlike ✗）").Append('\n');
                }
                catch { }
                try { sb.Append("IsColonist=").Append(p.IsColonist ? "是 ✓" : "否 ✗").Append('\n'); } catch { }
                try { sb.Append("IsFreeColonist=").Append(p.IsFreeColonist ? "是 ✓" : "否 ✗").Append('\n'); } catch { }
                try
                {
                    sb.Append("在 FreeColonistsSpawned=")
                      .Append(p.Map.mapPawns.FreeColonistsSpawned.Contains(p) ? "是 ✓" : "否 ✗").Append('\n');
                }
                catch { }

                int act = 0, dis = 0;
                if (p.workSettings != null)
                {
                    foreach (WorkTypeDef w in DefDatabase<WorkTypeDef>.AllDefsListForReading)
                        if (p.workSettings.GetPriority(w) > 0) act++; else dis++;
                }
                sb.Append("workSettings=").Append(p.workSettings != null ? "存在 ✓" : "无 ✗")
                  .Append("（启用 ").Append(act).Append(" / 禁用 ").Append(dis).Append("）\n");
                try
                {
                    if (p.workSettings != null)
                    {
                        int wn = 0, we = 0;
                        try { wn = p.workSettings.WorkGiversInOrderNormal.Count; } catch { wn = -1; }
                        try { we = p.workSettings.WorkGiversInOrderEmergency.Count; } catch { we = -1; }
                        sb.Append("工作giver缓存=普通 ").Append(wn).Append(" 项 / 紧急 ").Append(we).Append(" 项")
                          .Append("  EverWork=").Append(p.workSettings.EverWork ? "是" : "否").Append('\n');
                    }
                    sb.Append("JobGiver_Work 被调用次数=").Append(MechColonistPatches.WorkGiverCalls)
                      .Append("  派出工作次数=").Append(MechColonistPatches.WorkGiverJobsIssued).Append('\n');
                }
                catch (Exception e) { sb.Append("工作诊断读取失败：").Append(e.Message).Append('\n'); }

                // 身体能力：无人机若无 Manipulation，绝大多数工作 giver 会被
                // MissingRequiredCapacity 直接跳过——那才是「优先级都设好了却不干活」的原因。
                try
                {
                    var caps = new List<string>();
                    foreach (PawnCapacityDef c in DefDatabase<PawnCapacityDef>.AllDefsListForReading)
                    {
                        float lv = -1f;
                        try { lv = p.health.capacities.GetLevel(c); } catch { continue; }
                        if (lv <= 0.001f || c.defName == "Manipulation" || c.defName == "Moving"
                            || c.defName == "Sight" || c.defName == "Consciousness")
                            caps.Add(c.defName + "=" + lv.ToString("0.##"));
                    }
                    sb.Append("关键身体能力=").Append(string.Join(", ", caps.ToArray())).Append('\n');

                    int total = 0, missingCap = 0, skipped = 0, usable = 0;
                    var samples = new List<string>();
                    var list = p.workSettings.WorkGiversInOrderNormal;
                    for (int i = 0; i < list.Count && total < 400; i++)
                    {
                        WorkGiver g = list[i];
                        total++;
                        try
                        {
                            WorkGiver_Scanner sc = g as WorkGiver_Scanner;
                            // 本移植版返回 PawnCapacityDef（缺失的那项），不是 bool
                            PawnCapacityDef miss = sc == null ? null : sc.MissingRequiredCapacity(p);
                            if (miss != null)
                            {
                                missingCap++;
                                if (samples.Count < 6)
                                    samples.Add(g.def.defName + "[缺" + miss.defName + "]");
                                continue;
                            }
                            if (g.ShouldSkip(p))
                            {
                                skipped++;
                                if (samples.Count < 6) samples.Add(g.def.defName + "[跳过]");
                                continue;
                            }
                            usable++;
                        }
                        catch { }
                    }
                    sb.Append("giver 统计=共 ").Append(total).Append("，缺身体能力 ").Append(missingCap)
                      .Append("，ShouldSkip ").Append(skipped).Append("，可用 ").Append(usable).Append('\n');
                    if (samples.Count > 0)
                        sb.Append("样例=").Append(string.Join(", ", samples.ToArray())).Append('\n');
                }
                catch (Exception e) { sb.Append("身体能力诊断失败：").Append(e.Message).Append('\n'); }

                // 逐个 giver 问「这个目标你接不接」，定位是目标不被接受还是流程问题
                try
                {
                    Thing tgt = null;
                    foreach (Designation dg in p.Map.designationManager.AllDesignations)
                    {
                        if (dg.def == DesignationDefOf.Deconstruct && dg.target.Thing != null)
                        { tgt = dg.target.Thing; break; }
                    }
                    if (tgt == null) sb.Append("目标探测：找不到已标拆除的目标\n");
                    else
                    {
                        var yes = new List<string>();
                        int asked = 0;
                        var l2 = p.workSettings.WorkGiversInOrderNormal;
                        for (int i = 0; i < l2.Count && asked < 400; i++)
                        {
                            WorkGiver_Scanner sc = l2[i] as WorkGiver_Scanner;
                            if (sc == null) continue;
                            asked++;
                            try
                            {
                                if (sc.MissingRequiredCapacity(p) != null) continue;
                                if (sc.ShouldSkip(p)) continue;
                                if (sc.HasJobOnThing(p, tgt, false)) yes.Add(sc.def.defName);
                            }
                            catch { }
                        }
                        sb.Append("目标探测(").Append(tgt.def.defName).Append(")：问了 ").Append(asked)
                          .Append(" 个 giver，接受 ").Append(yes.Count).Append(" 个")
                          .Append(yes.Count > 0 ? "：" + string.Join(", ", yes.ToArray()) : "").Append('\n');
                    }
                }
                catch (Exception e) { sb.Append("目标探测失败：").Append(e.Message).Append('\n'); }

                try
                {
                    sb.Append("90 秒后任务=").Append(JobLabel(p)).Append('\n');
                sb.Append("期间观察到的工作任务=").Append(
                    string.IsNullOrEmpty(sawWorkJob) ? "无" : sawWorkJob + " ✓").Append('\n');
                sb.Append("期间观察到的攻击任务=").Append(
                    string.IsNullOrEmpty(sawCombatJob) ? "无" : sawCombatJob + " ✓").Append('\n');
                try
                {
                    if (testEnemy == null) sb.Append("敌方测试单位=未生成\n");
                    else if (testEnemy.Dead) sb.Append("敌方测试单位=已被击杀（战斗验证不 conclusive，人类可能先动手）\n");
                    else sb.Append("敌方测试单位=存活，其任务=").Append(JobLabel(testEnemy)).Append('\n');
                }
                catch { }
                try
                {
                    Type mu = AccessTools.TypeByName("MechanitorUtility");
                    MethodInfo cdm = mu == null ? null : AccessTools.Method(mu, "CanDraftMech");
                    if (cdm != null)
                    {
                        object r = cdm.Invoke(null, new object[] { p });
                        PropertyInfo ap = r == null ? null : r.GetType().GetProperty("Accepted");
                        bool acc = ap != null && (bool)ap.GetValue(r, null);
                        sb.Append("可征召=").Append(acc ? "是 ✓" : "否 ✗").Append('\n');
                    }
                }
                catch { }
                try
                {
                    var bar = Find.ColonistBar.GetColonistsInOrder();
                    sb.Append("在殖民者栏=").Append(bar != null && bar.Contains(p) ? "是 ✓" : "否 ✗").Append('\n');
                }
                catch { }
                }
                catch { }

                try
                {
                    string treeName = p.RaceProps.thinkTreeMain != null
                        ? p.RaceProps.thinkTreeMain.defName : "(无)";
                    sb.Append("主思考树=").Append(TreeReport(treeName)).Append('\n');
                    sb.Append("对比树：").Append(TreeReport("Humanlike"))
                      .Append("  ").Append(TreeReport("Mechanoid")).Append('\n');
                }
                catch (Exception e) { sb.Append("主思考树读取失败：").Append(e.Message).Append('\n'); }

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

                try
                {
                    var nd = new List<string>();
                    if (p.needs != null && p.needs.AllNeeds != null)
                        foreach (Need n in p.needs.AllNeeds) nd.Add(n.def.defName);
                    sb.Append("需求=").Append(nd.Count == 0 ? "(无)" : string.Join(", ", nd.ToArray())).Append('\n');
                }
                catch { }

                // 对照：拿一个「土生土长」的普通殖民者比需求表，判断多出来的需求是不是
                // 我改 Humanlike 造成的（对照组也有 → 属本整合包常态，无需处理）。
                try
                {
                    Pawn ctrl = null;
                    foreach (Pawn q in p.Map.mapPawns.FreeColonistsSpawned)
                        if (q != p && !MechColonistUtil.IsMarked(q) && q.RaceProps != null
                            && q.RaceProps.intelligence == Intelligence.Humanlike)
                        { ctrl = q; break; }
                    if (ctrl != null)
                    {
                        var cd = new List<string>();
                        if (ctrl.needs != null && ctrl.needs.AllNeeds != null)
                            foreach (Need n in ctrl.needs.AllNeeds) cd.Add(n.def.defName);
                        sb.Append("[对照] ").Append(ctrl.LabelShort).Append(" (")
                          .Append(ctrl.def.defName).Append(") 需求=")
                          .Append(cd.Count == 0 ? "(无)" : string.Join(", ", cd.ToArray())).Append('\n');
                    }
                    else sb.Append("[对照] 地图上没有可比的普通殖民者\n");
                }
                catch (Exception e) { sb.Append("[对照] 读取失败：").Append(e.Message).Append('\n'); }

                sb.Append("转化瞬间任务=").Append(testJobAtStart ?? "?").Append('\n');
                {
                    string jd = (p.CurJob != null && p.CurJob.def != null) ? p.CurJob.def.defName : null;
                    bool work = jd != null && (jd == "CutPlant" || jd == "Harvest" || jd == "Haul"
                        || jd == "Mine" || jd.StartsWith("Clean") || jd.StartsWith("DoBill")
                        || jd == "Sow" || jd == "Repair" || jd == "Deconstruct" || jd.StartsWith("Construct"));
                    // 结论以「期间是否真的干过活」为准：活干完了当前任务当然已经变回闲逛，
                    // 只看到达终点那一刻的任务会误判成「不能干活」。
                    bool everWorked = work || !string.IsNullOrEmpty(sawWorkJob);
                    sb.Append("能否自主干活=").Append(everWorked ? "是 ✓" : "否 ✗").Append('\n');
                }
                try { sb.Append("玩家控制判定=").Append(p.IsPlayerControlled ? "是 ✓" : "否 ✗").Append('\n'); } catch { }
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
                try
                {
                    sb.Append("心智状态=").Append(p.MentalStateDef != null ? p.MentalStateDef.defName + " ✗" : "无 ✓").Append('\n');
                }
                catch { }
            }
            WriteTest(sb.ToString());
            Log.Message("[PannyMechColonist] 自检完成，结果见 PannyTrainer_MechTestResult.txt");
            EndTest();
        }

        void EndTest()
        {
            phase = 0;
            testPawn = null;
            try { if (testEnemy != null && !testEnemy.Dead) testEnemy.Kill(null); } catch { }
            testEnemy = null;
            MuteRestore();
            try { if (File.Exists(FlagPath)) File.Delete(FlagPath); } catch { }
        }

        static void WriteTest(string text)
        {
            try { File.WriteAllText(ResultPath, text, Encoding.UTF8); }
            catch (Exception e) { Log.Warning("[PannyMechColonist] 写结果失败：" + e.Message); }
        }

        // ── 全量体检：用户实验存档里 6 台沃芬机械（3 称已转化 / 3 未转化）逐台核对 ──
        void RunAudit()
        {
            var sb = new StringBuilder();
            sb.Append("=== 机械审计 ").Append(DateTime.Now.ToString("HH:mm:ss")).Append(" ===\n");
            sb.Append("克隆表=").Append(MechColonistUtil.CloneKeySummary()).Append('\n');
            try { sb.Append("存档地图数=").Append(Find.Maps.Count).Append('\n'); }
            catch { }
            int total = 0;
            try
            {
                foreach (Map m in Find.Maps)
                {
                    foreach (Pawn p in m.mapPawns.AllPawnsSpawned)
                    {
                        try
                        {
                            if (p.def == null || p.def.race == null || !p.def.race.IsMechanoid) continue;
                            total++;
                            bool marked = MechColonistUtil.IsMarked(p);
                            bool hasClone = MechColonistUtil.HasClone(p.def);
                            sb.Append("--- [地图").Append(m.uniqueID).Append("] ").Append(p.Label)
                              .Append(" (").Append(p.def.defName).Append(") ---\n");
                            sb.Append("  派系=").Append(p.Faction == null ? "null" : p.Faction.Name)
                              .Append(p.Faction == Faction.OfPlayer ? "(玩家✓)" : "").Append('\n');
                            sb.Append("  标记Hediff=").Append(marked ? "有✓" : "无✗")
                              .Append("  克隆存在=").Append(hasClone ? "有✓" : "无✗")
                              .Append("  实际intelligence=").Append(p.RaceProps.intelligence)
                              .Append("  RaceProps是def原件=").Append(
                                  ReferenceEquals(p.RaceProps, p.def.race) ? "是(克隆未生效✗)" : "否(克隆生效✓)").Append('\n');
                            sb.Append("  IsColonist=").Append(p.IsColonist ? "✓" : "✗")
                              .Append(" IsFreeColonist=").Append(p.IsFreeColonist ? "✓" : "✗")
                              .Append(" IsColonyMech=").Append(p.IsColonyMech ? "✓" : "✗")
                              .Append(" IsColonyMechPlayerControlled=").Append(p.IsColonyMechPlayerControlled ? "✓" : "✗")
                              .Append(" IsPlayerControlled=").Append(p.IsPlayerControlled ? "✓" : "✗").Append('\n');
                            try
                            {
                                sb.Append("  draft组件=").Append(p.drafter == null ? "无✗" : "有✓")
                                  .Append(p.drafter != null && p.drafter.Drafted ? "(已征召)" : "");
                            }
                            catch { }
                            try
                            {
                                sb.Append("  workSettings=").Append(p.workSettings == null ? "无✗" : "有✓")
                                  .Append("  skills=").Append(p.skills == null ? "无✗" : "有✓").Append('\n');
                            }
                            catch { sb.Append('\n'); }
                            try
                            {
                                var bar = Find.ColonistBar.GetColonistsInOrder();
                                sb.Append("  在殖民者栏=").Append(bar != null && bar.Contains(p) ? "是✓" : "否✗");
                            }
                            catch { }
                            try
                            {
                                bool sel = false;
                                Find.Selector.Select(p, false, false);
                                sel = Find.Selector.IsSelected(p);
                                if (sel) Find.Selector.Deselect(p);
                                sb.Append("  可被选中=").Append(sel ? "是✓" : "否✗");
                            }
                            catch (Exception ex) { sb.Append("  可被选中=异常:").Append(ex.GetType().Name); }
                            sb.Append('\n');
                            try
                            {
                                sb.Append("  任务=").Append(JobLabel(p))
                                  .Append("  心智=").Append(p.MentalStateDef != null ? p.MentalStateDef.defName : "无")
                                  .Append('\n');
                            }
                            catch { }
                        }
                        catch (Exception e)
                        {
                            sb.Append("  !! 单台审计异常：").Append(e.Message).Append('\n');
                        }
                    }
                }
            }
            catch (Exception e) { sb.Append("!! 审计异常：").Append(e.Message).Append('\n'); }
            sb.Append("=== 共 ").Append(total).Append(" 台机械 ===\n");

            // 补充：替换出来的沃芬殖民者体检（它们不是机械，上面的循环扫不到）
            try
            {
                int col = 0;
                foreach (Map m in Find.Maps)
                    foreach (Pawn q in m.mapPawns.AllPawnsSpawned)
                    {
                        if (q.kindDef == null || q.kindDef.defName != MechColonistUtil.ColonistKindDefName) continue;
                        col++;
                        sb.Append("+++ ").Append(q.LabelShort)
                          .Append(" IsColonist=").Append(q.IsColonist ? "✓" : "✗")
                          .Append(" IsFreeColonist=").Append(q.IsFreeColonist ? "✓" : "✗")
                          .Append(" IsPlayerControlled=").Append(q.IsPlayerControlled ? "✓" : "✗");
                        try { sb.Append(" drafter=").Append(q.drafter != null ? "✓" : "✗"); } catch { }
                        try { sb.Append(" work=").Append(q.workSettings != null ? "✓" : "✗"); } catch { }
                        try { sb.Append(" skills=").Append(q.skills != null ? "✓" : "✗"); } catch { }
                        try
                        {
                            var bar = Find.ColonistBar.GetColonistsInOrder();
                            sb.Append(" 殖民者栏=").Append(bar != null && bar.Contains(q) ? "✓" : "✗");
                        }
                        catch { }
                        sb.Append('\n');
                    }
                sb.Append("=== 共 ").Append(col).Append(" 名替换出的沃芬殖民者 ===\n");
            }
            catch { }
            try
            {
                File.WriteAllText(AuditResultPath, sb.ToString(), Encoding.UTF8);
                Log.Message("[PannyMechColonist] 审计完成，共 " + total + " 台 → PannyTrainer_MechAuditResult.txt");
            }
            catch (Exception e) { Log.Warning("[PannyMechColonist] 写审计失败：" + e.Message); }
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
        // ⚠ 这里所有 [DebugAction] 方法都必须是「void + 无参数」。
        // 千万不要写返回 IEnumerable<DebugActionNode> 的子菜单：本整合包里
        // DevInYourLanguage 会 transpile LudeonTK.DebugTabMenu_Actions.GenerateCacheForMethod，
        // 返回 IEnumerable 的方法会走 System.Delegate.CreateDelegate 分支，
        // 在该改写后签名对不上，直接抛
        //   ArgumentException: Cannot bind to the target method because its signature
        //   is not compatible with that of the delegate type.
        // 而 BuildTab 是一次性构建：一抛异常整张「动作」标签页就不会被登记，
        // 之后点调试按钮就是 KeyNotFoundException: 'Actions' —— 菜单彻底打不开。
        // （已实测踩过，见调研_机械体转殖民者_2026-12-12.md 第九节）

        [DebugAction("Pawns", "全图机械体转殖民者")]
        public static void ConvertAllMechs()
        {
            Map map = Find.CurrentMap;
            if (map == null) { Log.Warning("[PannyMechColonist] 无当前地图"); return; }
            var tmp = new List<Pawn>();
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
                if (MechColonistUtil.IsMech(p) && !MechColonistUtil.IsMarked(p)) tmp.Add(p);
            int n = 0, f = 0, skipped = 0;
            var done = new List<Pawn>();
            foreach (Pawn p in tmp)
            {
                // 只转沃芬（用户需求）；别家 mod 的机械不碰——实测会引发思想系统灾难
                if (!MechColonistUtil.IsConvertAllowedRace(p)) { skipped++; continue; }
                // 保留机械外观与战力：只转阵营+打标记，绝不改 RaceProps（B117）
                string r;
                if (MechColonistUtil.Convert(p, out r)) { n++; done.Add(p); }
                else { f++; Log.Warning("[PannyMechColonist] 转化失败 " + p.LabelShort + "：" + r); }
            }
            // 关键：编入机械师控制组，才能拿到征召/工作模式/战斗模式 UI
            Pawn mec = MechColonistUtil.EnsurePlayerMechanitor();
            int asg = MechColonistUtil.AssignMechsToMechanitor(mec, done);
            Log.Message("[PannyMechColonist] 全图转化：成功 " + n + " 台，失败 " + f +
                "，跳过非沃芬机械 " + skipped + " 台；编入控制组 " + asg +
                " 台（机械师=" + (mec != null ? mec.LabelShort : "无") + "）。");
            Messages.Message("潘妮：已把 " + n + " 台沃芬机械转为友军并编入控制组" +
                (mec != null ? "（机械师：" + mec.LabelShort + "）" : "") +
                (skipped > 0 ? "；另有 " + skipped + " 台其它种族机械未处理" : "") + "。",
                MessageTypeDefOf.TaskCompletion, false);
        }

        [DebugAction("Pawns", "选中机械体转殖民者")]
        public static void ConvertSelected()
        {
            var sel = Find.Selector.SelectedObjects;
            var tmp = new List<object>(sel.Count);
            for (int i = 0; i < sel.Count; i++) tmp.Add(sel[i]);
            int n = 0, f = 0, skipped = 0;
            var done = new List<Pawn>();
            foreach (object o in tmp)
            {
                Pawn p = o as Pawn;
                if (p == null || !MechColonistUtil.IsMech(p)) continue;
                if (!MechColonistUtil.IsConvertAllowedRace(p))
                {
                    skipped++;
                    Log.Warning("[PannyMechColonist] 跳过非沃芬机械：" + p.LabelShort +
                        "（" + p.def.defName + "）");
                    continue;
                }
                string r;
                if (MechColonistUtil.Convert(p, out r)) { n++; done.Add(p); }
                else { f++; Log.Warning("[PannyMechColonist] 转化失败 " + p.LabelShort + "：" + r); }
            }
            Pawn mec2 = MechColonistUtil.EnsurePlayerMechanitor();
            int asg2 = MechColonistUtil.AssignMechsToMechanitor(mec2, done);
            Log.Message("[PannyMechColonist] 选中转化：成功 " + n + " 台，失败 " + f +
                "，跳过 " + skipped + " 台；编入控制组 " + asg2 + " 台。");
        }

        // 按种类生成并转化。退化成若干个「void 无参」扁平条目，
        // 不再用 IEnumerable<DebugActionNode> 子菜单（会破坏整张调试菜单，见文件上方注释）。
        static void SpawnKindConverted(string kindDefName)
        {
            try
            {
                PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamedSilentFail(kindDefName);
                if (kind == null)
                {
                    // 退路：按前缀找第一个机械 kind，避免版本差异导致条目失效
                    foreach (PawnKindDef k in DefDatabase<PawnKindDef>.AllDefsListForReading)
                    {
                        if (k.race == null || k.race.race == null || !k.race.race.IsMechanoid) continue;
                        if (k.defName.StartsWith("Wolfein_Mechanoid")) { kind = k; break; }
                    }
                }
                if (kind == null) { Log.Warning("[PannyMechColonist] 找不到 " + kindDefName); return; }
                SpawnOne(kind);
            }
            catch (Exception e)
            {
                Log.Warning("[PannyMechColonist] 生成 " + kindDefName + " 失败：" + e.Message);
            }
        }

        [DebugAction("Pawns", "生成沃芬民用机械殖民者")]
        public static void SpawnWolfeinCivil() { SpawnKindConverted("Wolfein_Mechanoid_CivilBase"); }

        [DebugAction("Pawns", "生成沃芬无人机殖民者")]
        public static void SpawnWolfeinDrone() { SpawnKindConverted("Wolfein_Mechanoid_DroneArmed"); }

        [DebugAction("Pawns", "生成沃芬军用机械殖民者")]
        public static void SpawnWolfeinMilitary() { SpawnKindConverted("Wolfein_Mechanoid_MilitaryA"); }

        [DebugAction("Pawns", "生成机械殖民者（任选一台机械）")]
        public static void SpawnAnyMech()
        {
            try
            {
                foreach (PawnKindDef k in DefDatabase<PawnKindDef>.AllDefsListForReading)
                {
                    if (k.race == null || k.race.race == null || !k.race.race.IsMechanoid) continue;
                    SpawnOne(k);
                    return;
                }
                Log.Warning("[PannyMechColonist] 没有任何机械 PawnKindDef。");
            }
            catch (Exception e) { Log.Warning("[PannyMechColonist] 生成失败：" + e.Message); }
        }

        static void SpawnOne(PawnKindDef kind)
        {
            string r;
            Pawn p = SpawnAndConvert(kind, out r, false);
            if (p != null)
                Log.Message("[PannyMechColonist] 已生成并转化机械殖民者：" +
                    (p.Name != null ? p.Name.ToString() : p.Label) + "（" + kind.defName + "）");
            else
                Log.Warning("[PannyMechColonist] 生成/转化失败：" + r);
        }

        /// 生成一台机械并立即转化。
        /// forcePlayerFaction=false 时按 PawnKind 默认派系生成（= 沃芬敌对，真实场景）。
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
                if (!GenPlace.TryPlaceThing(p, UI.MouseCell(), map, ThingPlaceMode.Near))
                    GenPlace.TryPlaceThing(p, map.Center, map, ThingPlaceMode.Near);
                string r;
                if (!MechColonistUtil.Convert(p, out r)) { reason = r; return null; }
                return p;
            }
            catch (Exception e)
            {
                reason = e.GetType().Name + ": " + e.Message;
                return null;
            }
        }
    }
}