# Fork 本地补丁说明（lijialong1313 fork · v2.5.1）

基于上游 main（v2.5.0，0fb68e1）的本地构建分支。功能行为与上游一致，本文件只记录 **fork 相对上游的改动**。

## 1. 移除内置署名气泡（用户要求）

- `SurvivalLog.CabinetEverywhere.csproj` 不再编译 `ModShared/WelcomeTip.cs`；
  `CabinetEverywherePlugin.Load()` 中 `WelcomeTip.Install(Log)` 调用移除。
  本 mod 进档不再弹「MOD作者Night免费分享…」主角头顶气泡。
- 新增 `AdSilencer.cs`：作者 7 件套的其他套件 mod（本机装有
  PreDisasterLoot / EndlessGuard / PlanPick）内嵌同一份 WelcomeTip 拷贝，
  只删本 dll 的挂载点广告仍会从别的 mod 弹出来。AdSilencer 用 Harmony 前缀
  在两条官方气泡入口（`CharacterTalkManager.EnqueueTalk(long,string)` 主通道、
  `AgentModel.Unit_ShowHeadTalk(string,float)` 兜底通道）按文案标记
  `MOD作者Night` 拦截——**只静默署名文案，官方 NPC 气泡原样通过**；
  与插件加载顺序无关，不改动任何其他 mod 文件。
- `railui.page.js` 幂等早退路径（`if (window.__CERAIL__) return`）补发
  `vuplex.postMessage('__CERAIL__:ready')`，配合下述第 3 条的自愈重注
  （存活页被重注时须回报 ready，否则 C# 判活标志永假退化为每秒盲注）。

## 2. WebView 子进程内存驻留修复（用户报告：游戏玩久了 WebView 进程吃几 GB → 崩溃）

- `railui.page.js` `scanFrames()` iframe 移除分支旧版只 `mo.disconnect()`：
  `badgeMO`/`lgTabMO` 引用、`TABS[key]` 页签缓存、`DEADHOST[key]`
  脱文档宿主节点全部残留——每跨场景往返一次积一份死文档树（Root 文档
  JS 闭包持引用，子进程 GC 不掉）。现补齐为与「(重)载换文档」分支同款的
  全套作废（disconnect 三个 observer、清 TABS/DEADHOST、断 f.doc/f.el），
  splice 后整链可回收。跨场景往返是长会话主循环，本条是页面侧主修复。

## 3. C# 侧推送风暴退避 + 崩溃重建自愈（`RailUi.cs PushWatchdog`）

- 旧行为：回执缺口 ≥6 且 10s 静默后，每 10s 一次 ForceRepublish 全量
  JSON（~130KB 分片）塞进通道——renderer 卡死/未重建期间这是浏览器进程
  IPC 积压的放大器。现连续命中 4 次起**退避停强推**（数据真变化时签名门
  照常推送不受影响；JS 心跳回执恢复即解除），并只保留一行退避日志。
- 每次命中顺带复位 `_bootstrapLive`/`_lastInjMs` 触发重注：bridge 模式下
  注入判活只靠 JS sentinel（OnRootReloaded），而 WebView 崩溃被游戏重建后
  新文档不含 mod 脚本、sentinel 永不到达 → 功能失联到重启（旧 bug）。
  bootstrap IIFE 本身幂等（已装则早退+现回报 ready），盲重注安全，
  重建后 10s 内自动复活。

## 4. 构建本地化（不改仓库默认行为）

- csproj 新增 `$(GameDir)` 属性（默认仍为作者机 E:\SteamLibrary 路径），
  所有 BepInEx interop 引用 HintPath 改走 `$(GameDir)`。构建机游戏目录
  不同时：`dotnet build -c Release -p:GameDir="D:\path\to\game"`。
- 版本号 2.5.0 → 2.5.1（BepInPlugin 属性与 csproj 同步）。

## 构建与部署（本机）

```powershell
cd SurvivalLog.CabinetEverywhere
dotnet build -c Release -p:GameDir="E:\Games\SurvivalLog"
# 产物 bin\Release\SurvivalLog.CabinetEverywhere.dll → BepInEx\plugins\
```

回滚 = 换回备份 dll，游戏与存档零残留（本 mod 不改游戏文件）。
