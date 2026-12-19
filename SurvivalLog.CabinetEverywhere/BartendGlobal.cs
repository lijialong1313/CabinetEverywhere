using System;
using System.Collections.Generic;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Logic;
using HarmonyLib;
using SurvivalLog.ModShared;

namespace SurvivalLog.CabinetEverywhere;

internal static class BartendGlobal
{
    private static bool _installed;

    private sealed class Cand
    {
        public int IngId, ConfigId, Units, SourceRank, Tier;
        public float Days;
        public long OwnerId, InstanceId;
        public bool IsInfinite, NoPackage, IsGround, IsStackedSingle;
        public ItemData Item;
        public DropItem Drop;
    }

    internal static void Install()
    {
        if (_installed) return;
        try
        {
            var furnType = typeof(Furniture);
            var collect = AccessTools.Method(furnType, "CollectBartendStock", Type.EmptyTypes);
            var cost = AccessTools.Method(furnType, "CostBartendIngredients",
                new[] { typeof(Il2CppSystem.Collections.Generic.List<int>) });
            if (collect == null || cost == null)
            {
                CabinetEverywherePlugin.Log.LogWarning("[CE.调酒] 未找到 Furniture.CollectBartendStock/CostBartendIngredients，跳过安装");
                return;
            }
            var h = new Harmony("com.local.survivallog.cabineteverywhere.bartend");
            h.Patch(collect, postfix: new HarmonyMethod(typeof(BartendGlobal), nameof(CollectStockPostfix)));
            h.Patch(cost, prefix: new HarmonyMethod(typeof(BartendGlobal), nameof(CostIngredientsPrefix)));
            _installed = true;
            CabinetEverywherePlugin.Log.LogInfo("[CE.调酒] 已挂：全局取材（含地面）+ 保质期优先扣料");
        }
        catch (Exception e) { CabinetEverywherePlugin.Log.LogWarning("[CE.调酒] 安装失败（不影响游戏）: " + e.Message); }
    }

    private static bool Enabled() =>
        CabinetEverywherePlugin.Enabled != null && CabinetEverywherePlugin.Enabled.Value;

    private static void CollectStockPostfix(Furniture __instance, Il2CppSystem.Collections.Generic.Dictionary<int, int> __result)
    {
        if (!Enabled() || __instance == null || __result == null) return;
        try
        {
            var cands = CollectCandidates(__instance.InstanceId, out var im, out _, out var byItem);
            if (im == null || byItem == null || cands == null) return;
            var totals = new Dictionary<int, int>();
            for (int i = 0; i < cands.Count; i++)
            {
                var c = cands[i];
                totals.TryGetValue(c.IngId, out int cur);
                totals[c.IngId] = cur + c.Units;
            }
            __result.Clear();
            foreach (var kv in totals) __result[kv.Key] = kv.Value;
        }
        catch (Exception e) { CabinetEverywherePlugin.Log.LogWarning("[CE.调酒] 库存汇总失败（回退原版）: " + e.Message); }
    }

    private static bool CostIngredientsPrefix(Furniture __instance, Il2CppSystem.Collections.Generic.List<int> seq)
    {
        if (!Enabled() || __instance == null || seq == null || seq.Count == 0) return true;

        long bartendOwner;
        Dictionary<int, int> need;
        List<Cand> cands;
        ItemManager im;
        DropItemManager dim;
        Dictionary<int, int> byItem;
        try
        {
            bartendOwner = __instance.InstanceId;
            need = CountNeed(seq);
            if (need.Count == 0) return false;
            cands = CollectCandidates(bartendOwner, out im, out dim, out byItem);
            if (im == null || byItem == null || cands == null) return true;
        }
        catch (Exception e)
        {
            CabinetEverywherePlugin.Log.LogWarning("[CE.调酒] 扣料预处理失败（回退原版）: " + e.Message);
            return true;
        }

        var allReturns = new Il2CppSystem.Collections.Generic.List<Il2CppSystem.Collections.Generic.KeyValuePair<int, int>>();
        bool groundTouched = false, anyConsumed = false;
        try
        {
            foreach (var kv in need)
            {
                int ingId = kv.Key, rem = kv.Value;
                if (rem <= 0) continue;
                bool hasInfinite = false;
                var list = new List<Cand>();
                for (int i = 0; i < cands.Count; i++)
                {
                    var c = cands[i];
                    if (c.IngId != ingId) continue;
                    if (c.IsInfinite) { hasInfinite = true; break; }
                    list.Add(c);
                }
                if (hasInfinite || list.Count == 0) continue;
                list.Sort(CompareCandidates);

                for (int i = 0; i < list.Count && rem > 0; i++)
                {
                    var c = list[i];
                    int take = Math.Min(rem, c.Units);
                    if (take <= 0) continue;
                    if (!ConsumeOne(im, dim, c, take, bartendOwner, allReturns, ref groundTouched)) continue;
                    rem -= take;
                    anyConsumed = true;
                }
            }
        }
        catch (Exception e) { CabinetEverywherePlugin.Log.LogWarning("[CE.调酒] 扣料中断: " + e.Message); }

        try { if (allReturns.Count > 0) ItemManager.NotifyConsumeReturnPop(allReturns); }
        catch (Exception e) { CabinetEverywherePlugin.Log.LogWarning("[CE.调酒] 空瓶返还提示失败: " + e.Message); }
        if (groundTouched) { try { dim?.PushGroundDock(); } catch { } }
        if (anyConsumed) RailData.MarkGlobalDirty();
        return false;
    }

