using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using HarmonyLib;
using Verse;

namespace PannyTrainer
{
    // 开发者模式「调试操作菜单」全量汉化（12-12 窗口四，第二版）。
    //
    // 覆盖：原版 412 个调试项 + 全部 18 个原版分类标题 + 41 个第三方 mod 分类
    // + 308 个第三方 mod 调试项 + 20 个工具项 + 248 条「输出」页 + 47 条「设置」页
    // + 「生成复杂房间」子菜单（defName 与 N threat points 动态项）。
    //
    // 出口：postfix LudeonTK.DebugActionNode.get_LabelNow（菜单项/子项）
    //       prefix  LudeonTK.Dialog_Debug.DoLabel（分类标题）
    // 解析链（结果缓存）：精确命中 → "T: " 前缀 → "N threat points" → "..." 后缀
    //       → Dev In Your Language 的「译文 原文」拼接串做最长后缀反查 → 原样。
    // 只在中文语言下生效；找不到/没命中一律保持原样，绝不抛。
    [StaticConstructorOnStartup]
    public static class DebugMenuZh
    {
        static readonly Dictionary<string, string> Map =
            new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { " droppod", "空投舱" },
            { "+500 kill count", "击杀数 +500" },
            { "10 damage", "10点伤害" },
            { "10 damage until dead", "每次10点伤害直至死亡" },
            { "300 damage", "300点伤害" },
            { "5000 damage", "5000点伤害" },
            { "Abandon Thing", "遗弃物品" },
            { "Ability Costs", "能力消耗" },
            { "Actions", "操作" },
            { "Activate All Building Demands", "激活所有建筑需求" },
            { "Activate All Ideo Roles", "激活所有文化职位" },
            { "Activate HediffGiver", "激活状态施加器" },
            { "Activate HediffGiver World Pawn", "激活世界小人的状态施加器" },
            { "Adaption Progress10 Days", "适应度进度 +10 天" },
            { "Add 10 Support", "增加10点支持度" },
            { "Add 5", "增加5" },
            { "Add 5 days to obligation timer", "义务计时器 +5 天" },
            { "Add Development Point", "添加发展点数" },
            { "Add Dialog", "添加对话" },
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
            { "Add atmosphere gas at mouse", "在鼠标处添加大气气体" },
            { "Add gas...", "添加气体..." },
            { "Add techprint to project", "为项目添加科技图纸" },
            { "Add water mist at mouse", "在鼠标处添加水汽" },
            { "Add/remove pawn relation", "添加/移除小人的关系" },
            { "AddMoeLotlCultFaction", "添加萌螈邪教派系" },
            { "Adjacent Distance Between Layer Tiles", "行星层地块相邻距离" },
            { "Aid Incident Debug", "增援事件调试" },
            { "AlienRace", "异族框架" },
            { "All Apparel Test", "全衣物测试" },
            { "All Apparel Test (8yo, child apparel only)", "全衣物测试（8岁，仅儿童衣物）" },
            { "All Factions", "所有派系" },
            { "All Factions From Pawns", "小人所属的所有派系" },
            { "All Factions To Remove", "待移除的所有派系" },
            { "All Graphics Loaded", "全部图形已加载" },
            { "Allow Undrafted Mech Orders", "允许未征召机械族命令" },
            { "Alpha prefabs", "阿尔法预制体" },
            { "Always Do Lovin", "必定亲密行为" },
            { "Always Negative Catches", "必定负面捕获" },
            { "Always Rare Catches", "必定稀有捕获" },
            { "Always Social Fight", "必定社交斗殴" },
            { "Analysis Details", "分析详情" },
            { "Ancient Junk", "远古垃圾" },
            { "AncientComplex_Mechanitor_Loot", "古代机械师复合体（战利品）" },
            { "AncotLibrary", "绮罗前置库" },
            { "Animal Behavior", "动物行为" },
            { "Animal Breeding", "动物繁殖" },
            { "Animal Combat Balance", "动物战斗平衡" },
            { "Animal Economy", "动物经济" },
            { "Animal Points To Hunt Or Slaughter", "狩猎/屠宰动物点数" },
            { "Animal Special Trainables", "动物特殊可训练项" },
            { "Animal Trade Tags", "动物交易标签" },
            { "Animal Wild Counts On Map", "地图上野生动物数量" },
            { "Animals Basics", "动物基础" },
            { "Animals Ecosystem", "动物生态" },
            { "Anomaly", "异象" },
            { "Anomaly DarkeningFX", "异象暗化特效" },
            { "Apparel Armor", "衣物护甲" },
            { "Apparel By Stuff", "按材质的衣物" },
            { "Apparel Counts For Nudity", "裸体所需衣物数" },
            { "Apparel Insulation", "衣物隔热" },
            { "Apparel Pairs", "衣物配对" },
            { "Apparel Pairs By Thing", "按物品衣物配对" },
            { "Apparel Valid Life Stages", "衣物有效生命阶段" },
            { "Apply damage", "施加伤害" },
            { "Apply techprint on project", "在项目上应用科技图纸" },
            { "Archonexus Allowed Items", "枢纽方尖碑允许物品" },
            { "Ariandel Library", "亚兰德前置库" },
            { "Art Descs Database Tales", "艺术描述：图鉴故事" },
            { "Art Descs Random Tales", "艺术描述：随机故事" },
            { "Art Descs Specific Tale", "艺术描述：指定故事" },
            { "Art Descs Taleless", "艺术描述：无故事" },
            { "Atlas Rebuild", "图集重建" },
            { "Atmosphere Overhaul", "大气大修" },
            { "Attach Custom Fire", "附加自定义火焰" },
            { "Attach Fire", "点燃" },
            { "Autotests", "自动测试" },
            { "Award 10 honor", "授予10点荣誉点数" },
            { "Award 4 honor", "授予4点荣誉点数" },
            { "Backstory Counts Per Tag", "每标签背景故事数" },
            { "Bad Hygiene", "卫生系统" },
            { "BaseGen", "基地生成" },
            { "Battle Royale All PawnKinds", "大乱斗：全部小人类型" },
            { "Battle Royale By Damagetype", "大乱斗：按伤害类型" },
            { "Battle Royale Humanlikes", "大乱斗：类人生物" },
            { "Beauties", "美观度" },
            { "Beggar Quest Items", "乞丐任务物品" },
            { "Benchmark Performance", "性能基准测试" },
            { "Best Thing Request Group", "最佳物品请求组" },
            { "Best relationship with taoist", "与道士关系拉满" },
            { "Biome Animals Spawn Chances", "群落动物生成概率" },
            { "Biome Animals Typical Counts", "群落动物典型数量" },
            { "Biome Plants Expected Count", "群落植物预期数量" },
            { "Biomes", "生态群落" },
            { "Bladder -20%", "膀胱 -20%" },
            { "Bodies", "身体" },
            { "Body Part Tag Groups", "身体部位标签组" },
            { "Body Parts", "身体部位" },
            { "Books", "书籍" },
            { "Bossgroups", "首领组" },
            { "Breach", "突破" },
            { "Break down...", "崩溃..." },
            { "Buildings", "建筑" },
            { "Burning And Smelting Things", "燃烧与熔炼物品" },
            { "CE", "战斗拓展" },
            { "CQF", "自定义任务框架" },
            { "CQF_Cinematic_MapStudio", "过场动画地图工作室" },
            { "CQF_CompositeMap", "复合地图工具" },
            { "CQF_MP_Title", "多人模式标题" },
            { "CQF_MP_ToggleControls", "多人模式控制开关" },
            { "CQF_MapHibernation", "地图休眠" },
            { "CQF_TestDomainExpansion", "领域扩张测试" },
            { "Calculate prefab mods", "计算预制体改造" },
            { "Calculate prefab techs", "计算预制体科技" },
            { "Calculate prefab value", "计算预制体价值" },
            { "Carried Damage To Death", "被搬运时伤害至死" },
            { "Celestial Glow", "天体辉光" },
            { "Celestial debugger", "天体调试器" },
            { "Certainty - 20%", "认可度 -20%" },
            { "Change Camera Config", "更改摄像机配置" },
            { "Change Map", "切换地图" },
            { "Change Pawn To Monolyn", "将小人转为墨诺灵" },
            { "Change Taoist name", "更改道士名字" },
            { "Change Thing Style", "更改物品风格" },
            { "Change Thing Style Player Crafted", "更改物品为玩家制作风格" },
            { "Change camera config", "更改摄像机配置" },
            { "Change stuff", "更换材质" },
            { "Change style", "更改风格" },
            { "Change weather...", "更改天气..." },
            { "Check Reachability", "检查可达性" },
            { "Check Region Listers", "检查区域登记表" },
            { "CheckForJobOverride", "检查工作覆盖" },
            { "ChezhouLib", "车州前置库" },
            { "Clear All Fog", "清除所有迷雾" },
            { "Clear All Gas", "清除所有气体" },
            { "Clear All Sand", "清除所有沙" },
            { "Clear All Snow", "清除所有雪" },
            { "Clear Bound Unfinished Things", "清除绑定的未完成物品" },
            { "Clear Development Points", "清空发展点数" },
            { "Clear Generation Cells", "清除生成格子" },
            { "Clear Landmark", "清除地标" },
            { "Clear Prisoner Interaction Schedule", "清除囚犯互动日程" },
            { "Clear Region Cache", "清除区域缓存" },
            { "Clear SRA_SR Tracker", "清除地砖事件追踪" },
            { "Clear area (rect)", "清空区域（矩形）" },
            { "Clear cached materials", "清除缓存材质" },
            { "Clear local flow", "清除局部气流" },
            { "Clear mutant", "清除变异体" },
            { "Clear suppression schedule", "清除压制日程" },
            { "Clear temp terrain (rect)", "清除临时地形（矩形）" },
            { "Collections Memory Usage", "集合内存占用" },
            { "Colonist Relative Chance", "殖民者亲属概率" },
            { "Column height dump", "导出列高度" },
            { "Compare Line Of Sight", "比较视线" },
            { "Complete Royal Title IX Prerequisite", "完成九阶皇家头衔前置" },
            { "Complete Royal Title VIII Prerequisite", "完成八阶皇家头衔前置" },
            { "Complete Royal Title X Prerequisite", "完成十阶皇家头衔前置" },
            { "Compute network: consistency check", "计算网络：一致性检查" },
            { "Compute network: force reconcile", "计算网络：强制对账" },
            { "Compute network: snapshot", "计算网络：快照" },
            { "Convert To Ideo", "转换为文化" },
            { "Create Baby From Parents (1000x)", "由父母生成婴儿（1000次）" },
            { "Create Colonist Duplicate", "创建殖民者副本" },
            { "Create Prefab", "创建预制件" },
            { "Create baby from parents", "由父母生成婴儿" },
            { "Crops", "作物" },
            { "Cube Descriptions", "立方体描述" },
            { "Current Threat Points", "当前威胁点数" },
            { "Custom Structure Generation", "自定义结构生成" },
            { "Damage Held Pawn To Death", "伤害被持有小人至死" },
            { "Damage Legs", "伤害腿部" },
            { "Damage Test", "伤害测试" },
            { "Damage To Death", "伤害至死" },
            { "Damage Until Down", "伤害至倒地" },
            { "Damage Until Incapable Of Manipulation", "伤害至无法操作" },
            { "Damage selected domain (250)", "伤害选中领域（250）" },
            { "Darklight At Position", "位置暗光值" },
            { "Database Tales Interest", "图鉴故事兴趣度" },
            { "Database Tales List", "图鉴故事列表" },
            { "Debug Build", "调试构建" },
            { "Debug Rebuild All Connections", "重建所有连接(调试)" },
            { "DebugBuild", "调试构建" },
            { "Decree Selection Weights Now", "当前教令选择权重" },
            { "Def Labels", "Def 标签" },
            { "Def Names", "Def 名称" },
            { "Def Names All", "Def 全部名称" },
            { "Default Stuffs", "默认材质" },
            { "Delete Roof Mark Area", "删除屋顶标记区域" },
            { "Destroy", "销毁" },
            { "Destroy All Corpses", "销毁所有尸体" },
            { "Destroy All Hats", "销毁所有帽子" },
            { "Destroy All Plants", "销毁所有植物" },
            { "Destroy All Things", "销毁所有物品" },
            { "Destroy Clutter", "销毁杂物" },
            { "Destroy Map", "销毁地图" },
            { "Destroy Site", "销毁地点" },
            { "Destroy all hostile pawns", "销毁所有敌对小人" },
            { "Destroy all hostile pawns on map", "销毁地图上所有敌对小人" },
            { "Destroy all pawns", "销毁所有小人" },
            { "Destroy factionless animals", "销毁无派系动物" },
            { "Destroy fire", "熄灭火焰" },
            { "Destroy hostile pawns", "销毁敌对小人" },
            { "Destroy non-colonists", "销毁非殖民者" },
            { "Destroy player animals", "销毁玩家动物" },
            { "Detect Region Listers Bugs", "检测区域登记器错误" },
            { "Dev Palette", "开发调色板" },
            { "Difficulty Details", "难度详情" },
            { "Disable Mechs", "禁用机械族" },
            { "Discard", "丢弃" },
            { "Disclear Generation Data", "清除生成数据" },
            { "Discover All Entities", "发现所有实体" },
            { "Discover Hediffs", "发现健康状态" },
            { "Disgenerate By Core", "按核心去生成" },
            { "Display Interactions Info", "显示互动信息" },
            { "Display Relations Info", "显示关系信息" },
            { "Do Next Gen Step", "执行下一步生成" },
            { "Do Voice Call", "播放语音" },
            { "Do incident", "执行事件" },
            { "Do incident x10", "执行事件 x10" },
            { "Do trade caravan arrival...", "执行贸易商队抵达..." },
            { "Draw Attach Points", "绘制附着点" },
            { "Draw Hitbox Size", "绘制碰撞盒尺寸" },
            { "Draw breach path...", "绘制突破路径..." },
            { "Drawer Types", "绘制器类型" },
            { "Drop pod raid at location...", "在指定位置执行空投舱袭击..." },
            { "Drugs", "药物" },
            { "Dump Pawn Atlases", "导出小人图集" },
            { "Dump Static Atlases", "导出静态图集" },
            { "Dump active visuals", "导出当前特效" },
            { "Dump graph structure", "导出图结构" },
            { "Duplicate", "复制" },
            { "Dynamic Draw Things List", "动态绘制列表" },
            { "Dynamic Drawn Things By Category Now", "当前按类别动态绘制物品" },
            { "Dynamic Drawn Things Now", "当前动态绘制物品" },
            { "Economy", "经济" },
            { "Edit Animation...", "编辑动画..." },
            { "Edit effecter...", "编辑效果器..." },
            { "Edit roof (rect)", "编辑屋顶（矩形）" },
            { "Editable Glower Colors", "可编辑辉光颜色" },
            { "Emerge Metalhorrors", "使金属怪形现身" },
            { "Enable Damage", "启用伤害" },
            { "Enable Player Damage", "启用玩家伤害" },
            { "Enable Random Diseases", "启用随机疾病" },
            { "Enable Random Mental States", "启用随机精神状态" },
            { "Enable Storyteller", "启用叙事者" },
            { "Enable Translation Window In English", "翻译窗口以英文显示" },
            { "Enable wound debug draw", "启用伤口调试绘制" },
            { "End Custom Game Condition", "结束自定义游戏条件" },
            { "End Revenant Hypnosis", "结束幽魂催眠" },
            { "End Situation", "结束局势" },
            { "End forced music", "结束强制音乐" },
            { "End game condition...", "结束环境状态..." },
            { "EndCurrentJob(InterruptForced)", "结束当前工作（强制打断）" },
            { "Enslave", "奴役" },
            { "Entities", "实体" },
            { "Equip primary (selected)...", "装备主武器（选中）..." },
            { "Execute raid with faction...", "按派系执行袭击..." },
            { "Execute raid with points...", "按点数执行袭击..." },
            { "Execute raid with specifics...", "按详细参数执行袭击..." },
            { "Explosion...", "爆炸..." },
            { "Export prefab(s)", "导出一组预制体" },
            { "Export rect → PrefabDrop pieces (clipboard)", "导出矩形→空投预制碎片（剪贴板）" },
            { "Face cell (selected)...", "面向格子（选中）..." },
            { "Factions", "派系" },
            { "Factory control panel", "工厂控制面板" },
            { "Fall Color", "秋季颜色" },
            { "Fast Caravans", "快速商队" },
            { "Fast Crafting", "快速制作" },
            { "Fast Ecology", "快速生态" },
            { "Fast Ecology Regrow Rate Only", "仅加快生态再生速度" },
            { "Fast Learning", "快速学习" },
            { "Fast Map Unpollution", "快速地图去污染" },
            { "Fast Monolith Respawn", "巨石快速重生" },
            { "Fast Research", "快速研究" },
            { "Fetch Existing SRA_SR", "获取已有地砖事件" },
            { "Fill All Gas", "填满所有气体" },
            { "Fill All Needs", "填满所有需求" },
            { "Fill Map With Trees", "用树木填满地图" },
            { "Fill map with blind smoke %", "全图填充遮蔽烟雾（%）" },
            { "Fill map with water mist %", "全图填充水汽（%）" },
            { "Finish All Research", "完成所有研究" },
            { "Fix Incantation Execute", "修复咒文执行" },
            { "Flash Blocked Landing Cells", "高亮被阻挡的降落格" },
            { "Flash Closewalk Cell30", "高亮近走格30" },
            { "Flash Direct Flee Dest", "高亮直接逃离目的地" },
            { "Flash Path Costs", "高亮路径代价" },
            { "Flash Random Region Grid", "高亮随机区域网格" },
            { "Flash Shuttle Drop Cells Near", "高亮附近穿梭机降落格" },
            { "Flash Skygaze Cell", "高亮观星格" },
            { "Flash Spectators Cells", "高亮观众格" },
            { "Flash Trade Drop Spot", "高亮贸易投放点" },
            { "Flash TryFindRandomPawnExitCell", "高亮随机小人出口格" },
            { "Flash Walk Path", "高亮行走路径" },
            { "Flavorful Combat Test", "风味战斗测试" },
            { "Floors", "地板" },
            { "Fog (rect)", "迷雾（矩形）" },
            { "Food Poison Chances", "食物中毒概率" },
            { "Food Preferability", "食物偏好度" },
            { "Force Birthday", "强制生日" },
            { "Force End Outpost Raid", "强制结束前哨袭击" },
            { "Force Enemy Assault", "强制敌人进攻" },
            { "Force Enemy Flee", "强制敌人逃跑" },
            { "Force Interaction", "强制互动" },
            { "Force Reform In Current Map", "在当前地图强制文化改革" },
            { "Force Regenerate Region", "强制重新生成区域" },
            { "Force Register Special Pawn", "强制注册特殊小人" },
            { "Force Remove Unused Regions", "强制移除未使用区域" },
            { "Force Ship Countdown", "强制飞船倒计时" },
            { "Force Start Ship", "强制启动飞船" },
            { "Force Stop Worshp Moon", "强制停止拜月" },
            { "Force age reversal demand now", "立即强制要求年龄逆转" },
            { "Force engagement (ToolMapForPawns)", "强制交战（小人工具）" },
            { "Force recycle all visuals", "强制回收所有特效" },
            { "Force sleep", "强制睡眠" },
            { "Force stop music from this mod", "强制停止本模组音乐" },
            { "Force vomit", "强制呕吐" },
            { "Frame profiler", "帧分析器" },
            { "Full Screen Title Test", "全屏标题测试" },
            { "Future Incidents", "未来事件" },
            { "Future Incidents Current Map", "当前地图未来事件" },
            { "Garbage Collect World Pawn", "回收世界小人" },
            { "Gen Steps", "生成步骤" },
            { "General", "通用" },
            { "Generate 200 ritual names", "生成200个仪式名称" },
            { "Generate CreepJoiner...", "生成古怪同伴..." },
            { "Generate Custom Map Data", "生成自定义地图数据" },
            { "Generate Gene Sets X10", "生成基因组合 x10" },
            { "Generate Landmark Screenshots", "生成地标截图" },
            { "Generate Map", "生成地图" },
            { "Generate Map With Caves", "生成带洞穴的地图" },
            { "Generate Pawns Of All Shapes", "生成各种形态的小人" },
            { "Generate Pocket Map", "生成口袋地图" },
            { "Generate missing faction", "生成缺失派系" },
            { "Generate quest", "生成任务" },
            { "Generate quests (1x for each points)", "生成任务（每个点数各1次）" },
            { "Generate quests x#", "生成任务 x数量" },
            { "Generation", "生成器" },
            { "Genes", "基因" },
            { "Get Component Information", "获取组件信息" },
            { "Get Core Rect", "获取核心范围" },
            { "Get Core Size", "获取核心尺寸" },
            { "Get Custom Map Data Information", "获取自定义地图数据信息" },
            { "Get Game Condition Information", "获取游戏条件信息" },
            { "Get Map Information", "获取地图信息" },
            { "Get Quest From Target", "从目标获取任务" },
            { "Get Quest Tag", "获取任务标签" },
            { "Give Ability", "给予能力" },
            { "Give Birth", "分娩" },
            { "Give Psylink", "给予启灵" },
            { "Give Taoist name", "赋予道士名字" },
            { "Give Trait", "给予特质" },
            { "Give ability...", "给予能力…" },
            { "Give bad thought", "给予负面想法" },
            { "Give good thought", "给予正面想法" },
            { "GivePawnMoeLotlQiSkills", "赋予小人萌螈气功技能" },
            { "Gizmo chrome debug", "控件外观调试" },
            { "Global Power Transmitter Debug", "全球电力传输调试" },
            { "Global: collapse sea ice under player colony", "全球：压塌玩家殖民地下的海冰" },
            { "Global: list climate devices", "全球：列出气候设备" },
            { "Global: seed tropical cyclone", "全球：播撒热带气旋" },
            { "Global: seed tropical cyclone (auto site)", "全球：播撒热带气旋（自动选址）" },
            { "Glow At Position", "位置的光照值" },
            { "God Mode", "上帝模式" },
            { "Goto", "前往" },
            { "Grant Immunities", "授予免疫" },
            { "Gravship Building Checklist", "逆重飞船建筑清单" },
            { "Ground All Aerial Vehicles", "使所有飞行器降落" },
            { "Grow Pawn To Maturity", "让小人成长至成年" },
            { "Grow plant 1 day", "植物生长1天" },
            { "Grow plant to maturity", "植物生长至成熟" },
            { "Grow pollution (x10 cell)", "增加污染（x10格）" },
            { "Grow pollution (x100 cell)", "增加污染（x100格）" },
            { "Grow pollution (x1000 cell)", "增加污染（x1000格）" },
            { "Growth Moment Flavor", "成长时刻文案" },
            { "HSV At Position", "位置的颜色(HSV)值" },
            { "Heal World Object", "治疗世界对象" },
            { "Heal random injury (10)", "治疗随机伤势（10处）" },
            { "Hediffs Price Impact", "健康状态价格影响" },
            { "Hits To Kill", "击杀所需命中" },
            { "Honor Availability (slow)", "荣誉点数可得性（慢）" },
            { "Hot Reload Defs", "热重载 Def" },
            { "Hygiene -20%", "清洁度 -20%" },
            { "Ideo Thoughts", "文化想法" },
            { "Ideoligion", "文化" },
            { "Ignore Gravship Range", "忽略逆重飞船范围" },
            { "Incident Chances", "事件概率" },
            { "Incident Chances Sampled", "事件概率采样" },
            { "Incident Targets List", "事件目标列表" },
            { "Incidents", "事件" },
            { "Increment time", "时间推进" },
            { "Infect all wounds of all colonists", "感染所有殖民者的伤口" },
            { "Infection Simulator", "感染模拟器" },
            { "Infection pathway debugger", "感染途径调试器" },
            { "Infections", "感染" },
            { "Ingestible Max Satisfied Title", "可摄入物最高满足头衔" },
            { "Insect", "虫族" },
            { "Inspiration", "灵感" },
            { "Installable Body Parts", "可安装身体部位" },
            { "Instant Recruit", "瞬间招募" },
            { "Instant Visitors Gift", "访客礼物即时" },
            { "Interaction Logs", "互动日志" },
            { "Item Accessibility", "物品可及性" },
            { "Item And Building Acquisition", "物品与建筑获取" },
            { "Joy Givers", "娱乐给予器" },
            { "Joy Jobs", "娱乐工作" },
            { "Joy Kinds", "娱乐类型" },
            { "KCSG", "结构生成框架" },
            { "Key Strings", "键字符串" },
            { "Kidnap colonist", "绑架殖民者" },
            { "Kidnapped Pawns", "被绑架小人" },
            { "Kill", "杀死" },
            { "Kill All Entities", "消灭所有实体" },
            { "Kill Faction Leader", "杀死派系领袖" },
            { "Kill Kidnapped Pawn", "杀死被绑架的小人" },
            { "Kill Random Lent Colonist", "杀死随机借出的殖民者" },
            { "Kill World Pawn", "杀死世界小人" },
            { "Landmark Names", "地标名称" },
            { "Landmarks", "地标" },
            { "Layer pathfinder...", "层级寻路器..." },
            { "Layout metrics dump", "导出布局指标" },
            { "Leak Map", "泄漏地图" },
            { "Lighting", "光照" },
            { "Lightning Strike", "雷击" },
            { "Lightning Strike Delayed", "延迟雷击" },
            { "List Melee Verbs", "列出近战手段" },
            { "List Non-Sellable RK Equipment", "列出鼠族不可出售装备" },
            { "List Solid Backstories", "列表：坚实背景故事" },
            { "Live Pawns Inspiration Chances", "存活小人灵感概率" },
            { "Loaded Assets", "已加载资源" },
            { "Loaded Files For Mod", "查看模组的已加载文件" },
            { "Local: reset compressible stored pressure", "本地：重置可压缩存储压力" },
            { "Local: seed sealed rooms from vanilla vacuum", "本地：用原版真空密封房间" },
            { "Local: spawn natural tornado here", "本地：在此生成自然龙卷风" },
            { "Lock Camera To Thing", "锁定镜头到物品" },
            { "Lock Rotation", "锁定朝向" },
            { "Log Any Player Home Map", "记录玩家本据点地图" },
            { "Log Carpet Palette Mapping", "记录地毯色板映射" },
            { "Log Cell Grid Result", "记录格子网格结果" },
            { "Log Cell Map Data", "记录格子地图数据" },
            { "Log Enroute", "记录在途状态" },
            { "Log Job Details", "记录工作详情" },
            { "Log MVCF ManagedVerbs", "记录托管手段列表" },
            { "Log Map Pollution", "记录地图污染" },
            { "Log Mismatched Layout Factions", "记录布局派系不匹配" },
            { "Log Pathfinder State", "记录寻路器状态" },
            { "Log Planet Layer Connections", "记录行星层连接" },
            { "Log Psychic Ritual Transitions", "记录心灵仪式过渡" },
            { "Log RaceSettings (HAR) state", "记录异族框架设置状态" },
            { "Log Raid Info", "记录袭击信息" },
            { "Log SRA_SR Info", "记录地砖事件信息" },
            { "Log Translation Lookup Errors", "记录翻译查找错误" },
            { "Log Verbs", "记录手段列表" },
            { "Log generated quest savedata", "记录已生成任务的存档数据" },
            { "Log lights affecting cell", "记录影响该格的光源" },
            { "Log unsupported jobs", "记录不支持的工作" },
            { "Loop Gravship Cutscene", "循环逆重飞船过场" },
            { "Lords", "主宰" },
            { "Lotus drop pod test", "莲花空投舱测试" },
            { "LowFPS", "低帧率" },
            { "LumiParticle", "流萤粒子" },
            { "Main story: mech raid tick = 300", "主线剧情：机械袭击刻=300" },
            { "Make +1 day older", "年龄 +1 天" },
            { "Make +1 year older", "年龄 +1 岁" },
            { "Make Faction Leader", "设为派系领袖" },
            { "Make RatkinTest (ForEach)", "创建鼠族测试（逐个）" },
            { "Make RatkinTest (Full)", "创建鼠族测试（全量）" },
            { "Make colony (ancient junk)", "建立殖民地（远古垃圾）" },
            { "Make colony (animals)", "建立殖民地（动物）" },
            { "Make colony (full)", "建立殖民地（完整）" },
            { "Make empty room (rect)", "创建空房间（矩形）" },
            { "Make filth x100", "制造污秽 x100" },
            { "Make guilty", "判定有罪" },
            { "Make injuries permanent", "使伤势永久化" },
            { "Make plant leafless", "使植物无叶" },
            { "Make rock (rect)", "生成岩石（矩形）" },
            { "Manage Event Variables", "管理事件变量" },
            { "Manhunter Results", "狂暴狩猎结果" },
            { "Map", "地图" },
            { "Map Danger", "地图危险度" },
            { "Map Pawns List", "地图小人列表" },
            { "Map noise visualizer", "地图噪声可视化" },
            { "Material Delta", "材质差异" },
            { "Material Report", "材质报告" },
            { "Material Snapshot", "材质快照" },
            { "Max All Passions", "所有兴趣度全满" },
            { "Max All Skills", "所有技能全满" },
            { "Max Development Points", "发展点数全满" },
            { "Max Passion", "兴趣度全满" },
            { "Max Skill", "技能全满" },
            { "Max ghoul upgrades", "食尸鬼升级全满" },
            { "Measure Draw Size", "测量绘制尺寸" },
            { "Measure World Distance", "测量世界距离" },
            { "Mech Cluster Building Selection", "机械集群建筑选择" },
            { "Mechanoid", "机械族" },
            { "Mechanoids", "机械族" },
            { "Medicines", "药品" },
            { "Meditation Foci", "冥想焦点" },
            { "Melee Attack Target", "近战攻击目标" },
            { "Memes And Precepts", "模因与戒律" },
            { "Mental Breaks", "精神崩溃" },
            { "Mental break", "精神崩溃" },
            { "Mental state...", "精神状态..." },
            { "Mesh Pool Stats", "网格池统计" },
            { "Milira Imperium", "米莉拉帝国" },
            { "Min Threat Points", "最小威胁点数" },
            { "Minifiable Tags", "可压缩标签" },
            { "Mining Resource Generation", "采矿资源生成" },
            { "Mission Ancient Complex", "任务：古代复合体" },
            { "Mods", "模组" },
            { "MoeLotlDeBugTools", "萌螈调试工具" },
            { "Monolyn", "墨诺灵" },
            { "More debug actions", "更多调试操作" },
            { "Music", "音乐" },
            { "Music debugger", "音乐调试器" },
            { "Muzzle Flash", "枪口焰" },
            { "Name settlement...", "命名定居点..." },
            { "Names From Rulepack", "规则包取名" },
            { "Natural Rocks", "天然岩石" },
            { "Next Lesson", "下一课" },
            { "Next main menu background", "下一张主菜单背景" },
            { "Nira Metrics Window", "妮拉指标窗口" },
            { "Nivarian", "涅瓦莲" },
            { "No Animals", "无动物" },
            { "Normalize qualities", "归一化品质" },
            { "Nuzzle Pawn", "蹭蹭小人" },
            { "OberoniaAurea", "金鸢尾兰" },
            { "Open Animator", "打开动画器" },
            { "Open Custom UI...", "打开自定义界面…" },
            { "Other", "其他" },
            { "Output", "输出" },
            { "Outputs", "输出" },
            { "Pass To World", "移入世界" },
            { "Path Through Walls", "穿墙寻路" },
            { "Pathing", "寻路" },
            { "Pause On Error", "出错时暂停" },
            { "Pawn Arrival Candidates", "小人到达候选" },
            { "Pawn Column Test", "小人栏列测试" },
            { "Pawn Generation Histogram", "小人生成直方图" },
            { "Pawn Group Gen Sampled", "小人群组生成采样" },
            { "Pawn Groups Made", "已生成小人群组" },
            { "Pawn Kind Ability Check", "小人类型能力检查" },
            { "Pawn Kind Apparel Check", "小人类型服装检查" },
            { "Pawn Kind Gear Sampled", "小人类型装备采样" },
            { "Pawn Kinds Apparel Usage", "小人类型衣物使用" },
            { "Pawn Kinds Basics", "小人类型基础" },
            { "Pawn Kinds Tech Hediff Usage", "小人类型科技部件使用" },
            { "Pawn Kinds Weapon Usage", "小人类型武器使用" },
            { "Pawn Work Disables Sampled", "小人工作禁用采样" },
            { "Pawns", "小人" },
            { "Pawns List All On Map", "地图上全部小人列表" },
            { "Peace Talks Chances", "和谈概率" },
            { "Perf: cycle stress multiplier", "性能：循环压力倍率" },
            { "Perf: toggle render overlay", "性能：切换渲染叠层" },
            { "Performance", "性能" },
            { "Permanent Injury Calculations", "永久伤害计算" },
            { "Pick Copy", "拾取副本" },
            { "Pipe System", "管道系统" },
            { "Plant Counts On Map", "地图上植物数量" },
            { "Plant Current Proportions", "植物当前比例" },
            { "Plants", "植物" },
            { "Play Animation...", "播放动画..." },
            { "Play Ritual Ambience", "播放仪式氛围音" },
            { "Play song...", "播放歌曲..." },
            { "Play sound...", "播放音效..." },
            { "Player Has Grav Engine Test", "玩家持有逆重引擎测试" },
            { "Player Wealth", "玩家财富" },
            { "Pod Contents Possible Defs", "空投舱内容可能定义" },
            { "Pod Contents Test", "空投舱内容测试" },
            { "Pollute (rect)", "污染（矩形）" },
            { "Pollution +1%", "污染 +1%" },
            { "Pollution +25%", "污染 +25%" },
            { "Pollution -25%", "污染 -25%" },
            { "Pop Turret", "弹出炮塔" },
            { "Population Intents", "人口意图" },
            { "Precept Defs", "戒律定义" },
            { "Preview Path", "预览路径" },
            { "Print Leaked Map", "打印泄漏的地图" },
            { "Progress life stage", "推进生命阶段" },
            { "Prosthetics", "假肢" },
            { "Psychic Rituals", "心灵仪式" },
            { "Psychic ritual siege...", "心灵仪式围攻..." },
            { "Push heat...", "注入热量..." },
            { "Quality Generation Data", "品质生成数据" },
            { "Quest Defs", "任务定义" },
            { "Quest Rewards Sampled", "任务奖励采样" },
            { "Quest Selection Weights Now", "当前任务选择权重" },
            { "QuestEditor", "任务编辑器" },
            { "QuestPart test", "任务部件测试" },
            { "Quests", "任务" },
            { "Queue Training Decay", "排队训练衰退" },
            { "Quickspawn mod symbol...", "快速生成模组符号…" },
            { "Quickspawn structure", "快速生成结构" },
            { "Quickspawn structure...", "快速生成结构…" },
            { "Quickspawn...", "快速生成…" },
            { "Races Butchery", "种族屠宰产物" },
            { "Races Food Consumption", "种族食物消耗" },
            { "Raid Arrivemode Sampled", "袭击到达方式采样" },
            { "Raid Faction Sampled", "袭击派系采样" },
            { "Raid Strategy Sampled", "袭击策略采样" },
            { "Raids Info Sampled", "袭击信息采样" },
            { "Raise corpse as shambler", "将尸体复活为蹒跚怪" },
            { "Rand By Curve Tests", "按曲线随机测试" },
            { "Rand Tests", "随机数测试" },
            { "Random Spot Near Thing Avoiding Hostiles", "物品附近避开敌人的随机点" },
            { "RandomSpotJustOutsideColony", "殖民地外随机点" },
            { "Ratkin", "鼠族" },
            { "Ratkin Anomaly", "鼠族异象" },
            { "RavenRace_Core_DebugActions_Label", "渡鸦族核心调试动作" },
            { "RavenRace_Core_DebugActions_Label_2", "渡鸦族核心调试动作2" },
            { "RavenRace_Core_DebugActions_Label_3", "渡鸦族核心调试动作3" },
            { "Rebuild local obstacle mask", "重建本地障碍遮罩" },
            { "Recalculate Path Grid", "重新计算路径网格" },
            { "Recalculate Reachability Grid", "重新计算可达性网格" },
            { "Recalculate threat points", "重新计算威胁点数" },
            { "Recipe Skills", "配方技能" },
            { "Recipes", "配方" },
            { "Recruit", "招募" },
            { "Redesignate SRA_SR", "重新标记地砖事件" },
            { "Reduce royal title", "降低皇家头衔" },
            { "Refog Map", "重新覆盖地图迷雾" },
            { "Regen All Map Mesh Sections", "重新生成所有地图网格区块" },
            { "Regen Section", "重新生成区块" },
            { "Regen glow grid cells (rect)", "重新生成光照网格（矩形）" },
            { "Regenerate All Grids", "重新生成所有网格" },
            { "Regenerate Current Map", "重新生成当前地图" },
            { "Regenerate Current Map Stepped", "分步重新生成当前地图" },
            { "Regenerate Map Features", "重新生成地图特征" },
            { "Regenerate Map With Landmark", "重新生成带地标的地图" },
            { "Regenerate WorldPathGrid", "重新生成世界路径网格" },
            { "Regenerate all colorchannels", "重新生成所有颜色通道" },
            { "Register Psionic Pawn", "注册灵能小人" },
            { "Reinforcement Arms Debug", "增援武器调试" },
            { "Relation", "关系" },
            { "Relic Market Values", "圣物市值" },
            { "Relic Stuffs", "圣物材质" },
            { "Relic Things", "圣物物品" },
            { "Reload Safe Patcher", "重载安全补丁器" },
            { "Remove 10 Support", "减少10点支持度" },
            { "Remove 4 honor", "移除4点荣誉点数" },
            { "Remove 5", "减少5" },
            { "Remove Body Part", "移除身体部位" },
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
            { "Report symbol amount now", "立即上报符号数量" },
            { "Request style change", "请求风格变更" },
            { "Reresolve graphics", "重新解析图形" },
            { "Research Projects", "研究项目" },
            { "Reset", "重置" },
            { "Reset Bossgroup Cooldown", "重置首领组冷却" },
            { "Reset Bossgroup Killed Pawns", "重置首领组已杀小人" },
            { "Reset Manager Icon Position", "重置管理器图标位置" },
            { "Reset age reversal demand", "重置年龄逆转需求" },
            { "Reset pawn render cache", "重置小人渲染缓存" },
            { "Resistance -1", "抵抗 -1" },
            { "Resistance -10", "抵抗 -10" },
            { "Respawn NPCs", "重生非玩家角色" },
            { "Restore Body Part", "恢复身体部位" },
            { "Restore selected domain (250)", "修复选中领域（250）" },
            { "Resurrect", "复活" },
            { "Retroactively Add Landmarks To World", "追溯添加世界地标" },
            { "Reveal Hidden Defs", "显示隐藏的 Def" },
            { "Revert mutant", "还原变异体" },
            { "Reward Tags", "奖励标签" },
            { "Rewards Generation", "奖励生成" },
            { "Rewards Generation Sampled", "奖励生成采样" },
            { "Rigor Mortis", "尸僵" },
            { "RimUnity", "统一渲染" },
            { "Ritual Duration", "仪式时长" },
            { "Roaming Vs Economy", "游荡与经济" },
            { "Rot 1 day", "腐烂1天" },
            { "Rotate", "旋转" },
            { "Rotate Prefab Spawn", "旋转预制件生成" },
            { "Royal Favor Availability", "荣誉点数可得性" },
            { "Royal Titles", "皇家头衔" },
            { "Run Map Generator", "运行地图生成器" },
            { "Run World Pawn Gc", "运行世界小人回收" },
            { "Run World Pawn Mothball", "运行世界小人封存" },
            { "SRA", "地砖框架" },
            { "SRAMod", "地砖模组" },
            { "Save Translation Report", "保存翻译报告" },
            { "Screen EFX clips", "屏幕特效片段" },
            { "Search Ignores Restrictions", "搜索忽略限制" },
            { "Second parent...", "第二亲代…" },
            { "Send To Backrooms", "送往后室" },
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
            { "Set Network Level...", "设置网络等级…" },
            { "Set Passion", "设置兴趣度" },
            { "Set Quality", "设置品质" },
            { "Set Roof Mark Area", "设置屋顶标记区域" },
            { "Set Skill", "设置技能" },
            { "Set Source Precept", "设置来源戒律" },
            { "Set Stuff", "设置材质" },
            { "Set Suppression: 0", "设置压制：0" },
            { "Set Suppression: 100%", "设置压制：100%" },
            { "Set Suppression: 50%", "设置压制：50%" },
            { "Set Xenotype", "设置异种人" },
            { "Set biome", "设置生态群落" },
            { "Set enemy target for (selected)", "为选中者设置敌人目标" },
            { "Set ideo role...", "设置文化职位..." },
            { "Set landmark", "设置地标" },
            { "Set mutant...", "设置变异体..." },
            { "Set pawn as beastly zombie", "将小人设为兽化丧尸" },
            { "Set pawn as flying zombie", "将小人设为飞行丧尸" },
            { "Set pawn as green zombie", "将小人设为绿色丧尸" },
            { "Set pawn as purple zombie", "将小人设为紫色丧尸" },
            { "Set pawn as white zombie", "将小人设为白色丧尸" },
            { "Set royal title", "设置皇家头衔" },
            { "Set temp terrain (rect)", "设置临时地形（矩形）" },
            { "Set terrain (rect)", "设置地形（矩形）" },
            { "SetCurLevel", "设置当前关系等级" },
            { "Settings", "设置" },
            { "Shooting Accuracy", "射击精度" },
            { "Show Beard Frequency", "胡须出现频率" },
            { "Show Cells", "显示格子" },
            { "Show Hidden Info", "显示隐藏信息" },
            { "Show Hidden Pawns", "显示隐藏小人" },
            { "Show Locomotion Urgency", "显示移动紧迫度" },
            { "Show Pawn Lord Job", "显示小人主宰工作" },
            { "Show Registered Special Pawns", "显示已注册的特殊小人" },
            { "Show Replace Dic", "显示替换字典" },
            { "Show more actions", "显示更多操作" },
            { "Show zombie info", "显示丧尸信息" },
            { "Shuttle Defs To Avoid", "穿梭机规避定义" },
            { "Simulate Sanguophage Meeting", "模拟血族会面" },
            { "Simulate Using Steam Deck", "模拟掌机模式" },
            { "Site Part Defs", "地点部件定义" },
            { "SketchGen", "草图生成" },
            { "Skip Gravship Tile Selection", "跳过逆重飞船地块选择" },
            { "Song Selection Data", "选曲数据" },
            { "Sound", "声音" },
            { "Spawn Airdrop", "生成空投" },
            { "Spawn All PawnKinds Test (25 each)", "生成全部小人类型测试（各25个）" },
            { "Spawn And Register StaticID", "生成并注册固定编号" },
            { "Spawn Animal Group", "生成动物群" },
            { "Spawn Boss", "生成首领" },
            { "Spawn Boss Aggressive", "生成首领（激进）" },
            { "Spawn Bossgroup", "生成首领组" },
            { "Spawn Child", "生成儿童" },
            { "Spawn Complex", "生成复杂房间" },
            { "Spawn Continuum AssaultCraft #01", "生成连续体突击艇 #01" },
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
            { "Spawn Prefab Roofed", "生成带屋顶预制体" },
            { "Spawn RK Equipment Per Colonist", "为每名殖民者生成鼠族装备" },
            { "Spawn RK Equipment...", "生成鼠族装备…" },
            { "Spawn Random Caravan", "生成随机商队" },
            { "Spawn Random Faction Base", "生成随机派系基地" },
            { "Spawn Relic", "生成圣物" },
            { "Spawn SRA_SR", "生成地砖事件" },
            { "Spawn Shuttle", "生成穿梭机" },
            { "Spawn Site", "生成地点" },
            { "Spawn Site With Points", "按点数生成地点" },
            { "Spawn Statue Crafted By", "生成由…制作的雕像" },
            { "Spawn Weapon", "生成武器" },
            { "Spawn World Object", "生成世界对象" },
            { "Spawn World Object Layered", "分层生成世界对象" },
            { "Spawn apparel", "生成衣物" },
            { "Spawn cocoon infestation", "生成虫茧感染" },
            { "Spawn damage dummy", "生成伤害假人" },
            { "Spawn domain challenger", "生成领域挑战者" },
            { "Spawn fill area (rect)", "在矩形区域填满生成" },
            { "Spawn fill area (rect)(chance)", "按概率填满区域生成（矩形）" },
            { "Spawn full thing stack", "生成整组物品" },
            { "Spawn meal with specifics...", "生成指定参数的餐食..." },
            { "Spawn particle prefab at cursor", "在光标处生成粒子预制体" },
            { "Spawn rocks (rect)", "生成岩石（矩形）" },
            { "Spawn rocks...", "生成岩石…" },
            { "Spawn roof...", "生成屋顶…" },
            { "Spawn stack of 25", "生成25个一组" },
            { "Spawn stack of 75", "生成75个一组" },
            { "Spawn test drone", "生成测试无人机" },
            { "Spawn thing", "生成物品" },
            { "Spawn thing set", "生成物品集" },
            { "Spawn thing with style", "生成指定风格的物品" },
            { "Spawn thing with wipe mode", "生成物品（指定擦除模式）" },
            { "Spawn unminified thing", "生成未打包的物品" },
            { "Spawn world pawn...", "生成世界小人..." },
            { "Spawning", "生成" },
            { "Start Gathering", "开始集会" },
            { "Start Marriage Ceremony", "开始婚礼" },
            { "Start Prison Break", "发动越狱" },
            { "Start Situation", "开始局势" },
            { "Start slave rebellion (aggressive)", "发动奴隶叛乱（激进）" },
            { "Start slave rebellion (random)", "发动奴隶叛乱（随机）" },
            { "Steam Workshop Status", "创意工坊状态" },
            { "Stock Generation Animals", "库存生成动物" },
            { "Stop mental state", "停止精神状态" },
            { "Storywatcher tick 1 day", "剧情监视器推进1天" },
            { "Structure Color Defs", "结构颜色定义" },
            { "Stuff Beauty", "材质美观度" },
            { "Stuffs", "材质" },
            { "Stun Chances", "眩晕概率" },
            { "Sun Angle", "太阳角度" },
            { "Suppression +10%", "压制 +10%" },
            { "Suppression -10%", "压制 -10%" },
            { "Surgeries", "手术" },
            { "Swim At", "在此游泳" },
            { "System", "系统" },
            { "Tail swing debug", "甩尾调试" },
            { "Tame Animal", "驯服动物" },
            { "Tech Levels", "科技等级" },
            { "Techprints From Factions", "派系科技图纸" },
            { "Techprints From Factions Chances", "派系科技图纸概率" },
            { "Teleport", "传送" },
            { "Teleport pawn (click pawn, then cells)", "传送小人（先点小人再点格子）" },
            { "Teleport: click cell (same pawn repeats)...", "传送：点击格子（同一小人反复）…" },
            { "Teleport: click pawn...", "传送：点击小人…" },
            { "Temperature Data", "温度数据" },
            { "Temperature Overlay Colors", "温度叠层颜色" },
            { "Tend Bleeding Hediffs", "照料流血状态" },
            { "Terrain Affordances", "地形承载属性" },
            { "Terrains", "地形" },
            { "Test Deferred Spawner", "测试延迟生成器" },
            { "Test Flood Unfog", "测试洪水驱散迷雾" },
            { "Test Icon Window", "测试图标窗口" },
            { "Test Math Perf", "测试数学性能" },
            { "Test SteamID Obfuscation", "测试平台ID混淆" },
            { "Test force downed x100", "测试强制倒地 x100" },
            { "Test force kill x100", "测试强制杀死 x100" },
            { "Test generate pawn x1000", "测试生成小人 x1000" },
            { "Test music fadeout and silence", "测试音乐淡出与静音" },
            { "Test time-to-down", "测试倒地时间" },
            { "Text generation", "文本生成" },
            { "Thing Damage Data", "物品伤害数据" },
            { "Thing Fill Percents", "物品填充百分比" },
            { "Thing Fillage And Passability", "物品填充与可通行性" },
            { "Thing Masses", "物品质量" },
            { "Thing Nutritions", "物品营养" },
            { "Thing Path Costs", "物品路径代价" },
            { "Thing Path Costs Ignore Repeaters", "物品路径代价（忽略中继器）" },
            { "Thing Set Maker Possible Defs", "物品集可能定义" },
            { "Thing Set Maker Sampled", "物品集采样" },
            { "Thing Set Maker Tags", "物品集生成器标签" },
            { "Thing Set Maker Test", "物品集测试" },
            { "Thing Smelt Products", "物品熔炼产物" },
            { "Thing Trade Tags", "物品交易标签" },
            { "Things Existing List", "已存在物品列表" },
            { "Things Power And Heat", "物品电力与热量" },
            { "Thirst -20%", "口渴 -20%" },
            { "Thoughts", "想法" },
            { "Threats", "威胁" },
            { "Threats Generator", "威胁生成器" },
            { "Tick Rates", "刻速率" },
            { "Toggle Job Logging", "切换工作日志" },
            { "Toggle MVCF Verb Logging", "切换手段日志" },
            { "Toggle MVCF Verb Score Logging", "切换手段评分日志" },
            { "Toggle Max Move Speed", "切换最大移动速度" },
            { "Toggle Movement", "切换移动" },
            { "Toggle Path Debugging", "切换寻路调试" },
            { "Toggle Pirate Tech Unlock", "切换海盗科技解锁" },
            { "Toggle Power Flow Log", "切换电力流日志" },
            { "Toggle Recruitable", "切换可招募" },
            { "Toggle Stance Logging", "切换姿态日志" },
            { "Toggle immunity", "切换免疫" },
            { "Toggle resources grids drawing", "切换资源网格绘制" },
            { "Toggle verbose loging", "切换详细日志" },
            { "Tools", "工具" },
            { "Trader Animal Tags", "商人动物标签" },
            { "Trader Kind Things", "商人类型物品" },
            { "Trader Kinds", "商人类型" },
            { "Trader Stock Generation", "商人库存生成" },
            { "Trader Stock Generators Defs", "商人库存生成器定义" },
            { "Trader Stock Market Values", "商人库存市值" },
            { "Train Animal", "训练动物" },
            { "Traits Sampled", "特质采样" },
            { "Transfer", "转移" },
            { "Transhumanist Body Parts", "超越者身体部位" },
            { "Translation", "翻译" },
            { "Trigger Custom Game Condition", "触发自定义游戏条件" },
            { "Trigger Date Ritual", "触发日期仪式" },
            { "Trigger Fleck", "触发特效粒子" },
            { "Trigger Maintained Effecter (12s)...", "触发持续效果器（12秒）..." },
            { "Trigger Maintained Effecter (5s)...", "触发持续效果器（5秒）..." },
            { "Trigger Maintained Effecter...", "触发持续效果器..." },
            { "Trigger effecter...", "触发效果器..." },
            { "Trigger transition...", "触发过渡..." },
            { "Try Develop Bound Relation", "尝试建立羁绊关系" },
            { "Try Find Exit", "尝试寻找出口" },
            { "Try Job Giver", "尝试工作给予器" },
            { "Try Joy Giver", "尝试娱乐给予器" },
            { "Try Learning Giver", "尝试学习给予器" },
            { "Try make animal fish for food", "让动物尝试捕鱼觅食" },
            { "Try place direct full stack", "尝试直接放置整组" },
            { "Try place direct stack of 25", "尝试直接放置25个一组" },
            { "Try place direct thing", "尝试直接放置物品" },
            { "Try spawn stack of market value...", "尝试生成指定市值的一堆..." },
            { "Turrets", "炮塔" },
            { "UFHICHE", "联合重工" },
            { "UI", "界面" },
            { "Unfinished Things", "未完成物品" },
            { "Unfog (rect)", "驱散迷雾（矩形）" },
            { "Universal Blueprints", "通用蓝图" },
            { "Unlimited Power", "无限电力" },
            { "Unload Unused Assets", "卸载未使用资源" },
            { "Unlock All Apparel", "解锁所有衣物" },
            { "Unlock Rotation", "解锁朝向" },
            { "Unpollute (rect)", "清除污染（矩形）" },
            { "UpdateTargetMoeLotlAbilityClass", "更新目标萌螈能力职业" },
            { "Use Gen Step", "使用生成步骤" },
            { "Use Scatterer", "使用散布器" },
            { "Vanilla Outposts Expanded", "原版前哨扩展" },
            { "Vehicle Framework", "载具框架" },
            { "View", "视图" },
            { "View Quest Chains", "查看任务链" },
            { "View render tree", "查看渲染树" },
            { "Virtual Records", "虚拟记录" },
            { "Visitor Gift", "访客礼物" },
            { "Visitor Gift Chance", "访客礼物概率" },
            { "Visual Debug Overlay", "可视化调试叠层" },
            { "Void Sculpture Descriptions", "虚空雕塑描述" },
            { "Volcanic Debris", "火山碎屑" },
            { "Volcanic Debris Delayed", "延迟火山碎屑" },
            { "Wall Stuffs", "墙体材质" },
            { "Water Emerge Pawn", "小人出水" },
            { "Weapon Classes", "武器类别" },
            { "Weapon Data Menu", "武器数据菜单" },
            { "Weapon Pairs", "武器配对" },
            { "Weapon Pairs By Thing", "按物品武器配对" },
            { "Weapons Melee", "近战武器" },
            { "Weapons Ranged", "远程武器" },
            { "Wear apparel (selected)", "穿戴衣物（选中）" },
            { "Weather Chances", "天气概率" },
            { "Weather Commonalities", "天气常见度" },
            { "Wild Miss Results", "野生失误结果" },
            { "Will +1", "意志 +1" },
            { "Will -1", "意志 -1" },
            { "Wind Speeds", "风速" },
            { "Wool", "羊毛" },
            { "Word Count", "词数统计" },
            { "Work Disables", "工作禁用" },
            { "Workshop", "创意工坊" },
            { "World Gen Steps", "世界生成步骤" },
            { "World Pawn Dotgraph", "世界小人点状图" },
            { "World Pawn Gc Breakdown", "世界小人回收明细" },
            { "World Pawn List", "世界小人列表" },
            { "World Pawn Mothball Info", "世界小人封存信息" },
            { "World Pawn Relations", "世界小人关系" },
            { "World noise visualizer", "世界噪声可视化" },
            { "World pawns", "世界小人" },
            { "Wound debug export (non-humanlike)", "伤口调试导出（非类人）" },
            { "Write Backstory Translation File", "写出背景故事翻译文件" },
            { "Xenotypes", "异种人" },
            { "YART", "区域调试" },
            { "Yayo's Animation", "呀哟动画" },
            { "[Test1] Spawn Apparel + Workbenches + Weapons", "【测试1】生成衣物+工作台+武器" },
            { "[Test2] Fire All Ratkin Incidents", "【测试2】触发全部鼠族事件" },
            { "activateAllBuildingDemands", "激活所有建筑需求" },
            { "activateAllIdeoRoles", "激活所有文化职位" },
            { "allowUndraftedMechOrders", "允许未征召机械族命令" },
            { "alwaysDoLovin", "必定亲密行为" },
            { "alwaysNegativeCatches", "必定负面捕获" },
            { "alwaysRareCatches", "必定稀有捕获" },
            { "alwaysSocialFight", "必定社交斗殴" },
            { "anomalyDarkeningFX", "异象暗化特效" },
            { "destroy", "摧毁" },
            { "detectRegionListersBugs", "检测区域登记器错误" },
            { "devPalette", "开发调色板" },
            { "editableGlowerColors", "可编辑辉光颜色" },
            { "enableDamage", "启用伤害" },
            { "enablePlayerDamage", "启用玩家伤害" },
            { "enableRandomDiseases", "启用随机疾病" },
            { "enableRandomMentalStates", "启用随机精神状态" },
            { "enableStoryteller", "启用叙事者" },
            { "enableTranslationWindowInEnglish", "翻译窗口以英文显示" },
            { "fastCaravans", "快速商队" },
            { "fastCrafting", "快速制作" },
            { "fastEcology", "快速生态" },
            { "fastEcologyRegrowRateOnly", "仅加快生态再生速度" },
            { "fastLearning", "快速学习" },
            { "fastMapUnpollution", "快速地图去污染" },
            { "fastMonolithRespawn", "巨石快速重生" },
            { "fastResearch", "快速研究" },
            { "godMode", "上帝模式" },
            { "ignoreGravshipRange", "忽略逆重飞船范围" },
            { "instantRecruit", "瞬间招募" },
            { "instantVisitorsGift", "访客礼物即时" },
            { "logMismatchedLayoutFactions", "记录布局派系不匹配" },
            { "logPsychicRitualTransitions", "记录心灵仪式过渡" },
            { "logRaidInfo", "记录袭击信息" },
            { "logTranslationLookupErrors", "记录翻译查找错误" },
            { "loopGravshipCutscene", "循环逆重飞船过场" },
            { "lowFPS", "低帧率" },
            { "noAnimals", "无动物" },
            { "output Translation Source", "输出翻译源文件" },
            { "pathThroughWalls", "穿墙寻路" },
            { "pauseOnError", "出错时暂停" },
            { "playRitualAmbience", "播放仪式氛围音" },
            { "searchIgnoresRestrictions", "搜索忽略限制" },
            { "showHiddenInfo", "显示隐藏信息" },
            { "showHiddenPawns", "显示隐藏小人" },
            { "showLocomotionUrgency", "显示移动紧迫度" },
            { "simulateUsingSteamDeck", "模拟掌机模式" },
            { "skipGravshipTileSelection", "跳过逆重飞船地块选择" },
            { "unlimitedPower", "无限电力" },
        };

