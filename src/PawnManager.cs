using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace PannyTrainer
{
    // 人员管理页：一张页面里管理当前地图所有单位（我方 / 奴隶 / 囚犯 / 客人 / 动物 / 敌人 / 尸体），
    // 行内直接操作，不用关窗口再开别的界面。我方置顶。
    public static class PawnManager
    {
        public enum Kind { Ours, Slave, Prisoner, Guest, Animal, Enemy, Corpse }

        static readonly string[] KindNames =
        {
            "我方人员", "奴隶", "囚犯", "客人/中立", "动物", "敌人", "尸体（我方）"
        };

        public class Entry
        {
            public Pawn pawn;
            public Corpse corpse;   // 非空 = 这是尸体行
            public Kind kind;
        }

        static List<Entry> _entries;
        static int _cacheTick = int.MinValue;
        static string _search = "";
        static int _filter;                                   // 0 全部 1 我方 2 敌人
        static readonly HashSet<int> _collapsed = new HashSet<int>();
        static readonly HashSet<int> _expanded = new HashSet<int>();

        // ================= 数据 =================

        static Kind Classify(Pawn p)
        {
            if (p.IsColonistPlayerControlled) return Kind.Ours;
            if (p.Faction == Faction.OfPlayer) return Kind.Ours;          // 玩家机甲、玩家动物
            if (p.IsSlaveOfColony) return Kind.Slave;
            if (p.IsPrisonerOfColony) return Kind.Prisoner;

            Faction fac = p.HostFaction ?? p.Faction;
            if (fac != null && fac != Faction.OfPlayer)
            {
                if (fac.RelationKindWith(Faction.OfPlayer) == FactionRelationKind.Hostile)
                    return Kind.Enemy;
                return Kind.Guest;
            }
            if (p.RaceProps != null && p.RaceProps.Animal) return Kind.Animal;
            if (fac != null && fac.RelationKindWith(Faction.OfPlayer) == FactionRelationKind.Hostile)
                return Kind.Enemy;
            return Kind.Guest;
        }

        static void BuildCache()
        {
            Map map = Find.CurrentMap;
            if (map == null) { _entries = new List<Entry>(); return; }

            var list = new List<Entry>();
            try
            {
                foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
                {
                    if (p == null || p.Dead) continue;
                    list.Add(new Entry { pawn = p, kind = Classify(p) });
                }
                foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse))
                {
                    Corpse c = t as Corpse;
                    if (c == null || c.InnerPawn == null) continue;
                    list.Add(new Entry { pawn = c.InnerPawn, corpse = c, kind = Kind.Corpse });
                }
            }
            catch (Exception e)
            {
                Log.WarningOnce("[PannyTrainer] 人员列表构建失败: " + e.Message, 0x5A17C7);
            }

            list.Sort((a, b) =>
            {
                if (a.kind != b.kind) return ((int)a.kind).CompareTo((int)b.kind);
                return string.Compare(NameOf(a.pawn), NameOf(b.pawn), StringComparison.Ordinal);
            });
            _entries = list;
        }

        static string NameOf(Pawn p)
        {
            if (p == null) return "?";
            return p.LabelShort ?? p.LabelNoCount ?? p.Label ?? "?";
        }

        static bool PassesFilter(Entry e)
        {
            if (_filter == 1 && e.kind != Kind.Ours && e.kind != Kind.Slave && e.kind != Kind.Prisoner && e.kind != Kind.Corpse)
                return false;
            if (_filter == 2 && e.kind != Kind.Enemy) return false;
            if (!string.IsNullOrEmpty(_search))
            {
                string n = NameOf(e.pawn);
                if (n.IndexOf(_search, StringComparison.OrdinalIgnoreCase) < 0) return false;
            }
            return true;
        }

        // ================= 绘制 =================

        public static void Draw(Rect inRect)
        {
            // 缓存：每 30 tick 重建一次（列表不长，0.5 秒刷新足够）
            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            if (_entries == null || now - _cacheTick >= 30)
            {
                _cacheTick = now;
                BuildCache();
            }

            float y = inRect.y;

            // ---- 第一行：搜索 + 筛选 + 计数
            _search = Widgets.TextField(new Rect(inRect.x, y, 240f, 24f), _search);
            float bx = inRect.x + 248f;
            if (Widgets.ButtonText(new Rect(bx, y, 64f, 24f), _filter == 0 ? "全部" : "全部"))
                _filter = 0;
            if (Widgets.ButtonText(new Rect(bx + 68f, y, 64f, 24f), "我方")) _filter = 1;
            if (Widgets.ButtonText(new Rect(bx + 136f, y, 64f, 24f), "敌人")) _filter = 2;

            int shown = 0;
            foreach (Entry e in _entries) if (PassesFilter(e)) shown++;
            Widgets.Label(new Rect(bx + 210f, y + 4f, 200f, 24f), "显示 " + shown + " / 共 " + _entries.Count);

            // ---- 第二行：批量操作
            y += 28f;
            if (Widgets.ButtonText(new Rect(inRect.x, y, 110f, 24f), "全图治疗我方"))
            {
                int n = HealUtil.Heal(HealUtil.ColonistsCurrentMap());
                Messages.Message("PannyTrainer：已治疗 " + n + " 名我方单位。", MessageTypeDefOf.PositiveEvent, false);
            }
            if (Widgets.ButtonText(new Rect(inRect.x + 116f, y, 110f, 24f), "全图复活我方"))
            {
                var dead = new List<Pawn>();
                foreach (Entry e in _entries) if (e.kind == Kind.Corpse) dead.Add(e.pawn);
                int n = HealUtil.Revive(dead);
                Messages.Message("PannyTrainer：已复活 " + n + " 名单位。", MessageTypeDefOf.PositiveEvent, false);
                _cacheTick = int.MinValue;
            }
            if (Widgets.ButtonText(new Rect(inRect.x + 232f, y, 110f, 24f), "全图补弹"))
            {
                int a = AmmoUtil.Fill();
                int b = AmmoUtil.FillTurretFuel();
                Messages.Message(string.Format("PannyTrainer：已补弹 —— 弹匣 {0} 个，炮塔 {1} 座。", a, b),
                    MessageTypeDefOf.PositiveEvent, false);
            }
            if (Widgets.ButtonText(new Rect(inRect.x + 348f, y, 80f, 24f), "刷新"))
                _cacheTick = int.MinValue;

            // ---- 列表
            var listRect = new Rect(inRect.x, y + 30f, inRect.width, inRect.height - 30f);
            var l = new Listing_Standard();
            l.Begin(listRect);

            for (int k = 0; k < KindNames.Length; k++)
            {
                Kind kind = (Kind)k;
                var group = new List<Entry>();
                foreach (Entry e in _entries) if (e.kind == kind && PassesFilter(e)) group.Add(e);
                if (group.Count == 0) continue;

                bool collapsed = _collapsed.Contains((int)kind);
                l.CheckoutMiddleRow(26f);
                var hr = l.MiddleRect;
                if (Widgets.ButtonText(new Rect(hr.x, hr.y, 20f, 24f), collapsed ? "▶" : "▼"))
                {
                    if (collapsed) _collapsed.Remove((int)kind); else _collapsed.Add((int)kind);
                }
                Widgets.Label(new Rect(hr.x + 24f, hr.y + 3f, 300f, 22f), KindNames[k] + "（" + group.Count + "）");
                if (collapsed) continue;

                foreach (Entry e in group) DrawRow(l, e);
            }
            l.End();
        }

        static void DrawRow(Listing_Standard l, Entry e)
        {
            Pawn p = e.pawn;
            bool expanded = _expanded.Contains(p.thingIDNumber);

            l.CheckoutMiddleRow(28f);
            var r = l.MiddleRect;
            float right = r.xMax;

            // ---- 行内按钮（从右往左排）
            const float bw = 34f, bh = 22f;
            float by = r.y + 3f;

            if (e.corpse != null)
            {
                right -= bw;
                if (Widgets.ButtonText(new Rect(right, by, bw, bh), "复活"))
                {
                    int n = HealUtil.Revive(new List<Pawn> { p });
                    Messages.Message(n > 0 ? "PannyTrainer：已复活 " + NameOf(p) + "。"
                                         : "PannyTrainer：复活失败（尸体可能已消失）。",
                        n > 0 ? MessageTypeDefOf.PositiveEvent : MessageTypeDefOf.RejectInput, false);
                    _cacheTick = int.MinValue;
                }
            }
            else
            {
                right -= bw;
                if (Widgets.ButtonText(new Rect(right, by, bw, bh), "选"))
                {
                    if (Find.Selector != null) Find.Selector.Select(p);
                }

                right -= bw;
                if (Widgets.ButtonText(new Rect(right, by, bw, bh), "治"))
                {
                    HealUtil.Heal(new List<Pawn> { p });
                    Messages.Message("PannyTrainer：已治疗 " + NameOf(p) + "。", MessageTypeDefOf.PositiveEvent, false);
                }

                right -= bw;
                if (Widgets.ButtonText(new Rect(right, by, bw, bh), "弹"))
                {
                    int n = AmmoUtil.FillPawn(p);
                    Messages.Message(n > 0 ? "PannyTrainer：已为 " + NameOf(p) + " 补弹。"
                                           : "PannyTrainer：" + NameOf(p) + " 没有需要补弹的武器。",
                        n > 0 ? MessageTypeDefOf.PositiveEvent : MessageTypeDefOf.RejectInput, false);
                }

                right -= bw;
                if (Widgets.ButtonText(new Rect(right, by, bw, bh), "队"))
                {
                    TryRecruit(p);
                }

                right -= bw;
                if (Widgets.ButtonText(new Rect(right, by, bw, bh), "传"))
                {
                    TeleportToMouse(p);
                }
            }

            right -= bw;
            if (Widgets.ButtonText(new Rect(right, by, bw, bh), expanded ? "▲" : "▼"))
            {
                if (expanded) _expanded.Remove(p.thingIDNumber); else _expanded.Add(p.thingIDNumber);
            }

            // ---- 左侧：名字 + 摘要
            float nameW = 220f;
            if (Widgets.ButtonText(new Rect(r.x, by, nameW, bh), NameOf(p)))
            {
                if (Find.Selector != null) Find.Selector.Select(p);
            }

            string info = Describe(p, e);
            Widgets.Label(new Rect(r.x + nameW + 6f, by, right - r.x - nameW - 10f, bh), info);

            // ---- 展开：装备清单
            if (expanded && e.corpse == null) DrawEquipment(l, p);
        }

        static string Describe(Pawn p, Entry e)
        {
            if (e.corpse != null) return "尸体 · " + (p.LabelShort ?? "");

            string who;
            switch (e.kind)
            {
                case Kind.Ours: who = "我方"; break;
                case Kind.Slave: who = "奴隶"; break;
                case Kind.Prisoner: who = "囚犯"; break;
                case Kind.Enemy: who = "敌人"; break;
                case Kind.Animal: who = "动物"; break;
                default: who = (p.HostFaction != null ? p.HostFaction.Label : "中立"); break;
            }

            string state = "";
            try
            {
                if (p.Downed) state = "倒地";
                else if (p.health != null && p.health.hediffSet != null)
                {
                    int inj = 0;
                    foreach (Hediff h in p.health.hediffSet.hediffs)
                        if (h is Hediff_Injury) inj++;
                    if (inj > 0) state = inj + " 处伤";
                }
            }
            catch { }

            return who + (state.Length > 0 ? " · " + state : "");
        }

        static void DrawEquipment(Listing_Standard l, Pawn p)
        {
            l.CheckoutMiddleRow(54f);
            var r = l.MiddleRect;
            float y = r.y + 2f;
            string line1 = "武器：无", line2 = "护甲：无", line3 = "衣物：无";

            try
            {
                if (p.equipment != null && p.equipment.Primary != null)
                {
                    ThingWithComps gun = p.equipment.Primary;
                    line1 = "武器：" + (gun.LabelShort ?? gun.def.Label);
                    int n = AmmoUtil.FillPawn(p);
                    if (n > 0) line1 += "（已补弹）";
                }
                if (p.apparel != null && p.apparel.WornApparel != null && p.apparel.WornApparel.Count > 0)
                {
                    var names = new List<string>();
                    foreach (ThingWithComps a in p.apparel.WornApparel)
                        if (a != null) names.Add(a.LabelShort ?? a.def.Label);
                    line2 = "护甲/衣物：" + string.Join("、", names.ToArray());
                }
            }
            catch { }

            Widgets.Label(new Rect(r.x + 18f, y, r.width - 20f, 16f), line1);
            Widgets.Label(new Rect(r.x + 18f, y + 17f, r.width - 20f, 16f), line2);
            Widgets.Label(new Rect(r.x + 18f, y + 34f, r.width - 20f, 16f), line3);
        }

        // ================= 动作 =================

        static void TryRecruit(Pawn p)
        {
            try
            {
                if (p.Faction == Faction.OfPlayer)
                {
                    Messages.Message("PannyTrainer：" + NameOf(p) + " 已经是我方了。", MessageTypeDefOf.RejectInput, false);
                    return;
                }
                p.SetFaction(Faction.OfPlayer);
                Messages.Message("PannyTrainer：" + NameOf(p) + " 已加入我方。", MessageTypeDefOf.PositiveEvent, false);
                _cacheTick = int.MinValue;
            }
            catch (Exception e)
            {
                Messages.Message("PannyTrainer：入队失败（" + e.Message + "）", MessageTypeDefOf.RejectInput, false);
            }
        }

        static void TeleportToMouse(Pawn p)
        {
            try
            {
                Map map = Find.CurrentMap;
                if (map == null) return;
                Cell cell = UI.MouseCell();
                if (!map.ThingsInCell(cell).Empty())
                {
                    Messages.Message("PannyTrainer：目标格上有东西，换个空地。", MessageTypeDefOf.RejectInput, false);
                    return;
                }
                p.Position = cell;
                p.Notify_Teleported();
                Messages.Message("PannyTrainer：" + NameOf(p) + " 已传送到鼠标处。", MessageTypeDefOf.PositiveEvent, false);
            }
            catch (Exception e)
            {
                Messages.Message("PannyTrainer：传送失败（" + e.Message + "）", MessageTypeDefOf.RejectInput, false);
            }
        }
    }
}
