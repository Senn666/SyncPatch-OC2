# SyncPatchOC2 构建说明

## 环境

- .NET SDK（本机实测 8.0.300 / 10.0.301 均可）+ `Microsoft.NETFramework.ReferenceAssemblies.net35` 1.0.3（已缓存）
- 目标框架：`net35`；BepInEx 5 x86；Windows / Steam 版 Overcooked! 2（Unity 2017.4.8f1 / Mono）

## 构建

游戏目录不写入仓库，构建时通过参数或环境变量注入：

```bash
# 方式 A：命令行参数
dotnet build src/SyncPatchOC2/SyncPatchOC2.csproj \
  -p:GameRoot="<Steam 库>/steamapps/common/Overcooked! 2"

# 方式 B：环境变量
export OC2_SYNCPATCH_GAMEROOT="<Steam 库>/steamapps/common/Overcooked! 2"
dotnet build src/SyncPatchOC2/SyncPatchOC2.csproj
```

产物：`src/SyncPatchOC2/bin/Debug/SyncPatchOC2.dll`（`.gitignore` 已排除 bin/obj）。
**本插件不会自动部署到游戏目录**；请手动取用产物。

## 引用程序集

全部来自游戏目录，`<Private>false</Private>`，不随产物复制：

| 引用 | 来源 |
|---|---|
| BepInEx / 0Harmony | `BepInEx/core/` |
| UnityEngine / CoreModule / PhysicsModule / IMGUIModule / Assembly-CSharp | `Overcooked2_Data/Managed/` |

BitStream（`BitStreamWriter` / `BitStreamReader`）类型在 `Assembly-CSharp.dll` 内，无需单独引用。

## 配置段一览

生成于 `BepInEx/config/com.senn.oc2.syncpatch.cfg`（首次运行后可见）。补丁默认关闭、徽标常驻；
配置管理器（F1）中按以下中文分组显示（共 7 段）：

| 段 | 配置项 | 默认 | 含义 |
|---|---|---|---|
| 基础 | 启用补丁 | false | 总开关；关时完全按原版运行；配置管理器中切换即时生效 |
| 诊断 | 启用诊断 / 详细日志 / 输出诊断表 / 诊断表最大行数 / 交互延迟探针 | true / false / true / 5000 / true | 本地日志、诊断 CSV、只读交互延迟探针 |
| 连接 | 心跳间隔（秒） / 心跳超时（秒） / 实体重识别间隔（秒） / 坐标上报频率（Hz） | 1 / 3 / 1 / 10 | 握手心跳、超时降级、换关实体重识别、**干预期**位置+朝向上报（2–30Hz） |
| 同步与保护 | 事件姿态最大借用距离（米） / 熔断次数 / 熔断窗口（秒） | 6 / 8 / 60 | 事件瞬间临时借用客机姿态（含携带物品容器）的距离上限、异常熔断；旧值 2.5 自动迁移为 6 |
| 按需介入 | 常开模式 / 主机跟随半衰期（毫秒） / 主机跟随最高速度（米/秒） / 主机跟随转向限速（度/秒） / 强制位移判定距离（米） / 强制位移回退保持（秒） / 触发窗口（秒） / 触发次数 / 单次纠偏阈值（米） / 触发冷却（秒） / 最短介入（秒） / 交还稳定时长（秒） / 交还纠偏阈值（米） / 漂移硬上限（米） / 漂移超限时长（秒） | false / 80 / 6 / 720 / 3 / 2 / 2 / 3 / 0.25 / 5 / 3 / 2 / 0.15 / 1.5 / 3 | 干预期主机平滑跟随（10–500ms / 0.5–20m/s / 90–1440°/s）、强制位移判定（1–10m）与回退保持（0.5–10s）、按需触发（v0.1.8：原版实际纠正量）/交还/冷却、看门狗兜底；`常开模式=true` 则握手后一直干预；v0.1.7 已移除合成轴追走 3 项配置 |
| 兜底平滑 | 启用兜底平滑 / 最大视觉偏移（米） / 偏移半衰期（毫秒） | false / 0.38 / 36 | 监测期或降级期的表现层兜底平滑（默认关闭） |
| 状态徽标 | 字体大小 / 背景透明度 / 水平偏移（像素） / 垂直偏移（像素） / 始终显示 / 状态变化显示秒数 | 14 / 0 / 20 / 20 / true / 3 | 左下角状态文字 |

