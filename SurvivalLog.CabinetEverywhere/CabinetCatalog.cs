using System;
using System.Collections.Generic;
using SurvivalLog.ModShared;

namespace SurvivalLog.CabinetEverywhere;

/// <summary>柜子家具的发现（配置层）与家中容器统一枚举（运行时：单遍扫描产出 全容器名单 + 柜子子集，直达/筛选共用）。</summary>
internal static class CabinetCatalog
{
    /// <summary>发现的柜子家具 ConfigId（配置层，重扫幂等重建）。</summary>
    internal static HashSet<int> ConfigIds = new();

    /// <summary>
    /// 家中容器实例（ownerId = Furniture.InstanceId，页签/取包/筛选都用它）。
    /// Kind：'c'=柜子（直达注入子集）/ 'f'=冰箱（冷链电器，走原生冰箱页签）/ 'r'=材料架（专属界面，不能打标签）。
    /// </summary>
    internal sealed class ContainerInst
    {
        public long OwnerId;
        public int ConfigId;
        public string Name;
        public char Kind;
        public int[] TagIds = Array.Empty<int>();
        /// <summary>材料架（MaterialRackComponent）：不能打标签但只能放材料，筛选时补"材料"伪标签。</summary>
        public bool IsMaterialRack;
    }

    /// <summary>
    /// 非储物功能包（与 cfg ExcludeBagIds 默认名单同源同维护；游戏更新加新功能包时两处同步）。
    /// cfg 名单用户可调、本常量随游戏版本兜底——运行时门槛两个都查，任一命中即跳过。
    /// 这些会出现在功能界面的页签数组里（如无人机交易的中控台页签）——误收进筛选名单又无
    /// 匹配标签会被当柜子藏掉，官方 A/D 步进切过去即被弹回＝卡死闪一下（2026-10-15 实测）。
    /// 排除=永不参与筛选=页签常显。
    /// </summary>
    private static readonly HashSet<int> NonStorageBagIds = new()
    {
        5001, 5002, 5003, 5004, 5005, 5006, 5011, // 厨房电器：燃料炉/电烤箱/微波炉/燃气灶/榨汁机/咖啡机/电火锅
        5007, 5008, 5009, 5014, 5015, 5016, 5017, 5018, 5019, 5020, 5021, 5022, 115002, 115004, // 老鼠笼/粉碎机投料接料/口粮压制槽产出/自动诱捕笼/暖房工程台/堆肥箱/酿酒桶
        3001, 1050, 1008, 1009, 1060, 1062, 1014, 10001, 10004, 110010, // 围栏/吊篮/无人机货舱/无人机中控台/门/通信设备燃料仓/窗/床/垃圾桶
        5023, 5024, 5026, // 饲养食槽(5023禽舍/5024兽笼/5026鱼池)
        5028, 5030, 5101, 5102, 115006, // 自动喂食器/饲养升级暂存/房车待交/导弹车待交/调酒台
    };

    internal static bool Stale;
    internal static void MarkStale() => Stale = true;

    private static bool IsFridge(GameCore.HotUpdate.Config_Furniture cfg)
    {
        if (cfg == null) return false;
        try { return GameCore.HotUpdate.Battle.Logic.ItemManager.IsFridgeConfig(cfg); }
        catch
        {
            try { return cfg.IsElectrical && cfg.ElectricalType == 1 && cfg.ColdRate > 0f; }
            catch { return false; }
        }
    }

    private static List<ContainerInst> _homeInstances = new();  // 柜子子集（直达注入用）
    private static List<ContainerInst> _allContainers = new();  // 全容器（筛选用）
    private static readonly HashSet<string> WarnedOnce = new();

    private static void WarnOnce(string key, string msg)
    {
        if (WarnedOnce.Add(key))
            CabinetEverywherePlugin.Log.LogWarning("[CabinetEverywhere] " + msg);
    }

