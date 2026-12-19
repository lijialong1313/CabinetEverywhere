using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SurvivalLog.CabinetEverywhere;

internal sealed class LgModel
{
    public List<(int Id, string Name)> Themes = new();
    public Dictionary<int, List<int>> CfgThemes = new();
    public Dictionary<string, float> Vals = new();
    public Dictionary<int, int> Needs = new();
}

internal static class LogisticsAid
{
    public static string KindKey(int cfg, int uses, int usesMax)
        => usesMax > 0 ? $"{cfg}|u{Math.Max(1, uses)}/{usesMax}" : cfg.ToString(CultureInfo.InvariantCulture);

    public static string BuildJson(LgModel m)
    {
        if (m == null) return null;
        var sb = new StringBuilder(256);
        sb.Append("{\"themes\":[");
        if (m.Themes != null)
        {
            for (int i = 0; i < m.Themes.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append("{\"id\":").Append(m.Themes[i].Id)
                  .Append(",\"name\":\"").Append(Esc(m.Themes[i].Name)).Append("\"}");
            }
        }
        sb.Append("],\"cfgThemes\":{");
        if (m.CfgThemes != null)
        {
            bool first = true;
            foreach (var kv in m.CfgThemes)
            {
                if (kv.Value == null || kv.Value.Count == 0) continue;
                if (!first) sb.Append(',');
                first = false;
                sb.Append('"').Append(kv.Key).Append("\":[");
                for (int i = 0; i < kv.Value.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(kv.Value[i]);
                }
                sb.Append(']');
            }
        }
        sb.Append("},\"vals\":{");
        if (m.Vals != null)
        {
            bool first = true;
            foreach (var kv in m.Vals)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append('"').Append(Esc(kv.Key)).Append("\":").Append(kv.Value.ToString("0.#", CultureInfo.InvariantCulture));
            }
        }
        sb.Append("},\"needs\":{");
        if (m.Needs != null)
        {
            bool first = true;
            foreach (var kv in m.Needs)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append('"').Append(kv.Key).Append("\":").Append(kv.Value);
            }
        }
        sb.Append("}}");
        return sb.ToString();
    }

    public static Dictionary<int, int> ParseUnfilledNeedCounts(string needsJson)
    {
        var counts = new Dictionary<int, int>();
        if (string.IsNullOrEmpty(needsJson)) return counts;
        try
        {
            if (RailJson.Parse(needsJson) is not Dictionary<string, object> root) return counts;
            if (!root.TryGetValue("sections", out var secsObj) || secsObj is not List<object> secs) return counts;
            for (int i = 0; i < secs.Count; i++)
            {
                if (secs[i] is not Dictionary<string, object> sec) continue;
                if (!sec.TryGetValue("pieces", out var pcsObj) || pcsObj is not List<object> pcs) continue;
                for (int j = 0; j < pcs.Count; j++)
                {
                    if (pcs[j] is not Dictionary<string, object> p) continue;
                    bool has = p.TryGetValue("has", out var hObj) && hObj is bool hb && hb;
                    if (has) continue;
                    int cfg = 0;
                    if (p.TryGetValue("configId", out var cObj))
                    {
                        if (cObj is long l) cfg = (int)l;
                        else if (cObj is double d) cfg = (int)d;
                    }
                    if (cfg > 0)
                        counts[cfg] = counts.TryGetValue(cfg, out var cur) ? cur + 1 : 1;
                }
            }
        }
        catch { }
        return counts;
    }

    private static string Esc(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            switch (c)
            {
                case '\\': sb.Append(@"\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < ' ') sb.Append(' '); else sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }
}
