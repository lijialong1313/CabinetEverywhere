using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime.Injection;
using SurvivalLog.ModShared;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SurvivalLog.CabinetEverywhere;

/// <summary>场景视图：Food=食物标签柜+全部冰箱；Material=材料/工具标签柜（不含冰箱与未打标签柜，2026-10-19 定版）；Browser=下拉自由筛选；
/// Fuel=带「燃料」官方标签(tagId 1013，Config_FurnitureTag 实证)的柜子——2026-11-07 燃油发电机 bagtabs 页专属（spec 2026-11-06-fuelgen-cabinet-tabs）。</summary>
public enum ScenarioView { Food, Material, Browser, Fuel }

/// <summary>
/// 储藏柜直达 + 标签筛选/场景视图（原独立 mod CabinetTagFilter 已于 2026-10-17 并回）。
///
/// 1. 直达：让普通储物类家具（储物柜/金属柜/床头柜等）出现在制作类界面的容器页签：
///    a. 白名单注入：把柜子家具 ID 加进 ToolCabinetConfig.CraftSourceFurnitureIds（官方"制作材料源"
///       白名单，原生驱动 工作台/无人机交易/无人机站/粉碎机/温室 五个系统的页签与自动取料，
///       GetAllLinkedOwnerIds 实证遍历 CabinetTabs 参与自动补料）。
///    b. 页签注入：烹饪/老鼠笼/酿酒桶/颜料桶 的容器过滤是内联的"冷链电器"判定（不走白名单），
///       改为向各自 Redux 状态的 BagTabs（ObservableList）追加柜子页签；切换/取放路径
///       ApplySwitchBag→GetBagData(ownerId) 已实证为通用取包，无类型过滤。
/// 2. 筛选/场景视图：按界面 cfg（[Scenario] View_*）固定收窄页签视野（食物/材料），或 Browser
///    模式自绘下拉按官方标签筛选；A/D 步进自动跳过被藏柜子（JS 侧扣发+伪造，DESIGN.md 附录）。
///
/// General.Enabled 总开关（2026-10-24，ModCenter 启停位）：false=白名单注入对称移除
/// （CraftSourceInjector.RemoveAll 按 _added 集合逐条 Remove）并全线停写停注入
/// （Ticker/页签注入/筛选/修剪/袋刷新合并均停）；已打开界面重开后收敛（原生重建页签）。
/// 下次启动不加载（不创建 Ticker、不装合并补丁，零日志零改写）。
///
/// 实证依据见 DESIGN.md（2026-10-10 全程反汇编 + 附录 A/C 取证史）。
/// </summary>
[BepInPlugin(Guid, Name, Version)]
public sealed class CabinetEverywherePlugin : BasePlugin
{
    public const string Guid = "com.local.survivallog.cabineteverywhere";
    public const string Name = "更好的储物系统";  // 2026-11-07 作者令正式更名（原 CabinetEverywhere/储藏柜直达）；GUID/dll/cfg 文件名保持稳定=配置与套件管线零迁移
    public const string Version = "2.5.1";

    internal static new ManualLogSource Log;

