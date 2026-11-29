using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
                    transpiler: new HarmonyMethod(typeof(LRDragPatch), nameof(LRDragPatch.Transpiler)));
                Log.Message("[PannyTrainer] 教学助手拖动补丁已注册。");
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

        // 检测鼠标拖拽，更新偏移量
        // 注意：Unity 的 Event.mousePosition 是 Vector3，需转成 Vector2
        public static void Prefix(LearningReadout __instance)
        {
            var e = Event.current;
            if (e == null || RectField == null) return;

            var rect = (Rect)RectField.GetValue(__instance);
            if (rect.width < 10f) return;

            // 拖动区域：面板顶部 28 像素高，右侧留 35 像素避开 + 按钮
            var dragArea = new Rect(rect.x, rect.y, rect.width - 35f, 28f);
            var mp = new Vector2(e.mousePosition.x, e.mousePosition.y);

            if (e.type == EventType.MouseDown && e.button == 0 && dragArea.Contains(mp))
            {
                LRDrag.dragging = true;
                LRDrag.dragStart = mp;
                LRDrag.offsetStart = LRDrag.offset;
                e.Use();
            }
            else if (e.type == EventType.MouseDrag && LRDrag.dragging)
            {
                LRDrag.offset = LRDrag.offsetStart + (mp - LRDrag.dragStart);
                e.Use();
            }
            else if (e.type == EventType.MouseUp && LRDrag.dragging)
            {
                LRDrag.dragging = false;
                LRDrag.Save();
                e.Use();
            }
        }

        // 在 windowRect 计算后加上拖动偏移量
        public static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var windowRectField = AccessTools.Field(typeof(LearningReadout), "windowRect");
            var offsetField = AccessTools.Field(typeof(LRDrag), "offset");
            var getPos = AccessTools.Method(typeof(Rect), "get_position");
            var setPos = AccessTools.Method(typeof(Rect), "set_position");
            var vecAdd = AccessTools.Method(typeof(Vector2), "op_Addition");

            if (windowRectField == null || offsetField == null ||
                getPos == null || setPos == null || vecAdd == null)
            {
                Log.Error("[PannyTrainer] 教学助手拖动 Transpiler 缺少必要成员，跳过位置偏移。");
                foreach (var ins in instructions) yield return ins;
                yield break;
            }

            var tmpRect = generator.DeclareLocal(typeof(Rect));

            foreach (var ins in instructions)
            {
                yield return ins;
                if (ins.opcode == OpCodes.Stfld &&
                    ins.operand is FieldInfo fi && fi.Name == "windowRect")
                {
                    // this.windowRect.position += LRDrag.offset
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
        }
    }
}
