# v0.1.7 变更说明：撤回合成轴追走 + 事件姿态一次性消费 + 松手速度继承 + 配置迁移修复

> 协议保持 `ProtocolVersion=4`、`OpcodeEventItem=7` 布局不变；与 v0.1.3–v0.1.6 报文兼容、与 v0.1.2 及更早不互通。新行为（事件一次性消费、松手速度继承、诊断 `event_result`）需主机与客机均为 v0.1.7，**建议主机与所有客机统一到 v0.1.7**。

## 一、背景

客机实测反馈两处体验问题：

1. **连续丢东西时第二个物品丢不出去**：v0.1.6 的「主机副本追走（实验）」会把合成的移动轴以 `ControllerStateMessage` 直接发进原版 `MessageType.Input`（按钮位 0、带朝向与时间戳）。主机 `ServerInputReceiver` 照单全收：覆盖该厨师的按钮、朝向、`m_underControl` 与输入时间戳；而玩家真实输入只在状态变化时才发包，被合成包冲掉后主机侧看不到对应输入/状态变化，连续操作的第二个动作（投掷/放下）容易丢失。此外追走还会把主机副本沿路径推着走，贴着障碍/台面时更容易触发「手中物品与静态碰撞重叠」（主机侧投掷被原版拒绝）。
2. **手里物品走着放下落在原地**：原版「走动中松手甩出」依赖主机侧物品容器带有速度（主机物理模拟下发）。而 v0.1.5 起主机跟随只用 `MovePosition/MoveRotation` 写位姿、不改 `velocity`；v0.1.6 的事件物品包虽然带了速度，但主机 `HandleServerEventItem`/`TryTakeEventItem`/`TryBeginEventPoseBorrow` 全链路把速度丢了；自由放下（`Take`）事件也根本没有补发事件包。结果主机侧物品在 0 速脱离，原地落下。

同时发现：
- 事件姿态缓存有 50ms 发送节流、且 `TryGetRemotePose` 在事件包未到时会退回 2 秒内任意普通 coord（`matched=last`，滞后可达数百 ms），连续操作时第二件物品可能拿到上一件物品的陈旧姿态。
- BepInEx 5 把未绑定/已废弃配置键保存为 orphan，`ConfigFile.Keys` 不含、`TryGetEntry` 查不到、`Remove` 删不掉；v0.1.3–v0.1.6 的旧键迁移/清理与「`事件姿态最大借用距离=2.5` → `6`」迁移实际从未生效（用户配置里仍是 2.5）。

## 二、改动内容

1. **撤回合成轴追走（删除）**：
   - 删除 `UpdateClientCatchUpWalk` / `IsLocalIdleForWalk` / `TryComputeWalkTarget` / `SendSyntheticAxis` / `StopClientCatchUpWalk` / `SendZeroAxisPacket` / `UpdateWalkStopPackets` 及全部 `_walk*` 状态、`_lastEventCoordTime` 节流字段。
   - 删除配置 `按需介入 → 主机副本追走（实验）` / `追走最大距离（米）` / `追走停止距离（米）`（旧键留在 cfg 中作为无害 orphan）；删除 CSV 事件 `walk_start` / `walk_end`。
   - 插件不再向原版输入通道注入任何内容；主机副本落后只由平滑跟随与看门狗兜底。
2. **事件姿态一次性消费 + 不节流**：
   - 客机 `SendEventPose` 去掉 50ms 节流，每个事件独立发送一条 `IsEvent` coord；`NotifyClientChefEvent` 由 `Place|Throw` 扩展为 `Place|Throw|Take`（无目标自由放下发的是 `Take`）。
   - 主机 `TryGetRemotePose` 改为 `TryConsumeEventPose`：只消费 0.45s 内新鲜、且该实体处于主机干预期的事件姿态，取用即移除；不再回退普通 `_remotePoses`。事件到达但没有新鲜事件姿态时按原版处理，CSV 记 `matched=none;applied=0`。
   - `event_pose` detail 改为 `action=Place|Throw|Take;matched=event|none;applied=1|0;item=exact|rigid|none;vel=0|1;lag_ms=...`。
3. **事件物品速度继承（走路松手被甩出）**：
   - 客机 `SendEventItemPose` 取携带物品刚体速度，若近乎 0（携带中容器多为 kinematic）回退为客机厨师刚体水平速度。
   - 主机 `EventItemSnapshot` / `HandleServerEventItem` / `TryTakeEventItem` / `HostAuthority.TryBeginEventPoseBorrow` 全链路携带速度；`ItemBorrow` 记录 `HasEventVelocity/EventVelocity`。
   - `EndEventPoseBorrow` 对已脱离携带（被投出/放下/松手）的物品调用 `ApplyReleasedItemVelocity`：仅当容器非 kinematic 且当前速度 <0.5m/s 时写入客机上报的事件速度——投掷（`CalculateThrowVelocity` 已给大速度）与台面吸附（kinematic）不覆盖。
   - `Place` 的 `expectItem` 改为 0（放置目标不是携带物品）、`Throw` 仍按物品实体匹配、`Take` 传 0 取最近一条。