    /// <summary>
    /// 扫描 Config_Furniture：默认收录**全部带储物包**的家具（不按 FurnitureType 分类——实测
    /// Type=0/3 里也有大量真容器：置物架/衣柜/抽屉柜/床头柜/纸箱/金属柜等），仅排除
    /// 非储物包（用户 cfg 的 ExcludeBagIds，默认=炉具/无人机/门窗/床/垃圾桶）与冷链电器
    /// （冰箱本来就有冰箱页签）。再套用户 Include/Exclude（家具粒度优先）。
    /// 返回 null 表示配置表未就绪。
    /// </summary>
    internal static HashSet<int> RebuildConfigIds()
    {
        var cm = BagTable.Cm();
        var dict = BagTable.FurnDict(cm);
        if (dict == null || dict.Count == 0) return null;

        var result = new HashSet<int>();
        var excludeCfg = BagTable.ParseIds(CabinetEverywherePlugin.ExcludeFurnitureIds.Value);
        var includeCfg = BagTable.ParseIds(CabinetEverywherePlugin.IncludeFurnitureIds.Value);
        var excludeBag = BagTable.ParseIds(CabinetEverywherePlugin.ExcludeBagIds.Value);

        foreach (var pair in dict)
        {
            var f = pair.Value;
            if (f == null) continue;

            int bagId = 0;
            try { bagId = f.BagId; }
            catch { continue; }

            bool coldChain = IsFridge(f);
            bool want;
            if (includeCfg.Contains(pair.Key)) want = true;
            // 配置层与运行时门槛（RefreshHomeInstances）同查双名单：cfg 默认值改了也盖不掉
            // 老配置文件里的旧值（BepInEx 已有键不重写）——只查 cfg 时 115002 堆肥箱经
            // CraftSourceInjector 进原生制作源白名单，工作台/粉碎机把它当柜子出页签（2026-11-16）
            else if (excludeCfg.Contains(pair.Key) || NonStorageFurnitureIds.Contains(pair.Key)) want = false;
            else want = bagId > 0 && !coldChain && !excludeBag.Contains(bagId) && !NonStorageBagIds.Contains(bagId);

            if (want) result.Add(pair.Key);
        }

        ConfigIds = result;
        return result;
    }

    /// <summary>非储物功能家具（家具级排除，与 cfg ExcludeFurnitureIds 默认名单同源同维护；游戏更新加新
    /// 功能家具时两处同步）。代码兜底原因与 NonStorageBagIds 同款：BepInEx 老配置文件不重写默认值，
    /// 默认名单后补的条目（如 66196 染料桶曾于 2026-10-17 补入）在老 cfg 上不生效——染料桶原料槽
    /// 物品混进全局物品栏（2026-11-17 实报）。这些家具与普通柜共用包，BagId 级排除会误伤，只能家具级。</summary>
    private static readonly HashSet<int> NonStorageFurnitureIds = new()
    {
        66196,                                    // 染料桶（与纸箱共用包）
        330, 384, 389, 9126,                      // 材料堆四变体（角色专属）
        313, 80033, 80164, 80158, 322,            // 自制工具台三变体 / 工具台 / 工具桌
        1026, 42033,                              // 载具：自行车/旧SUV
        922, 923, 43001, 43003,                   // 军用物资箱/垃圾桶/宠物食盆/自动喂食器
    };