    private static bool ConsumeOne(
        ItemManager im, DropItemManager dim, Cand c, int take, long bartendOwner,
        Il2CppSystem.Collections.Generic.List<Il2CppSystem.Collections.Generic.KeyValuePair<int, int>> allReturns,
        ref bool groundTouched)
    {
        int left = c.Units - take;
        if (!c.IsGround)
        {
            if (c.IsStackedSingle)
            {
                for (int k = 0; k < take; k++) CollectReturns(im, c, bartendOwner, allReturns);
                if (left > 0)
                {
                    if (!im.ReduceItemCountByInstance(c.InstanceId, take)) return false;
                    NotifyItemChanged(c.Item);
                }
                else im.RemoveItem(c.InstanceId);
            }
            else if (left > 0)
            {
                im.SetUseTimes(c.Item, left);
                NotifyItemChanged(c.Item);
            }
            else
            {
                CollectReturns(im, c, bartendOwner, allReturns);
                im.RemoveItem(c.InstanceId);
            }
            return true;
        }

        if (dim == null) return false;
        if (c.IsStackedSingle)
        {
            for (int k = 0; k < take; k++) CollectReturns(im, c, bartendOwner, allReturns);
            if (left > 0)
            {
                c.Item.ItemCount = left;
                EventDispatcherTools.NotifyGlobal(EnumNotify_ItemBag.ItemPickup_CountChanged, c.Drop.InstanceId, left);
            }
            else dim.ConsumeDrop(c.Drop.InstanceId);
        }
        else if (left > 0) im.SetUseTimes(c.Item, left);
        else
        {
            CollectReturns(im, c, bartendOwner, allReturns);
            dim.ConsumeDrop(c.Drop.InstanceId);
        }
        groundTouched = true;
        return true;
    }

    private static void NotifyItemChanged(ItemData item)
    {
        var dto = ItemDataExtensions.ToDto(item);
        if (dto != null) EventDispatcherTools.NotifyGlobal(EnumNotify_ItemBag.AddOrNotifyItem, dto);
    }

    private static void CollectReturns(
        ItemManager im, Cand c, long bartendOwner,
        Il2CppSystem.Collections.Generic.List<Il2CppSystem.Collections.Generic.KeyValuePair<int, int>> allReturns)
    {
        if (c.NoPackage) return;
        try
        {
            var rets = im.ResolveConsumeReturnItems(c.ConfigId, bartendOwner, false);
            if (rets == null) return;
            for (int i = 0; i < rets.Count; i++) allReturns.Add(rets[i]);
        }
        catch { }
    }

    private static Dictionary<int, int> CountNeed(Il2CppSystem.Collections.Generic.List<int> seq)
    {
        var need = new Dictionary<int, int>();
        for (int i = 0; i < seq.Count; i++)
        {
            int id = seq[i];
            if (id <= 0) continue;
            need.TryGetValue(id, out int cur);
            need[id] = cur + 1;
        }
        return need;
    }

    private static int CompareCandidates(Cand a, Cand b)
    {
        int cmp = a.Tier.CompareTo(b.Tier);
        if (cmp != 0) return cmp;
        cmp = a.Days.CompareTo(b.Days);
        if (cmp != 0) return cmp;
        cmp = a.SourceRank.CompareTo(b.SourceRank);
        if (cmp != 0) return cmp;
        cmp = a.Units.CompareTo(b.Units);
        if (cmp != 0) return cmp;
        return a.InstanceId.CompareTo(b.InstanceId);
    }

