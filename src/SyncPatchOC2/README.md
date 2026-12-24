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
| 诊断 | 启用诊断 / 详细日志 / 输出诊断表 / 诊断表最大行数 / 交互延迟探针 | true / false / true / 5000 / true | 本地日志、单文件诊断 CSV（只记有作用数据）、只读交互延迟探针 |
| 连接 | 心跳间隔（秒） / 心跳超时（秒） / 实体重识别间隔（秒） / 坐标上报频率（Hz） | 1 / 3 / 1 / 30 | 握手心跳、超时降级、换关实体重识别、**干预期（默认常驻）**位置+朝向上报（2–60Hz） |
| 同步与保护 | 事件姿态最大借用距离（米） / 熔断次数 / 熔断窗口（秒） | 6 / 8 / 60 | 事件瞬间临时借用客机姿态（含携带物品容器）的距离上限、异常熔断；旧值 2.5 自动迁移为 6 |
| 按需介入 | 常开模式 / 主机跟随半衰期（毫秒） / 主机跟随最高速度（米/秒） / 主机跟随转向限速（度/秒） / 效果阈值（米） / 效果保持（秒） / 强制位移判定距离（米） / 强制位移回退保持（秒） / 触发窗口（秒） / 触发次数 / 单次纠偏阈值（米） / 触发冷却（秒） / 最短介入（秒） / 交还稳定时长（秒） / 交还纠偏阈值（米） / 漂移硬上限（米） / 漂移超限时长（秒） | true / 40 / 15 / 1440 / 0.05 / 2 / 3 / 2 / 2 / 3 / 0.25 / 5 / 3 / 2 / 0.15 / 1.5 / 3 | `常开模式=true`（默认）为常驻客机权威；`false` 为按需介入。含主机平滑跟随参数（10–500ms / 0.5–30m/s / 90–2880°/s）、实际效果判定（0.01–0.5m / 0.5–5s）、强制位移判定（1–10m）与回退保持（0.5–10s）、按需触发/交还/冷却、看门狗兜底 |
| 兜底平滑 | 启用兜底平滑 / 最大视觉偏移（米） / 偏移半衰期（毫秒） | false / 0.38 / 36 | 按需监测期或降级期的表现层兜底平滑（默认关闭） |
| 状态徽标 | 字体大小 / 背景透明度 / 水平偏移（像素） / 垂直偏移（像素） / 始终显示 / 状态变化显示秒数 | 14 / 0 / 20 / 20 / true / 3 | 左下角状态文字 |

> 旧英文段（`General` / `Diagnostics` / `Handshake` / `Coord` / `Handover` / `Safety` / `Probe` / `FallbackSmooth` / `StatusHud`）
> 及已废弃键（v0.1.3 前旧中文键、v0.1.4 旧看门狗键、v0.1.6 追走 3 项）在首次加载时**按配置文件原文读取并迁移取值**到对应中文键
> （BepInEx 5 把未绑定键保存为 orphan，`file.Keys` / `TryGetEntry` / `Remove` 看不到它们）。
> 旧键行会作为无害 orphan 保留在 `.cfg` 里，不再绑定、不再生效。
> v0.2.0 新增旧默认值迁移：`常开模式 false→true`、`坐标上报频率 10→30`、`跟随半衰期 80→40`、`最高速度 6→15`、`转向限速 720→1440`
> （仅当文件里仍是旧默认值且当前绑定值为新默认时迁移；用户明确改过的值保留）。

## 状态徽标

左下角 IMGUI 小字，始终显示：`SyncPatch` 白色前缀 + 三态词分色——

| 文案 | 颜色 | 条件 |
|---|---|---|
| `未开启` | 黄 | `基础 → 启用补丁=false` |
| `监测中` | 青 `#4FC3F7` | 补丁开、已启用且当前**无实际效果**（常驻模式刚握手前/被抑制窗口/按需未触发） |
| `干预中` | 绿 `#69F0AE` | **有实际效果**：客机估算原版本帧纠正量 ≥ `效果阈值` 并保持 `效果保持`；主机镜像到至少一个客机的效果位并保持同样时长 |

降级时文字仍为 `监测中`，但**转红 `#FF5252`**：通道未就绪、熔断触发、hook 未安装、客机握手/心跳应答丢失，或本机角色未知。
`始终显示=false` 时改为状态变化后显示数秒再隐藏。

> 配置生效方式：hook 随插件加载**常驻安装**，所有回调按开关放行原版。
> 用配置管理器（F1 面板）修改 `基础 → 启用补丁` **运行中即时生效**，无需重启：打开即重置握手并接入通道，
> 关闭即立即放行原版并清理视觉偏移；其余数值项（`按需介入` 阈值、`常开模式`、`兜底平滑` 等）同样即时生效。
> 若直接编辑磁盘上的 `.cfg` 文件，BepInEx 5 不监听文件变化，仍需**重启游戏**后才读到新值。

## 常驻客机权威（v0.2.0 默认，协议 v5）

