using System;
using System.Collections.Generic;
using System.Text;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Logic;
using GameCore.HotUpdate.ReduxUI;
using SurvivalLog.ModShared;

namespace SurvivalLog.CabinetEverywhere;

internal static class LogisticsGlist
{
    internal static bool LogisticsOn;
    internal static string LogisticsJson;
    internal static bool Dirty;
    internal static bool Disabled;

    private static readonly HashSet<int> _allowedCfgs = new();
    private static readonly Dictionary<int, int> _needMap = new();
    private static readonly Dictionary<int, int[]> _cfgThemeCache = new();
    private static List<(int Id, string Name, Config_LogisticsTheme Obj)> _themesCache;
    private static readonly HashSet<string> _warned = new();
    private static bool _hasBuilt;
    private static string _lastSig;
    private static bool _wasLive;

    private static int _liveFrame = -1;
    private static bool _liveCache;

    internal static bool LiveFast()
    {
        int f = UnityEngine.Time.frameCount;
        if (f != _liveFrame)
        {
            _liveFrame = f;
            bool v = false;
            try
            {
                var st = BasketGlist.State();
                v = st != null && st.IsDualBag && st.IsLogisticsBox_B != null && st.IsLogisticsBox_B.Value;
            }
            catch { }
            _liveCache = v;
        }
        return _liveCache;
    }

    internal static bool SceneOn() => LiveFast();

    internal static bool RowKeep(int cfgId) => !_hasBuilt || _allowedCfgs.Contains(cfgId);

    internal static int NeedRoom(int cfgId)
    {
        try
        {
            var lm = RailData.World()?._LogisticsManager;
            if (lm != null) return lm.NeedRoom(cfgId);
        }
        catch { }
        return _needMap.TryGetValue(cfgId, out var n) ? n : 0;
    }

    internal static void Poll(bool forceRebuild = false)
    {
        if (Disabled) return;
        if (RailData.ActivePage() != "BackpackUI" || !LiveFast())
        {
            Retire();
            return;
        }
        try
        {
            var st = BasketGlist.State();
            string sig = Sig(st);
            if (!forceRebuild && _wasLive && sig == _lastSig) return;
            bool wasOn = LogisticsOn;

            LogisticsOn = true;
            LogisticsJson = Build(st);
            _wasLive = true;
            _lastSig = sig;
            if (!wasOn || !forceRebuild) Dirty = true;
        }
        catch (Exception e)
        {
            WarnOnce("LogisticsGlist poll failed: " + e.Message);
            Disabled = true;
        }
    }

    internal static void Reset()
    {
        LogisticsOn = false;
        LogisticsJson = null;
        _allowedCfgs.Clear();
        _needMap.Clear();
        _cfgThemeCache.Clear();
        _themesCache = null;
        _hasBuilt = false;
        _wasLive = false;
        _lastSig = null;
        _liveFrame = -1;
        _liveCache = false;
    }

    private static void Retire()
    {
        if (!LogisticsOn && !_wasLive && !_hasBuilt) return;
        LogisticsOn = false;
        LogisticsJson = null;
        _allowedCfgs.Clear();
        _needMap.Clear();
        _hasBuilt = false;
        _wasLive = false;
        _lastSig = null;
        Dirty = true;
    }

    private static string Sig(State_Web_BackpackUI st)
    {
        var sb = new StringBuilder(128);
        try { sb.Append(st.OwnerIdRP_B?.Value ?? 0); } catch { }
        try { sb.Append('|').Append(st.LogisticsNeeds_B?.Value); } catch { }
        try { sb.Append('|').Append(st.LogisticsHint_B?.Value); } catch { }
        try
        {
            var b = st.ItemDataList_B;
            sb.Append("|b[");
            if (b != null)
            {
                for (int i = 0; i < b.Count; i++)
                {
                    var it = b[i];
                    if (it == null) continue;
                    sb.Append(it.ItemConfigId).Append('x').Append(it.ItemCount).Append(';');
                }
            }
            sb.Append(']');
        }
        catch { }
        try { sb.Append(RailGround.KindsSig()); } catch { }
        return sb.ToString();
    }

