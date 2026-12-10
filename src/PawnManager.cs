using System;
using System.Collections.Generic;
using System.Reflection;
using RimWorld;
using UnityEngine;
using Verse;

namespace PannyTrainer
{
    // 人员管理页：一张页面里管理当前地图所有单位（我方 / 奴隶 / 囚犯 / 客人 / 动物 / 敌人 / 尸体），
    // 行内直接操作，不用关窗口再开别的界面。我方置顶。
    //
    // 注意：这个移植版的 Listing_Standard 没有 CheckoutMiddleRow / MiddleRect，
    // 所以这里手动画滚动区，自己控制每一行的位置。
    public static class PawnManager
    {
        public enum Kind { Ours, Slave, Prisoner, Guest, Animal, Enemy, Corpse, CorpseOther }

        static readonly string[] KindNames =
        {
            "我方人员", "奴隶", "囚犯", "客人/中立", "动物", "敌人", "尸体（我方）", "尸体（敌方/中立）"
        };

        const float RowH = 28f;
        const float HeadH = 26f;
        const float EquipH = 54f;
        const float BtnW = 34f;
        const float BtnH = 22f;

        public class Entry
        {
            public Pawn pawn;
            public Corpse corpse;   // 非空 = 这是尸体行
            public Kind kind;
        }

        static List<Entry> _entries;
        static int _cacheTick = -99999;
        static string _search = "";
        static int _filter;                                   // 0 全部 1 我方 2 敌人
        static Vector2 _scroll;
        static readonly HashSet<int> _collapsed = new HashSet<int>();
        static readonly HashSet<int> _expanded = new HashSet<int>();

        // 招募后回看用：2 秒后再打一次状态，看是谁把囚犯标记写回去了
        static Pawn _watch;
        static int _watchTick;

        static void Watch(Pawn p, int now)
        {
            _watch = p;
            _watchTick = now + 120;
        }