    // General.Enabled 总开关（ModCenter 启停位，2026-10-24）：false=对称移除白名单注入并停写停注入；
    // 下次启动不加载（不创建 Ticker、不装合并补丁，零日志零改写）。
    internal static ConfigEntry<bool> Enabled;
    internal static ConfigEntry<bool> EnableCraftSource;
    internal static ConfigEntry<bool> EnableCooking;
    internal static ConfigEntry<bool> CookingFxEnable;
    internal static ConfigEntry<string> IncludeFurnitureIds;
    internal static ConfigEntry<string> ExcludeFurnitureIds;
    internal static ConfigEntry<string> ExcludeBagIds;
    internal static ConfigEntry<bool> FilterEnable;
    // [Rail] Enable 已退役（rail 恒开；绑定删除，老 cfg 残留值忽略）——同 Rail.UniformBagWidth 退役先例。
    // ==== 高度修改批（2026-11-07，spec 2026-11-07-bag-height-design §4.1）====
    // 宽度退役恒 12（Rail.UniformBagWidth 绑定删除，代码常量 RailUi.UniformWidth；老 cfg 残留值忽略）。
    // 高度 15 键逐包/逐组，全部默认 0=恢复原生；上限内建逐包/逐档夹（背包 100（面板仍 30）/柜子 100，2026-11-14 作者令 MaxHeight 键退役不可改；2026-11-27 背包硬上限 30→100）；缩高=越界物品官方掉落（ShrinkDrop）。
    // SettingChanged→RailUi.SizeDirty（帧内主线程重算=立即生效硬验收，勿直调 Il2Cpp）。
    internal static ConfigEntry<int> BackpackHeight;   // 背包链统一行数（全部可穿背包；天赋换包链必须同高，spec §7）
    internal static ConfigEntry<int> DrawerHeight;     // 工作台抽屉基准行数：三档=H/H+1/H+2（升级链保留）
    internal static Dictionary<int, ConfigEntry<int>> HeightByBag; // 13 个单包键（置物架4+工具柜1+冰箱4+载具3+材料架1）
    // 可穿背包名单（背包行数/背包负重/缩高掉落三处共用）。基线=官方背包扩容链
    // （SurvivalPlanningComponent.BagGridBagIdsByInitialBag，1.2.24311 反汇编实证）：初始包 1/8/12
    // 各带 3 档扩容包（12~15=退伍军人，2026-12-16 新增）+ 链外可穿的 2 野外登山包。
    // 首次取用时并上官方 ModRuleApplier.PlayerBagIds()（官方 Mod 规则 bag.player 的「玩家背包」
    // 口径=全部背包链并集）：官方以后加角色/改链自动跟随；取不到（旧版 interop 无此 API/异常）
    // 退回基线。
    internal static int[] BackpackBagIds => _backpackBagIds ??= ResolveBackpackBagIds();
    private static int[] _backpackBagIds;
    private static readonly int[] BackpackBagIdsBaseline = { 1, 2, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15 };
    // 柜宽白名单（十六批）：Access 双名单（ExcludeBagIds/NonStorageBagIds）挡的是页签/筛选语义，
    // 不应连带挡宽度——名单内包的格子是真储物格、宽度照 12 统一（默认 1009 中控台）。
    internal static ConfigEntry<string> SizeIncludeBagIds;
    // ==== 不常用柜子高度批（2026-11-15 二批 17 包）：下拉添加的柜子行数（整串序列化，解析在 RailUi）====
    internal static ConfigEntry<string> UncommonHeights;
    // ==== 负重批（2026-11-07 作者令：背包负重调整新增 + 原独立 mod CabinetBurden 并回）====
    internal static ConfigEntry<int> BackpackBurden;   // 背包负重上限（公斤，0=官方原值，0~1000，写表=kg×1000）
    internal static ConfigEntry<bool> CabinetUnburden; // 柜子负重解放：true=家具储物包负重清零；false=还原
    // 搬运通知合并（2026-11-13 方案 A·V1，PERF_NOTES.md 拆账终审）：批量搬运期间静默界面逐件
    // 刷新（每搬一件=官方整包重建界面 JSON=扩容后批量搬运秒级冻结主因，占 65-80%），批末走
    // 官方 SyncBothBags 整包同步一次=状态完全追平（官方 ExecuteMoveBag 批末同构）。
    internal static ConfigEntry<bool> EnableMoveCoalescer;
    internal static ConfigEntry<bool> ClassicWebViewScrollbars; // v1.8.8 关 fluent 滚动条（环境变量级，重启生效）

    // 场景视图（键=实测 iframe id，T1 report L203-214：Trade 不是 TradeUI、Brew 页 id=BrewPanel）
    internal static ConfigEntry<ScenarioView> ViewCooking, ViewRatCage, ViewBrewPanel, ViewDyePanel, ViewCompressor,
                                              ViewToolTable, ViewShredder, ViewGreenhouseBuild, ViewTrade, ViewDroneHub, ViewFuelGenerator, ViewHeater;
    // EnableFuelGen/EnableHeater/EnableGlistDye/EnableGlistHeater/EnableGlistFuelGen/EnableGlistBasket
    // 已退役（2026-11-16 作者令「glist 必须启用，不留开关不留回退面」）；glist 六页（染料桶/暖炉/
    // 发电机/老鼠笼/酿酒桶/篮子）恒启用。老 cfg 残留值忽略（UniformBagWidth 退役先例）。

    internal static volatile bool Rerun = true;

