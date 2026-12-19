using System;
using HarmonyLib;

namespace SurvivalLog.CabinetEverywhere;

/// <summary>
/// 套件署名气泡静默器（fork 补丁 2026-12-19，用户要求：启动进档不再弹署名广告）。
/// 作者原版 ModShared/WelcomeTip 随每个套件 mod 的 Load() 挂载，进档后经两条通道显示：
///   主通道 CharacterTalkManager.EnqueueTalk(long,string)（官方说话队列，2026-10-14 六修）；
///   兜底通道 AgentModel.Unit_ShowHeadTalk(string,float)（直显 3 秒文字）。
/// 本补丁在两条通道入口按文案标记前缀拦截：命中即跳过该条，官方 NPC 碎碎念等其余
/// 气泡原样通过。静默拦截任何套件 mod（PreDisasterLoot/EndlessGuard/PlanPick 等）
/// 内嵌的同款署名——与插件加载顺序无关，不改动其他 mod 文件，删本 dll 即还原。
/// 只读参数不改游戏数据（红线 1 语义：纯放行/拦截判定）。
/// </summary>
internal static class AdSilencer
{
    private const string Marker = "MOD作者Night"; // 文案恒定前缀（改抖音号也命中）
    private static bool _hitLogged;

    internal static void Install()
    {
        try
        {
            var h = new Harmony("com.local.survivallog.cabineteverywhere.adsilencer");
            var enq = AccessTools.Method(typeof(GameCore.HotUpdate.Battle.Logic.CharacterTalkManager),
                "EnqueueTalk", new[] { typeof(long), typeof(string) });
            if (enq != null) h.Patch(enq, prefix: new HarmonyMethod(typeof(AdSilencer), nameof(PreTalk)));
            var head = AccessTools.Method(typeof(GameCore.HotUpdate.Battle.Show.AgentModel),
                "Unit_ShowHeadTalk", new[] { typeof(string), typeof(float) });
            if (head != null) h.Patch(head, prefix: new HarmonyMethod(typeof(AdSilencer), nameof(PreHead)));
            if (enq == null && head == null)
            {
                CabinetEverywherePlugin.Log?.LogWarning("[CE.广告静默] 两条气泡通道方法均未找到（本游戏版本签名或已变）——不拦截");
                return;
            }
            CabinetEverywherePlugin.Log?.LogInfo("[CE.广告静默] 已挂：套件署名气泡进档不再显示（官方气泡不受影响）");
        }
        catch (Exception e) { CabinetEverywherePlugin.Log?.LogWarning("[CE.广告静默] 未挂（署名气泡照旧）: " + e.Message); }
    }

    // EnqueueTalk 前缀：命中署名文案则跳过入队
    private static bool PreTalk(long instanceId, string text) => !Skip(text);
    // Unit_ShowHeadTalk 前缀：命中署名文案则跳过直显
    private static bool PreHead(string text, float during) => !Skip(text);

    private static bool Skip(string text)
    {
        if (string.IsNullOrEmpty(text) || text.IndexOf(Marker, StringComparison.Ordinal) < 0) return false;
        if (!_hitLogged)
        {
            _hitLogged = true;
            CabinetEverywherePlugin.Log?.LogInfo("[CE.广告静默] 已拦截一条套件署名气泡");
        }
        return true;
    }
}
