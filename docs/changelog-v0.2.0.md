# v0.2.0 变更说明：默认常驻客机权威 + 实际效果 HUD/effect 事件 + 协议 v5 + 诊断 CSV 重构

> 协议升级到 `ProtocolVersion=5`（报文末尾新增 1 bit `EffectActive`）；**v0.2.0 与 v0.1.8 及更早版本不互通**，异版本包直接丢弃并限流记 `version_dropped`。**主机与所有已安装客机必须同时更新到 v0.2.0**。
> 原「按需介入」模式保留为可选（`按需介入 → 常开模式=false`），行为沿用 v0.1.8；默认改为常驻客机权威（`常开模式=true`）。

## 背景

v0.1.8 的按需模式平时完全按原版运行，只有检测到反复回弹才临时介入、稳定即交还。对比参考同类路线后判断：按需模式"大多数时间仍走原版主机权威 + 触发滞后 + 交还/冷却循环"，体感仍不如持续客机权威；用户拍板选择**路线一：常驻客机权威**，并把 HUD 改为反映**实际有没有起作用**、诊断 CSV 重构为单文件结构化记录。

## 架构（默认：常驻客机权威）

| 项 | v0.2.0 行为 |
|---|---|
| 默认模式 | `按需介入 → 常开模式` 默认 `true`：握手（`ack`）完成即进入干预期，持续上报位置/朝向/速度直到退出条件命中 |
| 取消循环 | 常驻模式**取消交还循环**（不再因"稳定"交还，`handover` 只属于按需模式）；退出仅发生在强制位移、看门狗硬上限撤销、熔断、关闭补丁、链路断开 |
| 重入 | 常驻模式退出后冷却为 0，强制位移抑制窗口（默认 2s）或撤销窗口（2s）结束即自动重新介入；按需模式仍按 `触发冷却` |
| 上报频率 | `连接 → 坐标上报频率（Hz）` 默认 30（夹取 2–60）；干预期持续上报；事件姿态包仍不节流 |
| 主机跟随 | 半衰期默认 40ms（10–500）、最高速度 15m/s（0.5–30）、转向限速 1440°/s（90–2880）；物理帧 `MovePosition/MoveRotation`，**并同步 `velocity` / `angularVelocity` 为实际推进速度**（受同一上限保护，保持速度连续，供推挤/松手继承）；跟随期临时开启刚体插值、退出还原；目标 >0.5s 未更新停跟 |
| 保留 | 强制位移回退、事件姿态一次性消费、事件物品精确位姿、松手速度继承、漂移看门狗硬上限（1.5m / 3s）、三态降级语义、配置迁移机制、不向原版输入通道注入任何内容 |
| 按需模式 | `常开模式=false` 时可回退到 v0.1.8 的按需触发/交还/冷却（触发看原版实际纠正量） |

## 实际效果判定与 HUD

| 项 | v0.2.0 行为 |
|---|---|
| 客机判定 | 干预期原版 `RunCorrection` 被跳过时，估算本帧原版会施加的纠正量：`gap = |主机最近下发位置 - 本机位置|`，`num6 = Lerp(1,2,(gap-1.25)/1.25)`，`estimate = gap × num6`；`≥ 效果阈值（米）` 即"有实际效果"，HUD 转绿「干预中」，并自最后达标起保持 `效果保持（秒）`；超时无新达标回落「监测中」 |
| 主机判定 | 不重算估算，靠协议 v5 的 `EffectActive` 位镜像：已握手客机 0.5s 内有 coord 且最近效果位在 `效果保持` 内 → 主机效果态（HUD 绿、启用 `residual` 采样） |
| 按需模式 | 共用同一判定，只在本帧未交还（确实跳过原版纠正）时计入 |
| 新配置 | `按需介入 → 效果阈值（米）` 默认 0.05（0.01–0.5）；`效果保持（秒）` 默认 2（0.5–5） |
| 共用门槛 | `vanilla_corr` 写入门槛同步改为 `效果阈值（米）`（默认仍 0.05m） |
| HUD | 未开启=黄；已启用且正常无实际效果=青蓝「监测中」；有实际效果=绿「干预中」；降级（通道未就绪/未握手/熔断）=文字仍「监测中」、变红。`始终显示=false` 行为不变 |
| CSV | 新增 `effect_start` / `effect_end`（客机 value=估算值/峰值，主机 value=-1 且 `src=peer`）；详见 `docs/diagnostics.md` |

## 协议 v5

- `SyncMessage.ProtocolVersion = 5`；报文末尾 `IsEvent` 后追加 1 bit `EffectActive`（所有消息写读该位，仅 coord 使用）；`OpcodeEventItem=7` 复用原布局。
- 客机每条 coord 携带当前 `EffectActive`；主机在归属校验通过后记录该用户 coord 新鲜度与效果时刻。
- 与 ≤v0.1.8 不互通；`version_dropped` detail 仍为 `peer=vX`，日志提示升级到 v0.2.0。

