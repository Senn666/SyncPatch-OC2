# 诊断口径（v0.2.1）

数据全部落本地 `BepInEx/diagnostics.csv` 与 `BepInEx/LogOutput.log`，不发起外部网络请求。
详细逆向记录保留在本地（不入库），本文件只描述公开可复现的诊断口径。

## CSV 结构

单文件 `BepInEx/diagnostics.csv`，**持续追加、不归档、不再产生第二个 CSV**；每次启动以一行 `session_start` 开始新会话，正常退出补一行 `session_end`。

列（v0.2.0，10 列）：

`time,sid,ver,role,entity,event,value,seq,rtt,detail`

| 列 | 含义 |
|---|---|
| `time` | 本机时间 `yyyy-MM-dd HH:mm:ss.fff` |
| `sid` | 会话号 `yyyyMMdd-NN`（如 `20261224-01`）：启动时统计文件内当天已有 `session_start` 行数再 +1 |
| `ver` | 写该行时的插件版本（`PluginInfo.Version`，如 `0.2.1`；迁移来的旧行为 `legacy`） |
| `role` | `host` / `client`（会话异常时为 `unknown`） |
| `entity` | 涉及的实体 ID；无则 `-1`（v0.1.x 旧行里的 `0` 在迁移时改为 `-1`） |
| `event` | 事件名（见下表） |
| `value` | 该行的主数值（米，语义按事件表）；无值写 `-1` |
| `seq` | 坐标包序号（或探针序号、事件包序号）；无值写 `-1` |
| `rtt` | 客机估算往返（秒）；无值写 `-1` |
| `detail` | 严格 `k=v;k=v`；值内的 `,` `;` `=` 与换行写入前替换为 `_`，无 `=` 的片段规范为 `raw=<值>`；允许为空 |

规则：

- **数值列无值一律 `-1`**（`entity` / `value` / `seq` / `rtt`），不写空白、不写 0。
- **只记有作用的数据**（v0.2.0）：
  - 正常握手/保活不写行：`payload_registered`、`hello`、`rehandshake`、`ack` 已移除；
  - 异常事件照写：`version_dropped` / `ack_timeout` / `heartbeat_timeout` / `coord_rejected` / `align_failed` / `packet_loss` / `entity_changed` / `forced_move` / `drift_revoke`；
  - 实际效果与干预照写：`effect_start` / `effect_end` / `intervene_start` / `intervene_end` / `vanilla_corr`（达到 `效果阈值` 才写）/ `event_pose` / `event_result` / `probe_client` / `probe_host`；
  - `residual` 采样**只在主机处于「干预中」效果保持期**时按 2Hz 写，监测中不写。
- **不记录坐标绝对值**。
- **裁剪**：超过 `诊断 → 诊断表最大行数`（默认 5000，最小 100）时**整会话删除最旧会话**（以 `session_start` 行为界）；若只剩当前会话仍超限，才删当前会话最旧行（保留其 `session_start`），然后整文件重写。
- **旧文件就地升级**：启动读到旧 8 列（`time,role,entity,event,residual,seq,rtt,detail`）或无法识别表头时，逐行转成新 10 列并整文件重写：`time` 原样保留（无日期）、`sid=-1`、`ver=legacy`、旧 `residual` 仅对 `residual` / `vanilla_corr` / `drift_revoke` / 主机侧 `intervene_start` 转入 `value`（其余 `-1`）、`entity=0→-1`、`seq=0→-1`、`rtt≤0→-1`、`detail` 规范化。

## 会话行

| event | 哪侧 | 含义 / detail |
|---|---|---|
| `session_start` | 两侧 | 每次启动（识别出 host/client 角色后）写一行；`entity`=本地实体或 `-1`；detail 为关键参数快照（按当前配置夹取后输出） |
| `session_end` | 两侧 | 正常退出时补一行；detail=`reason=quit` |

`session_start` detail 字段：`proto`（协议版本，当前 5）、`send_hz`（坐标上报频率）、`mode`（`always` / `ondemand`）、`effect_thr`（效果阈值米）、`effect_hold`（效果保持秒）、`follow_half_ms`（跟随半衰期毫秒）、`follow_max_mps`（跟随最高速度）、`turn_dps`（转向限速）、`patch`（0/1）、`diag`（0/1）、`probe`（0/1）。
默认值示例：`proto=5;send_hz=30;mode=always;effect_thr=0.050;effect_hold=2.0;follow_half_ms=40;follow_max_mps=15.0;turn_dps=1440;patch=0;diag=1;probe=1`

