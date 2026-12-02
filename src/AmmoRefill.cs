using System;
using System.Collections.Generic;
using System.Reflection;
using RimWorld;
using Verse;

namespace PannyTrainer
{
    // 一键补充弹药：把地图上属于我方的、消耗弹药的炮塔/武器弹匣一次性填满。
    // 走反射访问 CombatExtended 的 CompAmmoUser，工程不直接引用 CE ——
    // 这样没装 CE 的存档也不会因此报错，只是按钮点了提示"找不到目标"。
    public static class AmmoUtil
    {
        static bool _resolved;
        static Type _compType;
        static PropertyInfo _magSize;
        static PropertyInfo _curMagCount;
        static MethodInfo _reset;

        static void Resolve()
        {
            if (_resolved) return;
            _resolved = true;
            try
            {
                _compType = GenTypes.GetTypeInAnyAssembly("CombatExtended.CompAmmoUser");
                if (_compType == null) return;
                _magSize = _compType.GetProperty("MagSize");
                _curMagCount = _compType.GetProperty("CurMagCount");
                _reset = _compType.GetMethod("ResetAmmoCount", new[] { typeof(int) });
                Log.Message("[PannyTrainer] 弹药模块初始化：" + (_reset != null ? "已对接 CombatExtended" : "CE 类型不完整"));
            }
            catch (Exception e)
            {
                Log.Warning("[PannyTrainer] 弹药模块初始化失败: " + e.Message);
            }
        }

        public static bool Supported { get { Resolve(); return _compType != null && _reset != null && _magSize != null; } }

        static void CollectFrom(ThingWithComps thing, List<object> comps)
        {
            if (thing == null || thing.AllComps == null) return;
            for (int i = 0; i < thing.AllComps.Count; i++)
            {
                ThingComp c = thing.AllComps[i];
                if (c != null && _compType.IsInstanceOfType(c)) comps.Add(c);
            }
        }

        // 收集当前地图上我方的、带弹药的组件
        static List<object> Targets()
        {
            var list = new List<object>();
            Resolve();
            if (_compType == null) return list;

            Map map = Find.CurrentMap;
            if (map == null || map.listerThings == null) return list;

            List<Thing> all = map.listerThings.AllThings;
            for (int i = 0; i < all.Count; i++)
            {
                Thing t = all[i];
                if (t == null) continue;

                if (t is Pawn p)
                {
                    if (p.Faction == Faction.OfPlayer && p.equipment != null && p.equipment.Primary != null)
                        CollectFrom(p.equipment.Primary, list);
                    continue;
                }

                ThingWithComps twc = t as ThingWithComps;
                if (twc != null && twc.Faction == Faction.OfPlayer) CollectFrom(twc, list);
            }
            return list;
        }

        // 返回补满的目标数量
        public static int Fill()
        {
            List<object> comps = Targets();
            int done = 0;
            for (int i = 0; i < comps.Count; i++)
            {
                try
                {
                    object c = comps[i];
                    int cap = Convert.ToInt32(_magSize.GetValue(c, null));
                    if (cap <= 0) continue;

                    int reserve = Math.Max(cap * 10, 200);   // 备弹给足，保证持续输出
                    _reset.Invoke(c, new object[] { reserve });
                    done++;
                }
                catch (Exception e)
                {
                    Log.WarningOnce("[PannyTrainer] 补充弹药失败: " + e.Message, 0x5A17C5);
                }
            }
            return done;
        }
    }
}