    public override void Load()
    {
        Log = base.Log;
        // General.Enabled 放最前 Bind（保证 cfg 键已生成后才可能早退）
        Enabled = Config.Bind("General", "Enabled", true,
            "总开关：false=对称移除白名单注入并停写停注入；下次启动不加载。");
        Enabled.SettingChanged += (object s0, System.EventArgs e0) => { Rerun = true; };
        EnableMoveCoalescer = Config.Bind("Perf", "EnableMoveCoalescer", true,
            "批量搬运通知合并：搬运期间暂缓界面逐件刷新（每搬一件官方会整包重建一次界面 JSON——扩容后批量搬运秒级冻结的主因），搬运结束一次性整包同步。false=回原行为。重启生效。");
        ClassicWebViewScrollbars = Config.Bind("Rail", "ClassicWebViewScrollbars", true,
            "v1.8.8 关闭 WebView2 fluent（悬浮式）滚动条：fluent 闲置自动淡出且无视页面 ::-webkit-scrollbar 自定义样式=「轨道常驻但滚动条切柜闪一下消失」的根因；经进程环境变量 WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS 注入 --disable-features（只在游戏进程内生效、落盘零写，需重启游戏生效）。关闭后 railui.css 的 8px 自定义经典滚动条接管：恒久绘制、永不自动隐藏。");
        ApplyWebViewScrollbarEnv();
        // ==== 高度修改批 15 键（spec §4.1 逐字；全部默认 0=恢复原生；宽度恒 12 不可改——
        // 材料架 110009 例外：2026-11-12 作者令开高度，宽保持原生 20=每行件数，不进宽度统一）====
        BackpackHeight = Config.Bind("Rail", "BackpackHeight", 0,
            "背包行数（普通背包/野外登山包/仓管背包/退伍军人背包，含扩容链共 13 包统一——换包逻辑要求链上同高；官方后续新增背包自动跟随；0=恢复原生；手改 cfg 最高 100（ModCenter 面板仍限 30；直接改文件须关游戏改、启动生效）；超过 30 行背包界面会明显变卡）。宽度恒 12。");
        HeightByBag = new Dictionary<int, ConfigEntry<int>>
        {
            { 110002, Config.Bind("Rail", "Height_110002", 0, "小型置物架行数（原生 8；0=恢复原生）。宽恒 12。") },
            { 110001, Config.Bind("Rail", "Height_110001", 0, "中型置物架行数（65 家具：中型置物架/工具柜(70006)/烧烤架等共用；原生 10；0=恢复原生）。宽恒 12。") },
            { 110000, Config.Bind("Rail", "Height_110000", 0, "大型置物架行数（原生 10；0=恢复原生）。宽恒 12。") },
            { 110008, Config.Bind("Rail", "Height_110008", 0, "超大型置物架行数（原生 12；0=恢复原生）。宽恒 12。") },
            { 10007,  Config.Bind("Rail", "Height_10007",  0, "工具柜行数（家具 406；原生 7；0=恢复原生）。宽恒 12。") },
            { 1004,   Config.Bind("Rail", "Height_1004",   0, "双门冰箱行数（12 家具共用：双门冰箱/冰柜/食堂冰箱/冷饮柜/医用冷藏柜等；原生 7；0=恢复原生）。宽恒 12。") },
            { 115000, Config.Bind("Rail", "Height_115000", 0, "双开门冰箱行数（原生 7；0=恢复原生）。宽恒 12。") },
            { 115001, Config.Bind("Rail", "Height_115001", 0, "冰柜行数（5 家具：冰柜/冰箱/豪华版双门冰箱等；原生 10；0=恢复原生）。宽恒 12。") },
            { 115005, Config.Bind("Rail", "Height_115005", 0, "大容量冰柜行数（原生 10；0=恢复原生）。宽恒 12。") },
            { 1021,   Config.Bind("Rail", "Height_1021",   0, "自行车车筐行数（原生 4；0=恢复原生）。宽恒 12。") },
            { 1022,   Config.Bind("Rail", "Height_1022",   0, "小汽车后备箱行数（原生 8；0=恢复原生）。宽恒 12。") },
            { 1023,   Config.Bind("Rail", "Height_1023",   0, "SUV后备箱行数（与门口塑料袋共用包——运行时指派，表无引用；原生 10；0=恢复原生）。宽恒 12。") },
            // 材料架高度批（2026-11-12 作者令）：110009 宽 20=每行可放件数（行长÷材料宽=cap），
            // 高 12=材料行数（MaterialRackRowBuilder.GetRackBagSize 反汇编实证实时直读 Size）。
            // 只开高度——宽保持 20（SizeEnginePoll 宽度段跳过），行数>12 由注入 CSS 给官方面板
            // rackBody 加纵向滚动（原生 12 行内零滚动条零视觉差）。
            { 110009, Config.Bind("Rail", "Height_110009", 0, "材料架行数（家具 205 专属包，原生 12；0=恢复原生）。宽恒 20=每行可放件数，不可改；超过 12 行后官方面板右栏纵向滚动。") },
        };
        DrawerHeight = Config.Bind("Rail", "DrawerHeight", 0,
            "工作台抽屉基准行数：三档=H/H+1/H+2（工作台升级加行语义保留；原生链 5/6/7；0=恢复原生链）。宽恒 12。");
        // 立即生效硬验收（spec §2）：改键即置脏，RailUi.Tick 主线程帧内重算（SettingChanged 线程不定，禁直调 Il2Cpp）
        BackpackHeight.SettingChanged += (object s, System.EventArgs e) => RailUi.SizeDirty = true;
        DrawerHeight.SettingChanged += (object s, System.EventArgs e) => RailUi.SizeDirty = true;
        foreach (var hb in HeightByBag.Values)
            hb.SettingChanged += (object s, System.EventArgs e) => RailUi.SizeDirty = true;
        SizeIncludeBagIds = Config.Bind("Rail", "SizeIncludeBagIds", "1009",
            "柜宽统一的功能包白名单（逗号分隔 BagId）。这些包在 [Access] ExcludeBagIds/代码 NonStorageBagIds 双名单里（页签/筛选语义：不注入不筛选=页签常显，该语义不动），但其格子是真储物格、宽度应随恒定 12 列统一——默认 1009 无人机中控台（2026-11-05 作者复测「宽度不是 12」：Access 排除连带把宽度挡了，同冰箱漏网同病根）。无人机货舱 1008 等也要统一请自行追加；空=不追加。");
        // 不常用柜子高度批（2026-11-15 二批）：面板下拉添加/删除=恢复原生（modcenter.json cabs 正源）。
        // 白名单 23 包见 RailUi.UncommonBagIds（含仓管金属柜族/女大学生储物柜等角色初始家具与
        // 工作台抽屉基准 5010；其中选入制 6 包见 RailUi.OptInBagIds——未配置零写、删除后读档还原）；
        // 白名单外 id 解析时忽略。
        UncommonHeights = Config.Bind("Rail", "UncommonHeights", "",
            "不常用柜子行数清单（\"BagId:行数\" 逗号分隔，如 \"1003:12,5010:10\"）。只收白名单 23 包：1003 橱柜/储物柜/保险箱/书架（原生10）、1006 抽屉柜、110003 床头柜、110004 大衣柜、110005 玄关台、110006 小衣柜、1001 箱子/置物架/小型置物架（原生6）、1002 大储物柜/家中收纳架2/收纳架（原生10）、10002/10005/10006 仓管金属柜族、10008 专属金属柜、10009 女大学生储物柜（原生4）、10003 工具箱、2002 啤酒箱、3003 纸箱堆/手推车、5010 工作台抽屉基准（三档=H/H+1/H+2，与旧 DrawerHeight 键二选一、此处优先）；以上 0=恢复原生；上限 100；宽恒 12。1001/1002/1003 与探索场景储物柜共用包（改高全族一起变）。选入制 6 包：1015/1016/1017 家中收纳架1/2/3（原生 8 列×6/10/10 行）、3002 箱子（保险箱/货栏/货堆等，原生 5 行）、2003 纸箱（原生 3 行）、3001 箱子（货堆/饮料箱/军用托盘货箱等，原生 5 列×3 行）——未添加=完全不动（原生宽高）；添加后宽 12、高 1~100；删除=停止生效，重新读档后还原原生（越界物品按官方规则掉落）。3001/3002/2003 与野外场景箱子共用包，添加即家里野外一起变。ModCenter 面板提供下拉添加，改此值与 15 键同通道帧级生效。");
        UncommonHeights.SettingChanged += (object s, System.EventArgs e) => RailUi.SizeDirty = true;
        // ==== 负重批（[Burden] 区，Rail 区后 Access 区前；Burden 是 OnInit 快照→读档后对已存在容器/已穿背包生效）====
        BackpackBurden = Config.Bind("Burden", "BackpackBurden", 0,
            "背包负重上限（公斤）。0=官方原值；范围 0~1000，写表换算 kg×1000（游戏内部单位=克，UI 显示 Kg）。对全部可穿背包（13 包，官方后续新增自动跟随）统一生效，天赋加成照常独立叠加；改后重新读档对已穿背包生效。");
        CabinetUnburden = Config.Bind("Burden", "CabinetUnburden", true,
            "柜子负重解放（原独立 mod CabinetBurden 并回）：true=储物家具包负重清零（官方无负重语义，柜子界面负重条整行隐藏）；false=恢复官方原值。名单自动发现，默认排除购物车 3/轿车 4；改后重进存档对已存在容器生效。");
        System.EventHandler burdenReload = (object s, System.EventArgs e) => { Rerun = true; };
        BackpackBurden.SettingChanged += burdenReload;
        CabinetUnburden.SettingChanged += burdenReload;
        EnableCraftSource = Config.Bind("Access", "EnableCraftSource", true,
            "白名单注入：工作台/无人机交易/无人机站/粉碎机/温室 的柜子页签与自动取料。");
        EnableCooking = Config.Bind("Access", "EnableCooking", true, "烹饪界面注入柜子页签。");
        // EnableRatCage/EnableBrew/EnableDye 已退役（2026-11-16）：三页 glist 化后 TabInjector 停注；老 cfg 残留值忽略。
        CookingFxEnable = Config.Bind("CookingFx", "Enable", true,
            "烹饪界面改造：菜谱书属性排序标签（饱腹/心态/精力/生命）+这一锅产出属性区间。");
        IncludeFurnitureIds = Config.Bind("Access", "IncludeFurnitureIds", "",
            "追加的家具 ConfigId（逗号分隔，强制加入）。");
        ExcludeFurnitureIds = Config.Bind("Access", "ExcludeFurnitureIds", "313,80033,80164,80158,322,1026,42033,66196,330,384,389,9126,922,923,43001,43003",
            "排除的家具 ConfigId（优先级最高）。默认排除：313/80033/80164/80158/322工具台与工具桌；载具 1026自行车/42033旧SUV；66196染料桶、330/384/389/9126材料堆（四个变体）；922军用物资箱、923垃圾桶、43001宠物食盆、43003自动喂食器。1024购物塑料袋/1025购物车/1027小汽车/1028SUV 2026-11-01 作者令撤出排除（收录为柜子，进直达页签/筛选）。");
        ExcludeBagIds = Config.Bind("Access", "ExcludeBagIds",
            "1008,1009,1014,1050,1060,1062,10001,10004,3001,110010,115002,115004,115006,5001,5002,5003,5004,5005,5006,5007,5008,5009,5011,5014,5015,5016,5017,5018,5019,5020,5021,5022,5023,5024,5026,5028,5030,5101,5102",
            "排除的 BagId（整包系排除）。默认排除非储物容器：厨房电器(5001燃料炉/5002电烤箱/5003微波炉/5004燃气灶/5005榨汁机/5006咖啡机/5011电火锅)、老鼠笼(5007-5009/5014)、粉碎机(5015投料/5016接料)、口粮压制机(5017槽/5018产出)、自动诱捕笼(5019/5021/5022)、暖房工程台(5020)、堆肥箱(115002)、酿酒桶(115004)、调酒台(115006)、饲养食槽(5023禽舍/5024兽笼/5026鱼池)、自动喂食器(5028)、饲养升级暂存(5030)、房车/导弹车待交(5101/5102)、围栏及场景搜刮容器(3001)、吊篮(1050)、无人机货舱(1008)/中控台(1009)、门(1060)、通信设备燃料仓(1062)、窗(1014)、床(10001)、垃圾桶(10004/110010)。其余带储物包家具默认全部生效。");
        FilterEnable = Config.Bind("Filter", "Enable", true,
            "标签筛选总开关：关闭后不注入筛选（场景视图也一并失效，容器页签全部显示）。");
        FilterEnable.SettingChanged += (object s, System.EventArgs e) => { Rerun = true; };

        // 场景视图默认值按 spec 场景表：烹饪/老鼠笼/酿酒/颜料桶/口粮压制机=Food，
        // 工作台/粉碎机/温室=Material，无人机交易/调度机队=Browser（键名=实测页面 id）
        const string viewDesc = "界面视图：Food=食物标签柜+全部冰箱；Material=材料/工具标签柜（不含冰箱与未打标签柜，通信设备等无标签容器不进，要看请切 Browser 选「其他」）；Browser=下拉自由筛选。";
        ViewCooking         = Config.Bind("Scenario", "View_Cooking",         ScenarioView.Food,    "烹饪" + viewDesc);
        ViewRatCage         = Config.Bind("Scenario", "View_RatCage",         ScenarioView.Food,    "老鼠笼" + viewDesc);
        ViewBrewPanel       = Config.Bind("Scenario", "View_BrewPanel",       ScenarioView.Food,    "酿酒桶" + viewDesc);
        ViewDyePanel        = Config.Bind("Scenario", "View_DyePanel",        ScenarioView.Food,    "颜料桶" + viewDesc);
        ViewCompressor      = Config.Bind("Scenario", "View_Compressor",      ScenarioView.Food,    "口粮压制机" + viewDesc);
        ViewToolTable       = Config.Bind("Scenario", "View_ToolTable",       ScenarioView.Material, "工作台" + viewDesc);
        ViewShredder        = Config.Bind("Scenario", "View_Shredder",        ScenarioView.Material, "粉碎机" + viewDesc);
        ViewGreenhouseBuild = Config.Bind("Scenario", "View_GreenhouseBuild", ScenarioView.Material, "温室工程台" + viewDesc);
        ViewTrade           = Config.Bind("Scenario", "View_Trade",           ScenarioView.Browser, "无人机交易" + viewDesc);
        ViewDroneHub        = Config.Bind("Scenario", "View_DroneHub",        ScenarioView.Browser, "调度机队（无人机站）" + viewDesc);
        // Fuel 视图（燃料标签 1013 柜）当前仅本页消费；Browser/其他视图照常可指派（spec §5.4）
        ViewFuelGenerator   = Config.Bind("Scenario", "View_FuelGenerator",   ScenarioView.Fuel,
            "燃油发电机（Fuel=只显示带「燃料」标签的柜子；spec 2026-11-06-fuelgen-cabinet-tabs）" + viewDesc);
        // 暖炉（bagtabs 族第二页，暖炉移植批 2026-11-07）：Fuel 视图默认与发电机同视角（烧火同语义）
        ViewHeater          = Config.Bind("Scenario", "View_Heater",          ScenarioView.Fuel, "暖炉" + viewDesc);
        // EnableFuelGen/EnableHeater/EnableGlistDye/EnableGlistHeater/EnableGlistFuelGen/EnableGlistBasket
        // 已退役（2026-11-16 作者令「glist 必须启用，不留开关不留回退面」）：六 glist 页恒启用；老 cfg 残留值忽略。

        System.EventHandler reload = (object s, System.EventArgs e) => { Rerun = true; };
        IncludeFurnitureIds.SettingChanged += reload;
        ExcludeFurnitureIds.SettingChanged += reload;
        ExcludeBagIds.SettingChanged += reload;
        EnableCraftSource.SettingChanged += reload;
        EnableCooking.SettingChanged += reload;
        ViewCooking.SettingChanged += reload;
        ViewRatCage.SettingChanged += reload;
        ViewBrewPanel.SettingChanged += reload;
        ViewDyePanel.SettingChanged += reload;
        ViewCompressor.SettingChanged += reload;
        ViewToolTable.SettingChanged += reload;
        ViewShredder.SettingChanged += reload;
        ViewGreenhouseBuild.SettingChanged += reload;
        ViewTrade.SettingChanged += reload;
        ViewDroneHub.SettingChanged += reload;
        ViewFuelGenerator.SettingChanged += reload;
        ViewHeater.SettingChanged += reload;

        // General.Enabled=false：不启 Ticker/不装合并补丁，零日志零改写
        //（白名单本会话从未注入，无需移除；运行中关闭由 AccessTicker 首行门处理）
        if (!Enabled.Value) return;

        RailBridge.Install();

        if (!ClassInjector.IsTypeRegisteredInIl2Cpp<AccessTicker>())
            ClassInjector.RegisterTypeInIl2Cpp<AccessTicker>();
        var go = new GameObject("CabinetEverywhere.Ticker");
        Object.DontDestroyOnLoad(go);
        go.AddComponent<AccessTicker>();
        Log.LogInfo("[CabinetEverywhere] loaded：白名单注入=" + EnableCraftSource.Value +
                    "，页签注入=烹饪(" + EnableCooking.Value + ")，glist 六页恒开（鼠/酿/染/暖炉/发电机/篮子）");
        Log.LogInfo("[CERail] 通道模式：推送/注入/进度走双参无回调 (js, null)，JS→C# " +
                    (RailBridge.Installed ? "走 vuplex.postMessage 主动通知（零轮询）" : "降级回 0.5s 轮询"));
        // fork 补丁（2026-12-19）：原版此处挂 ModShared.WelcomeTip 署名气泡（每次进档弹
        // 「MOD作者Night免费分享…」广告条）——按用户要求移除自身挂载，并挂 AdSilencer
        // 拦截其余套件 mod 内嵌的同款署名气泡（两条官方气泡通道前缀过滤）。
        AdSilencer.Install();

        // 袋刷新帧尾合并（一次做一次算）：默认行为
        RefreshCoalescer.Install();
        // TradeFx 官方刷新事件（第 4 个 patch，实机批改二批）：Reducer_Web_TradeUI.Refresh
        // postfix 置事件位，AccessTicker.Update 每帧 TradeFx.FastPoll 消费——官方状态落定即推，
        // 治 0.5s 轮询落在官方 DOM 半渲染瞬间的竞态（BT ValuesOnRefresh 同款事件驱动）
        TradeFxRefreshHook.Install();
        // 交易页货舱物品表护持（2026-11-15）：筛选收窄页签后，给出柜物品表补回 TabItems
        // ——货舱栏物品不随筛选消失（postfix 挂官方 RebuildBagTabs；取证见 TabGate.cs 尾类）
        TradeTabItemsFix.Install();
        // CookingFx 官方刷新沿（2026-11-15 批改9②）：Reducer_Web_Cooking.RefreshRecipeList postfix
        // 置事件位，AccessTicker.Update 每帧 CookingFx.FastPoll 消费——开界面/换食材后区间与排序
        // 数值帧级推送（治 0.5s 轮询可感延迟；TradeFxRefreshHook 同款架构）
        CookingFxRefreshHook.Install();
        TabInjector.InstallOpenHooks();
        BartendGlobal.Install();
        // 尺寸抢写钩（读档掉物品修复 2026-11-12）：读档表回原生+物品按原生校验越界官方掉落
        // ——ItemManager 启动族 prefix 抢写 + 帧级 SizeGuard 守卫（RailUi.FastPoll）
        SizeGuardHook.Install();
        // 搬运通知合并（2026-11-13 方案 A·V1）：批量搬运批末整包同步——治全部存入/取出等
        // 批量搬运的秒级单帧冻结（PERF_NOTES.md 拆账：每件 3002/3005→BuildBagJson 整包重建占 65-80%）
        MoveNotifyCoalescer.Install();
        // 变化信号（2026-11-14 数据链瘦身）：挂官方物品通知 → 脏标记（事件驱动推送，替代轮询签名）
        ItemChangeSignal.Install();
        // 官方「整理冷藏/材料」预览跳过（2026-11-29 实机探针：背包侧每次刷新都重跑，各 ≈800ms；作者定案按钮不要了）
        QuickStoreSkip.Install();
        // 关页动作标记跳过（2026-11-14 官方成本拦截）：LogicAdapter 九页无门扇出，页面已关仍全量重算
        StaleMarksGuard.Install();
    }