## 事件表

| event | 哪侧 | value | 含义 / detail |
|---|---|---|---|
| `effect_start` | 客机 | 估算值（米） | 常驻客机权威干预期内，本帧原版本会施加的纠正量估算 `gap × num6` 达到 `效果阈值` → HUD 转绿「干预中」；detail=`est_m=...;thr_m=...;hold_s=...` |
| `effect_end` | 客机 | 峰值估算值（米） | 效果保持到期（最后一次达标后超过 `效果保持`）、退出干预或换实体；detail=`est_m=...;thr_m=...;hold_s=...;dur_s=...;reason=hold_elapsed|forced_move|handover|revoked|entity_changed|...` |
| `effect_start` | 主机 | `-1` | 镜像到客机 `EffectActive=1`（且该客机 0.5s 内有 coord、最近效果位在保持期内）→ 主机 HUD 转绿；detail=`src=peer;est_m=-1;thr_m=...;hold_s=...;user=...` |
| `effect_end` | 主机 | `-1` | 镜像效果保持到期（`reason=hold_elapsed`）；detail=`src=peer;est_m=-1;thr_m=...;hold_s=...;dur_s=...;reason=hold_elapsed;user=...` |
| `intervene_start` | 客机 | `-1` | 客机进入干预期：常驻模式 `reason=always_on`；按需模式 `reason=trigger;hits=...;window_s=...;dist=...` |
| `intervene_end` | 客机 | `-1` | 客机退出干预期：`reason=forced_move;...` / `revoked` / `handover;stable_s=...;dist=...`（仅按需）/ `entity_changed` / `timeout` |
| `intervene_start` | 主机 | 跟随前残差（米） | 首次收到该客机干预期 coord；detail=`user=...` |
| `intervene_end` | 主机 | `-1` | 收不到 coord 超过 1 秒（`reason=idle`）或心跳超时（`reason=timeout`）；detail 含 `user=...` |
| `residual` | 主机 | 残差（米） | 主机当前位置（含平滑跟随后的位置）与客机上报位置的只读偏差；**仅主机处于「干预中」效果保持期**时按 2Hz 写；事件包带 `event=1` |
| `vanilla_corr` | 客机 | 窗口最大实际纠正量（米） | 非干预期原版 `RunCorrection` 实际施加的纠正量（调用前后位移跳变 `jump` 与弹簧脉冲换算 `dv/CorrectionForce`，新速度≈0 不计）；≤1Hz 窗口；达到 `效果阈值`（默认 0.05m）才写；detail=`jump=...;dv=...;window_s=...` |
| `drift_revoke` | 主机 | 残差（米） | 主机撤销干预并 `Ack(Ready=false)`：看门狗硬上限 `reason=hard;...`，或强制位移回退 `reason=forced_move;trigger=respawn|kinematic|control_disabled|jump;...;hold_s=...;user=...` |
| `forced_move` | 客机 | `-1` | 客机检测到强制位移（重生/控件失活/运动学/≤0.25s 跳变），退出干预并进入抑制窗口：`reason=forced_move;trigger=...;hold_s=...` |
| `event_pose` | 主机 | `-1` | 处理 ChefEvent 前临时借用上报姿态（`Place` 只借角色；`Throw`/`Take` 校验通过时含物品精确位姿）的判定：`action=Place|Throw|Take;matched=event|none;applied=1|0;item=exact|none|na;lag_ms=...`（v0.2.1 去掉 `vel=`；`item=exact`=物品精确位姿已应用，`none`=`Throw`/`Take` 无有效物品快照已整体不借用，`na`=`Place` 不应用物品位姿或未匹配事件姿态） |
| `event_result` | 主机 | `-1` | 原版 `OnChefEvent` 返回后厨师是否仍携带物品：`action=...;held=1|0`（`held=1` = 原版未接受该事件） |
| `align_failed` | 主机 | `-1` | 测量偏差/借用姿态时实体不存在（detail=`entity missing`） |
| `coord_rejected` | 主机 | `-1` | 归属校验失败 |
| `packet_loss` | 主机 | `-1` | seq 间隙统计丢包（detail=`lost=...`） |
| `heartbeat_timeout` | 主机 | `-1` | 客机心跳超时，移除就绪用户及其干预状态 |
| `ack_timeout` | 客机 | `-1` | 主机 ack/心跳超时，终止干预并恢复原版纠正 |
| `entity_changed` | 客机 | `-1` | 本地实体 ID 变化（换关/换房，detail=`old=...`） |
| `version_dropped` | 两侧 | `-1` | 收到异版本包并丢弃（detail=`peer=vX`，同一版本只记一次） |
| `probe_client` | 客机 | `-1` | 交互逻辑延迟：按键到客机状态机生效（detail=`action=...;total_ms=...`，未配对超时 `result=timeout`） |
| `probe_host` | 主机 | `-1` | 主机处理交互事件耗时（detail=`action=...;proc_ms=...`） |