        static void TickWatch()
        {
            if (_watch == null) return;
            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            if (now < _watchTick) return;

            Pawn p = _watch;
            _watch = null;
            try
            {
                Building_Bed bed = p.CurrentBed();
                Log.Message(string.Format(
                    "[PannyTrainer] 招募回看 {0}：派系 {1}，囚犯 {2}，奴隶 {3}，当前工作 {4}，床上 {5}，倒地 {6}",
                    NameOf(p),
                    p.Faction != null ? p.Faction.Name : "?",
                    p.IsPrisonerOfColony, p.IsSlaveOfColony,
                    p.CurJobDef != null ? p.CurJobDef.defName : "无",
                    bed != null ? (bed.ForPrisoners ? "囚犯床" : "普通床") : "否",
                    p.Downed));
            }
            catch (Exception e)
            {
                Log.Warning("[PannyTrainer] 回看失败: " + e.Message);
            }
        }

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
                    // 12-11 修 bug：旧版所有尸体都进 Kind.Corpse（组名却叫"我方"），
                    // 导致「全图复活我方」把敌人也复活。现按内层 pawn 的阵营分流两组。
                    Kind ck = HealUtil.BelongsToPlayer(c.InnerPawn) ? Kind.Corpse : Kind.CorpseOther;
                    list.Add(new Entry { pawn = c.InnerPawn, corpse = c, kind = ck });
                }
            }
            catch (Exception e)
            {
                Log.WarningOnce("[PannyTrainer] 人员列表构建失败: " + e.Message, 0x5A17C7);
            }

            list.Sort(CompareEntries);
            _entries = list;
        }

        // 排序比较器（不用 lambda：这个工程的编译器对语句体 lambda 解析有问题）
        static int CompareEntries(Entry a, Entry b)
        {
            if (a.kind != b.kind) return ((int)a.kind).CompareTo((int)b.kind);
            return string.Compare(NameOf(a.pawn), NameOf(b.pawn), StringComparison.Ordinal);
        }

        static string NameOf(Pawn p)
        {
            if (p == null) return "?";
            return p.LabelShort ?? p.LabelNoCount ?? p.Label ?? "?";
        }

        static string DefLabel(ThingDef def)
        {
            if (def == null) return "?";
            return def.label ?? def.defName;
        }

        static bool PassesFilter(Entry e)
        {
            // 我方页：我方/奴隶/囚犯/我方尸体（敌方尸体不混入——12-11 修复的核心）
            if (_filter == 1 && e.kind != Kind.Ours && e.kind != Kind.Slave
                          && e.kind != Kind.Prisoner && e.kind != Kind.Corpse) return false;
            // 敌人页：敌人 + 敌方/中立尸体
            if (_filter == 2 && e.kind != Kind.Enemy && e.kind != Kind.CorpseOther) return false;
            if (!string.IsNullOrEmpty(_search))
            {
                if (NameOf(e.pawn).IndexOf(_search, StringComparison.OrdinalIgnoreCase) < 0) return false;
            }
            return true;
        }

        // ================= 绘制 =================

        public static void Draw(Rect inRect)
        {
            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            TickWatch();
            if (_entries == null || now - _cacheTick >= 30)
            {
                _cacheTick = now;
                BuildCache();
            }

            float y = inRect.y;

            // ---- 第一行：搜索 + 筛选 + 计数
            _search = Widgets.TextField(new Rect(inRect.x, y, 240f, 24f), _search);
            float bx = inRect.x + 248f;
            if (Widgets.ButtonText(new Rect(bx, y, 64f, 24f), "全部")) _filter = 0;
            if (Widgets.ButtonText(new Rect(bx + 68f, y, 64f, 24f), "我方")) _filter = 1;
            if (Widgets.ButtonText(new Rect(bx + 136f, y, 64f, 24f), "敌人")) _filter = 2;

            int shown = 0;
            foreach (Entry e in _entries) if (PassesFilter(e)) shown++;
            Widgets.Label(new Rect(bx + 210f, y + 4f, 240f, 24f), "显示 " + shown + " / 共 " + _entries.Count);

            // ---- 第二行：批量操作
            y += 28f;
            if (Widgets.ButtonText(new Rect(inRect.x, y, 110f, 24f), "全图治疗我方"))
                HealUtil.Heal(HealUtil.ColonistsCurrentMap());

            if (Widgets.ButtonText(new Rect(inRect.x + 116f, y, 110f, 24f), "全图复活我方"))
            {
                var dead = new List<Pawn>();
                int skipped = 0;
                foreach (Entry e in _entries)
                {
                    if (e.kind == Kind.Corpse) dead.Add(e.pawn);
                    else if (e.kind == Kind.CorpseOther) skipped++;
                }
                int n = HealUtil.ReviveOursOnly(dead);
                Messages.Message("PannyTrainer：已复活 " + n + " 名我方单位。"
                    + (skipped > 0 ? "（跳过敌方/中立尸体 " + skipped + " 具）" : ""),
                    MessageTypeDefOf.PositiveEvent, false);
                Log.Message("[PannyTrainer] 全图复活我方：" + n + " 具复活，跳过敌方/中立尸体 " + skipped + " 具。");
                _cacheTick = -99999;
            }

            if (Widgets.ButtonText(new Rect(inRect.x + 232f, y, 110f, 24f), "全图补弹"))
            {
                int a = AmmoUtil.Fill();
                int b = AmmoUtil.FillTurretFuel();
                Messages.Message(string.Format("PannyTrainer：已补弹 —— 弹匣 {0} 个，炮塔 {1} 座。", a, b),
                    MessageTypeDefOf.PositiveEvent, false);
            }

            if (Widgets.ButtonText(new Rect(inRect.x + 348f, y, 80f, 24f), "刷新"))
                _cacheTick = -99999;

            if (Widgets.ButtonText(new Rect(inRect.x + 560f, y, 110f, 24f), "技能全满(20)"))
            {
                int pawns = 0, skills = 0;
                if (Find.CurrentMap != null)
                {
                    foreach (Pawn px in Find.CurrentMap.mapPawns.FreeColonistsSpawned)
                    {
                        if (px == null || px.skills == null) continue;
                        int n = MaxAllSkills(px);
                        if (n > 0) { pawns++; skills += n; }
                    }
                }
                Messages.Message(skills > 0
                    ? "PannyTrainer：已把 " + pawns + " 名殖民者的 " + skills + " 项技能升到 20。"
                    : "PannyTrainer：没有可提升的技能。",
                    skills > 0 ? MessageTypeDefOf.PositiveEvent : MessageTypeDefOf.RejectInput, false);
                Log.Message("[PannyTrainer] 技能全满：" + pawns + " 人 / " + skills + " 项。");
            }

            if (Widgets.ButtonText(new Rect(inRect.x + 434f, y, 120f, 24f), "修复装备异常(全图)"))
            {
                int fixedCount = 0;
                if (Find.CurrentMap != null)
                {
                    foreach (Pawn px in Find.CurrentMap.mapPawns.AllPawnsSpawned)
                        if (px != null && !px.Dead) fixedCount += StripBadEquipment(px);
                }
                Messages.Message(fixedCount > 0
                    ? "PannyTrainer：已从武器栏取出 " + fixedCount + " 件衣物类物品（放回地面）。"
                    : "PannyTrainer：没有发现卡进武器栏的衣物。",
                    fixedCount > 0 ? MessageTypeDefOf.PositiveEvent : MessageTypeDefOf.RejectInput, false);
            }

            // ---- 列表（手动画滚动区）
            var outer = new Rect(inRect.x, y + 30f, inRect.width, inRect.height - 30f);

            float contentH = 0f;
            for (int k = 0; k < KindNames.Length; k++)
            {
                int count = CountOf((Kind)k);
                if (count == 0) continue;
                contentH += HeadH;
                if (_collapsed.Contains((int)k)) continue;
                foreach (Entry e in Group((Kind)k))
                {
                    contentH += RowH;
                    if (e.corpse == null && _expanded.Contains(e.pawn.thingIDNumber)) contentH += EquipH;
                }
            }

            var view = new Rect(0f, 0f, outer.width - 40f, contentH);
            Widgets.BeginScrollView(outer, ref _scroll, view, true);
            _scroll.x = 0f;   // 只允许上下滚动，避免横向漂移把按钮挤出画面

            float cy = 0f;
            for (int k = 0; k < KindNames.Length; k++)
            {
                Kind kind = (Kind)k;
                var group = Group(kind);
                if (group.Count == 0) continue;

                bool collapsed = _collapsed.Contains((int)kind);
                if (Widgets.ButtonText(new Rect(view.x, cy, 20f, HeadH - 4f), collapsed ? "▶" : "▼"))
                {
                    if (collapsed) _collapsed.Remove((int)kind); else _collapsed.Add((int)kind);
                }
                Widgets.Label(new Rect(view.x + 24f, cy + 4f, 400f, 20f), KindNames[k] + "（" + group.Count + "）");
                cy += HeadH;

                if (collapsed) continue;
                foreach (Entry e in group)
                {
                    DrawRow(ref cy, view, e);
                }
            }
            Widgets.EndScrollView();
        }

        static List<Entry> Group(Kind kind)
        {
            var r = new List<Entry>();
            if (_entries == null) return r;
            foreach (Entry e in _entries) if (e.kind == kind && PassesFilter(e)) r.Add(e);
            return r;
        }

        static int CountOf(Kind kind)
        {
            int n = 0;
            if (_entries == null) return n;
            foreach (Entry e in _entries) if (e.kind == kind && PassesFilter(e)) n++;
            return n;
        }

        static void DrawRow(ref float cy, Rect view, Entry e)
        {
            Pawn p = e.pawn;
            bool expanded = e.corpse == null && _expanded.Contains(p.thingIDNumber);

            float right = view.x + view.width;
            float by = cy + 3f;

            // ---- 行内按钮（从右往左排）
            if (e.corpse != null)
            {
                bool hostileCorpse = e.kind == Kind.CorpseOther;
                right -= BtnW;
                if (Widgets.ButtonText(new Rect(right, by, BtnW, BtnH), hostileCorpse ? "晕" : "复"))
                {
                    int n = HealUtil.Revive(new List<Pawn> { p });
                    string note = "";
                    if (n > 0 && hostileCorpse)
                    {
                        // 复活敌人后必须打晕（与 TrainerWindow 选中复活一致）。
                        // 阵营要用入参 kind 判断：复活后尸体消失，下一轮刷新会被分类成 Enemy，
                        // 若届时再查会漏打（12-11）
                        HealUtil.DownOutsiders(new List<Pawn> { p });
                        note = "（已打晕，可逮捕）";
                    }
                    Messages.Message(n > 0 ? "PannyTrainer：已复活 " + NameOf(p) + note + "。"
                                         : "PannyTrainer：复活失败（尸体可能已消失）。",
                        n > 0 ? MessageTypeDefOf.PositiveEvent : MessageTypeDefOf.RejectInput, false);
                    _cacheTick = -99999;
                }
            }
            else
            {
                right -= BtnW;
                if (Widgets.ButtonText(new Rect(right, by, BtnW, BtnH), "选"))
                    SelectOnly(p);

                right -= BtnW;
                if (Widgets.ButtonText(new Rect(right, by, BtnW, BtnH), "治"))
                    HealUtil.Heal(new List<Pawn> { p });

                right -= BtnW;
                if (Widgets.ButtonText(new Rect(right, by, BtnW, BtnH), "弹"))
                {
                    int n = AmmoUtil.FillPawn(p);
                    Messages.Message(n > 0 ? "PannyTrainer：已为 " + NameOf(p) + " 补弹。"
                                           : "PannyTrainer：" + NameOf(p) + " 没有需要补弹的武器。",
                        n > 0 ? MessageTypeDefOf.PositiveEvent : MessageTypeDefOf.RejectInput, false);
                }

                right -= BtnW;
                if (Widgets.ButtonText(new Rect(right, by, BtnW, BtnH), "队")) TryRecruit(p);

                right -= BtnW;
                if (Widgets.ButtonText(new Rect(right, by, BtnW, BtnH), "传")) TeleportToViewCenter(p);
            }

            right -= BtnW;
            if (Widgets.ButtonText(new Rect(right, by, BtnW, BtnH), expanded ? "▲" : "▼"))
            {
                if (expanded) _expanded.Remove(p.thingIDNumber); else _expanded.Add(p.thingIDNumber);
            }

            // ---- 左侧：名字 + 摘要
            float nameW = 220f;
            if (Widgets.ButtonText(new Rect(view.x, by, nameW, BtnH), NameOf(p)))
                SelectOnly(p);

            float infoW = right - (view.x + nameW) - 8f;
            Widgets.Label(new Rect(view.x + nameW + 6f, by, infoW, BtnH), Describe(p, e));

            cy += RowH;

            if (expanded) DrawEquipment(ref cy, view, p);
        }

        static string Describe(Pawn p, Entry e)
        {
            // 尸体行要说清阵营，否则「尸体（我方）」组标题容易被误读（12-11）
            if (e.corpse != null)
            {
                string side;
                if (e.kind == Kind.Corpse) side = "我方";
                else if (HealUtil.BelongsToPlayer(p)) side = "我方";
                else
                {
                    Faction cf = p.HostFaction ?? p.Faction;
                    side = cf != null ? cf.Name : "中立";
                }
                return "尸体 · " + side + " · " + (p.LabelShort ?? "");
            }

            string who;
            switch (e.kind)
            {
                case Kind.Ours: who = "我方"; break;
                case Kind.Slave: who = "奴隶"; break;
                case Kind.Prisoner: who = "囚犯"; break;
                case Kind.Enemy: who = "敌人"; break;
                case Kind.Animal: who = "动物"; break;
                default:
                    Faction f = p.HostFaction ?? p.Faction;
                    who = f != null ? f.Name : "中立";
                    break;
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

        static void DrawEquipment(ref float cy, Rect view, Pawn p)
        {
            float y = cy + 2f;
            string line1 = "武器：无", line2 = "护甲/衣物：无";

            try
            {
                if (p.equipment != null && p.equipment.Primary != null)
                {
                    ThingWithComps gun = p.equipment.Primary;
                    line1 = "武器：" + DefLabel(gun.def);
                }
                if (p.apparel != null && p.apparel.WornApparel != null && p.apparel.WornApparel.Count > 0)
                {
                    var names = new List<string>();
                    foreach (ThingWithComps a in p.apparel.WornApparel)
                        if (a != null) names.Add(DefLabel(a.def));
                    line2 = "护甲/衣物：" + string.Join("、", names.ToArray());
                }
            }
            catch { }

            Widgets.Label(new Rect(view.x + 18f, y, view.width - 24f, 16f), line1);
            Widgets.Label(new Rect(view.x + 18f, y + 18f, view.width - 24f, 16f), line2);
            Widgets.Label(new Rect(view.x + 18f, y + 36f, view.width - 24f, 16f), "点「弹」补满武器弹药；点「传」把单位移到当前视角中心。");

            cy += EquipH;
        }

        // ================= 动作 =================

        // 技能全满：把一名殖民者的全部技能拉到 20。
        // 逆向实证（1.7.5021 移植版 IL）：
        //  - SkillRecord.set_Level 内部 Math.Clamp(v,0,20)，赋 20 即顶，无旁路；
        //  - Pawn_SkillTracker 无公开 AllSkills 属性（私有字段 skills，List<SkillRecord>）；
        //  - GetSkill(越界def) 竟返回 skills[0]（IL 尾部 return skills[0]），
        //    所以按 DefDatabase<SkillDef>.AllDefs 枚举、用 record.def==skillDef 精确配对，计数才准。
        // passion（热爱）一律不动。返回实际提升的技能项数。
        static int MaxAllSkills(Pawn p)
        {
            if (p.skills == null) return 0;
            const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            List<SkillRecord> records = null;
            try
            {
                // "skills" 是私有字段，沿继承链找（同 StripBadEquipment 的做法）
                FieldInfo f = null;
                Type t = p.skills.GetType();
                while (t != null && f == null) { f = t.GetField("skills", F); t = t.BaseType; }
                object raw = f != null ? f.GetValue(p.skills) : null;
                records = raw as List<SkillRecord>;
                if (records == null && raw is System.Collections.IList il)
                {
                    records = new List<SkillRecord>();
                    foreach (object o in il) { if (o is SkillRecord sr) records.Add(sr); }
                }
            }
            catch { }
            if (records == null)
            {
                // 反射失败兜底：按 AllDefs 逐个 GetSkill
                records = new List<SkillRecord>();
                foreach (SkillDef sd in DefDatabase<SkillDef>.AllDefs)
                {
                    SkillRecord sr = p.skills.GetSkill(sd);
                    if (sr != null && sr.def == sd && !records.Contains(sr)) records.Add(sr);
                }
            }
            int n = 0;
            foreach (SkillRecord sr in records)
            {
                if (sr == null || sr.def == null) continue;
                // levelInt 是私有字段，正常不可能 >20；反射兜底保险，理论上不会走到
                FieldInfo li = typeof(SkillRecord).GetField("levelInt", F);
                if (li != null)
                {
                    int cur = (int)li.GetValue(sr);
                    if (cur >= 20) continue;
                }
                else if (sr.Level >= 20) continue;
                sr.Level = 20; // set_Level 自动夹到 20
                n++;
            }
            if (n > 0)
            {
                // set_Level 是纯赋值不刷缓存（IL 实证），天赋值缓存需手动失效
                try { p.skills.DirtyAptitudes(); } catch { }
            }
            return n;
        }

        // 面板里的「选」：先清空游戏里已有的选择框再单选，
        // 否则双击/连点会把多个单位加进同一个选择框（Select 默认追加）。
        static void SelectOnly(Pawn p)
        {
            if (Find.Selector == null) return;
            Find.Selector.ClearSelection();
            Find.Selector.Select(p, playSound: false);
        }

        // 修复装备异常：AI 装备指令把动力外骨骼（衣物）塞进了武器栏，
        // 添加流程中途空引用炸掉，物品留在武器栏里 → 该单位每帧 tick 爆异常，
        // 卡成"无法操控"。这里把衣物从武器栏摘出来放回地面，并清掉空引用占位。
        static int StripBadEquipment(Pawn p)
        {
            if (p.equipment == null) return 0;
            int n = 0;
            try
            {
                const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                System.Collections.IList inner = null;
                // innerList 在泛型基类 ThingOwner<T> 上，沿继承链找
                Type tt = p.equipment.GetType();
                while (tt != null && inner == null)
                {
                    FieldInfo listF = tt.GetField("innerList", F);
                    if (listF != null) inner = listF.GetValue(p.equipment) as System.Collections.IList;
                    tt = tt.BaseType;
                }
                if (inner == null || inner.Count == 0) return 0;

                // 找坏成员：衣物，或 null 占位
                var bad = new List<ThingWithComps>();
                var nulls = new List<object>();
                for (int i = 0; i < inner.Count; i++)
                {
                    object o = inner[i];
                    if (o == null) { nulls.Add(o); continue; }
                    ThingWithComps eq = o as ThingWithComps;
                    if (eq != null && IsApparel(eq)) bad.Add(eq);
                }
                if (bad.Count == 0 && nulls.Count == 0) return 0;

                foreach (ThingWithComps eq0 in bad)
                {
                    ThingWithComps eq = eq0;
                    // 先走正规移除（会通知各 mod、清持有者）。这个版本的 Remove 返回 void，
                    // 以"列表里还在不在"判断是否成功；通知链炸了也算已摘除。
                    bool gone;
                    try { p.equipment.Remove(eq); gone = !inner.Contains(eq); }
                    catch { gone = !inner.Contains(eq); }
                    if (!gone)
                    {
                        // 最后手段：直接从内部列表摘
                        try { inner.Remove(eq); gone = true; } catch { gone = false; }
                    }
                    if (gone)
                    {
                        // 放回脚下地面，避免直接 Destroy 丢物品
                        bool placed = false;
                        if (p.Map != null)
                        {
                            try { placed = GenPlace.TryPlaceThing(eq, p.Position, p.Map, ThingPlaceMode.Direct); }
                            catch { placed = false; }
                            if (!placed)
                            {
                                // TryPlaceThing 要求 ParentHolder 为空， Remove 后仍占着就反射清一次再试
                                try
                                {
                                    PropertyInfo ph = typeof(Verse.Thing).GetProperty("ParentHolder",
                                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                                    if (ph != null && ph.CanWrite) ph.SetValue(eq, null);
                                    else
                                    {
                                        FieldInfo pf = typeof(Verse.Thing).GetField("parentHolder",
                                            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                                        if (pf != null) pf.SetValue(eq, null);
                                    }
                                    placed = GenPlace.TryPlaceThing(eq, p.Position, p.Map, ThingPlaceMode.Direct);
                                }
                                catch { placed = false; }
                                if (!placed) { try { eq.Destroy(); } catch { } }
                            }
                        }
                        n++;
                        Log.Message(string.Format("[PannyTrainer] 修复装备：已从 {0} 武器栏取出 {1}",
                            NameOf(p), eq.LabelShort));
                    }
                }
                // 清掉残留的衣物和 null 占位（正规移除全部失败时的最后手段）
                for (int i = inner.Count - 1; i >= 0; i--)
                {
                    if (inner[i] == null) { inner.RemoveAt(i); n++; }
                }
                if (nulls.Count > 0)
                    Log.Message("[PannyTrainer] 修复装备：已清理 " + NameOf(p) + " 武器栏空引用占位 " + nulls.Count + " 个。");

                if (n > 0 && p.CurJob != null && p.CurJob.def != null && p.CurJob.def.defName == "Equip")
                {
                    try { p.jobs.EndCurrentJob(Verse.AI.JobCondition.InterruptForced); } catch { }
                }
            }
            catch (Exception e)
            {
                Log.Warning("[PannyTrainer] 修复装备异常失败: " + e.Message);
            }
            return n;
        }

        // 只认一种已确认的坏状态：衣物（带 CompApparel 组件的东西）卡进了武器栏。
        // 枪、盾牌等其它物品一律不动，避免误拆。用组件名字符串匹配（移植版避免直接引用类型）。
        static bool IsApparel(ThingWithComps eq)
        {
            if (eq == null || eq.def == null) return false;
            try
            {
                if (eq.AllComps != null)
                    foreach (ThingComp c in eq.AllComps)
                        if (c != null && c.GetType().Name == "CompApparel") return true;
            }
            catch { }
            return false;
        }

        static void TryRecruit(Pawn p)
        {
            try
            {
                if (p.Faction == Faction.OfPlayer && !p.IsPrisonerOfColony && !p.IsSlaveOfColony)
                {
                    Messages.Message("PannyTrainer：" + NameOf(p) + " 已经是我方了。", MessageTypeDefOf.RejectInput, false);
                    return;
                }

                Map map = p.Map;
                bool spawned = p.Spawned;
                string factionBefore = p.Faction != null ? p.Faction.Name : "?";
                bool prisonerBefore = p.IsPrisonerOfColony;
                bool slaveBefore = p.IsSlaveOfColony;

                if (slaveBefore)
                {
                    // 奴隶走原版"解放"流程
                    GenGuest.EmancipateSlave(p, p);
                }
                else
                {
                    // 这版游戏里囚犯标记存在 guest 追踪器的 guestStatusInt（1 = 囚犯）。
                    // 用 SetGuestStatus(null) 清它等于"放走"：会改派系、安排离场，
                    // 游戏随后把人标回囚犯。所以这里直接改内部字段，绕开放走流程。
                    if (p.apparel != null) p.apparel.UnlockAll();
                    p.SetFaction(Faction.OfPlayer);
                    ClearGuestState(p);
                }

                // SetFaction 内部只 DeRegisterPawn（从地图注销）却没有重新登记，
                // 结果地图上留下一个"空气模型"，本体还在原地走 —— 这里补登记
                bool registered = map != null && IsRegistered(map, p);
                if (spawned && map != null && !registered)
                {
                    map.mapPawns.RegisterPawn(p);
                    registered = IsRegistered(map, p);
                }

                Log.Message(string.Format(
                    "[PannyTrainer] 招募 {0}：派系 {1}->{2}，囚犯 {3}->{4}，奴隶 {5}->{6}，地图登记 {7}",
                    NameOf(p), factionBefore, p.Faction != null ? p.Faction.Name : "?",
                    prisonerBefore, p.IsPrisonerOfColony, slaveBefore, p.IsSlaveOfColony, registered));

                Messages.Message("PannyTrainer：" + NameOf(p) + " 已加入我方。",
                    MessageTypeDefOf.PositiveEvent, false);
                _cacheTick = -99999;
                Watch(p, Find.TickManager != null ? Find.TickManager.TicksGame : 0);
            }
            catch (Exception e)
            {
                Messages.Message("PannyTrainer：入队失败（" + e.Message + "）", MessageTypeDefOf.RejectInput, false);
            }
        }

        // 判断 pawn 是否还在地图的 pawn 列表里
        static bool IsRegistered(Map map, Pawn p)
        {
            foreach (Pawn x in map.mapPawns.AllPawnsSpawned)
                if (x == p) return true;
            return false;
        }

        // 直接清掉 guest 追踪器里的囚犯/访客状态（不触发"放走"流程）
        static void ClearGuestState(Pawn p)
        {
            try
            {
                object guest = typeof(Pawn).GetField("guest", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .GetValue(p);
                if (guest == null) return;

                Type gt = guest.GetType();
                const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

                FieldInfo status = gt.GetField("guestStatusInt", F);
                if (status != null) status.SetValue(guest, 0);      // 0 = 非囚犯/非奴隶

                FieldInfo host = gt.GetField("hostFactionInt", F);
                if (host != null) host.SetValue(guest, null);       // 不再属于任何主人的客囚体系

                FieldInfo released = gt.GetField("releasedInt", F);
                if (released != null) released.SetValue(guest, false);
            }
            catch (Exception e)
            {
                Log.Warning("[PannyTrainer] 清除囚犯状态失败: " + e.Message);
            }
        }

        // 传送到当前视角中心：点按钮时鼠标一定停在按钮上，取 UI.MouseCell() 没有意义，
        // 所以改成"把镜头移到目标位置，再点传"。
        static void TeleportToViewCenter(Pawn p)
        {
            try
            {
                Map map = Find.CurrentMap;
                if (map == null) return;

                IntVec3 center = Find.CameraDriver.CurrentViewRect.CenterCell;
                if (TryFindFreeCell(map, center, out IntVec3 dest))
                {
                    p.Position = dest;
                    p.Notify_Teleported();
                    Messages.Message("PannyTrainer：" + NameOf(p) + " 已传送到当前视角中心。",
                        MessageTypeDefOf.PositiveEvent, false);
                }
                else
                {
                    Messages.Message("PannyTrainer：视角中心附近没有空地，先把镜头移到空地上再试。",
                        MessageTypeDefOf.RejectInput, false);
                }
            }
            catch (Exception e)
            {
                Messages.Message("PannyTrainer：传送失败（" + e.Message + "）", MessageTypeDefOf.RejectInput, false);
            }
        }

        // 从中心往外找一块可站立的空地
        static bool TryFindFreeCell(Map map, IntVec3 center, out IntVec3 result)
        {
            for (int r = 0; r <= 6; r++)
            {
                for (int dx = -r; dx <= r; dx++)
                {
                    for (int dz = -r; dz <= r; dz++)
                    {
                        if (Math.Abs(dx) != r && Math.Abs(dz) != r) continue;
                        IntVec3 c = new IntVec3(center.x + dx, 0, center.z + dz);
                        if (!c.InBounds(map)) continue;
                        if (!c.Standable(map)) continue;
                        if (map.thingGrid.ThingsListAt(c).Count > 0) continue;
                        result = c;
                        return true;
                    }
                }
            }
            result = center;
            return false;
        }
    }
}
