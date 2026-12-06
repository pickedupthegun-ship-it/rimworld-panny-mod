using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PannyTrainer
{
    // 大气大修（AtmosphereOverhaul）连续热源熔断。
    //
    // 起因（2026-12-07 排查「室外 27000℃ + 天气失控」）：
    //   AO 的 DBH 兼容层（AtmosphereOverhaul.DBH / DbhHeat.HotSide）把制冷机组从室内抽走的热量
    //   以 TemperaturePerTick 的形式灌进室外空调外机所在格子。实测正常值是 1.2~1.5 K/tick，
    //   而这台存档里两台外机是 +312.64 / +312.55 K/tick（约 240 倍）。
    //   AO 的 AtmosphereMapComponent.ApplyContinuousSourcesUnsafe 里：
    //       温度增量 = TemperaturePerTick × (当前 tick − 上次应用 tick)
    //   全程没有任何上限，于是格子温度冲到两万七千度，人站上去立刻热射病致死；
    //   高温又制造出极强热压风，把小人抛到墙上（日志 WindBorneThing 连续报 Wind injury）。
    //
    // 这里做两件事（都只走反射，不硬依赖 AO 程序集）：
    //   1) 在 AO 应用热源之前，把每个热源的 TemperaturePerTick 夹到 ±MaxRatePerTick；
    //   2) 每 15 tick 检查热源所在格子的温度，超出可玩范围就一次性拉回来（兜底，防止扩散）。
    public static class AoTempFuse
    {
        // 单热源每 tick 允许注入的温度上限（本存档实测正常最大 1.48，留一倍余量）
        public const float MaxRatePerTick = 3f;

        // 格子温度熔断区间与拉回目标
        public const float HotLimit = 150f;
        public const float ColdLimit = -100f;
        public const float HotTarget = 120f;
        public const float ColdTarget = -80f;

        // 单次兜底最多修正多少度，避免一步给求解器灌进几万度造成数值震荡
        public const float MaxStepPerPass = 1000f;

        static Type _compType, _ratesType, _sourceType;
        static MethodInfo _applyMethod, _patchApplyMethod;
        static MethodInfo _tryGetTemp, _addTempDelta;
        static FieldInfo _fSources, _fLock, _fRates, _fTempRate, _fCellIndex, _fOwner;
        static PropertyInfo _pValues;

        static bool _inited, _ready;
        static string _fail;

        static int _clampedTotal, _cooledTotal;
        static bool _failedOnce;
        static bool _scannedOnce;
        static string _firstDetail;
        static int _reportAt = -1;

        public static bool Ready { get { return _ready; } }

        public static void Apply()
        {
            try
            {
                _compType = FindType("AtmosphereMapComponent");
                if (_compType == null)
                {
                    _fail = "未检测到大气大修（AtmosphereMapComponent），熔断不启用";
                    Log.Message("[PannyTrainer] " + _fail);
                    return;
                }
                _ratesType = FindType("AtmosphereSourceRates");
                _sourceType = FindType("ContinuousSource");
                if (_ratesType == null || _sourceType == null)
                {
                    _fail = "大气大修类型不完整（rates=" + (_ratesType != null) + " source=" + (_sourceType != null) + "）";
                    Log.Warning("[PannyTrainer] " + _fail);
                    return;
                }

                _applyMethod = AccessTools.Method(_compType, "ApplyContinuousSourcesUnsafe");
                _patchApplyMethod = AccessTools.Method(_compType, "ApplyPatchContinuousSourcesUnsafe");
                if (_applyMethod == null)
                {
                    _fail = "未找到 ApplyContinuousSourcesUnsafe";
                    Log.Warning("[PannyTrainer] " + _fail + "，熔断未注册");
                    return;
                }

                _fSources = AccessTools.Field(_compType, "continuousSources");
                _fLock = AccessTools.Field(_compType, "continuousSourcesLock");
                _fRates = AccessTools.Field(_sourceType, "RatesPerTick");
                _fCellIndex = AccessTools.Field(_sourceType, "CellIndex");
                _fOwner = AccessTools.Field(_sourceType, "Owner");
                _fTempRate = AccessTools.Field(_ratesType, "TemperaturePerTick");
                _pValues = _fSources != null ? _fSources.FieldType.GetProperty("Values") : null;

                if (_fSources == null || _fRates == null || _fTempRate == null || _pValues == null)
                {
                    _fail = "字段解析失败（sources=" + (_fSources != null) + " rates=" + (_fRates != null)
                            + " temp=" + (_fTempRate != null) + " values=" + (_pValues != null) + "）";
                    Log.Warning("[PannyTrainer] " + _fail + "，熔断未注册");
                    return;
                }

                // 兜底降温用的两个公共接口（签名按参数类型名匹配，跨 corlib 更稳）
                _tryGetTemp = PickStatic("TryGetTemperature", 3, true);
                _addTempDelta = PickStatic("AddTemperatureDelta", 3, false);

                var h = new Harmony("panny.trainer.ao");
                var prefix = new HarmonyMethod(typeof(AoTempFuse), nameof(ClampSourcesPrefix));
                h.Patch(_applyMethod, prefix: prefix);
                if (_patchApplyMethod != null) h.Patch(_patchApplyMethod, prefix: prefix);

                _ready = true;
                Log.Message("[PannyTrainer] 大气大修热源熔断已注册：单源上限 " + MaxRatePerTick
                            + " K/tick，格子区间 " + ColdLimit + " ~ " + HotLimit + " ℃"
                            + (_tryGetTemp != null && _addTempDelta != null ? "，含格子兜底降温" : "，无兜底降温接口"));
            }
            catch (Exception e)
            {
                _fail = e.Message;
                Log.Warning("[PannyTrainer] 大气大修熔断注册失败: " + e);
            }
            finally { _inited = true; }
        }

        static Type FindType(string shortName)
        {
            try
            {
                Type t = AccessTools.TypeByName("AtmosphereOverhaul.RimWorld." + shortName);
                if (t != null) return t;
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    string n = asm.GetName().Name;
                    if (n == null || !n.StartsWith("AtmosphereOverhaul")) continue;
                    Type[] all;
                    try { all = asm.GetTypes(); } catch { continue; }
                    for (int i = 0; i < all.Length; i++)
                        if (all[i].Name == shortName) return all[i];
                }
            }
            catch { }
            return null;
        }

        // 参数签名按"类型名 + 参数个数"宽松匹配：
        // out 参数在反射里的 Type.Name 会带 & 后缀（Single&），不能直接比字符串。
        static MethodInfo PickStatic(string name, int count, bool thirdIsByRef)
        {
            Type t = FindType("AtmosphereInterface");
            if (t == null) return null;
            try
            {
                foreach (var m in t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (m.Name != name) continue;
                    var ps = m.GetParameters();
                    if (ps.Length != count) continue;
                    if (!ps[0].ParameterType.Name.StartsWith("Map")) continue;
                    if (!ps[1].ParameterType.Name.StartsWith("IntVec3")) continue;
                    bool byref = ps[2].ParameterType.IsByRef;
                    if (byref != thirdIsByRef) continue;
                    return m;
                }
            }
            catch { }
            return null;
        }

        // AO 每次应用连续热源前调用：把异常速率夹住
        static void ClampSourcesPrefix(object __instance)
        {
            if (!_ready || __instance == null) return;
            object lk = null;
            bool taken = false;
            try
            {
                if (_fLock != null)
                {
                    lk = _fLock.GetValue(__instance);
                    if (lk != null) taken = System.Threading.Monitor.TryEnter(lk, 5);
                }
                object dict = _fSources.GetValue(__instance);
                if (dict == null) return;
                object values = _pValues.GetValue(dict, null);
                var e = values as IEnumerable;
                if (e == null) return;

                int clamped = 0;
                foreach (object src in e)
                {
                    if (src == null) continue;
                    object rates = _fRates.GetValue(src);
                    if (rates == null) continue;
                    float t = (float)_fTempRate.GetValue(rates);
                    if (!(t > MaxRatePerTick) && !(t < -MaxRatePerTick)) continue;

                    float nv = t > 0f ? MaxRatePerTick : -MaxRatePerTick;
                    _fTempRate.SetValue(rates, nv);
                    _fRates.SetValue(src, rates);
                    clamped++;
                    if (_firstDetail == null)
                    {
                        string owner = "?";
                        try
                        {
                            object o = _fOwner != null ? _fOwner.GetValue(src) : null;
                            if (o is Thing th) owner = th.LabelShort + "(" + th.def.defName + ")@" + th.Position;
                        }
                        catch { }
                        _firstDetail = "首个热源 " + owner + " " + t.ToString("F2") + " → " + nv.ToString("F2") + " K/tick";
                    }
                }
                if (clamped > 0) _clampedTotal += clamped;
            }
            catch (Exception e)
            {
                if (!_failedOnce)
                {
                    _failedOnce = true;
                    Log.Warning("[PannyTrainer] 热源熔断执行失败（本次游戏内不再重复提示）: " + e.Message);
                }
            }
            finally
            {
                if (taken) System.Threading.Monitor.Exit(lk);
            }
        }

        // 兜底：把热源格子的残余温度拉回可玩范围
        public static void TickCool()
        {
            if (!_ready || _tryGetTemp == null || _addTempDelta == null) return;
            try
            {
                int cooled = 0;
                foreach (Map map in Find.Maps)
                {
                    if (map == null) continue;
                    object comp = ComponentFor(map);
                    if (comp == null) continue;

                    int width = EngineWidth(comp);
                    if (width <= 0) width = map.Size.x;
                    if (width <= 0) continue;

                    object lk = _fLock != null ? _fLock.GetValue(comp) : null;
                    bool taken = false;
                    if (lk != null) taken = System.Threading.Monitor.TryEnter(lk, 5);
                    try
                    {
                    object dict = _fSources.GetValue(comp);
                    if (dict == null) continue;
                    object values = _pValues.GetValue(dict, null);
                    var e = values as IEnumerable;
                    if (e == null) continue;

                    float hi = float.MinValue, lo = float.MaxValue;
                    int scanned = 0, foundHot = 0;
                    int widthUsed = width;

                    foreach (object src in e)
                    {
                        if (src == null) continue;
                        int idx = (int)_fCellIndex.GetValue(src);
                        int x = idx % width, z = idx / width;
                        if (x < 0 || z < 0 || x >= map.Size.x || z >= map.Size.z) continue;

                        var cell = new IntVec3(x, 0, z);
                        object[] args = { map, cell, 0f };
                        if (!(bool)_tryGetTemp.Invoke(null, args)) continue;
                        float t = (float)args[2];
                        scanned++;
                        if (t > hi) hi = t;
                        if (t < lo) lo = t;
                        if (!(t > HotLimit) && !(t < ColdLimit)) continue;
                        float target = t > HotLimit ? HotTarget : ColdTarget;
                        if (foundHot == 0)
                        {
                            string lbl = "?";
                            try
                            {
                                object o = _fOwner != null ? _fOwner.GetValue(src) : null;
                                if (o is Thing th) lbl = th.LabelShort + "(" + th.def.defName + ")@" + th.Position;
                            }
                            catch { }
                            Log.Message("[PannyTrainer] 热源格子降温：首个 " + lbl + " " + cell + " 温度 "
                                        + t.ToString("F1") + "℃ → " + target + "℃");
                        }
                        foundHot++;

                        float d = target - t;
                        if (d > MaxStepPerPass) d = MaxStepPerPass;
                        if (d < -MaxStepPerPass) d = -MaxStepPerPass;
                        _addTempDelta.Invoke(null, new object[] { map, cell, d });
                        cooled++;
                    }
                    if (!_scannedOnce && scanned > 0)
                    {
                        _scannedOnce = true;
                        Log.Message("[PannyTrainer] 大气大修温度体检（首次）：宽度 " + widthUsed + "，扫描 " + scanned
                                    + " 个热源格，最高 " + hi.ToString("F1") + "℃，最低 " + lo.ToString("F1")
                                    + "℃，超限 " + foundHot + " 格");
                    }
                    }
                    finally
                    {
                        if (taken) System.Threading.Monitor.Exit(lk);
                    }
                }

                if (cooled > 0)
                {
                    _cooledTotal += cooled;
                    int now = Find.TickManager.TicksGame;
                    if (_reportAt < 0) _reportAt = now + 600;
                    else if (now >= _reportAt)
                    {
                        _reportAt = now + 600;
                        Log.Message("[PannyTrainer] 热源格子降温：本次 " + cooled + " 格，累计 " + _cooledTotal + " 格次");
                    }
                }
            }
            catch (Exception e)
            {
                _ready = false;
                Log.Warning("[PannyTrainer] 热源格子降温失败，已停用该兜底: " + e.Message);
            }
        }

        static object ComponentFor(Map map)
        {
            try
            {
                var list = map.components;
                if (list == null) return null;
                for (int i = 0; i < list.Count; i++)
                {
                    object c = list[i];
                    if (c != null && _compType.IsInstanceOfType(c)) return c;
                }
            }
            catch { }
            return null;
        }

        static int EngineWidth(object comp)
        {
            try
            {
                var m = AccessTools.Method(_compType, "get_EngineWidth");
                if (m != null) return (int)m.Invoke(comp, null);
            }
            catch { }
            try
            {
                var f = AccessTools.Field(_compType, "engine");
                object eng = f != null ? f.GetValue(comp) : null;
                if (eng != null)
                {
                    var w = eng.GetType().GetMethod("get_Width");
                    if (w != null) return (int)w.Invoke(eng, null);
                }
            }
            catch { }
            return 0;
        }

        public static void ReportQuiet()
        {
            if (!_ready || _firstDetail == null || _clampedTotal <= 0) return;
            Log.Message("[PannyTrainer] 大气大修热源熔断：累计夹住 " + _clampedTotal + " 次 | " + _firstDetail);
            _firstDetail = null;
        }
    }

    public class AoTempFuseComponent : GameComponent
    {
        public AoTempFuseComponent(Game g) { }

        int _frames;

        public override void GameComponentTick()
        {
            if (!TrainerSettings.AoTempGuard) return;
            // 15 帧一次：多倍速下 TicksGame 取模会跳号，用帧计数更稳
            if (++_frames % 15 != 0) return;
            AoTempFuse.TickCool();
            if (_frames % 900 == 0) AoTempFuse.ReportQuiet();
        }

        public override void ExposeData() { }
    }
}