> 已废弃、不应再出现：`payload_registered` / `hello` / `rehandshake` / `ack`（v0.2.0 起正常握手不写行）、`walk_start` / `walk_end`（v0.1.7 起随合成轴追走删除）、`converged` / `converge_timeout`（v0.1.3 起停用）。CSV 出现这些行说明仍在跑旧版 DLL 或迁移前的旧文件。

## 同步机制（v0.2.0，默认常驻客机权威）

- **默认常驻客机权威**（`按需介入 → 常开模式=true`，v0.2.0 新默认）：握手（`ack`）完成后客机立刻进入干预期并持续按 `坐标上报频率`（默认 30Hz，2–60）上报位置/朝向/速度，跳过原版 `RunCorrection` 纠正；不存在"稳定交还"循环。
- **主机平滑跟随**：物理帧后置（`PlayerControls.FixedUpdate` 之后）按指数趋近（`主机跟随半衰期` 默认 40ms，10–500）与上限（`主机跟随最高速度` 默认 15m/s，0.5–30；`主机跟随转向限速` 默认 1440°/s，90–2880）用 `MovePosition/MoveRotation` 推进，并把 `Rigidbody.velocity` / `angularVelocity` 同步为实际推进速度（保持主机副本速度连续；v0.2.1 起不再用于物品松手速度继承）；跟随期间临时开启刚体插值（退出/清理时还原原始插值模式）；目标超过 0.5 秒未更新则停止跟随、交还原版模拟。
- **退出与重入**：仅在强制位移（默认 `强制位移判定距离` 3m 且速率异常，或重生/控件失活/运动学，抑制窗口 `强制位移回退保持` 默认 2s）、主机看门狗硬上限（残差 > `漂移硬上限` 默认 1.5m 持续 ≥ `漂移超限时长` 默认 3s → `drift_revoke` + `Ack(Ready=false)`）、熔断、关闭补丁、链路断开时退出干预期；常驻模式退出后冷却为 0，抑制/2s 撤销窗口结束即自动重新介入；按需模式仍按触发/冷却规则。
- **实际效果判定（HUD + CSV）**：
  - 客机：干预期的原版 `RunCorrection` 被跳过时，用当前 `GetServerGlobalPosition() - 本机位置`（含单向延迟）估算原版本帧会施加的纠正量：`num6 = Lerp(1,2,(gap-1.25)/1.25)`，`estimate = gap × num6`。`estimate ≥ 效果阈值（米）`（默认 0.05，0.01–0.5）→ 立即判定"有实际效果"，HUD 显示「干预中」，并保持 `效果保持（秒）`（默认 2，0.5–5）；超过保持时长无新达标 → 回落「监测中」。估算不是原版精确复现，只作显示与写行门控。
  - 主机：不重算估算，靠协议 v5 的 `EffectActive` 位镜像：某已握手客机 0.5s 内有 coord、且最近一次带 `EffectActive=1` 的时间在 `效果保持` 内 → 主机处于效果态（HUD 绿、`residual` 采样启用）。
  - 按需模式（`常开模式=false`）共用同一判定，只在本帧未交还（确实跳过原版纠正）时才算效果。
  - 降级语义不变：未开启=黄；已启用但通道未就绪/未握手/熔断 → 文字仍为「监测中」但变红；已启用且正常但无实际效果 = 青蓝「监测中」；有实际效果 = 绿「干预中」。