        // 后缀反查用：按长度降序，优先匹配更长的原文。LoadOverride 后会重建，故非 readonly。
        static string[] Keys;
        static readonly Dictionary<string, string> Cache =
            new Dictionary<string, string>(StringComparer.Ordinal);
        static readonly Regex ThreatPoints =
            new Regex(@"^(\d[\d,]*) threat points$", RegexOptions.Compiled);
        // defName 形态：无空格、字母开头、含大小写或下划线，长度≥4。
        static readonly Regex DefNameLike =
            new Regex(@"^[A-Za-z][A-Za-z0-9_]{3,}$", RegexOptions.Compiled);
        static Dictionary<string, string> defLabelIndex;   // 懒建：defName → 已汉化 label
        static bool active;

        static DebugMenuZh()
        {
            var ks = new List<string>(Map.Keys);
            ks.Sort(delegate(string a, string b) { return b.Length.CompareTo(a.Length); });
            Keys = ks.ToArray();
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

        // 可选：模组根目录放一份 DebugMenuZh.txt（UTF-8，每行「英文|中文」，# 注释）。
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
                if (n > 0)
                {
                    Cache.Clear();
                    var ks = new List<string>(Map.Keys);
                    ks.Sort(delegate(string a, string b) { return b.Length.CompareTo(a.Length); });
                    Keys = ks.ToArray();
                    Log.Message("[PannyDebugZh] 已加载外部词条 " + n + " 条：" + file);
                }
            }
            catch (Exception e)
            {
                Log.Warning("[PannyDebugZh] 读取外部词条失败：" + e.Message);
            }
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

