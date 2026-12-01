using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace PannyTrainer
{
    [StaticConstructorOnStartup]
    public static class HealBoot
    {
        static HealBoot()
        {
            var h = new Harmony("panny.trainer");
            h.Patch(AccessTools.Method(typeof(Game), "FinalizeInit"),
                postfix: new HarmonyMethod(typeof(HealBoot), nameof(AddComponent)));
            // 项目约定：补丁一律手动注册，不使用 [HarmonyPatch] 特性 + PatchAll。
            // 原因见交接包 §6 B2：两种方式混用必然重复注册；且 PatchAll 一处失败会连累后续全部静默失效。
            Log.Message("[PannyTrainer] 主窗口补丁注册完成。");
        }
        private static void AddComponent(Game __instance)
        {
            if (!__instance.components.OfType<HealComponent>().Any())
                __instance.components.Add(new HealComponent(__instance));
        }
    }

    public class HealComponent : GameComponent
    {
        public HealComponent(Game g) { }

        public override void GameComponentUpdate()
        {
            var kb = DefDatabase<KeyBindingDef>.GetNamed("Panny_HealAll", false);
            if (kb == null || !kb.JustPressed) return;
            try
            {
                Find.WindowStack.Add(new Dialog_HealScope());
            }
            catch (Exception e)
            {
                Log.Error("[PannyTrainer] 打开恢复窗口失败: " + e);
            }
        }
    }

    public static class HealUtil
    {
        public static bool Usable(Pawn p)
        {
            return p != null && !p.Dead && p.health != null && p.needs != null;
        }

        public static List<Pawn> Selected()
        {
            var r = new List<Pawn>();
            try
            {
                if (Find.Selector != null)
                    foreach (object o in Find.Selector.SelectedObjects)
                        if (o is Pawn p && Usable(p)) r.Add(p);
            }
            catch { }
            return r;
        }

        // 阵营判定（不看生死状态）：殖民者、囚犯、奴隶、属于玩家的动物
        public static bool BelongsToPlayer(Pawn p)
        {
            if (p == null) return false;
            if (p.IsColonistPlayerControlled) return true;
            if (p.IsPrisonerOfColony || p.IsSlaveOfColony) return true;
            if (p.RaceProps != null && p.RaceProps.Animal && p.Faction == Faction.OfPlayer) return true;
            return false;
        }

        public static bool IsOurs(Pawn p)
        {
            return Usable(p) && BelongsToPlayer(p);
        }

        public static List<Pawn> OurPawns(Func<Map, IEnumerable<Pawn>> source)
        {
            var r = new List<Pawn>();
            try
            {
                foreach (Map m in Find.Maps)
                    foreach (Pawn p in source(m))
                        if (IsOurs(p)) r.Add(p);
            }
            catch { }
            return r;
        }

        public static List<Pawn> ColonistsAllMaps() { return OurPawns(m => m.mapPawns.AllPawnsSpawned); }

        public static List<Pawn> ColonistsCurrentMap()
        {
            var r = new List<Pawn>();
            try
            {
                Map m = Find.CurrentMap;
                if (m == null) return r;
                foreach (Pawn p in m.mapPawns.AllPawnsSpawned)
                    if (IsOurs(p)) r.Add(p);
            }
            catch { }
            return r;
        }

        public static List<Pawn> DeadOurs()
        {
            var r = new List<Pawn>();
            var seen = new HashSet<Pawn>();
            try
            {
                // 只查尸体分组，不遍历地图上全部物体（后者在成熟存档里是几万条）
                foreach (Map m in Find.Maps)
                    foreach (Thing t in m.listerThings.ThingsInGroup(ThingRequestGroup.Corpse))
                        if (t is Corpse c && c.InnerPawn != null && BelongsToPlayer(c.InnerPawn) && seen.Add(c.InnerPawn))
                            r.Add(c.InnerPawn);
            }
            catch { }
            try
            {
                if (Find.WorldPawns != null)
                    foreach (Pawn p in Find.WorldPawns.AllPawnsDead)
                        if (BelongsToPlayer(p) && seen.Add(p)) r.Add(p);
            }
            catch { }
            return r;
        }

        public static int Revive(List<Pawn> dead)
        {
            int ok = 0;
            foreach (Pawn p in dead)
            {
                try
                {
                    ResurrectionUtility.TryResurrect(p);
                    if (!p.Dead)
                    {
                        ok++;
                        // 尸体已不在地图（只剩 WorldPawns 记录）时可能没有落点，明确告知而不是静默
                        if (!p.Spawned && p.Map == null)
                            Log.Warning("[PannyTrainer] " + (p.LabelShort ?? "?") + " 已复活但未出现在地图上（原尸体可能已消失）");
                        Heal(new List<Pawn> { p });
                    }
                }
                catch (Exception e)
                {
                    Log.Warning("[PannyTrainer] 复活 " + (p.LabelShort ?? "?") + " 失败: " + e.Message);
                }
            }
            return ok;
        }

        // 选中尸体（或已死亡单位），不限阵营
        public static List<Pawn> DeadSelected()
        {
            var r = new List<Pawn>();
            var seen = new HashSet<Pawn>();
            try
            {
                if (Find.Selector != null)
                    foreach (object o in Find.Selector.SelectedObjects)
                    {
                        Pawn p = null;
                        if (o is Corpse c) p = c.InnerPawn;
                        else if (o is Pawn pp && pp.Dead) p = pp;
                        if (p != null && p.Dead && seen.Add(p)) r.Add(p);
                    }
            }
            catch { }
            return r;
        }

        // 非我方单位复活后自动打晕（否则敌人会立刻站起来开打，无法逮捕）
        public static void DownOutsiders(List<Pawn> list)
        {
            foreach (Pawn p in list)
            {
                try
                {
                    if (p == null || p.Dead || p.Downed) continue;
                    if (BelongsToPlayer(p)) continue;
                    HealthUtility.DamageUntilDowned(p);
                    Log.Message("[PannyTrainer] 已打晕非我方单位 " + (p.LabelShort ?? "?") + "（可逮捕）");
                }
                catch (Exception e)
                {
                    Log.Warning("[PannyTrainer] 打晕失败: " + e.Message);
                }
            }
        }

        public static void Heal(List<Pawn> list)
        {
            int colonists = 0, prisoners = 0, animals = 0, others = 0, events = 0;
            foreach (Pawn p in list)
            {
                try
                {
                    var hs = p.health.hediffSet;
                    foreach (Hediff h in hs.hediffs.ToList())
                    {
                        if (h == null) continue;
                        // 只清"伤病"，保留"资产"：这三类是玩家花资源换来的，删了不可逆
                        if (h is Hediff_Pregnant) continue;   // 怀孕
                        if (h is Hediff_Implant) continue;    // 仿生体/植入物
                        if (h is Hediff_Psylink) continue;    // 灵能等级（等级存在 hediff 上）
                        p.health.RemoveHediff(h);
                        events++;
                    }
                    foreach (Hediff_MissingPart miss in hs.GetMissingPartsCommonAncestors().ToList())
                    {
                        p.health.RestorePart(miss.Part, null, false);
                        events++;
                    }
                    foreach (Need n in p.needs.AllNeeds)
                        if (n != null) n.CurLevel = n.MaxLevel;

                    if (p.IsColonistPlayerControlled) colonists++;
                    else if (p.IsPrisonerOfColony || p.IsSlaveOfColony) prisoners++;
                    else if (p.RaceProps != null && p.RaceProps.Animal) animals++;
                    else others++;
                }
                catch (Exception e)
                {
                    Log.Warning("[PannyTrainer] 恢复 " + (p.LabelShort ?? "?") + " 时出错: " + e.Message);
                }
            }
            string msg = "PannyTrainer：已恢复 殖民者 " + colonists + " / 囚犯奴隶 " + prisoners + " / 动物 " + animals;
            if (others > 0) msg += " / 其他 " + others;
            msg += "；处理健康条目 " + events + " 条。";
            Messages.Message(msg, MessageTypeDefOf.PositiveEvent, false);
        }
    }

    public class Dialog_HealScope : Window
    {
        public Dialog_HealScope()
        {
            doCloseX = true;
            absorbInputAroundWindow = true;
            closeOnClickedOutside = true;
        }

        public override Vector2 InitialSize => new Vector2(470f, 590f);

        // 窗口内容每帧都要重算（本引擎每帧送 Layout + Repaint）。
        // 全图扫描与反射不能每帧做，缓存 15 tick（约 0.25 秒）；暂停时 tick 不前进，正好不浪费。
        int _cacheTick = int.MinValue;
        List<Pawn> _dead;
        List<Pawn> _selDead;
        int _fTotal, _fNeed;

        void RefreshCache()
        {
            bool hasTick = Find.TickManager != null;
            int now = hasTick ? Find.TickManager.TicksGame : 0;
            if (_dead != null && hasTick && now - _cacheTick < 15) return;
            if (_dead != null && !hasTick) return;
            _cacheTick = now;
            _dead = HealUtil.DeadOurs();
            _selDead = HealUtil.DeadSelected();
            FuelUtil.Count(out _fTotal, out _fNeed);
        }

        public override void DoWindowContents(Rect inRect)
        {
            var l = new Listing_Standard();
            l.Begin(inRect);
            Text.Font = GameFont.Medium;
            l.Label("恢复范围");
            Text.Font = GameFont.Small;
            l.Gap(8f);

            var sel = HealUtil.Selected();
            var all = HealUtil.ColonistsAllMaps();
            var cur = HealUtil.ColonistsCurrentMap();
            RefreshCache();

            if (l.ButtonText("仅选中的单位（" + sel.Count + "）"))
            {
                if (sel.Count == 0) Messages.Message("没有选中任何可用单位。", MessageTypeDefOf.RejectInput, false);
                else { HealUtil.Heal(sel); Close(); }
                return;
            }
            if (l.ButtonText("全部我方单位·所有地图（" + all.Count + "）"))
            {
                HealUtil.Heal(all); Close(); return;
            }
            if (l.ButtonText("我方单位·当前地图（" + cur.Count + "）"))
            {
                HealUtil.Heal(cur); Close(); return;
            }
            l.Gap(8f);
            var dead = _dead;
            if (dead.Count > 0)
            {
                if (l.ButtonText("复活我方阵亡单位（" + dead.Count + "）"))
                {
                    int n = HealUtil.Revive(dead);
                    Messages.Message("PannyTrainer：已复活 " + n + " 名单位。", MessageTypeDefOf.PositiveEvent, false);
                    Close();
                    return;
                }
            }
            else
            {
                l.Label("  没有阵亡的我方单位。");
            }
            l.Gap(8f);
            var selDead = _selDead;
            if (selDead.Count > 0)
            {
                if (l.ButtonText("复活选中的对象（" + selDead.Count + "）"))
                {
                    int n = HealUtil.Revive(selDead);
                    HealUtil.DownOutsiders(selDead);
                    Messages.Message("PannyTrainer：已复活 " + n + " 名单位。非我方单位已自动打晕，可直接逮捕。",
                        MessageTypeDefOf.PositiveEvent, false);
                    Close();
                    return;
                }
            }
            else
            {
                l.Label("  提示：先点击选中一具尸体，再打开本面板，可复活任意单位（含敌人）。");
            }
            l.Gap(8f);
            int fTotal = _fTotal, fNeed = _fNeed;
            if (l.ButtonText("加满我方载具燃料（未满 " + fNeed + " / 共 " + fTotal + "）"))
            {
                int n = FuelUtil.FillAll();
                Messages.Message("PannyTrainer：已加满 " + n + " 个燃料组件。", MessageTypeDefOf.PositiveEvent, false);
                Close();
                return;
            }
            l.Gap(6f);
            if (l.ButtonText("白天光照：" + (VisualDaylight.Enabled ? "开（点此关闭）" : "关（点此开启）")))
            {
                VisualDaylight.Toggle();
            }
            l.Gap(6f);
            if (l.ButtonText("写入诊断日志"))
            {
                Log.Message(FuelUtil.DiagnosticLine());
                Log.Message(FuelUtil.DumpSelected());
                Log.Message(FuelUtil.ListAll());
                Messages.Message("PannyTrainer：诊断信息已写入 Player.log", MessageTypeDefOf.TaskCompletion, false);
            }
            l.Gap(10f);
            if (l.ButtonText("取消")) Close();
            l.Gap(6f);
            Text.Font = GameFont.Tiny;
            l.Label("范围说明：我方 = 殖民者、囚犯、奴隶、以及属于你的动物。不包含野生动物、访客与敌对单位。");
            l.End();
            Text.Font = GameFont.Small;
        }
    }
}
