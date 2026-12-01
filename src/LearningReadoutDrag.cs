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
    // 教学助手面板拖动：位置偏移量 + 持久化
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
                    Log.Error("[PannyTrainer] 找不到 LearningReadoutOnGUI，教学助手拖动不可用。");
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

        // 本引擎（Waylith ImGui 移植）的 OnGUI 只送 layout/repaint 事件，
        // 收不到 MouseDown/MouseDrag，所以直接读系统鼠标状态。
        static Vector2 ToGui(Vector3 pm)
        {
            return new Vector2(pm.x / UIScale(), (Screen.height - pm.y) / UIScale());
        }

        static float UIScale()
        {
            float scale = Prefs.UIScale;
            return scale <= 0.01f ? 1f : scale;
        }

        public static void Prefix(LearningReadout __instance)
        {
            if (RectField == null) return;
            var rect = (Rect)RectField.GetValue(__instance);
            if (rect.width < 20f) return;

            var mp = ToGui(Input.mousePosition);
            bool down = Input.GetMouseButtonDown(0);
            bool hold = Input.GetMouseButton(0);
            bool up = Input.GetMouseButtonUp(0);

            // 兜底：若面板在拖动途中被隐藏，本方法不再被调用 → 收不到 MouseUp →
            // dragging 会永久为真，之后任何一次按住鼠标面板都会跟着光标跑。
            if (LRDrag.dragging && !hold)
            {
                LRDrag.dragging = false;
                LRDrag.Save();
            }

            // 拖动把手：标题栏（顶部 32 像素），右侧留 50 像素避开 + 按钮
            var handle = new Rect(rect.x, rect.y, rect.width - 50f, 32f);

            if (down && handle.Contains(mp))
            {
                LRDrag.dragging = true;
                LRDrag.dragStart = mp;
                LRDrag.offsetStart = LRDrag.offset;
            }
            else if (hold && LRDrag.dragging)
            {
                var next = LRDrag.offsetStart + (mp - LRDrag.dragStart);

                // 边界限制：面板至少 60 像素横向可见，标题栏纵向不越界。
                // rect 与鼠标都是 GUI 坐标，边界也必须换算到 GUI 坐标再比较；
                // 直接用 Screen.width（物理像素）在 UIScale != 1 时会算错。
                var basePos = new Vector2(rect.x - LRDrag.offset.x, rect.y - LRDrag.offset.y);
                float sw = Screen.width / UIScale();
                float sh = Screen.height / UIScale();
                float minX = -(basePos.x + rect.width - 60f);
                float maxX = sw - 60f - basePos.x;
                float minY = -basePos.y;
                float maxY = sh - 40f - basePos.y;
                if (minX > maxX) { float t = minX; minX = maxX; maxX = t; }
                if (minY > maxY) { float t = minY; minY = maxY; maxY = t; }

                next.x = Mathf.Clamp(next.x, minX, maxX);
                next.y = Mathf.Clamp(next.y, minY, maxY);
                LRDrag.offset = next;
            }
            else if (up && LRDrag.dragging)
            {
                LRDrag.dragging = false;
                LRDrag.Save();
            }
        }

        // windowRect 每帧由 UI.screenWidth 重算，这里在赋值之后叠加偏移量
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

            var list = instructions.ToList();
            var tmpRect = generator.DeclareLocal(typeof(Rect));
            int hits = 0;

            foreach (var ins in list)
            {
                yield return ins;
                if (ins.opcode == OpCodes.Stfld &&
                    ins.operand is FieldInfo fi && fi.Name == "windowRect")
                {
                    hits++;
                    // 只对第一处写入叠加偏移。若游戏更新后出现多处写入，每处都加一次
                    // 会让面板按倍数飞出屏幕，宁可只偏移一次并告警。
                    if (hits > 1) continue;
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

            if (hits > 1)
                Log.Warning("[PannyTrainer] 教学助手拖动：windowRect 写入点 = " + hits + "，仅对第一处应用偏移");
            Log.Message("[PannyTrainer] 教学助手拖动 Transpiler 插入点数量 = " + hits);
        }
    }
}
