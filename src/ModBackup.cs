using System;
using System.IO;
using System.Linq;
using UnityEngine;
using Verse;

namespace PannyTrainer
{
    // 每次启动游戏时给 Mod 清单拍一张快照（内容有变化才存，最多保留 20 份）。
    // 目的：万一启用列表又被清空或改乱（2026-11-27 出过一次），可以从上一份快照回滚。
    // 只在游戏启动时跑一次，写的是游戏自己的备份目录，不碰游戏任何逻辑。
    [StaticConstructorOnStartup]
    public static class ModBackup
    {
        const int Keep = 20;

        static ModBackup()
        {
            try { Run(); }
            catch (Exception e)
            {
                Log.Warning("[PannyTrainer] Mod 清单快照失败（不影响游戏）: " + e.Message);
            }
        }

        static void Run()
        {
            string root = Application.persistentDataPath;
            string cfg = Path.Combine(root, "Config", "ModsConfig.xml");
            if (!File.Exists(cfg)) return;

            string backupRoot = Path.Combine(root, "PannyTrainer_ModBackups");
            if (!Directory.Exists(backupRoot)) Directory.CreateDirectory(backupRoot);

            string current = File.ReadAllText(cfg);

            // 与最近一份对比：内容一样就不重复存
            DirectoryInfo info = new DirectoryInfo(backupRoot);
            var existing = info.GetDirectories().OrderByDescending(d => d.Name).ToList();
            foreach (DirectoryInfo d in existing)
            {
                string f = Path.Combine(d.FullName, "ModsConfig.xml");
                if (!File.Exists(f)) continue;
                if (File.ReadAllText(f) == current)
                {
                    Log.Message("[PannyTrainer] Mod 清单与最近快照一致，跳过备份（共 " + existing.Count + " 份）");
                    return;
                }
                break;
            }

            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string dst = Path.Combine(backupRoot, stamp);
            Directory.CreateDirectory(dst);
            File.Copy(cfg, Path.Combine(dst, "ModsConfig.xml"), true);
            Log.Message("[PannyTrainer] 已备份 Mod 清单: " + dst);

            // 轮转：只删自己生成的那种"目录里仅一份 ModsConfig.xml"的旧快照
            var all = new DirectoryInfo(backupRoot).GetDirectories().OrderByDescending(d => d.Name).ToList();
            for (int i = Keep; i < all.Count; i++)
            {
                try
                {
                    FileInfo[] only = all[i].GetFiles();
                    if (only.Length == 1 && only[0].Name == "ModsConfig.xml") all[i].Delete(true);
                }
                catch { }
            }
        }
    }
}
