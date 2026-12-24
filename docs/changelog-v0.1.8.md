# v0.1.8 变更说明：修正按需触发判据（改量「原版实际纠正量」）+ 新增 `vanilla_corr` 采样

> 协议保持 `ProtocolVersion=4`、`OpcodeEventItem=7` 布局不变；与 v0.1.3–v0.1.7 报文兼容、与 v0.1.2 及更早不互通。**建议主机与所有客机统一到 v0.1.8**（v0.1.7 的全部修复已包含在本版）。

## 一、背景：为什么之前「按需介入」体验差、越调越不对

复查发现旧版触发判据量错了对象：

- 旧代码 `GetCorrectionDistance` 用的是 `ClientChefSynchroniser.GetServerGlobalPosition() - 本机当前位置`。
  这是**主机最近一次下发的陈旧快照**与客机当前位置之差，天然含「单向延迟 + 服务端更新间隔」×行走速度；
  RTT 50ms、走路 3–5m/s 时，单是这个延迟差就能到 0.25–0.6m，与是否回弹无关。
- 真正决定回弹的是原版 `RunCorrection` 用 `PositionRecorder` 做的事后补偿目标 `m_DesiredPosition`
  （把主机轨迹按客机记录的位移重放到当前时刻），正常情况下它 ≈ 本机位置，几乎不纠正。
- 结果：旧版的「按需」实际退化为「**只要在走路就在触发介入、站定 2 秒才交还、冷却 5 秒后又重新介入**」。
  实测日志（RTT ≈0.05s）完全吻合：`intervene_start reason=trigger;hits=3;dist=0.26~0.95` 紧跟在每次起步之后；
  `intervene_end reason=handover` 全部发生在停步后；下一次触发总在 `触发冷却=5s` 刚结束时。
  v0.1.6 的合成轴追走 bug 与事件物品速度丢失后来又叠加在这条「几乎常驻」的干预之上，放大了体验问题。
- 同一缺陷也影响交还判据：干预期仍用「主机最近下发位置 - 本机位置」，所以只有站定后才可能 ≤0.15m 并交还（本版未改，见下）。

## 二、改动内容

1. **按需触发改量原版本次实际纠正量**（`PatchRuntime` / `ClientCorrectionPatch` / `ChannelHub`）：
   - `RunCorrection` Prefix 在非干预期先快照刚体位置/速度；Postfix 在调用后取差值：
     - `jump = |position_after - position_before|`（原版 `Teleport` 或 `!m_bDoCorrection` 直接落位产生的位移跳变）；
     - `spring = (新速度≈0 ? 0 : |velocity_after - velocity_before| / CorrectionForce)`（原版弹簧 `velocity += CorrectionForce * num6 * delta`，num6∈[1,2]，阈值附近按等价 1 倍保守估算）；
     - `correction = max(jump, spring)`。
   - `ObserveClientVanillaCorrection` 用该 `correction` 与 `单次纠偏阈值`/`触发窗口`/`触发次数` 判定触发（`intervene_start` detail 的 `dist=` 即该值）。
   - 干预期跳过原版纠正，故该度量只用于非干预期触发；干预期交还仍用「主机最近下发位置与本机位置差」（`ObserveClientIntervention`），语义见 `docs/diagnostics.md`。
2. **新增 CSV 事件 `vanilla_corr`（客机，≤1Hz）**：每秒窗口内原版实际纠正量最大值（列 `residual`=米），
   detail=`jump=…;dv=…;window_s=…`；窗口内最大值 <0.05m 不写行。用于校准 `单次纠偏阈值`、评估原版到底有没有回弹、以及「关补丁 / 常开 / 修正后按需」对照。
3. **注释/文档修正**：旧版文档称「观察原版若未跳过会产生的纠偏量」，与实现不符；本版起区分「原版实际纠正量（触发）」与「主机下发滞后（交还）」。

## 三、未改动 / 已知风险（诚实列出）

- **交还判据未改**：移动中「主机下发位置 - 本机位置」始终含单向延迟，>0.15m，所以按需模式仍是「走路时保持干预、站定约 2 秒后交还」。是否要改成更细的判据（例如主机上报残差、或时间上限）待本轮实测数据后再定。
- **干预中跳过 `RunCorrection` 的副作用**：原版 `PositionRecorder` 的 `TakeSample` 只在 `RunCorrection` 内调用，跳过期间记录器漏采样，交还瞬间的滞后补偿可能短暂失真（v0.1.7 起存在）。本轮通过 `vanilla_corr` 与实测观察交还瞬间是否闪动。
- **主机跟随仍只用 `MovePosition/MoveRotation` 不写 velocity**：v0.1.7 对事件物品的松手速度继承属补偿；主机副本本体速度/动画状态与跟随位姿是否一致仍需实测。
- **本版未验证 v0.1.7 的两处体验修复**：游戏目录仍为 v0.1.6（`SyncPatchOC2.dll` 哈希 `128abcf4…`），v0.1.7 的「撤回追走、事件姿态一次性消费、松手速度继承、`event_result`」与本版一起待两机实测。

## 四、涉及文件

| 文件 | 改动 |
|---|---|
| `src/SyncPatchOC2/PluginInfo.cs` | 版本号 `0.1.8` |
| `src/SyncPatchOC2/Patch/ClientCorrectionPatch.cs` | 增加 Postfix 调 `PatchRuntime.AfterClientCorrection` |
| `src/SyncPatchOC2/Patch/PatchRuntime.cs` | `ShouldRunCorrection` 区分干预期交还观察 / 非干预期快照；新增 `AfterClientCorrection`（量实际纠正量）、`GetServerGap`；新增快照字段 |
| `src/SyncPatchOC2/Net/ChannelHub.cs` | `ObserveClientCorrection` 拆为 `ObserveClientIntervention`（交还）与 `ObserveClientVanillaCorrection`（触发 + `vanilla_corr` 采样）；新增采样字段/常量与重置 |
| 文档 | `docs/changelog-v0.1.8.md`、`README.md`、`src/SyncPatchOC2/README.md`、`docs/{diagnostics,faq,sync-flow,test-card,test-checklist}.md` 同步 |

## 五、构建与发布

- 编译：`dotnet build src/SyncPatchOC2/SyncPatchOC2.csproj -p:GameRoot="<Overcooked! 2>"`，0 警告 0 错误。
- 产物：`src/SyncPatchOC2/bin/Debug/SyncPatchOC2.dll`（81–82KB，SHA-256 见 Release 与提交记录）。
- 版本标签：`v0.1.8`；仓库仍为私有，仅供私人联机研究。