- **模式**（`常开模式=true`，默认）：握手（`ack`）完成后客机立即进入干预期并持续按 `坐标上报频率`（默认 30Hz，2–60）上报位置/朝向/速度；**取消稳定交还循环**（`handover` 仅属按需模式）。
- **客机**：干预期跳过原版 `RunCorrection` 纠正（`ShouldRunCorrection` 返回 false）；每帧读取「主机最近下发位置与本机位置之差」估算本帧原版会施加的纠正量（`gap × num6`，`num6=Lerp(1,2,(gap-1.25)/1.25)`），`≥ 效果阈值`（默认 0.05m）即标记实际效果并保持 `效果保持`（默认 2s），驱动 HUD 与 CSV `effect_start/end`。
- **主机**：收到 coord 后更新平滑跟随目标（物理帧后置由 `HostFollowPatch` 调 `StepHostFollow`）：
  - 位置：`MovePosition(current + step)`，`step = (target - current) * α`（`α = 1 - 0.5^(dt/halfLife)`，半衰期默认 40ms），按 `最高速度`（默认 15m/s）限幅；随后把 `Rigidbody.velocity` 同步为 `step / dt`（同一上限），保持速度连续；
  - 朝向：`Quaternion.Slerp` 后按 `转向限速`（默认 1440°/s）`RotateTowards` 限幅，`MoveRotation`，并同步 `angularVelocity` 为实际旋转速度（`freezeRotation` 时跳过）；
  - 进入跟随时保存并临时开启刚体插值（`Interpolate`），退出/清理/重置时还原；目标超过 0.5s 未更新则停止跟随、交还原版；
  - 目标过期或实体不可跟（kinematic/重生/控件失活）时清理跟随状态。
  - 同时镜像客机效果位（协议 v5 `EffectActive`）：已握手客机 0.5s 内有 coord 且最近效果位在 `效果保持` 内 → 主机效果态（HUD 绿、`residual` 采样启用；`effect_start/end` 写主机行，`est_m=-1;src=peer`）。
- **退出与重入**：强制位移（主机 `drift_revoke reason=forced_move` / 客机 `forced_move`，抑制窗口默认 2s）、看门狗硬上限（主机 `drift_revoke reason=hard` + `Ack(Ready=false)`）、熔断、关开关、链路断开；常驻模式退出后冷却为 0，窗口结束自动重新介入（`intervene_start reason=always_on`）。
- **事件瞬间姿态与物品（v0.2.1 对齐参照路线）**：客机在 `Place / Throw / Take`（松手/自由放下）消息发出瞬间补发 `IsEvent` 姿态包（不节流，每个事件独立一条，`Seq` 为本次事件绑定键）；**只有 `Throw`/`Take`** 再另发 `OpcodeEventItem=7` 物品包，且仅当物品 `transform.IsChildOf(chef.transform)` 才附带当前位姿（否则回退 `ClientPlayerAttachmentCarrier.TakeItem` 前缀同帧抓取的位姿；都没有则不发），物品包 `Seq` = 同一次事件 coord 的 `Seq`、`Velocity` 恒 0（不再采样/上报速度）。主机只消费 0.45s 内新鲜事件姿态（一次性、仅当该实体处于主机干预期）；`Place` 只借用角色姿态（距离 ≤ `事件姿态最大借用距离` 默认 6m），物品落点交给原版吸附/放置；`Throw`/`Take` 必须物品包 `Seq` 与事件一致（1s 内）、主机侧 `InspectCarriedItem(Default)` 的 `ServerPhysicalAttachment.IsAttached()` 且物品是厨师子节点、快照物品实体与主机携带物一致（`Throw` 还要求 `msg.EntityID` 即该物品），全部满足才按精确位姿摆放物品，否则**整体不借用**按原版处理。原版 `OnChefEvent` 返回后还原角色主机值；物品只在 `transform.parent` 仍是借用前父节点时还原 `localPosition/localRotation` 与容器，已投出/放下的物品留在事件位姿交给原版物理，**不写/不继承任何物品速度**。CSV `event_pose`（`matched=event|none;applied=1|0;item=exact|none|na;lag_ms=...`，`Place` 记 `na`）与 `event_result`（`action=...;held=1|0`，`held=1` 表示原版侧未生效）。不改判定规则、不改分数与工序。
- **看门狗兜底**：仅当跟随后的残差 > `漂移硬上限`（默认 1.5m）持续 ≥ `漂移超限时长`（默认 3s）才撤销干预并 `Ack(Ready=false)`；撤销后 2 秒内忽略在途 coord。
- **按需模式（`常开模式=false`）**：沿用 v0.1.8——平时按原版运行，客机只读观察原版 `RunCorrection` 实际纠正量（`单次纠偏阈值` / `触发窗口` / `触发次数`）达到条件才临时介入，稳定后交还并冷却；触发/交还/冷却参数保持原语义；HUD/effect 判定与常驻模式共用，只在本帧未交还（确实跳过原版纠正）时计入。
- **协议 v5**：`ProtocolVersion=5`，在报文 `IsEvent` 后增加 1 bit `EffectActive`（所有消息写读，仅 coord 使用）；`OpcodeEventItem=7` 复用原布局（v0.2.1 起 `Seq`=配对事件 coord 的 Seq、`Velocity` 恒 0）。**与 ≤v0.1.8 不互通**，异版本包直接丢弃并限流记一次 `version_dropped`；**主机与所有客机必须统一 v0.2.1**（报文与 v0.2.0 互通，但事件物品语义需两端 v0.2.1）。