    /// <summary>日志用：全部候选家具的 id/名称/BagId（含被默认排除的置物架提示）。</summary>
    /// <summary>
    /// 统一容器扫描（5s 一遍，原直达/筛选两个 5s 扫描合一）：**单遍直扫 AgentManager.agentList**
    /// （与原生 GetFurnituresWithBag 同一数据源，但不走其"主角当前楼层"过滤；也不再用
    /// GetFurnituresByConfigId 逐配置反查——833 配置×每次调用性能不可接受）。同一次遍历产出两份名单：
    /// AllContainers——家中全部储物容器（柜子/冰箱/材料架+标签，ToolTablePruner/RailData 消费）；
    /// HomeInstances——其中的柜子子集（kind=='c' 且 ConfigIds 名单命中，TabInjector 直达注入用，
    /// 语义与合并前一致；冰箱走原生冰箱页签、材料架有专属界面，均不注入）。全楼层收录。
    /// 顺序即性能：TryCast → 配置查包/名单（廉价，滤掉 ~90% 家具）→ 主图严格相等短路 →
    /// 仅非主图走 IsHomeMap（重）→ 通过者才读类别/标签（组件字典/电器属性最贵，放最后）。
    /// </summary>
    internal static void RefreshHomeInstances()
    {
        try
        {
            if (!GameCore.HotUpdate.BaseSingleton<GameCore.HotUpdate.Battle.Logic.BattleLogicWorld>.IsInstanceCreated)
                return;
            var world = GameCore.HotUpdate.BaseSingleton<GameCore.HotUpdate.Battle.Logic.BattleLogicWorld>.Instance;
            var am = world?._AgentManager;
            if (am == null) return;

            int mapId = am.GetHomeMapId();
            var agentList = am.agentList;
            if (agentList == null || agentList.Count == 0)
            {
                // 空=无家具可枚举（探险/换图边缘态）：清空产出而非保留旧缓存——旧缓存会让契约
                // ctn 恒带家的柜子（探险模式入库按钮不隐藏、点了任务空转的路由，作者实测 2026-11-11）
                _allContainers = new List<ContainerInst>();
                _homeInstances = new List<ContainerInst>();
                return;
            }

            var cm = BagTable.Cm();
            var dict = BagTable.FurnDict(cm);
            var excludeBagCfg = BagTable.ParseIds(CabinetEverywherePlugin.ExcludeBagIds.Value);
            var all = new List<ContainerInst>();
            var fresh = new List<ContainerInst>();
            var extraNames = new List<string>(); // 不在原生枚举结果里的（楼层过滤导致），日志用
            int withBagCount = 0;

            var nativeIds = new HashSet<long>();
            if (!_instanceLogged)
            {
                Il2CppSystem.Collections.Generic.List<GameCore.HotUpdate.Battle.Logic.Furniture> withBag = null;
                try { withBag = am.GetFurnituresWithBag(mapId, true, false, false); } catch { }
                if (withBag != null)
                    foreach (var f in withBag) { long v = 0; try { v = f.InstanceId; } catch { } if (v != 0) nativeIds.Add(v); }
            }

            for (int i = 0; i < agentList.Count; i++)
            {
                GameCore.HotUpdate.Battle.Logic.Furniture furn = null;
                try { furn = agentList[i]?.TryCast<GameCore.HotUpdate.Battle.Logic.Furniture>(); } catch { }
                if (furn == null) continue;

                long ownerId = 0; int cfgId = 0;
                try { ownerId = furn.InstanceId; cfgId = furn.AgentConfigId; } catch { continue; }
                if (ownerId == 0) continue;

                // 廉价门槛（顺序即性能）：配置查包 bagId>0，且不在 cfg ExcludeBagIds（用户可调）与
                // NonStorageBagIds（随游戏版本维护）任一名单——先滤掉绝大多数家具，再做地图判定
                // （IsHomeMap 较重，且用严格相等短路——绝大多数家具就在主图上），最后才读其余字段。
                // NonStorageFurnitureIds 家具级兜底（2026-11-17）：66196 染料桶与纸箱共用 BagId，
                // BagId 级挡不住不误伤；老 cfg ExcludeFurnitureIds 缺条目时由代码名单兜住。
                GameCore.HotUpdate.Config_Furniture cfg = null;
                try { dict?.TryGetValue(cfgId, out cfg); } catch { }
                int bagId = 0;
                try { if (cfg != null) bagId = cfg.BagId; } catch { }
                if (bagId <= 0 || excludeBagCfg.Contains(bagId) || NonStorageBagIds.Contains(bagId)
                    || NonStorageFurnitureIds.Contains(cfgId))
                    continue;

                int furnMap = 0;
                try { furnMap = furn.MapConfigId; } catch { }
                bool isHomeMap = furnMap == mapId; // 主图直接过（绝大多数）
                if (!isHomeMap)
                {
                    try { isHomeMap = am.IsHomeMap(furnMap); } catch { } // 家地图组判定（地下室等）
                    if (!isHomeMap) continue;
                }

                // 类别+标签（仅对通过门槛的家中容器读——组件字典索引/电器属性最贵，放最后）
                bool coldChain = IsFridge(cfg);
                bool rack = HasComponent(furn, typeof(GameCore.HotUpdate.Battle.Logic.MaterialRackComponent));
                char kind = rack ? 'r' : (coldChain ? 'f' : 'c');

                var inst = new ContainerInst
                {
                    OwnerId = ownerId,
                    ConfigId = cfgId,
                    Name = FurnNameSafe(dict, cfgId),
                    Kind = kind,
                    IsMaterialRack = rack,
                };
                inst.TagIds = ReadTagIds(furn);
                all.Add(inst);

                // 直达柜子子集判定（保持旧语义）：kind=='c' 且 ConfigIds 名单命中才进 _homeInstances
                if (kind == 'c' && ConfigIds.Contains(cfgId))
                {
                    fresh.Add(inst);
                    if (nativeIds.Contains(ownerId)) withBagCount++;
                    else extraNames.Add($"{inst.Name}(0x{ownerId:X})");
                }
            }

            // 变化时才打，防 5 秒刷屏
            var freshIds = new List<long>();
            foreach (var c in fresh) freshIds.Add(c.OwnerId);
            var extraKey = string.Join(",", freshIds);
            if (extraKey != _lastExtraKey)
            {
                _lastExtraKey = extraKey;
                if (extraNames.Count > 0)
                    CabinetEverywherePlugin.Log.LogInfo("[CabinetEverywhere] 全楼层补充 " + extraNames.Count + " 个（不在原生'当前楼层'枚举内）：" + string.Join("、", extraNames));
            }

            // 门口购物袋（DoorBox，地面/门口袋扩展批 2026-11-11）：物品挂合成 owner 常量
            // VehicleConfig.GetBoxOwnerId（ShrinkDrop ③④ 同源；官方 IsDoorBoxTabReady 实证
            // OwnerCache[boxOwnerId] 有条目）——白名单/取放全走既有 OwnerCache 路，零新数据路径。
            // BagCache 现值==DoorBoxBagId(1023) 才收=袋子在场判据（空袋官方自毁
            // RunDoorBoxEmptyCheck 后条目消失，5s 扫描自然跟随）。ConfigId=0：不进 ConfigIds
            // →不进 HomeInstances 直达注入（官方袋子自有 UI 不碰，保守）；cap 走 CapCells 的
            // BagCache 兜底路（1023 包 12×10）。只进 all（glist/筛选可见）。
            try
            {
                var boxCache = RailData.ItemState()?.BagCache;
                if (boxCache != null)
                {
                    int boxMax = 0;
                    try { boxMax = GameCore.HotUpdate.VehicleConfig.DoorBoxMaxCount; } catch { boxMax = 2; }
                    for (int b = 0; b < boxMax; b++)
                    {
                        long boxOwner = 0;
                        try { boxOwner = GameCore.HotUpdate.VehicleConfig.GetBoxOwnerId(b); } catch { }
                        if (boxOwner <= 0) continue;
                        int cur = 0;
                        try { if (!boxCache.TryGetValue(boxOwner, out cur) || cur != GameCore.HotUpdate.VehicleConfig.DoorBoxBagId) continue; }
                        catch { continue; }
                        all.Add(new ContainerInst
                        {
                            OwnerId = boxOwner,
                            ConfigId = 0,
                            Name = "购物塑料袋" + (b == 0 ? "①" : "②"),
                            Kind = 'c',
                        });
                    }
                }
            }
            catch (Exception e) { WarnOnce("doorbox", "门口购物袋收录失败: " + e.Message); }

            int prevN = _homeInstances.Count;
            _homeInstances = fresh;
            _allContainers = all;
            if (prevN != fresh.Count)
                CabinetEverywherePlugin.Log.LogInfo($"[CabinetEverywhere] 家中柜子实例 {prevN} → {fresh.Count} 个");

            // 镜像补全（根因修复）：新摆放家具的包要重读档才会进 Redux BagCache（GetBagData 对其直接索引，
            // 缺失即抛异常 → 页签点切换静默失败）。此处为缺失的柜子补 BagCache[owner]=bagConfigId + 空 OwnerCache，
            // 与读档后状态一致。
            try
            {
                var rus = GameCore.HotUpdate.BaseSingleton<GameCore.HotUpdate.ReduxUI.ReduxUISystem>.Instance;
                var store = rus?.reduxStoreLayer;
                var dataTree = store?.dataTree;
                GameCore.HotUpdate.ReduxUI.BaseReduxState raw = null;
                dataTree?.TryGetValue(Il2CppInterop.Runtime.Il2CppType.From(typeof(GameCore.HotUpdate.ReduxUI.State_Data_Item)), out raw);
                var itemState = raw?.TryCast<GameCore.HotUpdate.ReduxUI.State_Data_Item>();
                var bagCache = itemState?.BagCache;
                var ownerCache = itemState?.OwnerCache;
                if (bagCache != null)
                {
                    var repaired = new List<string>();
                    foreach (var c in fresh)
                    {
                        bool inCache = false;
                        try { inCache = bagCache.ContainsKey(c.OwnerId); } catch { }
                        if (inCache) continue;

                        int bagCfgId = 0;
                        GameCore.HotUpdate.Config_Furniture fcfg = null;
                        try { dict?.TryGetValue(c.ConfigId, out fcfg); } catch { }
                        if (fcfg != null) try { bagCfgId = fcfg.BagId; } catch { }
                        if (bagCfgId <= 0) continue;

                        bagCache[c.OwnerId] = bagCfgId;
                        if (ownerCache != null)
                        {
                            bool hasOwner = false;
                            try { hasOwner = ownerCache.ContainsKey(c.OwnerId); } catch { }
                            if (!hasOwner)
                                ownerCache[c.OwnerId] = new Il2CppSystem.Collections.Generic.Dictionary<long, GameCore.HotUpdate.ReduxUI.Data_Item>();
                        }
                        repaired.Add($"{c.Name}({c.OwnerId}→bag {bagCfgId})");
                    }
                    if (repaired.Count > 0)
                        CabinetEverywherePlugin.Log.LogInfo("[CabinetEverywhere] 补全 " + repaired.Count + " 个新柜子的包镜像（BagCache/OwnerCache）：" + string.Join("、", repaired));
                }
            }
            catch (Exception e) { WarnOnce("mirror", "包镜像补全失败: " + e.Message); }

            if (!_instanceLogged && fresh.Count >= 0)
            {
                _instanceLogged = true;
                var names = new List<string>();
                foreach (var c in fresh) names.Add($"{c.Name}({c.OwnerId})");
                CabinetEverywherePlugin.Log.LogInfo(
                    $"[CabinetEverywhere] 家中柜子实例 {fresh.Count} 个：{string.Join("、", names)}（进入烹饪/老鼠笼/酿酒界面时自动注入页签）");
            }
            Stale = false;
        }
        catch (Exception e)
        {
            WarnOnce("refresh", "家中容器枚举失败: " + e.Message);
        }
    }