    private static List<Cand> CollectCandidates(
        long bartendOwner, out ItemManager im, out DropItemManager dim, out Dictionary<int, int> byItem)
    {
        im = null; dim = null; byItem = null;
        var cm = BagTable.Cm();
        var world = RailData.World();
        if (cm == null || world == null) return null;
        im = world._ItemManager;
        dim = world._DropItemManager;
        if (im == null) return null;

        var rawMap = cm.GetBartendIngredientByItem();
        if (rawMap == null || rawMap.Count == 0) return null;
        byItem = new Dictionary<int, int>(rawMap.Count);
        foreach (var kv in rawMap) byItem[kv.Key] = kv.Value;

        if (CabinetCatalog.Stale || CabinetCatalog.AllContainers.Count == 0)
            CabinetCatalog.RefreshHomeInstances();

        var itemDict = cm._Config_Item_Dict;
        float nowHours = RailSortMath.NowHours();
        var seenOwners = new HashSet<long>();
        var result = new List<Cand>();

        CollectFromOwner(im, bartendOwner, 0, seenOwners, byItem, itemDict, nowHours, result);
        var containers = CabinetCatalog.AllContainers;
        for (int i = 0; i < containers.Count; i++)
            CollectFromOwner(im, containers[i].OwnerId, 1, seenOwners, byItem, itemDict, nowHours, result);
        CollectFromOwner(im, RailData.BagOwner(), 2, seenOwners, byItem, itemDict, nowHours, result);

        var drops = RailGround.HomeDrops();
        for (int i = 0; i < drops.Count; i++)
        {
            var drop = drops[i];
            if (drop == null) continue;
            ItemData it = null;
            try { it = drop.Item; } catch { continue; }
            TryAddCandidate(it, drop, 0, 3, true, byItem, itemDict, nowHours, result);
        }
        return result;
    }

    private static void CollectFromOwner(
        ItemManager im, long ownerId, int sourceRank, HashSet<long> seenOwners,
        Dictionary<int, int> byItem, Il2CppSystem.Collections.Generic.Dictionary<int, Config_Item> itemDict,
        float nowHours, List<Cand> result)
    {
        if (ownerId <= 0 || !seenOwners.Add(ownerId)) return;
        Il2CppSystem.Collections.Generic.List<ItemData> items = null;
        try { items = im.GetItemDataList(ownerId); } catch { return; }
        if (items == null) return;
        for (int i = 0; i < items.Count; i++)
        {
            ItemData it = null;
            try { it = items[i]; } catch { continue; }
            TryAddCandidate(it, null, ownerId, sourceRank, false, byItem, itemDict, nowHours, result);
        }
    }

    private static void TryAddCandidate(
        ItemData it, DropItem drop, long ownerId, int sourceRank, bool isGround,
        Dictionary<int, int> byItem, Il2CppSystem.Collections.Generic.Dictionary<int, Config_Item> itemDict,
        float nowHours, List<Cand> result)
    {
        if (it == null) return;
        try
        {
            int cfgId = it.ItemConfigId;
            if (!byItem.TryGetValue(cfgId, out int ingId)) return;
            Config_Item cfg = null;
            try { itemDict?.TryGetValue(cfgId, out cfg); } catch { }
            var d = RailSortMath.DaysLeftOf(cfg, it, nowHours);
            if (d.IsRotten) return;

            bool inf = it.IsInfiniteUse;
            int ut = it.UseTimes;
            if (!inf && ut <= 0) return;
            int cnt = it.ItemCount, mt = it.MaxUseTimes;
            bool stackedSingle = !inf && cnt > 1 && mt <= 1 && ut == 1;
            int units = inf ? 99 : (stackedSingle ? cnt : ut);
            int tier = d.IsExpired ? 0 : (d.HasNumber ? 1 : 2);
            float days = (d.IsExpired || d.HasNumber) ? (d.HasNumber ? d.Days : 0f) : 0f;

            result.Add(new Cand
            {
                IngId = ingId, ConfigId = cfgId, Units = units, SourceRank = sourceRank,
                Tier = tier, Days = days, OwnerId = ownerId, InstanceId = it.InstanceId,
                IsInfinite = inf, NoPackage = it.NoPackage, IsGround = isGround,
                IsStackedSingle = stackedSingle, Item = it, Drop = drop,
            });
        }
        catch { }
    }
}
