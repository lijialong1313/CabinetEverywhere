using System;
using System.Collections.Generic;
using HarmonyLib;

namespace SurvivalLog.CabinetEverywhere;

internal static class RailBridge
{
    private const string PrefixTag = "__CERAIL__:";
    private static bool _attempted;
    private static readonly HashSet<string> Warned = new();

    internal static bool Installed { get; private set; }

    internal static void Install()
    {
        if (_attempted) return;
        _attempted = true;
        try
        {
            var target = AccessTools.Method(
                typeof(Vuplex.WebView.Internal.BaseWebView),
                "HandleMessageEmitted",
                new[] { typeof(string) });
            if (target == null)
            {
                CabinetEverywherePlugin.Log?.LogWarning("[CERail] 主动通知桥未装上（BaseWebView.HandleMessageEmitted 缺失），降级回轮询通道");
                return;
            }
            var h = new Harmony("com.local.survivallog.cabineteverywhere.railbridge");
            h.Patch(target, prefix: new HarmonyMethod(typeof(RailBridge), nameof(HandleMessagePrefix)));
            Installed = true;
            CabinetEverywherePlugin.Log?.LogInfo("[CERail] 主动通知桥已挂（HandleMessageEmitted）：命令/就绪/送达改走 vuplex.postMessage，轮询清零");
        }
        catch (Exception e)
        {
            CabinetEverywherePlugin.Log?.LogWarning("[CERail] 主动通知桥安装异常（降级回轮询通道）: " + e.Message);
        }
    }

    private static bool HandleMessagePrefix(string __0)
    {
        if (string.IsNullOrEmpty(__0)) return true;
        bool own = __0.StartsWith(PrefixTag, StringComparison.Ordinal);
        try
        {
            if (!own)
            {
                if (__0.Length >= 2 && __0[0] == '1' && __0[1] == '\x1E')
                {
                    RailUi.OnRootReloaded();
                    CookingFx.OnRootReloaded();
                }
                return true;
            }

            var body = __0.Substring(PrefixTag.Length);
            if (body.StartsWith("cmd:", StringComparison.Ordinal))
            {
                RailCommands.EnqueueOne(body.Substring(4));
            }
            else if (body.StartsWith("ack:", StringComparison.Ordinal))
            {
                if (long.TryParse(body.Substring(4), out long pid) && pid > 0)
                    RailUi.OnChunkAck(pid);
            }
            else if (body == "ready")
            {
                RailUi.OnBootstrapReady();
            }
            else if (body.StartsWith("vp:", StringComparison.Ordinal))
            {
                RailUi.OnViewportReport(body.Substring(3));
            }
            else if (body == "cefx")
            {
                CookingFx.OnBootstrapReady();
            }
            return false;
        }
        catch (Exception e)
        {
            WarnOnce("prefix", "主动通知桥处理异常: " + e.Message);
            return !own;
        }
    }

    private static void WarnOnce(string key, string msg)
    {
        if (Warned.Add(key))
            CabinetEverywherePlugin.Log?.LogWarning("[CERail] " + msg);
    }
}