    private static int[] ResolveBackpackBagIds()
    {
        try { return UnionOfficialPlayerBags(); }
        catch (Exception e)
        {
            Log.LogWarning("[CabinetEverywhere] 官方 PlayerBagIds 取不到，背包名单退回内置基线：" + e.Message);
            return BackpackBagIdsBaseline;
        }
    }

    /// <summary>单独成方法：旧版 interop 无此 API 时本方法 JIT 失败的异常由调用方接住。</summary>
    private static int[] UnionOfficialPlayerBags()
    {
        var set = new HashSet<int>(BackpackBagIdsBaseline);
        var official = GameCore.HotUpdate.ModRuleApplier.PlayerBagIds();
        for (int i = 0; i < official.Count; i++) set.Add(official[i]);
        var ids = new int[set.Count];
        set.CopyTo(ids);
        Array.Sort(ids);
        return ids;
    }

    /// <summary>
    /// v1.8.8 fluent 滚动条关闭（作者实测：轨道常驻但 thumb 随切柜「闪一下然后消失」=fluent
    /// 渲染无视页面 ::-webkit-scrollbar 样式；overflow-y:scroll 与自定义样式两轮 CSS 都治不了）。
    /// WebView2 loader 原生支持进程级 WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS（
    /// CreateCoreWebView2Environment 时与 options 参数合并），注入 --disable-features 关 fluent
    /// 系 feature——此后 railui.css 的 8px 自定义经典滚动条接管：恒久绘制、永不自动隐藏、槽宽恒定。
    /// 只在游戏进程内生效、零落盘；已有 --disable-features 时把 feature 名追加进列表（不覆盖）。
    /// 链路时序：BepInEx chainloader（本方法）先于游戏首块 WebView 环境创建，变量来得及。
    /// </summary>
    private static void ApplyWebViewScrollbarEnv()
    {
        if (!Enabled.Value || ClassicWebViewScrollbars == null || !ClassicWebViewScrollbars.Value) return;
        const string varName = "WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS";
        const string feats = "msFluentScrollbars,msFluentScrollbar,msOverlayScrollbar,OverlayScrollbar,FluentScrollbar";
        try
        {
            var cur = Environment.GetEnvironmentVariable(varName);
            if (!string.IsNullOrEmpty(cur) && cur.IndexOf("msFluentScrollbars", StringComparison.Ordinal) >= 0)
            {
                Log.LogInfo("[CERail] WEBVIEW2 滚动条：环境变量已含 fluent 禁用，跳过");
                return;
            }
            string next;
            if (string.IsNullOrEmpty(cur))
                next = "--disable-features=" + feats;
            else if (cur.IndexOf("--disable-features=", StringComparison.Ordinal) >= 0)
                next = cur + "," + feats;
            else
                next = cur + " --disable-features=" + feats;
            Environment.SetEnvironmentVariable(varName, next);
            Log.LogInfo("[CERail] WEBVIEW2 滚动条：注入 --disable-features=" + feats + "（原值=" + (cur ?? "<空>") + "）");
        }
        catch (Exception e)
        {
            Log.LogWarning("[CERail] WEBVIEW2 滚动条环境变量注入失败（fluent 可能仍生效）: " + e.Message);
        }
    }
}