> 旧英文段（`General` / `Diagnostics` / `Handshake` / `Coord` / `Handover` / `Safety` / `Probe` / `FallbackSmooth` / `StatusHud`）
> 及已废弃键（v0.1.3 前旧中文键、v0.1.4 旧看门狗键、v0.1.6 追走 3 项）在首次加载时**按配置文件原文读取并迁移取值**到对应中文键
> （v0.1.7 修复：BepInEx 5 把未绑定键保存为 orphan，`file.Keys` / `TryGetEntry` / `Remove` 均看不到它们，旧迁移实际未生效）。
> 旧键行仍会作为无害 orphan 保留在 `.cfg` 里，不再绑定、不再生效；v0.1.5 的 `2.5 → 6` 迁移现在会真正生效。

## 状态徽标

左下角 IMGUI 小字，始终显示：`SyncPatch` 白色前缀 + 三态词分色——

| 文案 | 颜色 | 条件 |
|---|---|---|
| `未开启` | 黄 | `基础 → 启用补丁=false` |
| `监测中` | 青 `#4FC3F7` | 补丁开、按原版运行中（未介入） |
| `干预中` | 绿 `#69F0AE` | 客户端当前正在干预；主机侧则有任一客机正在干预 |

降级时文字仍为 `监测中`，但**转红 `#FF5252`**：通道未就绪、熔断触发、hook 未安装、客机握手/心跳应答丢失，或本机角色未知。
`始终显示=false` 时改为状态变化后显示数秒再隐藏。

> 配置生效方式：hook 随插件加载**常驻安装**，所有回调按开关放行原版。
> 用配置管理器（F1 面板）修改 `基础 → 启用补丁` **运行中即时生效**，无需重启：打开即重置握手并接入通道，
> 关闭即立即放行原版并清理视觉偏移；其余数值项（`按需介入` 阈值、`常开模式`、`兜底平滑` 等）同样即时生效。
> 若直接编辑磁盘上的 `.cfg` 文件，BepInEx 5 不监听文件变化，仍需**重启游戏**后才读到新值。

## 按需介入（v0.1.3 起，协议 v4）

- **默认按需模式**（`常开模式=false`）：未触发时完全按原版运行——不发坐标、主机不写刚体位置，仿真曲线即原版曲线。
  - 客机只读观察原版 `RunCorrection`：**v0.1.8 起量的是原版这一次实际施加的纠正量**——调用前后刚体位移跳变（`Teleport`/直接落位）与弹簧速度脉冲（`|Δvelocity| / CorrectionForce`，新速度≈0 时不计）取大者；`触发窗口` 内实际纠正量 ≥ `单次纠偏阈值` 达到 `触发次数` 即开始干预（`intervene_start reason=trigger`，`dist=` 为该实际纠正量）。**不再用 `GetServerGlobalPosition() - 本机位置` 作触发**（那是含单向延迟的服务端旧快照差，正常走路也会超阈值）。另以 ≤1Hz 写 `vanilla_corr` 采样（窗口内最大实际纠正量，<0.05m 不写）。
  - 干预期客机跳过原版纠正（`ShouldRunCorrection` 返回 false）并按 `坐标上报频率` 上报位置+朝向；主机不再硬对齐，而是在 `PlayerControls.FixedUpdate` 后置按 `主机跟随半衰期`（默认 80ms）与 `主机跟随最高速度`（默认 6m/s）用 `MovePosition/MoveRotation` 平滑跟随客机上报位置/朝向，不直接改 `velocity`；进入跟随时保存并临时开启刚体插值（`Interpolate`），退出/清理时还原；朝向先 `Slerp` 目标再按 `主机跟随转向限速`（默认 720°/s，90–1440）用 `RotateTowards` 限速；目标超过 0.5 秒未更新则停止跟随、交还原版模拟。
  - **强制位移回退（v0.1.6）**：主机侧在干预期每帧巡检 + 每条 coord 到达时检测 `m_bRespawning`（重生）、`Rigidbody.isKinematic`、`!controls.enabled`（大炮/传送门）与相邻 coord 跳变（> `强制位移判定距离` 默认 3m 且速率 >15m/s），任一命中立即撤销干预（`RevokeHostIntervention`，撤销窗口 = `强制位移回退保持` 默认 2s），清跟随与事件缓存并下发 `Ack(Ready=false)`，CSV 记 `drift_revoke`（detail=`reason=forced_move;trigger=respawn|kinematic|control_disabled|jump;...`）；客机每帧做同样检测（含 ≤0.25s 短时跳变），命中退出干预并进入抑制窗口（默认 2s，期间不触发按需介入、不交还、不统计纠正），CSV 记 `forced_move`。不依赖“是否直属于玩家控制”标志（会被输入包覆写）。
  - 残差（`residual`，供 CSV 与看门狗）在跟随后的主机位置与最近上报位置之间测量；交还阈值（≤0.15m 连续 2s）与看门狗阈值（>1.5m 持续 3s）沿用 v0.1.4，先实测再决定是否调整。
  - **已撤回：主机副本追走（v0.1.6 实验 → v0.1.7 删除）**：v0.1.6 曾把合成移动轴直接发到 `MessageType.Input`（`ControllerStateMessage`，按钮全 0），实测发现会覆盖主机 `ServerInputReceiver` 侧的按钮/朝向/时间戳并干扰玩家真实输入（连续操作时第二个动作丢失、主机副本被推着走造成踢撞），v0.1.7 整体移除相关代码、配置与 `walk_start/walk_end` 事件；主机副本落后时只由平滑跟随与看门狗兜底。
  - 交还：干预期内「主机最近下发位置 - 本机当前位置」（`GetServerGlobalPosition` 原始差，含单向延迟 + 服务端更新间隔）连续 `交还稳定时长` ≤ `交还纠偏阈值` 且已满 `最短介入` → 客机停止上报、恢复原版纠正（`intervene_end reason=handover`），进入 `触发冷却`；主机 1 秒收不到 coord 自动退出（`reason=idle`）。注意：该差值在移动中天然 >0.15m，实际只在站定约 2 秒后交还（v0.1.8 未改此判据，见 `docs/changelog-v0.1.8.md`）。