## 诊断 CSV 重构（v0.2.0）

- 单文件 `BepInEx/diagnostics.csv` 持续追加，不归档、不产生第二个 CSV；新增列结构 `time,sid,ver,role,entity,event,value,seq,rtt,detail`：
  - `time` 带日期 `yyyy-MM-dd HH:mm:ss.fff`；`sid`=`yyyyMMdd-NN`（按当天已有 `session_start` 行递增）；`ver` 每行写插件版本；旧 `residual` 列改名 `value`；新增 `detail` 单列严格 `k=v;k=v`；
  - 无值数值列统一 `-1`（`entity`/`value`/`seq`/`rtt`）；
- 会话行：启动写 `session_start`（角色+本地实体+关键参数快照 `proto/send_hz/mode/effect_thr/effect_hold/follow_half_ms/follow_max_mps/turn_dps/patch/diag/probe`），正常退出写 `session_end`（`reason=quit`）；
- **只记有作用的数据**：正常握手/保活事件不再写行（移除 `payload_registered` / `hello` / `rehandshake` / `ack`）；异常、干预、效果、事件姿态、探针照写；`residual` 仅在主机效果保持期 2Hz 写；
- 裁剪改为整会话删除最旧会话；仅剩当前会话仍超限时才删其最旧行并保留 `session_start`；
- 旧 8 列文件就地升级：`time` 原样、`sid=-1`、`ver=legacy`、按事件把旧 `residual` 转入 `value`、`entity/seq=0→-1`、`rtt≤0→-1`、`detail` 规范化，整文件重写。

## 配置默认值与迁移

| 配置项 | 旧默认 | 新默认 |
|---|---|---|
| `按需介入 → 常开模式` | false | **true** |
| `连接 → 坐标上报频率（Hz）` | 10 | **30**（范围 2–60） |
| `按需介入 → 主机跟随半衰期（毫秒）` | 80 | **40** |
| `按需介入 → 主机跟随最高速度（米/秒）` | 6 | **15**（上限 30） |
| `按需介入 → 主机跟随转向限速（度/秒）` | 720 | **1440**（上限 2880） |
| `按需介入 → 效果阈值（米）` | — | **0.05**（新增） |
| `按需介入 → 效果保持（秒）` | — | **2**（新增） |

- 迁移只针对"文件里仍是旧默认值"的项（用户明确改过的值保持不动），在读取原文时完成并保存。
- 旧 v0.1.5 的 `事件姿态最大借用距离 2.5 → 6` 迁移继续有效。

## 涉及文件

| 文件 | 变更 |
|---|---|
| `src/SyncPatchOC2/PluginInfo.cs` | 版本号 `0.2.0` |
| `src/SyncPatchOC2/Net/SyncMessage.cs` | `ProtocolVersion=5`；`EffectActive` 位；`Coord(..., effectActive)` |
| `src/SyncPatchOC2/Net/ChannelHub.cs` | 常驻客机权威默认；取消常驻交还/冷却；跟随速度同步；效果估算与镜像、`effect_start/end`；`residual` 门控；握手/保活 CSV 移除；协议 v5 文案 |
| `src/SyncPatchOC2/Config/PluginConfig.cs` | 默认值调整 + `效果阈值` / `效果保持` + 旧默认值迁移 |
| `src/SyncPatchOC2/Diagnostics/DiagnosticCsv.cs` | 重写为 v2 单文件结构化 + 会话行 + 裁剪 + 旧文件就地升级 |
| `src/SyncPatchOC2/Diagnostics/InteractionProbe.cs` / `Patch/PatchRuntime.cs` / `Plugin.cs` | 适配新 CSV 签名；启动写 `session_start`；HUD 效果属性 |
| `src/SyncPatchOC2/UI/StatusHud.cs`；`Patch/HostFollowPatch.cs` | HUD 改用实际效果状态；注释同步 |
| 文档 | `docs/changelog-v0.2.0.md`、`README.md`、`src/SyncPatchOC2/README.md`、`docs/{diagnostics,faq,sync-flow,compliance,roadmap,test-card,test-checklist}.md` 同步 |

## 兼容与验证

- 协议：`v5`，**与 ≤v0.1.8 不互通**（异版本包丢弃并记 `version_dropped`）。
- 发布：tag `v0.2.0`；仓库仍为私有，仅供私人联机研究。
- 待验证（无第二设备）：两机实测常驻模式曲线/跟随速度同步观感、效果阈值与保持时间下的 HUD 切换、`effect_start/end` 与 `residual` 门控、强制位移后重入、CSV 会话行/裁剪/旧文件升级、与常开模式关闭（按需）的 A/B 对照。
