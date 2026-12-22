# v0.1.6 变更说明：强制位移回退 + 跟随插值/转向限速 + 事件物品同步 + 主机副本追走（实验）

> 协议保持 `ProtocolVersion=4`，新增卡片内 opcode `OpcodeEventItem=7`（旧版对未知 opcode 直接忽略，握手仍兼容）；强制位移回退、跟随插值/转向限速、事件物品快照与追走均由主机/客机 v0.1.6 协同生效，**建议主机与所有客机统一到 v0.1.6**。

## 一、背景

v0.1.5 已把干预期主机位置、携带物品起点补上，但对照外部同类方案的本地机制分析（仅本地笔记，不入库）发现三处差距：

- **重生/大炮/传送门等强制位移**：原版会瞬移角色并短暂关闭控件/改刚体为运动学；此时如果还处于干预期，主机的平滑跟随会把角色硬拽回旧位置、客机侧会继续跳过原版纠正，表现为“死亡重生后飞回去”“进大炮/传送门被拉回”。
- **跟随画面与事件物品**：
  - 干预期主机以 `MovePosition` 写位置时，若刚体插值未开启，画面会按物理帧跳动；朝向直接 `MoveRotation` 到目标也可能在主机视角“甩头”。
  - 投掷/放置时主机虽按事件姿态借用了物品本体与容器，但事件姿态与普通坐标共用缓存，普通 coord 可能覆盖事件瞬间位姿；且物品是用相对变换搬过去的，并非客机事件瞬间携带物品的精确世界位姿。
- **远处“主机副本自己走过去”**：当客机空闲而主机副本落后较多（停步、被挡、传送带等）时，v0.1.5 只有平滑跟随会把主机副本直接平移过去，主机视角看起来像“滑步/飘移”，而不是沿地面走过去。

## 二、改动内容

1. **P0 强制位移回退**：
   - 主机侧每帧巡检（仅干预期）与每条 coord 到达时检测：`m_bRespawning`（重生）、`Rigidbody.isKinematic`、`!controls.enabled`（大炮发射/传送门）、相邻 coord 跳变（> `强制位移判定距离` 默认 3m 且速率 > 15m/s）任一命中即撤销干预：统一走 `RevokeHostIntervention(reason=forced_move)`，清跟随与事件缓存，下发 `Ack(Ready=false)`（撤销窗口时长 = `强制位移回退保持`，默认 2s），CSV 记 `drift_revoke`，detail=`reason=forced_move;trigger=respawn|kinematic|control_disabled|jump;...`。
   - 客机侧每帧检测重生、控件失活、运动学与短时位置跳变（≤0.25s），命中即退出干预并进入抑制窗口（默认 2s）；窗口内不触发按需介入、不交还、不统计纠正，结束后重新按原需触发。CSV 记 `forced_move`（detail 含 `reason=forced_move;trigger=...;hold_s=...`）。
   - 不依赖“是否直属于玩家控制”标志（该标志会被输入包覆写，不可靠）。
2. **P1 跟随插值与转向限速**：
   - 主机进入跟随的第一个 coord 时保存原 `Rigidbody.interpolation` 并临时置为 `Interpolate`，退出跟随/清理/重置时统一还原。
   - 跟随朝向改为先 `Slerp` 再按 `主机跟随转向限速（度/秒）`（默认 720，夹取 90–1440）经 `RotateTowards` 限速，避免朝向突变甩头。
3. **P2 事件物品精确位姿（`OpcodeEventItem=7`）**：
   - 复用 v4 的 148 字节布局：`EntityId`=厨师实体、`LastSeq`=携带物品实体、`Position/Velocity/Forward`=物品世界位姿、`Seq`=事件物品包序号。
   - 客机在投掷/放置按键瞬间与事件姿态包**同一瞬间**另发这条事件物品包（仅干预期、已握手），携带当时携带物品实体的世界位置、速度与水平朝向。
   - 主机独立缓存：事件姿态存 `_eventPoses`（0.45s 内优先于普通 coord，避免被普通坐标覆盖），事件物品存 `_eventItems`（1s 过期、按厨师实体索引、匹配物品实体 ID 后消费）。`Place` / `Throw` 时优先取事件姿态，物品实体匹配则按精确位姿借用，否则退回相对变换。
   - CSV `event_pose` 的 detail 增加 `;item=exact|rigid|none|na`（exact=精确物品快照，rigid=仅角色相对，none=无快照，na=非 Place/Throw）。
4. **P3 主机副本追走（实验，可关）**：
   - 干预期且客机空闲（受玩家直接控制、移动轴≈0、四个交互键未按下、水平速度 ≤0.2m/s、非重生），本地厨师与主机副本水平距离在（`追走停止距离` 0.45m，`追走最大距离` 8m] 时，用关卡地面网格 `GridNavSpace.FindPath` 规划路径（0.25s 重算），取距主机副本 ≥0.6m 的下一路径点作为目标。
   - 以 15Hz 向 `MessageType.Input` 发送合成 `ControllerStateMessage`（移动轴按客机轴向设置换算、按钮全 0、朝向对准路径点），让主机原版模拟把主机副本沿可行走地面走过去；停止时补发 3 条零轴包（60ms 间隔）；玩家开始操作（not_idle）时不补零轴，避免冲掉真实输入。
   - 无 `GridNavSpace`、寻路失败/异常、距离超限均静默跳过并停发零轴；CSV 记 `walk_start` / `walk_end`（detail 含 `max_m=` / `reason=`）。配置 `按需介入 → 主机副本追走（实验）` 默认 `true`，可关闭。
