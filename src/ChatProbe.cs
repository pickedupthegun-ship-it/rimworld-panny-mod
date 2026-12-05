using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace PannyTrainer
{
    // AI 指令探针：把「玩家留言」直接塞进 RimTalk 的对话队列，用于无人值守的自动化测试。
    //
    // 为什么不用界面：本整合包的 UI 自动化极不稳定，而 ChatOrders 已经证明了
    // Cache.Get(pawn) -> PawnState.AddTalkRequest(text, from, TalkType.User) 这条路可用，
    // 效果等同于玩家在聊天框里打了这行字。
    //
    // 触发方式（全程不碰游戏界面）：
    //   1) 在 persistentDataPath 写 PannyTrainer_Probe.txt（内容随便，存在即生效）
    //   2) 话术写在 PannyTrainer_ProbeLines.txt，每行一条，格式：小人名|话术
    //   3) 进游戏后每 25 秒自动发一条，发完写 PannyTrainer_ProbeResult.txt 并删除触发文件
    // 全部动作同时写进 Player.log（前缀 [ChatProbe]），便于和 ChatOrders/EA 的日志对齐。
    public class ChatProbeComponent : GameComponent
    {
        public ChatProbeComponent(Game g) { }

        const int CheckEvery = 60;      // 每 60 tick 检查一次触发文件
        const int WarmupTicks = 180;    // 开头等 3 秒，避免和读档初期的事件抢
        const int GapTicks = 1500;      // 两条之间隔 25 秒（RimTalk 单次回答通常 5~15 秒）

        static bool rtReady;
        static bool rtBroken;
        static MethodInfo mCacheGet, mGetPlayer;
        static Type tTalkRequest;
        static PropertyInfo pTalkType;
        static object vUser;

        static bool running;
        static int index, nextTick;
        static List<string[]> lines = new List<string[]>();
        static List<string> results = new List<string>();
        static string lastError;

        static string BaseDir => Application.persistentDataPath;
        static string FlagPath => Path.Combine(BaseDir, "PannyTrainer_Probe.txt");
        static string LinesPath => Path.Combine(BaseDir, "PannyTrainer_ProbeLines.txt");
        static string ResultPath => Path.Combine(BaseDir, "PannyTrainer_ProbeResult.txt");

        public override void GameComponentTick()
        {
            try
            {
                if (Find.TickManager == null || Find.TickManager.TicksGame % CheckEvery != 0) return;
                int now = Find.TickManager.TicksGame;

                if (!running)
                {
                    if (!File.Exists(FlagPath)) return;
                    StartRun(now);
                    return;
                }

                if (now < nextTick) return;
                if (index >= lines.Count) { Finish(); return; }

                SendNext(now);
            }
            catch (Exception e)
            {
                // 探针自己绝不能把游戏搞崩：出错就停下并留痕
                Log.Error("[ChatProbe] 探针异常，已停止：" + e);
                running = false;
                TryWrite(ResultPath, "异常终止：" + e.Message + "\n" + string.Join("\n", results.ToArray()));
                TryDelete(FlagPath);
            }
        }

        void StartRun(int now)
        {
            results.Clear();
            lines.Clear();
            lastError = null;

            if (!File.Exists(LinesPath))
            {
                Log.Error("[ChatProbe] 缺少话术文件：" + LinesPath);
                TryDelete(FlagPath);
                return;
            }

            foreach (string raw in File.ReadAllLines(LinesPath))
            {
                string s = (raw ?? "").Trim();
                if (s.Length == 0 || s.StartsWith("#")) continue;
                int bar = s.IndexOf('|');
                if (bar <= 0)
                {
                    Log.Warning("[ChatProbe] 跳过格式不对的行：" + s);
                    continue;
                }
                lines.Add(new[] { s.Substring(0, bar).Trim(), s.Substring(bar + 1).Trim() });
            }

            if (lines.Count == 0)
            {
                Log.Error("[ChatProbe] 话术文件没有有效行。");
                TryDelete(FlagPath);
                return;
            }

            if (!PrepareRimTalk()) { TryDelete(FlagPath); return; }

            running = true;
            index = 0;
            nextTick = now + WarmupTicks;
            Log.Message("[ChatProbe] 开始：共 " + lines.Count + " 条，每条间隔 " + (GapTicks / 60) + " 秒。");
        }

        void SendNext(int now)
        {
            string name = lines[index][0];
            string text = lines[index][1];
            string tag = "第" + (index + 1) + "条｜" + name + "｜" + text;

            Pawn pawn = FindPawn(name);
            if (pawn == null)
            {
                results.Add(tag + "｜失败：地图上找不到这名殖民者");
                Log.Warning("[ChatProbe] " + tag + " → 找不到小人");
                index++;
                nextTick = now + GapTicks;
                return;
            }

            string err = Inject(pawn, text);
            if (err == null)
            {
                results.Add(tag + "｜已投递 @" + DateTime.Now.ToString("HH:mm:ss"));
                Log.Message("[ChatProbe] " + tag + " → 已投递（" + pawn.LabelShort + "）");
            }
            else
            {
                results.Add(tag + "｜失败：" + err);
                Log.Warning("[ChatProbe] " + tag + " → 投递失败：" + err);
            }

            index++;
            nextTick = now + GapTicks;
        }

        void Finish()
        {
            string summary = "[ChatProbe] 完成 " + lines.Count + " 条。\n" + string.Join("\n", results.ToArray());
            Log.Message(summary);
            TryWrite(ResultPath, summary);
            TryDelete(FlagPath);
            running = false;
        }

        /// <summary>把 text 当成玩家对 pawn 说的话投进 RimTalk 队列。返回 null 表示成功，否则是失败原因。</summary>
        static string Inject(Pawn pawn, string text)
        {
            if (!PrepareRimTalk()) return "RimTalk 未就绪";
            try
            {
                object state = mCacheGet.Invoke(null, new object[] { pawn });
                if (state == null) return "取不到该小人的对话状态";

                Type enumType = pTalkType.PropertyType;
                MethodInfo add = state.GetType().GetMethod("AddTalkRequest",
                    new[] { typeof(string), typeof(Pawn), enumType });
                if (add == null) return "找不到 AddTalkRequest(string, Pawn, " + enumType.Name + ")";

                Pawn from = mGetPlayer.Invoke(null, null) as Pawn;
                if (from == null) return "取不到玩家代表（Cache.GetPlayer 返回 null）";

                add.Invoke(state, new[] { (object)text, from, vUser });
                return null;
            }
            catch (Exception e)
            {
                return (e.InnerException ?? e).Message;
            }
        }

        static bool PrepareRimTalk()
        {
            if (rtReady) return true;
            if (rtBroken) return false;
            try
            {
                Type tCache = AccessTools.TypeByName("RimTalk.Data.Cache");
                tTalkRequest = AccessTools.TypeByName("RimTalk.Data.TalkRequest");
                if (tCache == null || tTalkRequest == null)
                {
                    rtBroken = true;
                    Log.Error("[ChatProbe] 找不到 RimTalk.Data.Cache / TalkRequest —— 本功能需要 RimTalk 在场。");
                    return false;
                }
                mCacheGet = AccessTools.Method(tCache, "Get");
                mGetPlayer = AccessTools.Method(tCache, "GetPlayer");
                pTalkType = AccessTools.Property(tTalkRequest, "TalkType");
                if (mCacheGet == null || mGetPlayer == null || pTalkType == null)
                {
                    rtBroken = true;
                    Log.Error("[ChatProbe] RimTalk 反射成员缺失：Cache.Get=" + (mCacheGet != null)
                              + " Cache.GetPlayer=" + (mGetPlayer != null)
                              + " TalkRequest.TalkType=" + (pTalkType != null));
                    return false;
                }
                vUser = Enum.Parse(pTalkType.PropertyType, "User");
                rtReady = true;
                Log.Message("[ChatProbe] RimTalk 反射就绪（TalkType=" + pTalkType.PropertyType.FullName + "）。");
                return true;
            }
            catch (Exception e)
            {
                rtBroken = true;
                Log.Error("[ChatProbe] 反射初始化失败：" + e);
                return false;
            }
        }

        static Pawn FindPawn(string name)
        {
            Map map = Find.CurrentMap;
            if (map == null) return null;
            List<Pawn> pool = map.mapPawns.AllPawnsSpawned.ToList();
            for (int i = 0; i < pool.Count; i++)
            {
                Pawn p = pool[i];
                if (p == null || p.Dead || !p.RaceProps.Humanlike) continue;
                string l = p.LabelShort;
                if (string.IsNullOrEmpty(l)) continue;
                if (l == name) return p;
            }
            // 允许只写名字的前几个字（中文名较长时方便）
            for (int i = 0; i < pool.Count; i++)
            {
                Pawn p = pool[i];
                if (p == null || p.Dead || !p.RaceProps.Humanlike) continue;
                string l = p.LabelShort;
                if (!string.IsNullOrEmpty(l) && (l.StartsWith(name) || name.StartsWith(l))) return p;
            }
            return null;
        }

        static void TryWrite(string path, string content)
        {
            try { File.WriteAllText(path, content); }
            catch (Exception e) { Log.Warning("[ChatProbe] 写结果文件失败：" + e.Message); }
        }

        static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception e) { lastError = e.Message; }
        }

        public override void ExposeData() { }
    }
}
