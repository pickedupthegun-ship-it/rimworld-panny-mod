using System;
using System.Collections.Generic;
using System.Reflection;
using RimWorld;
using Verse;

namespace PannyTrainer
{
    // 一键补充弹药：把地图上属于我方的、消耗弹药的炮塔/武器弹匣一次性填满。
    // 走反射访问 CombatExtended 的 CompAmmoUser，工程不直接引用 CE ——
    // 这样没装 CE 的存档也不会因此报错，只是提示"找不到目标"。
    public static class AmmoUtil
    {
        const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        static bool _resolved;
        static Type _compType;
        static PropertyInfo _magSize;      // 弹匣容量
        static PropertyInfo _curMagCount;  // 当前弹匣内余弹
        static MethodInfo _reset;          // ResetAmmoCount(int)：设备弹并上满弹匣

        // 某些炮塔把"弹药"做成燃料组件（CompRefuelable，比如 KT 炮塔烧钢当弹药）。
        // CompRefuelable.Fuel 是只读属性，只能反射写它的私有字段 fuel。
        static FieldInfo _turretFuelField;

        // CE 化炮塔（沃芬等）的弹匣组件 CompAmmoUser 挂在炮塔"内部的枪"对象上，
        // 而枪不是地图独立实体、不在 listerThings 里，Targets() 扫不到 —— 这正是
        // 沃芬炮塔补不上弹的原因。这里反射取出建筑内部枪实例（CE 的 Gun 属性 / gunInt 字段）。
        static readonly string[] GunFieldNames = { "gunInt", "gun" };

        static void Resolve()
        {
            if (_resolved) return;
            _resolved = true;
            try
            {
                _compType = GenTypes.GetTypeInAnyAssembly("CombatExtended.CompAmmoUser");
                if (_compType == null)
                {
                    Log.Message("[PannyTrainer] 弹药模块：未找到 CombatExtended（未安装则忽略本功能）");
                }
                else
                {
                    _magSize = _compType.GetProperty("MagSize", Flags);
                    _curMagCount = _compType.GetProperty("CurMagCount", Flags);
                    _reset = _compType.GetMethod("ResetAmmoCount", Flags, null, new[] { typeof(int) }, null);
                    Log.Message(string.Format(
                        "[PannyTrainer] 弹药模块对接：MagSize={0} CurMagCount={1} ResetAmmoCount={2}",
                        _magSize != null, _curMagCount != null, _reset != null));
                }
                _turretFuelField = typeof(CompRefuelable).GetField("fuel", Flags);
                Log.Message("[PannyTrainer] 炮塔内枪字段探测：" + DescribeGunProbe());
            }
            catch (Exception e)
            {
                Log.Warning("[PannyTrainer] 弹药模块初始化失败: " + e.Message);
            }
        }

        public static bool Supported
        {
            get
            {
                Resolve();
                return (_compType != null && _magSize != null && (_curMagCount != null || _reset != null))
                       || _turretFuelField != null;
            }
        }

        // 收集当前地图上我方的、带弹药的组件
        static List<ThingWithComps> Targets()
        {
            var list = new List<ThingWithComps>();
            Resolve();
            if (_compType == null) return list;

            Map map = Find.CurrentMap;
            if (map == null || map.listerThings == null) return list;

            List<Thing> all = map.listerThings.AllThings;
            for (int i = 0; i < all.Count; i++)
            {
                Thing t = all[i];
                if (t == null) continue;

                Pawn p = t as Pawn;
                if (p != null)
                {
                    if (p.Faction == Faction.OfPlayer && p.equipment != null && p.equipment.Primary != null)
                        list.Add(p.equipment.Primary);
                    continue;
                }

                ThingWithComps twc = t as ThingWithComps;
                if (twc != null && twc.Faction == Faction.OfPlayer) list.Add(twc);
            }
            return list;
        }

        // 补满某个物体上的全部弹药组件；返回补满的组件数
        static int FillThing(ThingWithComps t)
        {
            if (t == null || t.AllComps == null) return 0;
            int done = 0;
            for (int i = 0; i < t.AllComps.Count; i++)
            {
                ThingComp c = t.AllComps[i];
                if (c == null || !_compType.IsInstanceOfType(c)) continue;
                try
                {
                    object capObj = _magSize.GetValue(c, null);
                    if (capObj == null) continue;
                    int cap = Convert.ToInt32(capObj);
                    if (cap <= 0) continue;

                    if (_reset != null)
                    {
                        // 备弹给足，保证炮塔能持续输出；同时会把弹匣上满
                        _reset.Invoke(c, new object[] { Math.Max(cap * 10, 200) });
                    }
                    else
                    {
                        _curMagCount.SetValue(c, cap, null);
                    }
                    done++;
                }
                catch (Exception e)
                {
                    Log.WarningOnce("[PannyTrainer] 补充弹药失败: " + e.Message, 0x5A17C5);
                }
            }
            return done;
        }