4. **诊断增强**：
   - 新增 CSV 事件 `event_result`（主机）：原版 `OnChefEvent` 返回后记录 `action=Place|Throw|Take;held=1|0`，`held=1` 表示主机侧厨师仍携带物品，即该次事件未被原版接受（例如 `IsHeldItemInsideStaticCollision` 为真或未持有物品），用于下一轮定位「丢不出去」是否还在主机侧被拒。
   - `HostAuthority.IsCarryingAnyItem` 辅助只读检查。
5. **配置迁移修复（按文件原文）**：
   - `PluginConfig` 构造时直接解析 cfg 原文（`ReadRawEntries`）得到 `段+键 -> 值`，旧英文段/旧中文键的取值迁移与 `2.5 → 6` 迁移都基于原文判断，不再依赖 `file.Keys`/`TryGetEntry`（对 orphan 无效）。
   - 旧键行不再尝试 `file.Remove`（对 orphan 无效），作为无害 orphan 保留在 `.cfg` 中，不绑定、不生效。
   - 实测验证：用当前用户 cfg 副本跑 `PluginConfig`，`事件姿态最大借用距离（米）` 由 2.5 正确迁移为 6，其余中文键取值保持不变。

## 三、协议与兼容性

- `ProtocolVersion=4`、`OpcodeEventItem=7` 布局均未变；与 v0.1.3–v0.1.6 报文兼容，与 v0.1.2 及更早不互通。
- 新行为生效条件：事件一次性消费、`event_result`、松手速度继承在主机 v0.1.7；事件包不节流与 `Take` 补发、事件物品速度回退在客机 v0.1.7。混合版本时新能力不完整，**建议全员 v0.1.7**。
- **不保证 / 待实测**：撤回追走后主机副本落后只靠平滑跟随，极端落后仍可能触发 `drift_revoke reason=hard`；两处体验问题与 `event_result` 是否彻底解决需两机实测确认。

## 四、涉及文件

| 文件 | 改动 |
|---|---|
| `src/SyncPatchOC2/PluginInfo.cs` | 版本号 `0.1.7` |
| `src/SyncPatchOC2/Config/PluginConfig.cs` | 删除追走 3 项配置；迁移改为读 cfg 原文（`ReadRawEntries` / `TryParseRawValue` / `MigrateIfNew` 重写）；`2.5→6` 迁移改用原文判断；移除对 orphan 无效的清理 |
| `src/SyncPatchOC2/Net/ChannelHub.cs` | 删除追走全套方法与 `_walk*` 字段、`_lastEventCoordTime` 节流；`SendEventPose` 去节流；`SendEventItemPose` 速度回退；`EventItemSnapshot.Velocity`；`TryConsumeEventPose`（替代 `TryGetRemotePose`）+ `IsEntityIntervening`；`TryTakeEventItem` 输出速度；`HandleServerEventItem` 存速度 |
| `src/SyncPatchOC2/Net/HostAuthority.cs` | `ItemBorrow.HasEventVelocity/EventVelocity`；`TryBeginEventPoseBorrow` 增加 `eventItemVelocity`；`EndEventPoseBorrow` 调 `ApplyReleasedItemVelocity`；新增 `IsCarryingAnyItem` |
| `src/SyncPatchOC2/Patch/PatchRuntime.cs` | `NotifyClientChefEvent` 允许 `Take`；`OnHostChefEventPrefix` 改用 `TryConsumeEventPose` / `TryTakeEventItem` 带速度 / `TryBeginEventPoseBorrow` 传速度，CSV 记 `matched=event|none`、`vel=`；新增 `event_result` 诊断（`EmitHostEventResult`） |
| `README.md`、`src/SyncPatchOC2/README.md`、`docs/{changelog-v0.1.7,compliance,diagnostics,faq,sync-flow,test-card,test-checklist,roadmap}.md` | 同步 v0.1.7 口径、配置表、事件表、测试项与验收 |

## 五、验收建议

沿用 `docs/test-checklist.md` 与 `docs/test-card.md`，重点新增：

1. **连续投掷不丢**：干预期连续快速投掷 8–10 次，每次都能出手；`event_result` 的 `held=0` 为主，CSV 无 `walk_start` / `walk_end`。
2. **走动松手被甩出**：走动中按松手（无目标放下）8–10 次，物品沿行走方向飞出而非落原地；`event_pose` 中 `action=Take`、`matched=event`、`vel=1` 为主。
3. **其余硬验收沿用**：干预期 0 回弹、各视角平滑、`residual` 低位、精确物品位姿、强制位移不被拉回。

## 六、构建与发布

- 编译：`dotnet build src/SyncPatchOC2/SyncPatchOC2.csproj -p:GameRoot="<Overcooked! 2>"`，0 警告 0 错误。
- 产物：`src/SyncPatchOC2/bin/Debug/SyncPatchOC2.dll`（GitHub Release 附件 `SyncPatchOC2.dll`，SHA-256 见 Release 页与提交记录）。
- 版本标签：`v0.1.7`；仓库仍为私有，仅供私人联机研究。