## 诊断 CSV（v0.2.0）

`BepInEx/diagnostics.csv`，单文件持续追加，列：`time,sid,ver,role,entity,event,value,seq,rtt,detail`
（`time`=`yyyy-MM-dd HH:mm:ss.fff`；`sid`=`yyyyMMdd-NN`；`ver`=插件版本；无值数值列统一 `-1`；`detail` 严格 `k=v;k=v`）。
每次启动写 `session_start`（角色+本地实体+参数快照 `proto/send_hz/mode/effect_thr/effect_hold/follow_half_ms/follow_max_mps/turn_dps/patch/diag/probe`），退出写 `session_end`（`reason=quit`）。
**只记有作用的数据**：正常握手/保活（`payload_registered` / `hello` / `rehandshake` / `ack`）不写行；异常、干预、效果、事件姿态/物品、探针照写；`residual` 仅在主机效果保持期 2Hz 写。
超出 `诊断表最大行数` 时整会话删除最旧会话；旧 8 列文件启动时就地升级为新 10 列（`sid=-1;ver=legacy`）。事件字典与裁剪/迁移规则见 `docs/diagnostics.md`。

## 交互逻辑延迟探针（只读）

- 口径：按键 → 客机状态机真正生效（逻辑延迟，不是动画/画面延迟）。
- 客机 CSV 事件 `probe_client`：detail=`action=...;total_ms=...`（未配对超时写 `result=timeout`）。
- 主机 CSV 事件 `probe_host`：detail=`action=...;proc_ms=...`（主机处理该交互事件耗时）。
- 动作：`PickUp` / `Place` / `Take` / `Interact` / `TriggerInteract` / `Throw`。
- 主机与客机时钟不同源，两侧各自记本地毫秒；用 `total_ms - proc_ms` 估算网络+排队部分。
- 纯只读观察，不修改任何参数、返回值或游戏状态；`诊断 → 交互延迟探针=false` 或关 `输出诊断表` 即停止记录。

## 降级兜底表现层平滑（默认关闭）

- 触发：`兜底平滑 → 启用兜底平滑=true` 且本机为客机、**当前未处于干预期**（按需监测期 / 降级期）；主机永不启用。
- 做法：FixedUpdate 前后只读差分检测纠正跳跃 → 误差按半衰期衰减、限幅 0.38m；
  仅在 `Camera.onPreCull` 临时偏移子物体 `Chef` 的 localPosition，`Camera.onPostRender` 立即还原。
- 不写根位置 / 物理 / 速度 / 位置记录；`StatusHud` 仍按实际状态显示（不会因此变绿）。
- 安全阀：y 跳变 >0.26m 或水平跳变 >1.55m 清空误差；父物体切换（平台）清空；
  帧时长异常/暂停清空；异常立即全量还原、一次性停用并汇入熔断；
  已加载程序集名含 `smooth` / `rubber` / `jitter` / `snap` 的第三方插件时保守不自启。

## 当前阶段

v0.2.1（协议仍 `ProtocolVersion=5`，报文布局不变）：阶段 3 + 在 v0.2.0（**默认常驻客机权威**：握手后客机持续 30Hz 上报、跳过原版纠正；主机物理帧 40ms/15m/s/1440°/s 平滑跟随并同步 velocity/angularVelocity；**实际效果 HUD** 与 `effect_start/end`；**诊断 CSV v2**；强制位移回退 + 三态徽标 + 中文配置页 7 段；按需模式保留为可选）基础上，**事件物品逻辑对齐参照路线**：删除松手速度继承（客户端不采速度、主机不写物品速度）；物品位姿只在 `Throw`/`Take` 应用且客户端必须物品挂在手下才附带、主机必须物品仍挂在手上且实体匹配（`Place` 只借角色姿态）；物品包用事件 coord 的 `Seq` 绑定同一次事件；事件后仅父节点未变的物品还原 `local` 位姿。另新增 `ClientPlayerAttachmentCarrier.TakeItem` 前缀同帧兜底抓取。
**协议 v5，与 ≤v0.1.8 不互通；主机与所有客机必须统一到 v0.2.1**（与 v0.2.0 报文互通但不建议混装）。
**全部运行时行为待私人联机实测**（无第二设备；连丢连续投掷/放置、走动中松手落点、`event_pose` 的 `item=exact|none|na` 分布、常驻模式曲线与跟随速度同步观感、效果阈值/保持时间下 HUD 切换与 `effect_start/end`、`residual` 门控、强制位移/撤销后重入、CSV 会话行/裁剪/旧文件升级、按需模式回归均需实测确认）。