        // 给单个单位身上的武器补弹
        public static int FillPawn(Pawn p)
        {
            Resolve();
            if (_compType == null || _magSize == null || p == null) return 0;
            int done = 0;
            try
            {
                if (p.equipment != null && p.equipment.AllEquipmentListForReading != null)
                {
                    foreach (ThingWithComps t in p.equipment.AllEquipmentListForReading)
                        done += FillThing(t);
                }
            }
            catch (Exception e)
            {
                Log.WarningOnce("[PannyTrainer] 单位补弹失败: " + e.Message, 0x5A17C8);
            }
            return done;
        }

        // 判断该燃料组件是不是"弹药当燃料"：炮塔本体，或标签里带 ammo/弹药
        static bool IsAmmoFuel(Thing t, CompRefuelable f)
        {
            if (t is Building_TurretGun) return true;
            if (t.def != null && t.def.building != null && t.def.building.IsTurret) return true;
            string a = f.Props.fuelLabel, b = f.Props.fuelGizmoLabel, c = f.Props.outOfFuelMessage;
            return ContainsAmmoWord(a) || ContainsAmmoWord(b) || ContainsAmmoWord(c);
        }

        static bool ContainsAmmoWord(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            s = s.ToLowerInvariant();
            return s.Contains("ammo") || s.Contains("ammunition") || s.Contains("弹药");
        }

        // 补满当前地图我方炮塔的"燃料=弹药"；返回补满的数量
        public static int FillTurretFuel()
        {
            Resolve();
            if (_turretFuelField == null) return -1;

            Map map = Find.CurrentMap;
            if (map == null || map.listerThings == null) return 0;

            int done = 0;
            List<Thing> all = map.listerThings.AllThings;
            for (int i = 0; i < all.Count; i++)
            {
                Thing t = all[i];
                if (t == null || t.Faction != Faction.OfPlayer) continue;

                CompRefuelable f = t.TryGetComp<CompRefuelable>();
                if (f == null || !IsAmmoFuel(t, f)) continue;

                try
                {
                    _turretFuelField.SetValue(f, f.Props.fuelCapacity);
                    done++;
                }
                catch (Exception e)
                {
                    Log.WarningOnce("[PannyTrainer] 炮塔燃料补满失败: " + e.Message, 0x5A17C6);
                }
            }
            return done;
        }

        // CE 化炮塔（沃芬等）：弹匣组件挂在炮塔内部的枪上，枪不在地图实体列表里。
        // 取枪的顺序：Gun 属性（CE 的 Building_TurretGunCE 有）→ gunInt / gun 字段。
        static ThingWithComps GetGun(Thing t)
        {
            if (t == null) return null;
            try
            {
                var type = t.GetType();
                PropertyInfo prop = type.GetProperty("Gun", Flags);
                if (prop != null)
                {
                    ThingWithComps gun = AsGun(prop.GetValue(t, null));
                    if (gun != null) return gun;
                }
                for (int i = 0; i < GunFieldNames.Length; i++)
                {
                    FieldInfo f = type.GetField(GunFieldNames[i], Flags);
                    if (f == null) continue;
                    // CE 的 gunInt 是直接引用；原版炮塔的 gun 是 ThingOwner 容器
                    ThingWithComps gun = AsGun(f.GetValue(t));
                    if (gun != null) return gun;
                }
            }
            catch { }
            return null;
        }

        static ThingWithComps AsGun(object v)
        {
            ThingWithComps gun = v as ThingWithComps;
            if (gun != null) return gun;
            ThingOwner owner = v as ThingOwner;
            if (owner != null)
            {
                foreach (Thing th in owner)
                {
                    ThingWithComps twc = th as ThingWithComps;
                    if (twc != null) return twc;
                }
            }
            return null;
        }

        // 启动诊断：把 Gun 访问器在各类型上的探测结果打进日志，方便排查
        static string DescribeGunProbe()
        {
            var sb = new System.Text.StringBuilder();
            Try("原版炮塔", typeof(Building_TurretGun), sb);
            Type ce = GenTypes.GetTypeInAnyAssembly("CombatExtended.Building_TurretGunCE");
            Try("CE炮塔", ce, sb);
            Type wf = GenTypes.GetTypeInAnyAssembly("Wolfein.Building_AutoMortar");
            Try("沃芬迫击炮", wf, sb);
            return sb.Length == 0 ? "全部未命中" : sb.ToString();

            void Try(string label, Type type, System.Text.StringBuilder o)
            {
                if (type == null) { o.Append(label + "=类型缺失 "); return; }
                string hit = "-";
                try
                {
                    if (type.GetProperty("Gun", Flags) != null) hit = "属性Gun";
                    else if (type.GetField("gunInt", Flags) != null) hit = "字段gunInt";
                    else if (type.GetField("gun", Flags) != null) hit = "字段gun";
                }
                catch { hit = "异常"; }
                o.Append(label + "=" + hit + " ");
            }
        }

        // 返回补满的目标数量；-1 表示环境不支持
        public static int Fill()
        {
            if (!Supported) return -1;

            List<ThingWithComps> things = Targets();
            int done = 0;
            for (int i = 0; i < things.Count; i++)
            {
                done += FillThing(things[i]);

                // CE 化炮塔的弹匣挂在内部枪上，本体扫不到 —— 单独取出枪再补一次
                ThingWithComps gun = GetGun(things[i]);
                if (gun != null && !ReferenceEquals(gun, things[i]))
                    done += FillThing(gun);
            }
            return done;
        }
    }
}
