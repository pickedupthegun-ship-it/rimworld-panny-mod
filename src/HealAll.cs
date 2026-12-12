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
            TrainerSettings.Load();
            var h = new Harmony("panny.trainer");
            h.Patch(AccessTools.Method(typeof(Game), "FinalizeInit"),
                postfix: new HarmonyMethod(typeof(HealBoot), nameof(AddComponent)));
            // 项目约定：补丁一律手动注册，不使用 [HarmonyPatch] 特性 + PatchAll。
            // 原因见交接包 §6 B2：两种方式混用必然重复注册；且 PatchAll 一处失败会连累后续全部静默失效。
            Log.Message("[PannyTrainer] 主窗口补丁注册完成。");
            // 黑科技温度建筑的空引用防护（对方 mod 的 bug，这里兜一层）
            TempGuard.PatchHkj();
            // RimTalk 自定义接口地址拼接修正（修千问等服务商的 404/400）
            RimTalkFix.Patch();
            // VVE × CE：把载具炮塔的 CE 发射通道打开（本整合包 CE 兼容层加载失败的兜底）
            VveCeFix.Apply();
            // 大气大修：空调外机热源熔断（27000℃ 格子 + 热压风失控）
            AoTempFuse.Apply();
        }
        private static void AddComponent(Game __instance)
        {
            if (!__instance.components.OfType<HealComponent>().Any())
                __instance.components.Add(new HealComponent(__instance));
            if (!__instance.components.OfType<InfinitePowerComponent>().Any())
                __instance.components.Add(new InfinitePowerComponent(__instance));
            if (!__instance.components.OfType<AutoRefillComponent>().Any())
                __instance.components.Add(new AutoRefillComponent(__instance));
            if (!__instance.components.OfType<TempGuardComponent>().Any())
                __instance.components.Add(new TempGuardComponent(__instance));
            if (!__instance.components.OfType<AoTempFuseComponent>().Any())
                __instance.components.Add(new AoTempFuseComponent(__instance));
            if (!__instance.components.OfType<ChatProbeComponent>().Any())
                __instance.components.Add(new ChatProbeComponent(__instance));
            if (!__instance.components.OfType<MechColonistComponent>().Any())
                __instance.components.Add(new MechColonistComponent(__instance));
        }
    }

    public class HealComponent : GameComponent
    {
        public HealComponent(Game g) { }

        // 诊断钩子：存在该文件时，进入游戏后自动打开一次功能窗口。
        // 用途是在无法模拟按键的环境里验证界面（自动化测试）。
        // 平时删除该文件即可，不影响正常使用。
        static int _frameCount;
        static string AutoOpenFile =>
            System.IO.Path.Combine(Application.persistentDataPath, "PannyTrainer_OpenWindow.txt");

        static bool TrainerOpen()
        {
            foreach (Window w in Find.WindowStack.Windows)
                if (w is Dialog_Trainer) return true;
            return false;
        }

        // DEL 键检测。必须每帧调用：JustPressed 只在按下那一帧为 true，
        // 任何节流（原先的 % 30）都会漏掉绝大部分真实按键。
        // 原实现把这段放在"触发文件不存在就 return"之后，是永远执行不到的死代码，
        // 这才是"按 DEL 没反应"的真正原因（不是移植版不支持按键绑定）。
        // 两条通道：优先 KeyBindingDef；若该版输入栈不派发，退化为 Unity 原生按键。
        static bool DeletePressed()
        {
            try
            {
                var kb = DefDatabase<KeyBindingDef>.GetNamed("Panny_HealAll", false);
                if (kb != null && kb.JustPressed) return true;
            }
            catch { }
            try { return UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.Delete); }
            catch { return false; }
        }

        public override void GameComponentUpdate()
        {
            // ① 按键：每帧检查，不节流。
            if (!TrainerOpen() && DeletePressed())
            {
                try
                {
                    Find.WindowStack.Add(new Dialog_Trainer());
                    Log.Message("[PannyTrainer] DEL 键已触发，打开功能窗口");
                    return;
                }
                catch (Exception e) { Log.Error("[PannyTrainer] DEL 键打开窗口失败: " + e); }
            }

            // ② 触发文件：每 30 帧查一次。
            // 用帧计数而不是 tick 取模：游戏暂停时 tick 不走，取模会永远不命中。
            if (++_frameCount % 30 != 0) return;
            try
            {
                if (!System.IO.File.Exists(AutoOpenFile)) return;
                if (TrainerOpen()) return;
                Find.WindowStack.Add(new Dialog_Trainer());
                Log.Message("[PannyTrainer] 诊断钩子：已自动打开功能窗口");
            }
            catch (Exception e) { Log.Warning("[PannyTrainer] 诊断钩子失败: " + e.Message); }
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

        // 阵营判定（不看生死状态）：属于玩家的（殖民者/机甲/动物）、囚犯、奴隶
        // 12-11 补：Faction==OfPlayer 兜底——死亡殖民者 IsColonistPlayerControlled 可能为 false，
        // 机甲此前两头不沾（既非动物也非殖民者），会漏出 DeadOurs/复活列表
        public static bool BelongsToPlayer(Pawn p)
        {
            if (p == null) return false;
            if (p.Faction == Faction.OfPlayer) return true;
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

        // 12-11 新增：只复活属于玩家的尸体（供人员列表「全图复活我方」使用）。
        // 与 Revive 分开写，是因为 Revive 还被"选中复活"用着——那条路是允许复活敌人的，
        // 只是复活后由 DownOutsiders 打晕。两条语义不能混。
        public static int ReviveOursOnly(List<Pawn> dead)
        {
            var filtered = new List<Pawn>();
            int skipped = 0;
            foreach (Pawn p in dead)
            {
                if (p == null) continue;
                if (BelongsToPlayer(p)) filtered.Add(p);
                else skipped++;
            }
            if (skipped > 0)
                Log.Message("[PannyTrainer] 全图复活我方：按阵营再过滤掉 " + skipped + " 具非我方尸体。");
            return Revive(filtered);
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

        public static int Heal(List<Pawn> list)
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
            return colonists + prisoners + animals + others;
        }
    }

    // VVE（Vehicles）× CE 兼容兜底
    //
    // 现象：载具炮塔能瞄准、有瞄准线，但永远不发射；每发日志一条
    //   InvalidCastException: Unable to cast 'CombatExtended.BulletCE' to 'Verse.Projectile'
    //   at Vehicles.VehicleTurret.FireTurret()
    // 根因：CE 的 ModPatches/VehicleFramework/Assemblies/VehiclesCompat.dll 按 Vehicles 1.6 编译
    //   （引用顶层类型 VehiclePartDepth），本整合包是 Vehicles 1.7（该类型改成了嵌套类型）
    //   → 兼容程序集整体加载失败 → VehicleTurret.LaunchProjectileCE 这个"发射委托"恒为 null
    //   → FireTurret 走原版分支 GenSpawn + (Projectile) 强转 → 撞上 CE 的 BulletCE → 抛异常、移出队列。
    // 处置：把 CE 自带的 CE_Utility.LaunchProjectileCE 反射绑到该委托（等价于兼容层 PostLoad 的那一行）。
    public static class VveCeFix
    {
        const System.Reflection.BindingFlags SF =
            System.Reflection.BindingFlags.Static |
            System.Reflection.BindingFlags.Public |
            System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.FlattenHierarchy;

        public static void Apply()
        {
            try
            {
                Type vt = AccessTools.TypeByName("Vehicles.VehicleTurret");
                Type ceu = AccessTools.TypeByName("CombatExtended.CE_Utility");
                if (vt == null || ceu == null)
                {
                    Log.Message("[PannyTrainer] 无 VVE 或 CE，跳过发射委托修正（vt=" + (vt != null) + ", ce=" + (ceu != null) + "）");
                    return;
                }

                System.Reflection.FieldInfo f = vt.GetField("LaunchProjectileCE", SF);
                if (f == null)
                {
                    Log.Warning("[PannyTrainer] 未找到 VehicleTurret.LaunchProjectileCE，跳过");
                    return;
                }
                if (f.GetValue(null) != null)
                {
                    Log.Message("[PannyTrainer] VVE×CE 发射委托已由兼容层挂上，无需处理");
                    return;
                }

                var ms = ceu.GetMethods(SF);
                int tried = 0;
                for (int i = 0; i < ms.Length; i++)
                {
                    if (ms[i].Name != "LaunchProjectileCE") continue;
                    tried++;
                    try
                    {
                        Delegate d = Delegate.CreateDelegate(f.FieldType, ms[i], false);
                        if (d == null) continue;
                        f.SetValue(null, d);
                        Log.Message("[PannyTrainer] 已挂上 VVE×CE 发射委托: CE_Utility.LaunchProjectileCE（"
                                    + ms[i].GetParameters().Length + " 参数，第 " + tried + " 个候选）");
                        return;
                    }
                    catch (Exception e1)
                    {
                        Log.Message("[PannyTrainer] 候选（" + ms[i].GetParameters().Length + " 参数）签名不匹配: " + e1.Message);
                    }
                }
                Log.Warning("[PannyTrainer] 没有签名匹配的 CE_Utility.LaunchProjectileCE（共试 " + tried + " 个）");
            }
            catch (Exception e)
            {
                Log.Warning("[PannyTrainer] 挂载 VVE×CE 发射委托失败: " + e.Message);
            }
        }
    }
}