- **常开模式**（`常开模式=true`）：握手完成即干涉并持续上报，用于对照和验证曲线；被撤销后冷却结束会自动重新介入；不会主动交还。
- **漂移看门狗（主机，v0.1.4 仅保留极宽兜底）**：仅当偏差 > `漂移硬上限`（默认 1.5m）持续 ≥ `漂移超限时长`（默认 3s）才判定为无法收敛，撤销干预并 `Ack(Ready=false)`，客机收到后结束干预（`reason=revoked`）并冷却；v0.1.3 的“静止 + 0.35m”误判判据已移除。
  撤销后 2 秒内忽略在途坐标、心跳应答保持 `Ready=false`；CSV 记 `drift_revoke`（`reason=hard`）。
- 干预期坐标包携带朝向与事件标记；`Place` / `Throw` / `Take`（松手/自由放下）消息发出瞬间补发一条事件姿态包（**v0.1.7 起不节流，每个事件独立一条**），并同一瞬间另发一条 `OpcodeEventItem=7` 携带此时携带物品的实体 ID、世界位置、速度与水平朝向（复用 v4 的 148 字节布局：`EntityId`=厨师、`LastSeq`=物品、`Position/Velocity/Forward`=物品位姿、`Seq`=事件物品包序号；旧版忽略未知 opcode）。携带中的物品刚体速度为 0 时，回退使用客机厨师刚体速度（水平），作为松手后的初速。
  主机把 `IsEvent` 姿态单独缓存（**v0.1.7：一次性消费**，0.45s 内有效，且仅当该实体处于主机干预期）；**不再回退普通 coord 的陈旧姿态**（旧版 `matched=last` 会把事件放在滞后位置生效）。事件到达但没有新鲜事件姿态时直接按原版处理并记 `matched=none;applied=0`。事件物品缓存 1s，`Throw` 按 `EntityID` 匹配物品，`Place`/`Take` 传 0 按厨师取最近一条。处理原版 `OnChefEvent` 前临时借用姿态（距离 ≤ `事件姿态最大借用距离`，默认 6m），物品实体匹配则按精确位姿借用，否则退回角色相对变换；原版方法返回后**立即还原**角色主机原值；同时借用时按同一刚体变换把角色当前携带的物品本体与物理容器移到事件位姿：
  - 事件返回后物品仍挂在角色身上（失败/未脱离）→ 物品与容器一并还原；
  - 物品已被投出或放下（脱离携带）→ 不还原物品，让它从事件位姿自然飞出/落下；**v0.1.7：若此时主机侧物品容器几乎无速度（<0.5m/s）且不是 kinematic，则写入客机上报的事件物品速度**（通常为行走速度），复现“走着放下被甩出”；已带投掷速度或已吸附（台面等）时不覆盖。
  CSV 记 `event_pose`（`matched=event|none;applied=1|0;item=exact|rigid|none;vel=0|1;lag_ms=...`）与 `event_result`（`action=...;held=1|0`，`held=1` 表示事件处理后厨师仍携带物品，即原版侧未生效/被拒绝）；不改判定规则、不改分数与工序，也不解决交互响应延迟（见 `docs/roadmap.md` R6）。
- 协议 `ProtocolVersion=4`（报文布局与 v3 相同但语义变更），v0.1.6 新增卡片内 opcode 7：与 v0.1.2 及更早版本不互通，异版本包直接丢弃并限流记一次 `version_dropped`；**建议主机与所有客机统一使用 v0.1.8**（v0.1.3–v0.1.7 报文兼容，但强制位移回退、插值/转向限速、事件物品精确位姿、松手速度继承与修正后的按需触发需两端均为 v0.1.8）。