internal sealed class AccessTicker : MonoBehaviour
{
    public AccessTicker(IntPtr ptr) : base(ptr) { }
    public AccessTicker() { }

    private float _fastCheck;          // 页签注入轮询（0.5s，仅目标界面打开时）
    private string _lastOpenPage;      // 储物界面打开沿/切页（按需扫描触发①，数据链瘦身 §F）

    public void Update()
    {
        try
        {
            // 帧尾合并补派：必须每帧最先跑（在 0.5s 门闩之前）
            RefreshCoalescer.Flush();
            // v1.8.9 Bug4 帧级快通道：官方排序/搬运改叠数 ≤1 帧检出并重推（替代 0.5s 泵量化等待，
            // 「一键整理响应 2s+」排查修复）；空闲≈零开销，重活仍在 0.5s Tick
            RailUi.FastPoll();
            // CookingFx 批改9②：官方刷新沿当帧推（事件位消费，空闲零开销）
            CookingFx.FastPoll();
            // glist 键盘门（实机批改#5）：Dye/Heater 页激活期间 SetKeyboardEnabled+IME On
            //（搜索框可输入+中文——PlanPick 装机实证方案同款，内部 0.3s 节流）
            RailUi.GlistKeyboardTick();
            // 按需扫描触发①（数据链瘦身 §F，原 5s 定时器退役）：储物界面关闭→打开沿/切页 →
            // 现扫柜子名单+元数据+筛选数据。置于 TabInjector.FastPoll 之前同帧完成——首开页签
            // 瞬帧注入与首推数据都取到新名单（新放柜子打好标签即显，零陈旧）。
            if (CabinetEverywherePlugin.Enabled == null || CabinetEverywherePlugin.Enabled.Value)
            {
                string openPage = RailData.ActivePageCached();
                if (!string.Equals(openPage, _lastOpenPage, StringComparison.Ordinal))
                {
                    if (_lastOpenPage == "BackpackUI") CabinetCatalog.MarkStale();
                    _lastOpenPage = openPage;
                    if (openPage != null && !CabinetEverywherePlugin.Rerun) SlowPass(false);
                }
            }
            // v1.8.9 十三批：开界面瞬帧注入柜子页签（0.5s 轮询量化是首开闪烁根源——首推只带
            // 原生背包+冰箱；每帧只查翻转，开界面那帧抢在首推序列化前注入全量；稳态零动作）
            TabInjector.FastPoll();
            // 二十批：开界面短窗每帧抢跑——视图修剪+抽屉页签随官方数组建成那帧落地（治开页闪全量）
            TabGate.FastPoll();
            DrawerTabs.FastPoll();
            // 交易页柜子页签补挂（回应求助路官方收集缺位，TradeTabs 头注释反汇编取证）
            TradeTabs.FastPoll();
            // TradeFx 官方刷新事件消费（实机批改二批）：Refresh postfix 置位→当帧重建推送，
            // 治 0.5s 轮询落在官方 DOM 半渲染瞬间的竞态
            TradeFx.FastPoll();
            Tick(Time.deltaTime);
        }
        catch { /* 单帧异常不终止轮询 */ }
    }