        static void LabelNowPostfix(ref string __result)
        {
            if (!active) return;
            __result = Resolve(__result);
        }

        static void DoLabelPrefix(ref string label)
        {
            if (!active) return;
            label = Resolve(label);
        }

        static string Resolve(string label)
        {
            if (string.IsNullOrEmpty(label)) return label;
            string hit;
            if (Cache.TryGetValue(label, out hit)) return hit;
            string outLabel = Compute(label) ?? label;
            if (Cache.Count < 8000) Cache[label] = outLabel;
            return outLabel;
        }

        static string Compute(string label)
        {
            string zh;
            if (Map.TryGetValue(label, out zh)) return zh;

            if (label.StartsWith("T: ", StringComparison.Ordinal))
            {
                string inner = label.Substring(3);
                string r = Resolve(inner);
                if (!ReferenceEquals(r, inner) && r != inner) return "工具：" + r;
            }

            Match m = ThreatPoints.Match(label);
            if (m.Success) return m.Groups[1].Value + " 点威胁点数";

            if (label.EndsWith("...", StringComparison.Ordinal))
            {
                string baseLabel = label.Substring(0, label.Length - 3);
                if (Map.TryGetValue(baseLabel, out zh)) return zh + "…";
                if (baseLabel.StartsWith("T: ", StringComparison.Ordinal))
                {
                    string inner = baseLabel.Substring(3);
                    string r = Resolve(inner);
                    if (!ReferenceEquals(r, inner) && r != inner) return "工具：" + r + "…";
                }
            }

            // Dev In Your Language 的「译文 原文」拼接串：按最长原文后缀反查。
            for (int i = 0; i < Keys.Length; i++)
            {
                string k = Keys[i];
                if (label.Length > k.Length + 1 && label[label.Length - k.Length - 1] == ' '
                    && string.CompareOrdinal(label, label.Length - k.Length, k, 0, k.Length) == 0)
                {
                    return Map[k];
                }
            }

            // 子菜单里用 defName 当标签的项：懒建 defName→已汉化 label 索引兜底。
            if (DefNameLike.IsMatch(label))
            {
                EnsureDefIndex();
                if (defLabelIndex != null && defLabelIndex.TryGetValue(label, out zh)) return zh;
            }
            return null;
        }