    private static string _lastExtraKey = "";

    private static string FurnNameSafe(Il2CppSystem.Collections.Generic.Dictionary<int, GameCore.HotUpdate.Config_Furniture> dict, int cfgId)
    {
        try
        {
            GameCore.HotUpdate.Config_Furniture cfg = null;
            dict?.TryGetValue(cfgId, out cfg);
            return cfg != null ? BagTable.FurnName(cfg) : "?";
        }
        catch { return "?"; }
    }

    /// <summary>
    /// 读容器的官方标签（FurnitureTagComponent.TagIds，原 ContainerScan.FillTags 的标签读取）。
    /// agentComponentDictionary 是 Dictionary&lt;Il2CppType, BaseEntity&gt;，按 Type 索引直达组件
    /// （无泛型/枚举坑）；无组件/异常一律空数组兜底。
    /// </summary>
    private static int[] ReadTagIds(GameCore.HotUpdate.Battle.Logic.Furniture furn)
    {
        try
        {
            var dict = furn.agentComponentDictionary;
            if (dict == null) return Array.Empty<int>();
            var raw = dict[Il2CppInterop.Runtime.Il2CppType.From(
                typeof(GameCore.HotUpdate.Battle.Logic.FurnitureTagComponent))];
            var comp = raw?.TryCast<GameCore.HotUpdate.Battle.Logic.FurnitureTagComponent>();
            var ids = comp?.TagIds;
            if (ids != null && ids.Count > 0)
            {
                var arr = new int[ids.Count];
                for (int i = 0; i < ids.Count; i++) arr[i] = ids[i];
                return arr;
            }
        }
        catch { /* 标签读不到=无标签 */ }
        return Array.Empty<int>();
    }

    /// <summary>组件存在性（agentComponentDictionary 按 Type 索引直达，无组件/异常一律 false）。</summary>
    private static bool HasComponent(GameCore.HotUpdate.Battle.Logic.Furniture furn, Type type)
    {
        try
        {
            var dict = furn.agentComponentDictionary;
            return dict != null && dict[Il2CppInterop.Runtime.Il2CppType.From(type)] != null;
        }
        catch { return false; }
    }

    private static bool _instanceLogged;

    /// <summary>家中全部储物容器（柜子/冰箱/材料架+标签，同一次遍历产出）——ToolTablePruner/RailData 消费。</summary>
    internal static IReadOnlyList<ContainerInst> AllContainers => _allContainers;

    /// <summary>柜子子集（kind=='c' 且 ConfigIds 名单命中，同一次遍历产出）——直达注入用，语义与合并前一致。</summary>
    internal static IReadOnlyList<ContainerInst> HomeInstances => _homeInstances;
}