- **强制位移回退**：主客机各自检测重生（`m_bRespawning`）、控件失活（`!controls.enabled`，大炮/传送门）、刚体 kinematic、相邻 coord 跳变（主机窗口 1s / 客机 0.25s，> `强制位移判定距离` 且速率 >15m/s），命中即撤销/退出干预并进入抑制窗口。
- **事件瞬间姿态与携带物品（v0.2.1 对齐参照路线）**：客机在 `Place` / `Throw` / `Take` 消息发出瞬间补发 `IsEvent` 姿态包（不节流，`Seq` 为本次事件绑定键）；只有 `Throw`/`Take` 另发 `OpcodeEventItem=7`，且仅当物品确实挂在厨师手下（`transform.IsChildOf(chef.transform)`）才附带当前位姿（否则回退 `ClientPlayerAttachmentCarrier.TakeItem` 前缀同帧抓到的脱离前位姿；都没有则不发）。物品包 `Seq` = 同一次事件包的 `Seq`、`Velocity` 恒 0（不采样/不继承速度）。主机只消费 0.45s 内新鲜事件姿态（一次性、仅干预期实体）；`Place` 只借角色姿态（距离 ≤ `事件姿态最大借用距离` 默认 6m），物品落点交给原版吸附/放置；`Throw`/`Take` 还必须：物品包绑定 `Seq` 一致（1s 内）、主机侧 `InspectCarriedItem(Default)` 的 `ServerPhysicalAttachment.IsAttached()` 且物品是厨师子节点、快照物品实体与主机携带物一致（`Throw` 还要求消息物品实体即该携带物），全部满足才按精确位姿摆放物品本体与容器，否则整体不借用按原版处理。原版 `OnChefEvent` 返回后还原角色主机值；物品只在 `transform.parent` 仍是借用前父节点时还原 `localPosition/localRotation` 与容器，已投出/放下的物品留在事件位姿由原版物理接管，**不写任何物品/容器速度**。
- **协议 v5**：`ProtocolVersion=5`，在报文末尾 `IsEvent` 之后增加 1 bit `EffectActive`（所有消息都带该位，仅 coord 使用）；`OpcodeEventItem=7` 复用原布局（v0.2.1 起 `Seq`=配对事件 coord 的 `Seq`、`Velocity` 恒 0）。**v0.2.0/v0.2.1 与 v0.1.8 及更早版本不互通**：异版本包直接丢弃并限流记一次 `version_dropped`；主机与所有客机必须统一到 v0.2.1（与 v0.2.0 报文互通但事件语义需两端 v0.2.1）。
- 按需模式（`常开模式=false`）保留 v0.1.8 的触发/交还/冷却规则：客机只读观察原版 `RunCorrection` 实际纠正量（`单次纠偏阈值` 默认 0.25m、`触发窗口` 2s、`触发次数` 3）触发；交还判据仍为「主机最近下发位置 - 本机位置」≤ `交还纠偏阈值` 连续 `交还稳定时长`（移动中天然大于阈值，实际只在站定后满足）；冷却 `触发冷却`。

## 交互逻辑延迟探针

- 目标动作：`PickUp` / `Place` / `Take` / `Interact` / `TriggerInteract` / `Throw`。
- 口径是**逻辑延迟**（客机状态机接受新状态的时刻），不是动画或画面延迟。
- 主机与客机时钟不同源：两侧各自记录本地毫秒，分析时以 `total_ms - proc_ms` 估算网络与排队部分。
- 只读观察，不改参数、返回值或游戏状态；配置项 `诊断 → 交互延迟探针`，并受 `诊断 → 启用诊断` / `输出诊断表` 约束。

## 降级兜底表现层平滑

- 默认关闭（`兜底平滑 → 启用兜底平滑=false`），仅在客机未处于干预期或已熔断降级时起作用，主机不启用。
- 仅渲染期临时偏移角色模型子物体并在渲染后立即还原，不写物理、速度或位置记录；不影响状态徽标判定。
- 异常立即全量还原、停用自身并汇入熔断；检测到已加载的同类平滑插件程序集时不自启。