        // 只建一次；遍历所有 Def 数据库，收录「defName ≠ 已汉化 label」的映射。
        // 全程 try/catch，任何失败都只是放弃兜底，不影响游戏。
        static void EnsureDefIndex()
        {
            if (defLabelIndex != null) return;
            var idx = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                Type gdb = AccessTools.TypeByName("Verse.GenDefDatabase");
                MethodInfo all = gdb == null ? null : AccessTools.Method(gdb, "AllDefTypesWithDatabases");
                if (all == null) { defLabelIndex = idx; return; }
                var types = all.Invoke(null, null) as System.Collections.IEnumerable;
                if (types == null) { defLabelIndex = idx; return; }
                Type defBase = AccessTools.TypeByName("Verse.Def");
                if (defBase == null) { defLabelIndex = idx; return; }
                FieldInfo fName = AccessTools.Field(defBase, "defName");
                FieldInfo fLabel = AccessTools.Field(defBase, "label");
                Type dbOpen = typeof(Verse.DefDatabase<>);
                if (fName == null || fLabel == null || dbOpen == null) { defLabelIndex = idx; return; }
                foreach (object o in types)
                {
                    Type dt = o as Type;
                    if (dt == null || dt.IsGenericType) continue;   // AllDefTypesWithDatabases 产出的是 Def 子类
                    try
                    {
                        Type closed = dbOpen.MakeGenericType(dt);
                        PropertyInfo allDefs = closed.GetProperty("AllDefsListForReading",
                            BindingFlags.Public | BindingFlags.Static);
                        if (allDefs == null) continue;
                        var list = allDefs.GetValue(null, null) as System.Collections.IEnumerable;
                        if (list == null) continue;
                        foreach (object def in list)
                        {
                            if (def == null) continue;
                            try
                            {
                                string dn = fName.GetValue(def) as string;
                                string lb = fLabel.GetValue(def) as string;
                                if (string.IsNullOrEmpty(dn) || string.IsNullOrEmpty(lb)) continue;
                                if (dn == lb) continue;                       // label 就是 defName，无中文，跳过
                                bool cjk = false;
                                for (int i = 0; i < lb.Length; i++)
                                    if (lb[i] >= 0x4E00 && lb[i] <= 0x9FFF) { cjk = true; break; }
                                if (cjk && !idx.ContainsKey(dn)) idx[dn] = lb;
                            }
                            catch { }
                        }
                    }
                    catch { }
                }
            }
            catch (Exception e)
            {
                Log.Warning("[PannyDebugZh] defName 索引构建失败（不影响其余汉化）：" + e.Message);
            }
            defLabelIndex = idx;
        }
    }
}
