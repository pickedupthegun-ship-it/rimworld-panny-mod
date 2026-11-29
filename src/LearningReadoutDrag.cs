using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace PannyTrainer
{
    // 教学助手面板拖动偏移量持久化
    public static class LRDrag
    {
        public static Vector2 offset = Vector2.zero;
        public static bool dragging;
        public static Vector2 dragStart;
        public static Vector2 offsetStart;

        // 诊断状态
        public static readonly HashSet<string> SeenEventTypes = new HashSet<string>();
        public static bool LoggedFirstFrame;
        public static bool LoggedInputDown;

        static string FilePath =>
            Path.Combine(Application.persistentDataPath, "PannyTrainer_LRPos.txt");

        public static void Save()
        {
            try
            {
                var dir = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllText(FilePath,
                    offset.x.ToString(CultureInfo.InvariantCulture) + "," +
                    offset.y.ToString(CultureInfo.InvariantCulture));
                Log.Message("[PannyTrainer] 教学助手位置已保存: " + offset);
            }
            catch (Exception e) { Log.Warning("[PannyTrainer] 保存教学助手位置失败: " + e.Message); }
        }

        public static void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                var parts = File.ReadAllText(FilePath).Split(',');
                if (parts.Length == 2)
                {
                    offset = new Vector2(
                        float.Parse(parts[0], CultureInfo.InvariantCulture),
                        float.Parse(parts[1], CultureInfo.InvariantCulture));
                    Log.Message("[PannyTrainer] 教学助手位置已恢复: " + offset);
                }
            }
            catch (Exception e) { Log.Warning("[PannyTrainer] 读取教学助手位置失败: " + e.Message); }
        }
    }

    [StaticConstructorOnStartup]
    public static class LRDragBoot
    {
        static LRDragBoot()
        {
            LRDrag.Load();
            try
            {
                var h = new Harmony("panny.trainer.lrdrag");
                var target = AccessTools.Method(typeof(LearningReadout), "LearningReadoutOnGUI");
                if (target == null)
                {
                    Log.Error("[PannyTrainer] 找不到 LearningReadout.LearningReadoutOnGUI，教学助手拖动不可用。");
                    return;
                }
                h.Patch(target,
                    prefix: new HarmonyMethod(typeof(LRDragPatch), nameof(LRDragPatch.Prefix)),
                    postfix: new HarmonyMethod(typeof(LRDragPatch), nameof(LRDragPatch.Postfix)),
                    transpiler: new HarmonyMethod(typeof(LRDragPatch), nameof(LRDragPatch.Transpiler)));
                Log.Message("[PannyTrainer] 教学助手拖动补丁已注册（诊断版 v3）。");
            }
            catch (Exception e)
            {
                Log.Error("[PannyTrainer] 教学助手拖动补丁注册失败: " + e);
            }
        }
    }

    public static class LRDragPatch
    {
        static FieldInfo _rectField;
        static FieldInfo RectField =>
            _rectField ?? (_rectField = AccessTools.Field(typeof(LearningReadout), "windowRect"));

        static Vector2 ToGui(Vector3 pm)
        {
            // Unity Input.mousePosition: 物理像素、左下原点。转成 GUI 左上原点 + UI 缩放
            float scale = Prefs.UIScale;
            if (scale <= 0.01f) scale = 1f;
            return new Vector2(pm.x / scale, (Screen.height - pm.y) / scale);
        }

        public static void Postfix(LearningReadout __instance)
        {
            if (LRDrag.LoggedFirstFrame || RectField == null) return;
            LRDrag.LoggedFirstFrame = true;
            var r = (Rect)RectField.GetValue(__instance);
            Log.Message(string.Format(
                "[PannyTrainer][诊断] 首帧 windowRect=({0:F1},{1:F1},{2:F1},{3:F1}) | UIScale={4:F3} | Screen={5}x{6} | Input.mouse={7}",
                r.x, r.y, r.width, r.height, Prefs.UIScale, Screen.width, Screen.height, Input.mousePosition));
        }

        public static void Prefix(LearningReadout __instance)
        {
            if (RectField == null) return;
            var rect = (Rect)RectField.GetValue(__instance);
            var e = Event.current;

            // 诊断 A：记录所有出现过的事件类型（每种只记一次）
            if (e != null)
            {
                string key = e.type.ToString();
                if (LRDrag.SeenEventTypes.Add(key))
                {
                    Log.Message(string.Format(
                        "[PannyTrainer][诊断-事件] type={0} | evtMouse=({1:F1},{2:F1}) | inputGui=({3:F1},{4:F1}) | rect=({5:F1},{6:F1},{7:F1},{8:F1})",
                        key, e.mousePosition.x, e.mousePosition.y,
                        ToGui(Input.mousePosition).x, ToGui(Input.mousePosition).y,
                        rect.x, rect.y, rect.width, rect.height));
                }
            }
            else if (LRDrag.SeenEventTypes.Add("<null>"))
            {
                Log.Message("[PannyTrainer][诊断-事件] Event.current 是 null！");
            }

            if (rect.width < 1f) return;

            // ---- 路径 B：直接读鼠标（应对 ImGui 移植每帧只调一次 OnGUI 的情况） ----
            var mpB = ToGui(Input.mousePosition);
            bool downB = Input.GetMouseButtonDown(0);
            bool holdB = Input.GetMouseButton(0);
            bool upB = Input.GetMouseButtonUp(0);

            if (downB && !LRDrag.LoggedInputDown)
            {
                LRDrag.LoggedInputDown = true;
                Log.Message(string.Format(
                    "[PannyTrainer][诊断-鼠标按下] inputGui=({0:F1},{1:F1}) | rect=({2:F1},{3:F1},{4:F1},{5:F1}) | inside={6}",
                    mpB.x, mpB.y, rect.x, rect.y, rect.width, rect.height, rect.Contains(mpB)));
            }

            if (downB && rect.Contains(mpB))
            {
                LRDrag.dragging = true;
                LRDrag.dragStart = mpB;
                LRDrag.offsetStart = LRDrag.offset;
            }
            else if (holdB && LRDrag.dragging)
            {
                LRDrag.offset = LRDrag.offsetStart + (mpB - LRDrag.dragStart);
            }
            else if (upB && LRDrag.dragging)
            {
                LRDrag.dragging = false;
                LRDrag.Save();
            }

            // ---- 路径 A：走 Event（保留，某些事件循环下可用） ----
            if (e == null) return;
            var mpA = new Vector2(e.mousePosition.x, e.mousePosition.y);
            if (e.type == EventType.MouseDown && e.button == 0 && rect.Contains(mpA))
            {
                LRDrag.dragging = true;
                LRDrag.dragStart = mpA;
                LRDrag.offsetStart = LRDrag.offset;
                e.Use();
            }
            else if (e.type == EventType.MouseDrag && LRDrag.dragging)
            {
                LRDrag.offset = LRDrag.offsetStart + (mpA - LRDrag.dragStart);
                e.Use();
            }
            else if (e.type == EventType.MouseUp && LRDrag.dragging)
            {
                LRDrag.dragging = false;
                LRDrag.Save();
                e.Use();
            }
        }

        public static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var list = instructions.ToList();
            var windowRectField = AccessTools.Field(typeof(LearningReadout), "windowRect");
            var offsetField = AccessTools.Field(typeof(LRDrag), "offset");
            var getPos = AccessTools.Method(typeof(Rect), "get_position");
            var setPos = AccessTools.Method(typeof(Rect), "set_position");
            var vecAdd = AccessTools.Method(typeof(Vector2), "op_Addition");

            if (windowRectField == null || offsetField == null ||
                getPos == null || setPos == null || vecAdd == null)
            {
                Log.Error("[PannyTrainer][诊断] Transpiler 缺少必要成员：rect=" + (windowRectField != null) +
                          " offset=" + (offsetField != null) + " getPos=" + (getPos != null) +
                          " setPos=" + (setPos != null) + " add=" + (vecAdd != null));
                foreach (var ins in list) yield return ins;
                yield break;
            }

            var stfldNames = new List<string>();
            foreach (var ins in list)
                if (ins.opcode == OpCodes.Stfld)
                    stfldNames.Add((ins.operand as FieldInfo)?.Name ?? ins.operand?.ToString() ?? "?");
            Log.Message("[PannyTrainer][诊断] Transpiler 收到的 stfld 字段: " + string.Join(", ", stfldNames.ToArray()));

            var tmpRect = generator.DeclareLocal(typeof(Rect));
            int hits = 0;

            foreach (var ins in list)
            {
                yield return ins;
                if (ins.opcode == OpCodes.Stfld &&
                    ins.operand is FieldInfo fi && fi.Name == "windowRect")
                {
                    hits++;
                    yield return new CodeInstruction(OpCodes.Ldarg_0);
                    yield return new CodeInstruction(OpCodes.Ldarg_0);
                    yield return new CodeInstruction(OpCodes.Ldfld, windowRectField);
                    yield return new CodeInstruction(OpCodes.Stloc, tmpRect);
                    yield return new CodeInstruction(OpCodes.Ldloca, tmpRect);
                    yield return new CodeInstruction(OpCodes.Ldloca, tmpRect);
                    yield return new CodeInstruction(OpCodes.Call, getPos);
                    yield return new CodeInstruction(OpCodes.Ldsfld, offsetField);
                    yield return new CodeInstruction(OpCodes.Call, vecAdd);
                    yield return new CodeInstruction(OpCodes.Call, setPos);
                    yield return new CodeInstruction(OpCodes.Ldarg_0);
                    yield return new CodeInstruction(OpCodes.Ldloc, tmpRect);
                    yield return new CodeInstruction(OpCodes.Stfld, windowRectField);
                }
            }

            Log.Message("[PannyTrainer][诊断] Transpiler 插入点数量 = " + hits);
        }
    }
}