    private void Tick(float dt)
    {
        // General.Enabled 总开关：false=白名单注入对称移除（_added 逐条 Remove，幂等：移除后
        // _added 空则静默空操作）并全线停写停注入；已打开界面重开后收敛（原生重建页签）。
        // Load 阶段 false 时 Ticker 不会创建，本分支覆盖运行中关闭（ModCenter 写 cfg 热生效）。
        if (CabinetEverywherePlugin.Enabled != null && !CabinetEverywherePlugin.Enabled.Value)
        {
            CraftSourceInjector.RemoveAll();
            BagBurden.SyncDisabled(); // 负重批对称还原（幂等降载：还原一遍后空转，SlowTick 重新接管时再武装）
            return;
        }

        // 按需慢通道（数据链瘦身 §F——原 5s 定时器退役）。四触发点：③ cfg 变更/首次（Rerun，
        // 全套）+调试 dump 标志（此处）；① 开页沿（Update 内）；② 一键入库执行前（OpStoreAll）；
        // ④ 读档（ReapplyOnBattleStart，含 BagBurden 收敛）。
        if (CabinetEverywherePlugin.Rerun)
        {
            if (!SlowPass(true)) return; // 配置表未就绪：Rerun 保留下帧重试（原 5s 通道同款语义）
            CabinetEverywherePlugin.Rerun = false;
        }

        // 页签注入（烹饪/老鼠笼/酿酒/颜料桶）：读慢通道刷新的柜子子集 HomeInstances，0.5s 轮询补挂
        _fastCheck += dt;
        if (_fastCheck < 0.5f) return;
        _fastCheck = 0f;
        TabInjector.PollAll();
        // 十八批：抽屉页签（交易/粉碎机）——全局抽屉包补进两页页签（DrawerTabs 内自带
        // General/EnableCraftSource 门；owner=WorkbenchDrawerConfig 常量直读）
        DrawerTabs.PollAll();
        // 交易页柜子页签补挂（回应求助路官方收集缺位——覆盖 roster→pick 页中重建；TradeTabs 头注释）
        TradeTabs.PollAll();
        // TradeFx 批1：交易页数值（A3 chips/A4 天平数字）0.5s 轮询——签名门控在 TradeFx.Poll
        // 首行（RailUi.Enabled 门+静置零重算；推送=TabGate 式独立通道 __CERAIL_TRADEFX__）
        TradeFx.Poll();
        // CookingFx 批1/批2：烹饪页排序 chips+这一锅区间——探活注入+静态表/图标包一次性推
        // （门控在 CookingFx.Poll 首行：[CookingFx] Enable+烹饪 UI 活跃，全关零注入零推送）
        CookingFx.Poll();
        // 篮子救援 glist（basket spec §5.1）：BackpackUI 篮子模式 0.5s 轮询——篮子态门+签名门控
        // 在 BasketGlist.Poll 首行；产出 BasketJson/Dirty 由 RailData 契约（ctx.basket）携带推出，
        // 非独立通道；须先于 RailUi.Tick（同帧 BuildJson 取到新鲜值）
        BasketGlist.Poll();
        LogisticsGlist.Poll();

        // CERail 数据推送（T6 的 bootstrap 注入循环与探活 ForceRepublish 已并入 Tick）：
        // 门控在 RailUi.Tick 内（无场景/未脏不推），常态空转零开销
        RailUi.Tick();

        // 工作台页签修剪（扫描=所见）：仅当白名单注入+筛选都开着才有意义
        if (CabinetEverywherePlugin.EnableCraftSource.Value &&
            CabinetEverywherePlugin.FilterEnable.Value)
            ToolTablePruner.Poll();

        // v1.8.7 T2 场景视图状态层对账（DroneHub/cart×3/Trade——bag×4 在 TabInjector 内联、
        // 工作台=上方 Pruner；总门 [Filter] Enable 在 TabGate.PollAll 首行，false=全显零动作）
        TabGate.PollAll();
    }

