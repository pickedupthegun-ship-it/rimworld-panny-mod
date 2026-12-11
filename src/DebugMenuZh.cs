using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using HarmonyLib;
using Verse;

namespace PannyTrainer
{
    // 开发者模式「调试操作菜单」汉化（14 窗口新增，2026-12-12）。
    //
    // 背景：RimWorld 的调试菜单项不是 Def、也不走 Keyed 翻译，它们的标题是 C# 属性
    // （LudeonTK.DebugActionAttribute.name）或方法名字面量，所以官方中文包覆盖不到。
    // 做法：给 DebugActionNode.LabelNow 装 postfix、给 Dialog_Debug.DoLabel 装 prefix，
    // 用一张英文→中文映射表把菜单项与分类标题翻成中文；没命中就保持原样（防御式，绝不抛）。
    //
    // 约束：只在中文语言下生效；不改任何 Def、不写盘、不改游戏文件。
    [StaticConstructorOnStartup]
    public static class DebugMenuZh
    {
        static readonly Dictionary<string, string> Map =
            new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "10 damage", "10点伤害" },
            { "10 damage until dead", "每次10点伤害直至死亡" },
            { "300 damage", "300点伤害" },
            { "5000 damage", "5000点伤害" },
            { "Abandon Thing", "遗弃物品" },
            { "Activate HediffGiver", "激活状态施加器" },
            { "Activate HediffGiver World Pawn", "激活世界小人的状态施加器" },
            { "Adaption Progress10 Days", "适应度进度 +10 天" },
            { "Add 5 days to obligation timer", "义务计时器 +5 天" },
            { "Add Development Point", "添加发展点数" },
            { "Add Game Condition", "添加环境状态" },
            { "Add Gene", "添加基因" },
            { "Add Guest", "添加客人" },
            { "Add Hediff", "添加健康状态" },
            { "Add Infection Pathway", "添加感染途径" },
            { "Add Learning Desire", "添加学习欲望" },
            { "Add Mutator To Current Map Tile", "为当前地图格添加变异器" },
            { "Add Opinion Talks About", "添加关于…的看法" },
            { "Add Precept", "添加戒律" },
            { "Add Prisoner", "添加囚犯" },
            { "Add Sand", "添加沙" },
            { "Add Slave", "添加奴隶" },
            { "Add Snow", "添加雪" },
            { "Add Test Planet Layer", "添加测试行星层" },
            { "Add Trade Ship Of Kind", "添加指定类型的贸易船" },
            { "Add Trait To Unique Weapon", "为独特武器添加特性" },
            { "Add gas...", "添加气体..." },
            { "Add techprint to project", "为项目添加科技图纸" },
            { "Add/remove pawn relation", "添加/移除小人的关系" },
            { "Apply damage", "施加伤害" },
            { "Apply techprint on project", "在项目上应用科技图纸" },
            { "Atlas Rebuild", "图集重建" },
            { "Attach Fire", "点燃" },
            { "Award 10 honor", "授予10点荣誉点数" },
            { "Award 4 honor", "授予4点荣誉点数" },
            { "BaseGen", "基地生成" },
            { "Battle Royale All PawnKinds", "大乱斗：全部小人类型" },
            { "Battle Royale By Damagetype", "大乱斗：按伤害类型" },
            { "Battle Royale Humanlikes", "大乱斗：类人生物" },
            { "Benchmark Performance", "性能基准测试" },
            { "Breach", "突破" },
            { "Break down...", "崩溃..." },
            { "Carried Damage To Death", "被搬运时伤害至死" },
            { "Celestial debugger", "天体调试器" },
            { "Certainty - 20%", "认可度 -20%" },
            { "Change Camera Config", "更改摄像机配置" },
            { "Change Map", "切换地图" },
            { "Change Thing Style", "更改物品风格" },
            { "Change camera config", "更改摄像机配置" },
            { "Change style", "更改风格" },
            { "Change weather...", "更改天气..." },
            { "Check Reachability", "检查可达性" },
            { "Check Region Listers", "检查区域登记表" },
            { "CheckForJobOverride", "检查工作覆盖" },
            { "Clear All Fog", "清除所有迷雾" },
            { "Clear All Gas", "清除所有气体" },
            { "Clear All Sand", "清除所有沙" },
            { "Clear All Snow", "清除所有雪" },
            { "Clear Bound Unfinished Things", "清除绑定的未完成物品" },
            { "Clear Development Points", "清空发展点数" },
            { "Clear Landmark", "清除地标" },
            { "Clear Prisoner Interaction Schedule", "清除囚犯互动日程" },
            { "Clear area (rect)", "清空区域（矩形）" },
            { "Clear cached materials", "清除缓存材质" },
            { "Clear suppression schedule", "清除压制日程" },
            { "Clear temp terrain (rect)", "清除临时地形（矩形）" },
            { "Compare Line Of Sight", "比较视线" },
            { "Convert To Ideo", "转换为文化" },
            { "Create Colonist Duplicate", "创建殖民者副本" },
            { "Create Prefab", "创建预制件" },
            { "Create baby from parents", "由父母生成婴儿" },
            { "Damage Held Pawn To Death", "伤害被持有小人至死" },
            { "Damage Legs", "伤害腿部" },
            { "Damage To Death", "伤害至死" },
            { "Damage Until Down", "伤害至倒地" },
            { "Damage Until Incapable Of Manipulation", "伤害至无法操作" },
            { "Darklight At Position", "位置暗光值" },
            { "Destroy", "销毁" },
            { "Destroy All Corpses", "销毁所有尸体" },
            { "Destroy All Hats", "销毁所有帽子" },
            { "Destroy All Plants", "销毁所有植物" },
            { "Destroy All Things", "销毁所有物品" },
            { "Destroy Clutter", "销毁杂物" },
            { "Destroy Map", "销毁地图" },
            { "Destroy Site", "销毁地点" },
            { "Destroy factionless animals", "销毁无派系动物" },
            { "Destroy fire", "熄灭火焰" },
            { "Destroy non-colonists", "销毁非殖民者" },
            { "Destroy player animals", "销毁玩家动物" },
            { "Disable Mechs", "禁用机械族" },
            { "Discard", "丢弃" },
            { "Discover All Entities", "发现所有实体" },
            { "Discover Hediffs", "发现健康状态" },
            { "Display Interactions Info", "显示互动信息" },
            { "Display Relations Info", "显示关系信息" },
            { "Do Next Gen Step", "执行下一步生成" },
            { "Do Voice Call", "播放语音" },
            { "Do trade caravan arrival...", "执行贸易商队抵达..." },
            { "Draw Attach Points", "绘制附着点" },
            { "Draw breach path...", "绘制突破路径..." },
            { "Drop pod raid at location...", "在指定位置执行空投舱袭击..." },
            { "Dump Pawn Atlases", "导出小人图集" },
            { "Dump Static Atlases", "导出静态图集" },
            { "Duplicate", "复制" },
            { "Edit Animation...", "编辑动画..." },
            { "Edit effecter...", "编辑效果器..." },
            { "Edit roof (rect)", "编辑屋顶（矩形）" },
            { "Emerge Metalhorrors", "使金属怪形现身" },
            { "Enable wound debug draw", "启用伤口调试绘制" },
            { "End Revenant Hypnosis", "结束幽魂催眠" },
            { "End game condition...", "结束环境状态..." },
            { "EndCurrentJob(InterruptForced)", "结束当前工作（强制打断）" },
            { "Enslave", "奴役" },
            { "Equip primary (selected)...", "装备主武器（选中）..." },
            { "Execute raid with faction...", "按派系执行袭击..." },
            { "Execute raid with points...", "按点数执行袭击..." },
            { "Execute raid with specifics...", "按详细参数执行袭击..." },
            { "Explosion...", "爆炸..." },
            { "Face cell (selected)...", "面向格子（选中）..." },
            { "Fill All Gas", "填满所有气体" },
            { "Fill Map With Trees", "用树木填满地图" },
            { "Finish All Research", "完成所有研究" },
            { "Flash Blocked Landing Cells", "高亮被阻挡的降落格" },
            { "Flash Closewalk Cell30", "高亮近走格30" },
            { "Flash Direct Flee Dest", "高亮直接逃离目的地" },
            { "Flash Shuttle Drop Cells Near", "高亮附近穿梭机降落格" },
            { "Flash Skygaze Cell", "高亮观星格" },
            { "Flash Spectators Cells", "高亮观众格" },
            { "Flash Trade Drop Spot", "高亮贸易投放点" },
            { "Flash TryFindRandomPawnExitCell", "高亮随机小人出口格" },
            { "Flash Walk Path", "高亮行走路径" },
            { "Fog (rect)", "迷雾（矩形）" },
            { "Force Birthday", "强制生日" },
            { "Force Enemy Assault", "强制敌人进攻" },
            { "Force Enemy Flee", "强制敌人逃跑" },
            { "Force Interaction", "强制互动" },
            { "Force Reform In Current Map", "在当前地图强制文化改革" },
            { "Force Ship Countdown", "强制飞船倒计时" },
            { "Force Start Ship", "强制启动飞船" },
            { "Force age reversal demand now", "立即强制要求年龄逆转" },
            { "Force sleep", "强制睡眠" },
            { "Force vomit", "强制呕吐" },
            { "Frame profiler", "帧分析器" },
            { "Garbage Collect World Pawn", "回收世界小人" },
            { "Generate 200 ritual names", "生成200个仪式名称" },
            { "Generate CreepJoiner...", "生成古怪同伴..." },
            { "Generate Landmark Screenshots", "生成地标截图" },
            { "Generate Map", "生成地图" },
            { "Generate Map With Caves", "生成带洞穴的地图" },
            { "Generate Pawns Of All Shapes", "生成各种形态的小人" },
            { "Generate Pocket Map", "生成口袋地图" },
            { "Generate quest", "生成任务" },
            { "Generate quests (1x for each points)", "生成任务（每个点数各1次）" },
            { "Generate quests x#", "生成任务 x数量" },
            { "Give Ability", "给予能力" },
            { "Give Birth", "分娩" },
            { "Give Psylink", "给予启灵" },
            { "Give Trait", "给予特质" },
            { "Give bad thought", "给予负面想法" },
            { "Give good thought", "给予正面想法" },
            { "Glow At Position", "位置的光照值" },
            { "Goto", "前往" },
            { "Grant Immunities", "授予免疫" },
            { "Grow Pawn To Maturity", "让小人成长至成年" },
            { "Grow plant 1 day", "植物生长1天" },
            { "Grow plant to maturity", "植物生长至成熟" },
            { "Grow pollution (x10 cell)", "增加污染（x10格）" },
            { "Grow pollution (x100 cell)", "增加污染（x100格）" },
            { "Grow pollution (x1000 cell)", "增加污染（x1000格）" },
            { "HSV At Position", "位置的颜色(HSV)值" },
            { "Heal random injury (10)", "治疗随机伤势（10处）" },
            { "Hot Reload Defs", "热重载 Def" },
            { "Increment time", "时间推进" },
            { "Infection pathway debugger", "感染途径调试器" },
            { "Inspiration", "灵感" },
            { "Kidnap colonist", "绑架殖民者" },
            { "Kill", "杀死" },
            { "Kill Faction Leader", "杀死派系领袖" },
            { "Kill Kidnapped Pawn", "杀死被绑架的小人" },
            { "Kill Random Lent Colonist", "杀死随机借出的殖民者" },
            { "Kill World Pawn", "杀死世界小人" },
            { "Layer pathfinder...", "层级寻路器..." },
            { "Leak Map", "泄漏地图" },
            { "Lightning Strike", "雷击" },
            { "Lightning Strike Delayed", "延迟雷击" },
            { "List Melee Verbs", "列出近战手段" },
            { "Loaded Files For Mod", "查看模组的已加载文件" },
            { "Lock Rotation", "锁定朝向" },
            { "Log Cell Grid Result", "记录格子网格结果" },
            { "Log Cell Map Data", "记录格子地图数据" },
            { "Log Job Details", "记录工作详情" },
            { "Log Map Pollution", "记录地图污染" },
            { "Log Pathfinder State", "记录寻路器状态" },
            { "Log Planet Layer Connections", "记录行星层连接" },
            { "Log generated quest savedata", "记录已生成任务的存档数据" },
            { "Log lights affecting cell", "记录影响该格的光源" },
            { "Make +1 day older", "年龄 +1 天" },
            { "Make +1 year older", "年龄 +1 岁" },
            { "Make Faction Leader", "设为派系领袖" },
            { "Make colony (ancient junk)", "建立殖民地（远古垃圾）" },
            { "Make colony (animals)", "建立殖民地（动物）" },
            { "Make colony (full)", "建立殖民地（完整）" },
            { "Make empty room (rect)", "创建空房间（矩形）" },
            { "Make filth x100", "制造污秽 x100" },
            { "Make guilty", "判定有罪" },
            { "Make injuries permanent", "使伤势永久化" },
            { "Make plant leafless", "使植物无叶" },
            { "Make rock (rect)", "生成岩石（矩形）" },
            { "Map noise visualizer", "地图噪声可视化" },
            { "Max All Passions", "所有兴趣度全满" },
            { "Max All Skills", "所有技能全满" },
            { "Max Development Points", "发展点数全满" },
            { "Max Passion", "兴趣度全满" },
            { "Max Skill", "技能全满" },
            { "Max ghoul upgrades", "食尸鬼升级全满" },
            { "Measure Draw Size", "测量绘制尺寸" },
            { "Measure World Distance", "测量世界距离" },
            { "Melee Attack Target", "近战攻击目标" },
            { "Mental break", "精神崩溃" },
            { "Mental state...", "精神状态..." },
            { "Music debugger", "音乐调试器" },
            { "Name settlement...", "命名定居点..." },
            { "Next Lesson", "下一课" },
            { "Nuzzle Pawn", "蹭蹭小人" },
            { "Pass To World", "移入世界" },
            { "Pawn Kind Ability Check", "小人类型能力检查" },
            { "Pawn Kind Apparel Check", "小人类型服装检查" },
            { "Pick Copy", "拾取副本" },
            { "Play Animation...", "播放动画..." },
            { "Play song...", "播放歌曲..." },
            { "Play sound...", "播放音效..." },
            { "Pollute (rect)", "污染（矩形）" },
            { "Pollution +1%", "污染 +1%" },
            { "Pollution +25%", "污染 +25%" },
            { "Pollution -25%", "污染 -25%" },
            { "Print Leaked Map", "打印泄漏的地图" },
            { "Progress life stage", "推进生命阶段" },
            { "Psychic ritual siege...", "心灵仪式围攻..." },
            { "Push heat...", "注入热量..." },
            { "QuestPart test", "任务部件测试" },
            { "Queue Training Decay", "排队训练衰退" },
            { "Raise corpse as shambler", "将尸体复活为蹒跚怪" },
            { "Random Spot Near Thing Avoiding Hostiles", "物品附近避开敌人的随机点" },
            { "RandomSpotJustOutsideColony", "殖民地外随机点" },
            { "Recalculate threat points", "重新计算威胁点数" },
            { "Recruit", "招募" },
            { "Reduce royal title", "降低皇家头衔" },
            { "Refog Map", "重新覆盖地图迷雾" },
            { "Regen All Map Mesh Sections", "重新生成所有地图网格区块" },
            { "Regen Section", "重新生成区块" },
            { "Regen glow grid cells (rect)", "重新生成光照网格（矩形）" },
            { "Regenerate Current Map", "重新生成当前地图" },
            { "Regenerate Current Map Stepped", "分步重新生成当前地图" },
            { "Regenerate Map Features", "重新生成地图特征" },
            { "Regenerate Map With Landmark", "重新生成带地标的地图" },
            { "Remove 4 honor", "移除4点荣誉点数" },
            { "Remove Game Condition", "移除环境状态" },
            { "Remove Gene", "移除基因" },
            { "Remove Mutator From Current Map Tile", "移除当前地图格的变异器" },
            { "Remove Precept", "移除戒律" },
            { "Remove Sand", "移除沙" },
            { "Remove Snow", "移除雪" },
            { "Remove Test Planet Layer", "移除测试行星层" },
            { "Remove Trait From Unique Weapon", "移除独特武器的特性" },
            { "Remove all traits", "移除所有特质" },
            { "Remove ritual obligation", "移除仪式义务" },
            { "Remove world pawn...", "移除世界小人..." },
            { "Replace All Trade Ships", "替换所有贸易船" },
            { "Request style change", "请求风格变更" },
            { "Reset Bossgroup Cooldown", "重置首领组冷却" },
            { "Reset Bossgroup Killed Pawns", "重置首领组已杀小人" },
            { "Reset age reversal demand", "重置年龄逆转需求" },
            { "Reset pawn render cache", "重置小人渲染缓存" },
            { "Resistance -1", "抵抗 -1" },
            { "Resistance -10", "抵抗 -10" },
            { "Restore Body Part", "恢复身体部位" },
            { "Resurrect", "复活" },
            { "Retroactively Add Landmarks To World", "追溯添加世界地标" },
            { "Reveal Hidden Defs", "显示隐藏的 Def" },
            { "Revert mutant", "还原变异体" },
            { "Rot 1 day", "腐烂1天" },
            { "Rotate", "旋转" },
            { "Rotate Prefab Spawn", "旋转预制件生成" },
            { "Run Map Generator", "运行地图生成器" },
            { "Save Translation Report", "保存翻译报告" },
            { "Set Backstory", "设置背景故事" },
            { "Set Body Type", "设置体型" },
            { "Set Color", "设置颜色" },
            { "Set Faction", "设置派系" },
            { "Set Faction Rect", "矩形区域设置派系" },
            { "Set Faction Relations", "设置派系关系" },
            { "Set Graphics Dirty", "设置图形脏标记" },
            { "Set Head Type", "设置头部类型" },
            { "Set Ideo", "设置文化" },
            { "Set Monolith Level", "设置巨石等级" },
            { "Set Passion", "设置兴趣度" },
            { "Set Quality", "设置品质" },
            { "Set Skill", "设置技能" },
            { "Set Source Precept", "设置来源戒律" },
            { "Set Stuff", "设置材质" },
            { "Set Xenotype", "设置异种人" },
            { "Set biome", "设置生态群落" },
            { "Set enemy target for (selected)", "为选中者设置敌人目标" },
            { "Set ideo role...", "设置文化职位..." },
            { "Set landmark", "设置地标" },
            { "Set mutant...", "设置变异体..." },
            { "Set royal title", "设置皇家头衔" },
            { "Set temp terrain (rect)", "设置临时地形（矩形）" },
            { "Set terrain (rect)", "设置地形（矩形）" },
            { "Simulate Sanguophage Meeting", "模拟血族会面" },
            { "SketchGen", "草图生成" },
            { "Spawn Animal Group", "生成动物群" },
            { "Spawn Bossgroup", "生成首领组" },
            { "Spawn Child", "生成儿童" },
            { "Spawn Complex", "生成建筑群" },
            { "Spawn Faction Leader", "生成派系领袖" },
            { "Spawn Filth", "生成污秽" },
            { "Spawn Flare", "生成耀斑" },
            { "Spawn Fleshmass Heart", "生成血肉心脏" },
            { "Spawn Mech Cluster", "生成机械集群" },
            { "Spawn Newborn", "生成新生儿" },
            { "Spawn Pawn", "生成小人" },
            { "Spawn Pawn With Lifestage", "生成指定生命阶段的小人" },
            { "Spawn Pit Burrow", "生成坑洞" },
            { "Spawn Pit Gate", "生成巨坑" },
            { "Spawn Player Prefab", "生成玩家预制件" },
            { "Spawn Prefab", "生成预制件" },
            { "Spawn Prefab Blueprint", "生成预制件蓝图" },
            { "Spawn Random Caravan", "生成随机商队" },
            { "Spawn Random Faction Base", "生成随机派系基地" },
            { "Spawn Relic", "生成圣物" },
            { "Spawn Shuttle", "生成穿梭机" },
            { "Spawn Site", "生成地点" },
            { "Spawn Site With Points", "按点数生成地点" },
            { "Spawn Statue Crafted By", "生成由…制作的雕像" },
            { "Spawn Weapon", "生成武器" },
            { "Spawn World Object", "生成世界对象" },
            { "Spawn apparel", "生成衣物" },
            { "Spawn cocoon infestation", "生成虫茧感染" },
            { "Spawn fill area (rect)", "在矩形区域填满生成" },
            { "Spawn full thing stack", "生成整组物品" },
            { "Spawn meal with specifics...", "生成指定参数的餐食..." },
            { "Spawn stack of 25", "生成25个一组" },
            { "Spawn stack of 75", "生成75个一组" },
            { "Spawn thing", "生成物品" },
            { "Spawn thing set", "生成物品集" },
            { "Spawn thing with style", "生成指定风格的物品" },
            { "Spawn thing with wipe mode", "生成物品（指定擦除模式）" },
            { "Spawn unminified thing", "生成未打包的物品" },
            { "Spawn world pawn...", "生成世界小人..." },
            { "Start Gathering", "开始集会" },
            { "Start Marriage Ceremony", "开始婚礼" },
            { "Start Prison Break", "发动越狱" },
            { "Start slave rebellion (aggressive)", "发动奴隶叛乱（激进）" },
            { "Start slave rebellion (random)", "发动奴隶叛乱（随机）" },
            { "Stop mental state", "停止精神状态" },
            { "Storywatcher tick 1 day", "剧情监视器推进1天" },
            { "Suppression +10%", "压制 +10%" },
            { "Suppression -10%", "压制 -10%" },
            { "Swim At", "在此游泳" },
            { "Tame Animal", "驯服动物" },
            { "Teleport", "传送" },
            { "Tend Bleeding Hediffs", "照料流血状态" },
            { "Test Deferred Spawner", "测试延迟生成器" },
            { "Test Flood Unfog", "测试洪水驱散迷雾" },
            { "Test force downed x100", "测试强制倒地 x100" },
            { "Test force kill x100", "测试强制杀死 x100" },
            { "Test generate pawn x1000", "测试生成小人 x1000" },
            { "Test music fadeout and silence", "测试音乐淡出与静音" },
            { "Test time-to-down", "测试倒地时间" },
            { "Toggle Job Logging", "切换工作日志" },
            { "Toggle Max Move Speed", "切换最大移动速度" },
            { "Toggle Movement", "切换移动" },
            { "Toggle Path Debugging", "切换寻路调试" },
            { "Toggle Recruitable", "切换可招募" },
            { "Toggle Stance Logging", "切换姿态日志" },
            { "Toggle immunity", "切换免疫" },
            { "Train Animal", "训练动物" },
            { "Transfer", "转移" },
            { "Trigger Date Ritual", "触发日期仪式" },
            { "Trigger Maintained Effecter (12s)...", "触发持续效果器（12秒）..." },
            { "Trigger Maintained Effecter (5s)...", "触发持续效果器（5秒）..." },
            { "Trigger Maintained Effecter...", "触发持续效果器..." },
            { "Trigger effecter...", "触发效果器..." },
            { "Trigger transition...", "触发过渡..." },
            { "Try Develop Bound Relation", "尝试建立羁绊关系" },
            { "Try Job Giver", "尝试工作给予器" },
            { "Try Joy Giver", "尝试娱乐给予器" },
            { "Try Learning Giver", "尝试学习给予器" },
            { "Try make animal fish for food", "让动物尝试捕鱼觅食" },
            { "Try place direct full stack", "尝试直接放置整组" },
            { "Try place direct stack of 25", "尝试直接放置25个一组" },
            { "Try place direct thing", "尝试直接放置物品" },
            { "Try spawn stack of market value...", "尝试生成指定市值的一堆..." },
            { "Unfog (rect)", "驱散迷雾（矩形）" },
            { "Unload Unused Assets", "卸载未使用资源" },
            { "Unlock All Apparel", "解锁所有衣物" },
            { "Unlock Rotation", "解锁朝向" },
            { "Unpollute (rect)", "清除污染（矩形）" },
            { "Use Gen Step", "使用生成步骤" },
            { "Use Scatterer", "使用散布器" },
            { "View render tree", "查看渲染树" },
            { "Visitor Gift", "访客礼物" },
            { "Volcanic Debris", "火山碎屑" },
            { "Volcanic Debris Delayed", "延迟火山碎屑" },
            { "Water Emerge Pawn", "小人出水" },
            { "Wear apparel (selected)", "穿戴衣物（选中）" },
            { "Will +1", "意志 +1" },
            { "Will -1", "意志 -1" },
            { "World noise visualizer", "世界噪声可视化" },
            { "Wound debug export (non-humanlike)", "伤口调试导出（非类人）" },
            { "Write Backstory Translation File", "写出背景故事翻译文件" },
            { "Actions", "操作" },
            { "Do incident", "执行事件" },
            { "Do incident x10", "执行事件 x10" },
            { "More debug actions", "更多调试操作" },
            { "Show more actions", "显示更多操作" },
        };

        static bool active;

        static DebugMenuZh()
        {
            try
            {
                if (!IsChinese())
                {
                    Log.Message("[PannyDebugZh] 当前语言不是中文，调试菜单汉化未启用。");
                    return;
                }
                Type nodeType = AccessTools.TypeByName("LudeonTK.DebugActionNode");
                Type dialogType = AccessTools.TypeByName("LudeonTK.Dialog_Debug");
                if (nodeType == null || dialogType == null)
                {
                    Log.Warning("[PannyDebugZh] 找不到 LudeonTK.DebugActionNode / Dialog_Debug，汉化未启用。");
                    return;
                }
                MethodInfo labelNow = AccessTools.PropertyGetter(nodeType, "LabelNow");
                MethodInfo doLabel = FindDoLabel(dialogType);
                int ok = 0;
                var harmony = new Harmony("panny.trainer.debugmenu.zh");
                if (labelNow != null)
                {
                    harmony.Patch(labelNow, postfix: new HarmonyMethod(
                        typeof(DebugMenuZh).GetMethod(nameof(LabelNowPostfix),
                            BindingFlags.Static | BindingFlags.NonPublic)));
                    ok++;
                }
                if (doLabel != null)
                {
                    harmony.Patch(doLabel, prefix: new HarmonyMethod(
                        typeof(DebugMenuZh).GetMethod(nameof(DoLabelPrefix),
                            BindingFlags.Static | BindingFlags.NonPublic)));
                    ok++;
                }
                active = ok > 0;
                LoadOverride();
                Log.Message("[PannyDebugZh] 调试操作菜单汉化已装 " + ok + "/2（LabelNow=" + (labelNow != null) + "，DoLabel=" + (doLabel != null) + "），词条 " + Map.Count + " 条。");
            }
            catch (Exception e)
            {
                Log.Warning("[PannyDebugZh] 汉化安装失败（不影响游戏）：" + e.Message);
            }
        }

        // 可选：模组根目录放一份 DebugMenuZh.txt（UTF-8，每行「英文|中文」，# 注释），
        // 即可在不重新编译的情况下覆盖/追加词条。
        static void LoadOverride()
        {
            try
            {
                string asmDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                if (string.IsNullOrEmpty(asmDir)) return;
                string modDir = Path.GetDirectoryName(asmDir);
                if (string.IsNullOrEmpty(modDir)) return;
                string file = Path.Combine(modDir, "DebugMenuZh.txt");
                if (!File.Exists(file)) return;
                int n = 0;
                foreach (string raw in File.ReadAllLines(file, Encoding.UTF8))
                {
                    string line = raw == null ? "" : raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                    int bar = line.IndexOf('|');
                    if (bar <= 0 || bar >= line.Length - 1) continue;
                    string en = line.Substring(0, bar).Trim();
                    string zh = line.Substring(bar + 1).Trim();
                    if (en.Length == 0 || zh.Length == 0) continue;
                    Map[en] = zh;
                    n++;
                }
                if (n > 0) Log.Message("[PannyDebugZh] 已加载外部词条 " + n + " 条：" + file);
            }
            catch (Exception e)
            {
                Log.Warning("[PannyDebugZh] 读取外部词条失败：" + e.Message);
            }
        }

        // DoLabel 的签名以本机实测为准：void DoLabel(string label, float columnWidth)
        // 早期版本误写 3 参数导致只装上 1/2；这里按 2→3 参数→按名字兜底。
        static MethodInfo FindDoLabel(Type dialogType)
        {
            try
            {
                MethodInfo m = AccessTools.Method(dialogType, "DoLabel", new[] { typeof(string), typeof(float) });
                if (m != null) return m;
                m = AccessTools.Method(dialogType, "DoLabel", new[] { typeof(string), typeof(float), typeof(float) });
                if (m != null) return m;
                foreach (MethodInfo cand in dialogType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
                {
                    if (cand.Name == "DoLabel") return cand;
                }
            }
            catch { }
            return null;
        }

        static bool IsChinese()
        {
            try
            {
                Type ldb = AccessTools.TypeByName("Verse.LanguageDatabase");
                if (ldb == null) return false;
                FieldInfo af = AccessTools.Field(ldb, "activeLanguage");
                object lang = af == null ? null : af.GetValue(null);
                if (lang == null) return false;
                FieldInfo fn = AccessTools.Field(lang.GetType(), "folderName");
                string folder = fn == null ? null : fn.GetValue(lang) as string;
                return !string.IsNullOrEmpty(folder)
                       && folder.IndexOf("Chinese", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch { return false; }
        }

        // 菜单项（含子菜单）：显示前翻译，未命中保持英文。
        static void LabelNowPostfix(ref string __result)
        {
            if (!active || string.IsNullOrEmpty(__result)) return;
            string zh;
            if (Map.TryGetValue(__result, out zh)) __result = zh;
        }

        // 分类标题（Pawns / Map / Spawning ...）。
        static void DoLabelPrefix(ref string label)
        {
            if (!active || string.IsNullOrEmpty(label)) return;
            string zh;
            if (Map.TryGetValue(label, out zh)) label = zh;
        }
    }
}
