# 诊断口径

数据全部落本地 `BepInEx/diagnostics.csv` 与 `BepInEx/LogOutput.log`，不发起外部网络请求。
详细逆向记录保留在本地（不入库），本文件只描述公开可复现的诊断口径。

## CSV 列

`time,role,entity,event,residual,seq,rtt,detail`

- `time`：本机时间 `HH:mm:ss.fff`
- `role`：`host` / `client`
- `entity`：涉及的实体 ID（0 表示无）
- `event`：事件名（见下表）
- `residual`：主机对齐前偏差（米），仅 `residual` / 收敛相关事件有值
- `seq`：坐标包序号（或探针序号）
- `rtt`：客机估算往返（秒）
- `detail`：分号分隔的补充字段（玩家名、`action=...;total_ms=...` 等）
- 不记录坐标绝对值；超过 `CsvMaxRows` 时整文件重写为最后 N 行。
- v0.1.1 起 `coord` 持续上报由 `[Coord] SendHz` 控制（默认 10Hz）；`residual` 采样独立节流为 2Hz（每 0.5 秒），避免 CSV 被高频包刷满截断。

## 事件表

| event | 哪侧 | 含义 |
|---|---|---|
| `payload_registered` | 两侧 | Example 通道注册成功（detail=`v3`） |
| `hello` | 主机 | 收到客机重新握手 |
| `rehandshake` | 主机 | 收到重新握手的 hello 时清除了旧收敛记录 |
| `ack` | 客机 | 收到主机 ack，握手完成 |
| `residual` | 主机 | 坐标对齐前偏差采样（2Hz；事件瞬间包带 `event=1`） |
| `event_pose` | 主机 | 处理 ChefEvent 前用上报姿态对齐主机侧角色，detail=`action=...;matched=event|last;applied=1|0;lag_ms=...` |
| `converged` | 主机/客机 | 软切换收敛完成 |
| `converge_timeout` | 主机 | 超时未收敛，本轮维持原版纠正 |
| `align_failed` | 主机 | 对齐时实体不存在 |
| `coord_rejected` | 主机 | 归属校验失败 |
| `packet_loss` | 主机 | seq 间隙统计丢包 |
| `heartbeat_timeout` | 主机 | 客机心跳超时，移除就绪用户 |
| `ack_timeout` | 客机 | 主机 ack 超时，恢复原版纠正 |
| `entity_changed` | 客机 | 本地实体 ID 变化（换关/换房） |
| `probe_client` | 客机 | 交互逻辑延迟：按键到客机状态机生效，detail=`action=...;total_ms=...`（未配对超时 `result=timeout`） |
| `probe_host` | 主机 | 主机处理交互事件耗时，detail=`action=...;proc_ms=...` |

## 朝向与事件瞬间姿态（v0.1.1）

- `coord` 报文新增 `Forward`（角色 `transform.forward`）与 `IsEvent` 标记；协议版本 `v3`，旧版包直接丢弃。
- 客机默认 10Hz 上报位置 + 朝向；在 `Place` / `Throw` 消息发出瞬间强制补发一条 `IsEvent` 姿态包（不受 `SendHz` 限制，50ms 最小间隔）。
- 主机每收到 `coord` 都对位置与朝向做对齐，并缓存该实体最近姿态（超过 2 秒视为失效）；处理原版 `OnChefEvent` 前先对齐到这份姿态，再让原版放置/投掷判定照常执行。
- `event_pose` 的 `matched=event` 表示消费到事件瞬间姿态包，`matched=last` 表示最近一次是周期包（事件包晚到或丢失）；`lag_ms` 为姿态包到达主机到事件处理的间隔。
- 只提供与原版一致的位姿输入，不改物品判定规则、分数与工序；交互响应延迟（按键到反馈）仍由原版主机权威链路决定，不在本机制范围内。

## 交互逻辑延迟探针

- 目标动作：`PickUp` / `Place` / `Take` / `Interact` / `TriggerInteract` / `Throw`。
- 口径是**逻辑延迟**（客机状态机接受新状态的时刻），不是动画或画面延迟。
- 主机与客机时钟不同源：两侧各自记录本地毫秒，分析时以 `total_ms - proc_ms` 估算网络与排队部分。
- 只读观察，不改参数、返回值或游戏状态；配置段 `[Probe] Enabled`，并受 `Diagnostics.Enabled` / `CsvEnabled` 约束。

## 降级兜底表现层平滑

- 默认关闭（`[FallbackSmooth] Enabled=false`），仅客机未握手/未收敛时起作用，主机不启用。
- 仅渲染期临时偏移角色模型子物体并在渲染后立即还原，不写物理、速度或位置记录；不影响状态徽标判定。
- 异常立即全量还原、停用自身并汇入熔断；检测到已加载的同类平滑插件程序集时不自启。
