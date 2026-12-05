using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace PannyTrainer
{
    // 物品生成器：左侧类别树 + 右侧物品列表 + 搜索 + 数量。
    // 全部走游戏的 DefDatabase 与 DebugThingPlaceHelper，支持其它 Mod 新增的物品。
    public static class ItemSpawner
    {
        const float RowH = 22f;
        const float ItemH = 28f;

        class CatNode
        {
            public ThingCategoryDef def;
            public List<CatNode> children = new List<CatNode>();
            public List<ThingDef> items = new List<ThingDef>();
        }

        static List<CatNode> roots = new List<CatNode>();
        static readonly List<ThingDef> spawnable = new List<ThingDef>();
        static readonly HashSet<ThingDef> spawnableSet = new HashSet<ThingDef>();
        static bool built;

        static readonly HashSet<ThingCategoryDef> expanded = new HashSet<ThingCategoryDef>();
        static ThingCategoryDef selCat;
        static ThingDef selItem;
        static string search = "";
        static string qtyText = "1";
        static Vector2 treeScroll;
        static Vector2 listScroll;

        // ---------------- 数据构建 ----------------

        static void EnsureBuilt()
        {
            if (built) return;
            built = true;
            try
            {
                spawnable.Clear();
                spawnableSet.Clear();
                foreach (ThingDef d in DefDatabase<ThingDef>.AllDefsListForReading)
                {
                    if (d == null) continue;
                    bool ok;
                    try { ok = DebugThingPlaceHelper.IsDebugSpawnable(d, true); }
                    catch { ok = false; }
                    if (!ok) continue;
                    spawnable.Add(d);
                    spawnableSet.Add(d);
                }
                spawnable.Sort((a, b) => string.Compare(a.label ?? a.defName, b.label ?? b.defName,
                                                       StringComparison.OrdinalIgnoreCase));

                roots.Clear();
                foreach (ThingCategoryDef c in DefDatabase<ThingCategoryDef>.AllDefsListForReading)
                {
                    if (c == null || c.parent != null) continue;
                    roots.Add(BuildNode(c, 0));
                }
                roots.Sort((a, b) => string.Compare(Lbl(a.def), Lbl(b.def),
                                                   StringComparison.OrdinalIgnoreCase));

                // 默认展开第一层，省得用户每次都要点开
                foreach (CatNode n in roots) expanded.Add(n.def);

                Log.Message("[PannyTrainer] 物品生成器已就绪：可生成 " + spawnable.Count + " 种，顶级类别 " + roots.Count + " 个");
            }
            catch (Exception e)
            {
                Log.Error("[PannyTrainer] 物品生成器构建失败: " + e);
            }
        }

        static CatNode BuildNode(ThingCategoryDef cat, int depth)
        {
            var n = new CatNode { def = cat };
            if (depth > 8) return n;   // 防御：避免异常数据造成无限递归

            if (cat.childThingDefs != null)
            {
                foreach (ThingDef d in cat.childThingDefs)
                    if (d != null && spawnableSet.Contains(d)) n.items.Add(d);
                n.items.Sort((a, b) => string.Compare(a.label ?? a.defName, b.label ?? b.defName,
                                                     StringComparison.OrdinalIgnoreCase));
            }

            if (cat.childCategories != null)
            {
                foreach (ThingCategoryDef c in cat.childCategories)
                    if (c != null) n.children.Add(BuildNode(c, depth + 1));
                n.children.Sort((a, b) => string.Compare(Lbl(a.def), Lbl(b.def),
                                                        StringComparison.OrdinalIgnoreCase));
            }
            return n;
        }

        // ---------------- 数据查询 ----------------

        static void Collect(ThingCategoryDef cat, List<ThingDef> outList, HashSet<ThingDef> seen)
        {
            foreach (CatNode n in roots) CollectNode(n, cat, outList, seen);
        }

        static void CollectNode(CatNode n, ThingCategoryDef cat, List<ThingDef> outList, HashSet<ThingDef> seen)
        {
            if (n.def == cat)
            {
                CollectAll(n, outList, seen);
                return;
            }
            foreach (CatNode c in n.children) CollectNode(c, cat, outList, seen);
        }

        static void CollectAll(CatNode n, List<ThingDef> outList, HashSet<ThingDef> seen)
        {
            foreach (ThingDef d in n.items)
                if (seen.Add(d)) outList.Add(d);
            foreach (CatNode c in n.children) CollectAll(c, outList, seen);
        }

        static List<ThingDef> CurrentItems()
        {
            string q = (search ?? "").Trim().ToLowerInvariant();
            if (q.Length > 0)
            {
                var hits = new List<ThingDef>();
                foreach (ThingDef d in spawnable)
                {
                    string lab = (d.label ?? "").ToLowerInvariant();
                    if (lab.Contains(q) || d.defName.ToLowerInvariant().Contains(q)) hits.Add(d);
                }
                return hits;
            }
            if (selCat != null)
            {
                var list = new List<ThingDef>();
                Collect(selCat, list, new HashSet<ThingDef>());
                return list;
            }
            return spawnable;
        }

        static string Lbl(Def d)
        {
            if (d == null) return "?";
            string s = d.label;
            return string.IsNullOrEmpty(s) ? d.defName : s;
        }

        // ---------------- 绘制 ----------------

        public static void Draw(Rect r)
        {
            EnsureBuilt();
            try
            {
                var searchRect = new Rect(r.x, r.y, 300f, 26f);
                search = Widgets.TextField(searchRect, search ?? "");
                if (search == null) search = "";
                Widgets.Label(new Rect(r.x + 310f, r.y + 4f, r.width - 310f, 22f),
                    "可生成 " + spawnable.Count + " 种物品。搜索框输入中文或英文名，留空则按类别浏览。");

                float bodyY = r.y + 34f;
                float bodyH = Mathf.Max(120f, r.height - 34f - 66f);
                var treeRect = new Rect(r.x, bodyY, 236f, bodyH);
                var listRect = new Rect(r.x + 244f, bodyY, r.width - 244f, bodyH);

                var items = CurrentItems();
                DrawTree(treeRect);
                DrawItems(listRect, items);
                DrawBottom(new Rect(r.x, bodyY + bodyH + 6f, r.width, 56f), items);
            }
            catch (Exception e)
            {
                Log.ErrorOnce("[PannyTrainer] 物品生成器绘制异常: " + e, 0x5A17C3);
            }
        }

        static float TreeHeight(CatNode n)
        {
            float h = RowH;
            if (expanded.Contains(n.def))
                foreach (CatNode c in n.children) h += TreeHeight(c);
            return h;
        }

        static void DrawTree(Rect rect)
        {
            float total = 0f;
            foreach (CatNode n in roots) total += TreeHeight(n);
            var view = new Rect(0f, 0f, rect.width - 18f, Mathf.Max(total, rect.height));
            Widgets.BeginScrollView(rect, ref treeScroll, view, true);
            float y = 0f;
            foreach (CatNode n in roots) y = DrawNode(n, y, view.width, 0);
            Widgets.EndScrollView();
        }

        static float DrawNode(CatNode n, float y, float width, int depth)
        {
            var row = new Rect(0f, y, width, RowH);
            bool selected = selCat == n.def;
            if (selected) Widgets.DrawHighlightSelected(row);

            string mark = n.children.Count > 0 ? (expanded.Contains(n.def) ? "\u25BE " : "\u25B8 ") : "   ";
            float indent = depth * 12f;
            Widgets.Label(new Rect(4f + indent, y + 3f, width - 8f - indent, RowH),
                mark + Lbl(n.def));

            if (Widgets.ButtonInvisible(row))
            {
                if (selCat == n.def)
                {
                    if (expanded.Contains(n.def)) expanded.Remove(n.def);
                    else expanded.Add(n.def);
                }
                else
                {
                    selCat = n.def;
                    expanded.Add(n.def);
                }
            }

            y += RowH;
            if (expanded.Contains(n.def))
                foreach (CatNode c in n.children) y = DrawNode(c, y, width, depth + 1);
            return y;
        }

        static void DrawItems(Rect rect, List<ThingDef> items)
        {
            if (items.Count == 0)
            {
                Widgets.Label(new Rect(rect.x + 6f, rect.y + 6f, rect.width, 24f), "（该范围内没有可生成的物品）");
                return;
            }

            var view = new Rect(0f, 0f, rect.width - 18f, Mathf.Max(items.Count * ItemH, rect.height));
            Widgets.BeginScrollView(rect, ref listScroll, view, true);
            float y = 0f;
            for (int i = 0; i < items.Count; i++)
            {
                ThingDef d = items[i];
                var row = new Rect(0f, y, view.width, ItemH);
                if (selItem == d) Widgets.DrawHighlightSelected(row);

                try { Widgets.ThingIcon(new Rect(2f, y + 2f, 24f, 24f), d); }
                catch { }

                Widgets.Label(new Rect(32f, y + 4f, view.width - 40f, 22f), Lbl(d));
                if (Widgets.ButtonInvisible(row)) selItem = d;
                y += ItemH;
            }
            Widgets.EndScrollView();
        }

        static void DrawBottom(Rect r, List<ThingDef> items)
        {
            Widgets.Label(new Rect(r.x, r.y + 4f, 40f, 24f), "数量");
            qtyText = Widgets.TextField(new Rect(r.x + 42f, r.y + 2f, 64f, 24f), qtyText ?? "1") ?? "1";

            int stack = selItem != null && selItem.stackLimit > 0 ? selItem.stackLimit : 75;
            if (Widgets.ButtonText(new Rect(r.x + 112f, r.y + 2f, 76f, 24f), "满堆叠"))
                qtyText = stack.ToString();

            if (Widgets.ButtonText(new Rect(r.x + 194f, r.y + 2f, 96f, 24f), "生成"))
                Spawn();

            string tip = selItem == null
                ? "未选中物品（在右侧点一下）"
                : "已选：" + Lbl(selItem) + "｜生成到鼠标所指的地面格";
            Widgets.Label(new Rect(r.x, r.y + 30f, r.width, 22f), tip);
        }

        // ---------------- 生成 ----------------

        static int ParseQty()
        {
            int n;
            if (!int.TryParse((qtyText ?? "").Trim(), out n)) n = 1;
            if (n < 1) n = 1;
            if (n > 9999) n = 9999;
            return n;
        }

        static void Spawn()
        {
            if (selItem == null)
            {
                Messages.Message("PannyTrainer：请先在右侧选一个物品。", MessageTypeDefOf.RejectInput, false);
                return;
            }
            Map map = Find.CurrentMap;
            if (map == null)
            {
                Messages.Message("PannyTrainer：当前没有地图。", MessageTypeDefOf.RejectInput, false);
                return;
            }

            IntVec3 cell = UI.MouseCell();
            if (!cell.InBounds(map)) cell = new IntVec3(map.Size.x / 2, 0, map.Size.z / 2);

            int n = ParseQty();
            if (selItem.stackLimit > 0 && n > selItem.stackLimit) n = selItem.stackLimit;

            try
            {
                DebugThingPlaceHelper.DebugSpawn(selItem, cell, n, true, null, false, WipeMode.Vanish);
                Messages.Message("PannyTrainer：已生成 " + n + " × " + Lbl(selItem),
                    MessageTypeDefOf.TaskCompletion, false);
            }
            catch (Exception e)
            {
                Log.Error("[PannyTrainer] 生成 " + selItem.defName + " 失败: " + e);
                Messages.Message("PannyTrainer：生成失败（详见日志）。", MessageTypeDefOf.NegativeEvent, false);
            }
        }
    }
}