    /// <summary>按需慢通道（§F）。full=true（cfg 变更/首次）=全套：配置层柜子名单+白名单注入+
    /// 负重改写+容器扫描+元数据+筛选数据+强制重推（视图/glist 门变了范围要重算）；false（开页沿/
    /// 入库前/dump）=容器扫描+元数据+筛选数据。返回 false=配置表未就绪（仅 full 路径）。</summary>
    private bool SlowPass(bool full)
    {
        HashSet<int> cfgIds = null;
        if (full)
        {
            // 1) 柜子家具名单（配置层，幂等重扫）
            cfgIds = CabinetCatalog.RebuildConfigIds();
            if (cfgIds == null) return false;

            // 1.5) 负重改写（背包 kg 调整 + 柜子负重解放，CabinetBurden 并回批）：
            //     配置表幂等直写（Burden 为 OnInit 快照→改表读档后对已存在容器/已穿背包生效）
            BagBurden.SlowTick();

            // 2) 白名单注入（工作台/无人机交易/无人机站/粉碎机/温室）；关=对称移除本会话
            //    注入（CraftSourceInjector.RemoveAll，幂等——含"运行中由开转关"的收敛路径）。
            //    白名单是家具类型级静态集合，新柜子实例无需重注入——只在 cfg 变更/读档时跑。
            if (CabinetEverywherePlugin.EnableCraftSource.Value)
                CraftSourceInjector.Ensure(cfgIds);
            else
                CraftSourceInjector.RemoveAll();
        }

        // 3) 统一容器扫描：单遍产出 AllContainers（全容器+标签，页签/筛选用）+ HomeInstances（柜子子集，
        //    直达注入用）；4) 容器行/背包容量元数据
        CabinetCatalog.RefreshHomeInstances();
        if (full) RailData.RefreshMeta();
        else RailData.RecomputeCaps();
        if (full) RailData.ForceRepublish(); // cfg 视图/glist 门变更→推送范围变→强制重推一包
        return true;
    }
}
