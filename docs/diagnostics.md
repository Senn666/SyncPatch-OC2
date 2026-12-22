# 诊断口径

数据全部落本地 `BepInEx/diagnostics.csv` 与 `BepInEx/LogOutput.log`，不发起外部网络请求。
详细逆向记录保留在本地（不入库），本文件只描述公开可复现的诊断口径。

## CSV 列

`time,role,entity,event,residual,seq,rtt,detail`

- `time`：本机时间 `HH:mm:ss.fff`
- `role`：`host` / `client`
- `entity`：涉及的实体 ID（0 表示无）
- `event`：事件名（见下表）
- `residual`：v0.1.5 为主机当前位置（含干预期平滑跟随后的位置）与客机上报位置的偏差（米，只读测量）；仅 `residual` / `intervene_*` / `drift_revoke` 等事件有值
- `seq`：坐标包序号（或探针序号）
- `rtt`：客机估算往返（秒）；主机事件若带客机心跳上报的 RTT 也会填入
- `detail`：分号分隔的补充字段（玩家名、`action=...;total_ms=...`、`reason=...` 等）
- 不记录坐标绝对值；超过 `诊断 → 诊断表最大行数` 时整文件重写为最近 N 行。
- v0.1.3 起坐标仅在**干预期**按 `连接 → 坐标上报频率（Hz）` 上报（默认 10Hz）；`residual` 采样独立节流为 2Hz（每 0.5 秒）。

## 事件表

| event | 哪侧 | 含义 |
|---|---|---|
| `payload_registered` | 两侧 | Example 通道注册成功（detail=`v4`，v0.1.5 协议仍为 v4） |
| `version_dropped` | 两侧 | 收到异版本包并丢弃（detail=`peer=vX`；同版本对端只记一次并写一条日志） |
| `hello` | 主机 | 收到客机 hello |
| `rehandshake` | 主机 | 收到重新握手的 hello 时清除了旧干预/撤销状态 |
| `ack` | 客机 | 收到主机 ack，握手完成 |
| `intervene_start` | 客机 / 主机 | 客机：开始干预（detail=`reason=trigger|always_on;...`）；主机：首次收到该客机干预期 coord（detail=`user=...`） |
| `intervene_end` | 客机 / 主机 | 客机：结束干预（detail=`reason=handover|revoked|timeout|entity_changed;...`）；主机：收不到 coord 超过 1 秒或心跳超时（detail=`reason=idle|timeout;user=...`） |
| `drift_revoke` | 主机 | 主机漂移看门狗撤销干预并下发 Ack(Ready=false)，detail=`reason=hard;residual=...;rtt_ms=...;hard_s=...;user=...` |
| `residual` | 主机 | 主机当前位置（含平滑跟随后的位置）与客机上报位置的只读偏差采样（2Hz；事件包带 `event=1`） |
| `event_pose` | 主机 | 处理 ChefEvent 前临时借用上报姿态（并同步携带物品本体与物理容器）的判定结果，detail=`action=...;matched=event|last;applied=1|0;lag_ms=...` |
| `align_failed` | 主机 | 测量偏差/借用姿态时实体不存在（detail=`entity missing`） |
| `coord_rejected` | 主机 | 归属校验失败 |
| `packet_loss` | 主机 | seq 间隙统计丢包 |
| `heartbeat_timeout` | 主机 | 客机心跳超时，移除就绪用户及其干预状态 |
| `ack_timeout` | 客机 | 主机 ack 超时，终止干预并恢复原版纠正 |
| `entity_changed` | 客机 | 本地实体 ID 变化（换关/换房） |
| `probe_client` | 客机 | 交互逻辑延迟：按键到客机状态机生效，detail=`action=...;total_ms=...`（未配对超时 `result=timeout`） |
| `probe_host` | 主机 | 主机处理交互事件耗时，detail=`action=...;proc_ms=...` |

> 说明：`converged` / `converge_timeout` 在 v0.1.3 已停用（不再硬对齐，也不再用绝对残差判断收敛）；
> `intervene_start` / `intervene_end` 可能主机与客机各记一条，用 `role` 区分两侧状态。

## 按需介入与漂移看门狗（v0.1.5，协议 v4）