    private static string Build(State_Web_BackpackUI st)
    {
        var model = new LgModel();
        if (_themesCache == null)
        {
            var cached = new List<(int Id, string Name, Config_LogisticsTheme Obj)>();
            try
            {
                var list = BagTable.Cm()?.GetLogisticsThemes();
                if (list != null)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        var t = list[i];
                        if (t == null) continue;
                        string name = string.IsNullOrEmpty(t.Name_Local) ? t.Name : t.Name_Local;
                        cached.Add((t.ID, name ?? ("#" + t.ID), t));
                    }
                }
            }
            catch { }
            if (cached.Count > 0) _themesCache = cached;
        }
        var themesList = _themesCache;
        if (themesList != null)
        {
            for (int i = 0; i < themesList.Count; i++)
                model.Themes.Add((themesList[i].Id, themesList[i].Name));
        }

        LogisticsManager lm = null;
        try { lm = RailData.World()?._LogisticsManager; } catch { }
        var itemDict = RailData.ItemDict();

        Dictionary<int, int> fallbackNeeds = null;
        if (lm == null)
        {
            string needsJson = null;
            try { needsJson = st?.LogisticsNeeds_B?.Value; } catch { }
            fallbackNeeds = LogisticsAid.ParseUnfilledNeedCounts(needsJson);
        }

        var samples = RailData.LogisticsItemSamples();
        var seenCfgs = new HashSet<int>();
        var allowed = new HashSet<int>();
        var nextNeeds = new Dictionary<int, int>();

        for (int i = 0; i < samples.Count; i++)
        {
            int cfg = samples[i].Cfg;
            if (!seenCfgs.Add(cfg)) continue;

            if (!_cfgThemeCache.TryGetValue(cfg, out var themeIds))
            {
                Config_Item ic = null;
                try { itemDict?.TryGetValue(cfg, out ic); } catch { }
                themeIds = Array.Empty<int>();
                if (ic != null && themesList != null)
                {
                    bool accepted = false;
                    try { accepted = LogisticsManager.IsBoxAccepted(ic) && LogisticsManager.IsCollected(ic); } catch { }
                    if (accepted)
                    {
                        List<int> hits = null;
                        for (int t = 0; t < themesList.Count; t++)
                        {
                            bool match = false;
                            try { match = LogisticsManager.MatchesTheme(themesList[t].Obj, ic); } catch { }
                            if (!match) continue;
                            hits ??= new List<int>();
                            hits.Add(themesList[t].Id);
                        }
                        if (hits != null && hits.Count > 0) themeIds = hits.ToArray();
                    }
                }
                if (themesList != null) _cfgThemeCache[cfg] = themeIds;
            }
            if (themeIds.Length > 0)
            {
                model.CfgThemes[cfg] = new List<int>(themeIds);
                allowed.Add(cfg);
            }

            int room = 0;
            if (lm != null)
            {
                try { room = lm.NeedRoom(cfg); } catch { }
            }
            else if (fallbackNeeds != null)
            {
                int key = cfg;
                try { key = LogisticsManager.RequestKey(cfg); } catch { }
                if (!fallbackNeeds.TryGetValue(key, out room))
                    fallbackNeeds.TryGetValue(cfg, out room);
            }
            if (room > 0)
            {
                model.Needs[cfg] = room;
                nextNeeds[cfg] = room;
                allowed.Add(cfg);
            }
        }

        for (int i = 0; i < samples.Count; i++)
        {
            var s = samples[i];
            if (!allowed.Contains(s.Cfg)) continue;
            Config_Item ic = null;
            try { itemDict?.TryGetValue(s.Cfg, out ic); } catch { }
            if (ic == null) continue;
            float uv = 0f;
            try { uv = LogisticsManager.UnitValue(ic, s.Sample); } catch { }
            if (uv > 0f)
                model.Vals[LogisticsAid.KindKey(s.Cfg, s.Uses, s.UsesMax)] = uv;
        }

        _allowedCfgs.Clear();
        foreach (var cfg in allowed) _allowedCfgs.Add(cfg);
        _needMap.Clear();
        foreach (var kv in nextNeeds) _needMap[kv.Key] = kv.Value;
        _hasBuilt = true;

        return LogisticsAid.BuildJson(model);
    }

    private static void WarnOnce(string msg)
    {
        if (_warned.Add(msg))
            CabinetEverywherePlugin.Log?.LogWarning("[logistics-glist] " + msg);
    }
}
