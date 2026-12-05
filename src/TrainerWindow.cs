using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace PannyTrainer
{
    // 统一的功能窗口（Delete 键打开）。
    // 改造为页签结构，后续新增功能只需往 switch 里加一个分支和对应的 Draw 方法，
    // 不用再动窗口本体。
    public class Dialog_Trainer : Window
    {
        enum Tab { Heal = 0, Spawn = 1, World = 2, Toggles = 3, Pawns = 4 }
        static Tab _tab = Tab.Heal;
        static readonly string[] TabNames = { "恢复", "物品", "世界", "开关", "人员" };

        public Dialog_Trainer()
        {
            doCloseX = true;
            absorbInputAroundWindow = true;
            closeOnClickedOutside = true;
        }

        public override Vector2 InitialSize => new Vector2(1000f, 680f);

        public override void DoWindowContents(Rect inRect)
        {
            // ---- 页签栏
            const float tabH = 30f;
            const float gap = 6f;
            float w = (inRect.width - gap * (TabNames.Length - 1)) / TabNames.Length;
            for (int i = 0; i < TabNames.Length; i++)
            {
                var r = new Rect(inRect.x + i * (w + gap), inRect.y, w, tabH);
                bool sel = (int)_tab == i;
                if (Widgets.ButtonText(r, sel ? "\u25BC " + TabNames[i] : TabNames[i]))
                    _tab = (Tab)i;
            }

            var body = new Rect(inRect.x, inRect.y + tabH + 8f, inRect.width, inRect.height - tabH - 8f);
            try
            {
                switch (_tab)
                {
                    case Tab.Heal: DrawHeal(body); break;
                    case Tab.Spawn: ItemSpawner.Draw(body); break;
                    case Tab.World: DrawWorld(body); break;
                    case Tab.Toggles: DrawToggles(body); break;
                    case Tab.Pawns: PawnManager.Draw(body); break;
                }
            }
            catch (Exception e)
            {
                Log.ErrorOnce("[PannyTrainer] 窗口绘制异常: " + e, 0x5A17C4);
            }
        }

        // ================= 恢复 =================

        int _cacheTick = -99999;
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

        void DrawHeal(Rect inRect)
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

            l.Gap(8f);
            if (l.ButtonText("一键补充弹药（当前地图·炮塔与枪械）"))
            {
                int n = AmmoUtil.Fill();
                int m = AmmoUtil.FillTurretFuel();
                if (n < 0 && m < 0)
                {
                    Messages.Message("PannyTrainer：未检测到可对接的弹药系统。",
                        MessageTypeDefOf.RejectInput, false);
                }
                else if (n == 0 && m == 0)
                {
                    Messages.Message("PannyTrainer：当前地图没有需要补弹的炮塔或武器。",
                        MessageTypeDefOf.RejectInput, false);
                }
                else
                {
                    Messages.Message(string.Format("PannyTrainer：已补充弹药 —— 弹匣 {0} 个，燃料式炮塔 {1} 座。", n, m),
                        MessageTypeDefOf.PositiveEvent, false);
                }
                Close();
                return;
            }

            l.Gap(10f);
            if (l.ButtonText("关闭窗口"))
            {
                Close();
                return;
            }
            l.Gap(6f);
            Text.Font = GameFont.Tiny;
            l.Label("范围说明：我方 = 殖民者、囚犯、奴隶、以及属于你的动物。不包含野生动物、访客与敌对单位。");
            Text.Font = GameFont.Small;
            l.End();
        }

        // ================= 世界（预留） =================

        static void DrawWorld(Rect inRect)
        {
            var l = new Listing_Standard();
            l.Begin(inRect);
            Text.Font = GameFont.Medium;
            l.Label("世界");
            Text.Font = GameFont.Small;
            l.Gap(8f);
            l.Label("此页签为后续功能预留，当前可用项：");
            l.Gap(6f);

            if (l.ButtonText("写入诊断日志（燃料 / 短路 / 待复活数量）"))
            {
                Log.Message(FuelUtil.DiagnosticLine());
                Log.Message(FuelUtil.DumpSelected());
                Log.Message(FuelUtil.ListAll());
                Messages.Message("PannyTrainer：诊断信息已写入 Player.log", MessageTypeDefOf.TaskCompletion, false);
            }

            l.Gap(12f);
            Text.Font = GameFont.Tiny;
            l.Label("规划中：全图一键收获、一键清理污渍与尸体、一键修理建筑、一键解锁科技。");
            Text.Font = GameFont.Small;
            l.End();
        }

        // ================= 开关 =================

        static void DrawToggles(Rect inRect)
        {
            var l = new Listing_Standard();
            l.Begin(inRect);
            Text.Font = GameFont.Medium;
            l.Label("持续生效的功能");
            Text.Font = GameFont.Small;
            l.Gap(8f);

            // 不用 CheckboxLabeled：本引擎缺少复选框贴图，会渲染成红色叉号。
            // 统一改用按钮切换，和白天光照的交互保持一致。
            if (l.ButtonText("无限电力：" + (TrainerSettings.InfinitePower ? "开（点此关闭）" : "关（点此开启）")))
            {
                TrainerSettings.InfinitePower = !TrainerSettings.InfinitePower;
                TrainerSettings.Save();
                Log.Message("[PannyTrainer] 无限电力：" + (TrainerSettings.InfinitePower ? "开" : "关"));
            }
            Text.Font = GameFont.Tiny;
            l.Label("   需要基地至少有 1 块电池；每 30 tick 把电量补满，不做其它改动。");
            Text.Font = GameFont.Small;
            l.Gap(10f);

            if (l.ButtonText("炮塔自动补弹：" + (TrainerSettings.AutoRefillAmmo ? "开（点此关闭）" : "关（点此开启）")))
            {
                TrainerSettings.AutoRefillAmmo = !TrainerSettings.AutoRefillAmmo;
                TrainerSettings.Save();
                Log.Message("[PannyTrainer] 炮塔自动补弹：" + (TrainerSettings.AutoRefillAmmo ? "开" : "关"));
            }
            Text.Font = GameFont.Tiny;
            l.Label("   每 60 tick 把当前地图我方炮塔/枪械的弹匣补满，实现持续输出。");
            Text.Font = GameFont.Small;
            l.Gap(10f);

            if (l.ButtonText("白天光照：" + (VisualDaylight.Enabled ? "开（点此关闭）" : "关（点此开启）")))
                VisualDaylight.Toggle();
            Text.Font = GameFont.Tiny;
            l.Label("   纯视觉，不影响作物生长、太阳能发电与光照心情。");
            Text.Font = GameFont.Small;
            l.Gap(10f);

            if (l.ButtonText("温度熔断：" + (TrainerSettings.TempGuard ? "开（点此关闭）" : "关（点此开启）")))
            {
                TrainerSettings.TempGuard = !TrainerSettings.TempGuard;
                TrainerSettings.Save();
                Log.Message("[PannyTrainer] 温度熔断：" + (TrainerSettings.TempGuard ? "开" : "关"));
            }
            Text.Font = GameFont.Tiny;
            l.Label("   房间温度超过 " + TempGuard.MaxTemp + "℃ 或低于 " + TempGuard.MinTemp
                + "℃ 时自动压回 " + TempGuard.ClampMax + "~" + TempGuard.ClampMin + "℃。");
            Text.Font = GameFont.Small;

            l.Gap(12f);
            Text.Font = GameFont.Tiny;
            l.Label("设置保存在 PannyTrainer_Settings.txt，不写入存档。");
            Text.Font = GameFont.Small;
            l.End();
        }
    }
}