- 默认（`按需介入 → 常开模式=false`）：静默期完全按原版逻辑运行，不发 `coord`、主机不写刚体位置；客机只读观察原版纠偏量（`RunCorrection` 若未跳过会纠正的距离）。
- 按需触发：`触发窗口（秒）`内，单次纠偏 ≥ `单次纠偏阈值（米）` 的次数达到 `触发次数`，且不在冷却期，则客机开始干预（`intervene_start reason=trigger`）。
- 常开模式（`常开模式=true`）：握手（`ack`）完成后客机直接进入干预期并持续上报；用于验证各视角曲线与强制接管。
- 干预期：客机跳过原版纠正、按 `坐标上报频率（Hz）` 上报位置+朝向；主机在 `PlayerControls.FixedUpdate` 后置按 `主机跟随半衰期（毫秒）`（默认 80，夹取 10–500）与 `主机跟随最高速度（米/秒）`（默认 6，夹取 0.5–20）用 `MovePosition/MoveRotation` 平滑跟随客机上报位置/朝向，不直接改 `velocity`。目标超过 0.5 秒未更新则停止跟随，交还原版模拟。
- 残差测量：`residual`（CSV 与看门狗）在跟随之后的主机位置与最近上报位置之间计算；交还阈值（`交还纠偏阈值` 0.15m / `交还稳定时长` 2s）与看门狗阈值（`漂移硬上限` 1.5m / `漂移超限时长` 3s）沿用 v0.1.4。
- 事件瞬间姿态：客机在 `Place` / `Throw` 消息发出瞬间补发一条 `IsEvent` 姿态包；主机在原版 `OnChefEvent` 前**临时借用**该姿态（距离 ≤ `事件姿态最大借用距离`，默认 6m），并把角色携带的物品本体与物理容器按同一刚体变换移到事件位姿。方法返回后还原角色主机原值；仍挂在角色身上的物品与容器一并还原，已投出/放下的物品不还原、留在事件位姿；`event_pose` 记录 `matched=event|last;applied=1|0;lag_ms=...`。
- 按需交还：干预期内纠偏量连续 `交还稳定时长（秒）` 不超过 `交还纠偏阈值（米）`，且已满足 `最短介入（秒）`，客机停止上报并恢复原版纠正（`intervene_end reason=handover`），之后 `触发冷却（秒）` 内不重新触发；主机 1 秒收不到 coord 自动退出干预状态（`intervene_end reason=idle`）。
- 主机漂移看门狗（v0.1.4 起仅保留极宽兜底）：当跟随后的残差 > `漂移硬上限（米）`（默认 1.5）持续 ≥ `漂移超限时长（秒）`（默认 3）时撤销干预，立即下发 `Ack(Ready=false)`（2 秒内心跳应答也保持 `Ready=false`、期间忽略在途 coord）。v0.1.3 的“静止 + 残差 >0.35m 持续 RTT+0.2s”判据已删除（实测停步天然滞后 0.3–1.1m，该判据造成频繁误撤销）。
  客机收到 `Ready=false` 立即结束干预（`intervene_end reason=revoked`）并进入冷却。
- 协议 `ProtocolVersion=4`（报文布局与 v3 相同但语义变更）：v0.1.2 及更早的包会被直接丢弃并限流记一次 `version_dropped`；v0.1.3 / v0.1.4 / v0.1.5 报文兼容，但 v0.1.5 的平滑跟随与携带物品同步在主机侧，主机需更新到 v0.1.5。

## 交互逻辑延迟探针

- 目标动作：`PickUp` / `Place` / `Take` / `Interact` / `TriggerInteract` / `Throw`。
- 口径是**逻辑延迟**（客机状态机接受新状态的时刻），不是动画或画面延迟。
- 主机与客机时钟不同源：两侧各自记录本地毫秒，分析时以 `total_ms - proc_ms` 估算网络与排队部分。
- 只读观察，不改参数、返回值或游戏状态；配置项 `诊断 → 交互延迟探针`，并受 `诊断 → 启用诊断` / `输出诊断表` 约束。

## 降级兜底表现层平滑

- 默认关闭（`兜底平滑 → 启用兜底平滑=false`），仅在客机未处于干预期（监测期）或已熔断降级时起作用，主机不启用。
- 仅渲染期临时偏移角色模型子物体并在渲染后立即还原，不写物理、速度或位置记录；不影响状态徽标判定。
- 异常立即全量还原、停用自身并汇入熔断；检测到已加载的同类平滑插件程序集时不自启。