## 诊断 CSV

`BepInEx/diagnostics.csv`：`time,role,entity,event,residual,seq,rtt,detail`。
只记事件与偏差采样，不记坐标绝对值；超过 `诊断 → 诊断表最大行数` 时重写为最近的这些行。
主要事件：`payload_registered` / `version_dropped` / `hello` / `rehandshake` / `ack` / `intervene_start` / `intervene_end` / `drift_revoke` / `forced_move` / `residual` / `vanilla_corr` / `event_pose` / `event_result` / `align_failed` / `coord_rejected` / `packet_loss` / `heartbeat_timeout` / `ack_timeout` / `entity_changed` / `probe_client` / `probe_host`（详见 `docs/diagnostics.md`；`walk_start` / `walk_end` 已随追走在 v0.1.7 删除）。

## 交互逻辑延迟探针（只读）

- 口径：按键 → 客机状态机真正生效（逻辑延迟，不是动画/画面延迟）。
- 客机 CSV 事件 `probe_client`：detail=`action=...;total_ms=...`（未配对超时写 `result=timeout`）。
- 主机 CSV 事件 `probe_host`：detail=`action=...;proc_ms=...`（主机处理该交互事件耗时）。
- 动作：`PickUp` / `Place` / `Take` / `Interact` / `TriggerInteract` / `Throw`。
- 主机与客机时钟不同源，两侧各自记本地毫秒；用 `total_ms - proc_ms` 估算网络+排队部分。
- 纯只读观察，不修改任何参数、返回值或游戏状态；`诊断 → 交互延迟探针=false` 或关 `输出诊断表` 即停止记录。

## 降级兜底表现层平滑（默认关闭）

- 触发：`兜底平滑 → 启用兜底平滑=true` 且本机为客机、**当前未处于干预期**（监测期 / 降级期）；主机永不启用。
- 做法：FixedUpdate 前后只读差分检测纠正跳跃 → 误差按半衰期衰减、限幅 0.38m；
  仅在 `Camera.onPreCull` 临时偏移子物体 `Chef` 的 localPosition，`Camera.onPostRender` 立即还原。
- 不写根位置 / 物理 / 速度 / 位置记录；`StatusHud` 仍按实际状态显示（不会因此变绿）。
- 安全阀：y 跳变 >0.26m 或水平跳变 >1.55m 清空误差；父物体切换（平台）清空；
  帧时长异常/暂停清空；异常立即全量还原、一次性停用并汇入熔断；
  已加载程序集名含 `smooth` / `rubber` / `jitter` / `snap` 的第三方插件时保守不自启。

## 当前阶段

v0.1.8（协议 `ProtocolVersion=4`）：阶段 3 + 按需介入（默认原版运行；**v0.1.8 起触发改为看原版本次实际纠正量**，不再看含延迟的服务端旧快照距离，检测到真实反复回弹才临时介入、稳定即交还）+ `vanilla_corr` 诊断采样 +
干预期主机物理帧有界平滑跟随（半衰期 80ms / 最高 6m/s / 转向 720°/s，MovePosition/MoveRotation，不改速度，跟随期临时开启刚体插值并还原）+ 残差跟随之后测量 +
事件姿态借用同步携带物品本体与物理容器（事件姿态一次性消费、仅干预期、仅 Place/Throw/Take、不再回退陈旧姿态），事件瞬间另发 `OpcodeEventItem=7` 携带物品精确位姿与速度（匹配则按精确位姿放置；松手后容器几乎无速度则继承客机速度，走动放下被甩出）+ 借用距离上限 6m +
强制位移回退（重生/大炮/传送门/异常跳变 → 撤销干预或抑制按需触发 2s）+ 看门狗极宽硬上限兜底（残差 >1.5m 持续 ≥3s）+ 撤回合成轴追走（v0.1.7，不再触碰原版 Input 通道）+ 配置旧键按原文迁移修复 + 三态状态徽标 + 中文配置页（7 段）。
**协议 v4 与 v0.1.3–v0.1.7 报文兼容，但不兼容 v0.1.2 及更早版本；新行为需主机与客机均为 v0.1.8 才完整生效，建议全员 v0.1.8。**
**全部运行时行为待私人联机实测**（无第二设备；修正后的按需触发频率/阈值（配 `vanilla_corr`）、强制位移触发阈值/抑制窗口、跟随插值/转向限速、事件物品精确位姿与松手速度衔接、事件被原版接受与否（`event_result`）均需实测确认）。