5. **文档与配置**：README、src README、compliance、diagnostics、faq、sync-flow、test-card、test-checklist、roadmap 全部同步；公共协议仍为 v4，仅新增卡片内 opcode 7，无外部请求、不改判定/分数/工序/速度。

## 三、协议与兼容性

- `ProtocolVersion=4` 未变；`OpcodeEventItem=7` 复用同一 148 字节布局，v0.1.3 / v0.1.4 / v0.1.5 收到未知 opcode 直接忽略，握手仍兼容；与 v0.1.2 及更早不互通（旧包丢弃并限流记 `version_dropped`）。
- 新行为生效条件：P0/P1/P2 的主机侧处理在 v0.1.6 主机；P2 物品包与 P0 客机检测、抑制窗口、P3 合成轴在 v0.1.6 客机。混合版本时新能力不完整，**建议全员 v0.1.6**。
- **不保证**：强制位移检测阈值（3m / 15m/s、0.25s / 1s 窗口）与抑制时长（2s）需两机实测确认；追走仅沿地面网格（无网格关卡跳过），且主机原版模拟仍受障碍/平台/机关影响；投掷/放置事件物品精确位姿的视觉衔接仍需实测。

## 四、涉及文件

| 文件 | 改动 |
|---|---|
| `src/SyncPatchOC2/PluginInfo.cs` | 版本号 `0.1.6` |
| `src/SyncPatchOC2/Config/PluginConfig.cs` | 新增 6 项：`主机跟随转向限速（度/秒）`、`强制位移判定距离（米）`、`强制位移回退保持（秒）`、`主机副本追走（实验）`、`追走最大距离（米）`、`追走停止距离（米）` |
| `src/SyncPatchOC2/Net/SyncMessage.cs` | 新增 `OpcodeEventItem=7` 与 `EventItem(...)` 工厂 |
| `src/SyncPatchOC2/Net/HostAuthority.cs` | `ItemBorrow` 记录物品实体 ID；`TryBeginEventPoseBorrow` 增加事件物品精确位姿参数与匹配判断（失败退回相对变换） |
| `src/SyncPatchOC2/Net/ChannelHub.cs` | 主机强制位移巡检/coord 检测、统一撤销入口 `RevokeHostIntervention`；跟随刚体插值保存/还原与转向限速；`_eventPoses` / `_eventItems` 缓存与 `SendEventItemPose/TryGetRemotePose(preferEvent)/TryTakeEventItem`；客机强制位移检测与抑制窗口；追走全套（空闲判定、网格寻路、合成轴、零轴停发） |
| `src/SyncPatchOC2/Patch/PatchRuntime.cs` | 事件瞬间同时发送姿态与事件物品包；`OnChefEvent` 前缀优先事件姿态与精确物品位姿并记录 `item=` |
| `README.md`、`src/SyncPatchOC2/README.md`、`docs/{changelog-v0.1.6,compliance,diagnostics,faq,sync-flow,test-card,test-checklist,roadmap}.md` | 同步 v0.1.6 口径、配置表、测试项与验收 |

## 五、验收建议

沿用 `docs/test-checklist.md` 与 `docs/test-card.md`，硬验收扩展为：

1. **干预期客机 0 回弹**（常开全程、按需 `intervene_start`→`intervene_end` 之间）。
2. **各视角曲线平滑无台阶**，且主机跟随期间刚体插值开启、朝向无甩头（转向限速生效、退出后插值还原）。
3. **主机看客机位置对得上**：干预期 `residual` 维持低位不持续上升，正常网络无 `drift_revoke`。
4. **投掷/放置从客机位置出手且落点准**：`event_pose` 以 `matched=event;applied=1;item=exact` 为主。
5. **强制位移不乱飞**：死亡重生、大炮、传送门后主机/客机按原版落点，无“被拽回去”；对应 `drift_revoke reason=forced_move` / `forced_move` 触发并进入抑制窗口；正常散步对局不误触发（0 次）。
6. **追走无异常**（若开着）：客机空闲且主机副本落后时，主机画面看到角色沿地面走过去（`walk_start` / `walk_end`）；玩家一操作不抢输入、无报错刷屏。

## 六、构建与发布

- 编译：`dotnet build src/SyncPatchOC2/SyncPatchOC2.csproj -p:GameRoot="<Overcooked! 2>"`，0 警告 0 错误。
- 产物：`src/SyncPatchOC2/bin/Debug/SyncPatchOC2.dll`（GitHub Release 附件 `SyncPatchOC2.dll`，SHA-256 见 Release 页与提交记录）。
- 版本标签：`v0.1.6`；仓库仍为私有，仅供私人联机研究。
