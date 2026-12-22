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
| 按需介入 | 常开模式 / 主机跟随半衰期（毫秒） / 主机跟随最高速度（米/秒） / 触发窗口（秒） / 触发次数 / 单次纠偏阈值（米） / 触发冷却（秒） / 最短介入（秒） / 交还稳定时长（秒） / 交还纠偏阈值（米） / 漂移硬上限（米） / 漂移超限时长（秒） | false / 80 / 6 / 2 / 3 / 0.25 / 5 / 3 / 2 / 0.15 / 1.5 / 3 | 干预期主机平滑跟随（10–500ms / 0.5–20m/s 夹取）、按需触发/交还/冷却、看门狗兜底；`常开模式=true` 则握手后一直干预 |
| 兜底平滑 | 启用兜底平滑 / 最大视觉偏移（米） / 偏移半衰期（毫秒） | false / 0.38 / 36 | 监测期或降级期的表现层兜底平滑（默认关闭） |
| 状态徽标 | 字体大小 / 背景透明度 / 水平偏移（像素） / 垂直偏移（像素） / 始终显示 / 状态变化显示秒数 | 14 / 0 / 20 / 20 / true / 3 | 左下角状态文字 |

> 旧英文段（`General` / `Diagnostics` / `Handshake` / `Coord` / `Handover` / `Safety` / `Probe` / `FallbackSmooth` / `StatusHud`）
> 首次加载时自动迁移到对应中文键并移除；v0.1.3 之前未发布的旧中文键（同步与保护下的软切换/收敛等 5 项）也会被清理，无需手动处理。
> v0.1.4 的旧看门狗键（`静止漂移阈值（米）` / `漂移持续时间（秒）`）会自动移除；v0.1.5 会把仍为旧默认值 `2.5` 的 `事件姿态最大借用距离（米）` 迁移为 `6`。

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
  - 客机只读观察原版 `RunCorrection` 若不跳过会产生的纠偏距离；`触发窗口` 内单次 ≥ `单次纠偏阈值` 的纠偏达到 `触发次数` 即开始干预（`intervene_start reason=trigger`）。
  - 干预期客机跳过原版纠正（`ShouldRunCorrection` 返回 false）并按 `坐标上报频率` 上报位置+朝向；主机不再硬对齐，而是在 `PlayerControls.FixedUpdate` 后置按 `主机跟随半衰期`（默认 80ms）与 `主机跟随最高速度`（默认 6m/s）用 `MovePosition/MoveRotation` 平滑跟随客机上报位置/朝向，不直接改 `velocity`；目标超过 0.5 秒未更新则停止跟随、交还原版模拟。
  - 残差（`residual`，供 CSV 与看门狗）在跟随后的主机位置与最近上报位置之间测量；交还阈值（≤0.15m 连续 2s）与看门狗阈值（>1.5m 持续 3s）沿用 v0.1.4，先实测再决定是否调整。
  - 交还：纠偏量连续 `交还稳定时长` ≤ `交还纠偏阈值` 且已满 `最短介入` → 客机停止上报、恢复原版纠正（`intervene_end reason=handover`），进入 `触发冷却`；主机 1 秒收不到 coord 自动退出（`reason=idle`）。
- **常开模式**（`常开模式=true`）：握手完成即干涉并持续上报，用于对照和验证曲线；被撤销后冷却结束会自动重新介入；不会主动交还。
- **漂移看门狗（主机，v0.1.4 仅保留极宽兜底）**：仅当偏差 > `漂移硬上限`（默认 1.5m）持续 ≥ `漂移超限时长`（默认 3s）才判定为无法收敛，撤销干预并 `Ack(Ready=false)`，客机收到后结束干预（`reason=revoked`）并冷却；v0.1.3 的“静止 + 0.35m”误判判据已移除。
  撤销后 2 秒内忽略在途坐标、心跳应答保持 `Ready=false`；CSV 记 `drift_revoke`（`reason=hard`）。
- 干预期坐标包携带朝向与事件标记；`Place` / `Throw` 消息发出瞬间补发一条事件姿态包（≥50ms 间隔）。
  主机处理原版 `OnChefEvent` 前临时借用这份姿态（距离 ≤ `事件姿态最大借用距离`，默认 6m），原版方法返回后**立即还原**角色主机原值；同时借用时按同一刚体变换把角色当前携带的物品本体与物理容器移到事件位姿：
  - 事件返回后物品仍挂在角色身上（失败/未脱离）→ 物品与容器一并还原；
  - 物品已被投出或放下（脱离携带）→ 不还原物品，让它从事件位姿自然飞出/落下。
  CSV 记 `event_pose`（`matched=event|last;applied=1|0;lag_ms=...`）；不改判定规则、不改分数与工序，也不解决交互响应延迟（见 `docs/roadmap.md` R6）。
- 协议 `ProtocolVersion=4`：与 v0.1.2 及更早版本不互通，异版本包直接丢弃并限流记一次 `version_dropped`；**主机必须更新到 v0.1.5**（v0.1.3 / v0.1.4 报文兼容，但平滑跟随与携带物品同步在主机侧，建议主机与所有客机统一到 v0.1.5）。

## 诊断 CSV

`BepInEx/diagnostics.csv`：`time,role,entity,event,residual,seq,rtt,detail`。
只记事件与偏差采样，不记坐标绝对值；超过 `诊断 → 诊断表最大行数` 时重写为最近的这些行。
主要事件：`payload_registered` / `version_dropped` / `hello` / `rehandshake` / `ack` / `intervene_start` / `intervene_end` / `drift_revoke` / `residual` / `event_pose` / `align_failed` / `coord_rejected` / `packet_loss` / `heartbeat_timeout` / `ack_timeout` / `entity_changed` / `probe_client` / `probe_host`（详见 `docs/diagnostics.md`）。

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

v0.1.5（协议 `ProtocolVersion=4`）：阶段 3 + 按需介入（默认原版运行，检测到反复回弹才临时介入、稳定即交还）+
干预期主机物理帧有界平滑跟随（默认半衰期 80ms / 最高 6m/s，MovePosition/MoveRotation，不改速度）+ 残差跟随之后测量 +
事件姿态借用同步携带物品本体与物理容器（未脱离则还原、已投出/放下则留在事件位姿）+ 借用距离上限 6m（旧 2.5 自动迁移）+
看门狗极宽硬上限兜底（残差 >1.5m 持续 ≥3s）+ 三态状态徽标（未开启 / 监测中 / 干预中）+ 中文配置页（7 段）。
**协议 v4 与 v0.1.3/0.1.4 报文兼容，但不兼容 v0.1.2 及更早版本；平滑跟随与物品同步在主机侧，主机必须更新到 v0.1.5。**
**全部运行时行为待私人联机实测**（无第二设备；平滑跟随曲线、跟随阈值、看门狗 1.5m/3s、投掷/放置起点与事件姿态视觉衔接均需实测确认）。
